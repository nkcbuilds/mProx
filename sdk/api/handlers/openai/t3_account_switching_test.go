package openai

import (
	"context"
	"fmt"
	"net/http"
	"net/http/httptest"
	"strconv"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/MoeForge/moego/ojson"
	"github.com/gin-gonic/gin"
	"github.com/gorilla/websocket"
	"github.com/router-for-me/CLIProxyAPI/v8/internal/config"
	"github.com/router-for-me/CLIProxyAPI/v8/internal/registry"
	runtimeexecutor "github.com/router-for-me/CLIProxyAPI/v8/internal/runtime/executor"
	"github.com/router-for-me/CLIProxyAPI/v8/sdk/api/handlers"
	coreauth "github.com/router-for-me/CLIProxyAPI/v8/sdk/cliproxy/auth"
)

// The upstream rejects an exhausted credential before emitting generated content.
// Each completed turn contains a real tool contract and a stable T3 task identity.
func TestT3FiveAccountSwitchingPreservesTools(t *testing.T) {
	gin.SetMode(gin.TestMode)
	for _, steering := range []bool{false, true} {
		t.Run(fmt.Sprintf("steering=%t", steering), func(t *testing.T) {
			var mu sync.Mutex
			used := map[string]int{}
			const quota = `{"type":"error","status":429,"error":{"type":"usage_limit_reached","resets_in_seconds":3600}}`
			upstream := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
				key := strings.TrimPrefix(r.Header.Get("Authorization"), "Bearer ")
				conn, err := (&websocket.Upgrader{}).Upgrade(w, r, nil)
				if err != nil {
					t.Error(err)
					return
				}
				defer func() { _ = conn.Close() }()
				for {
					_, raw, errRead := conn.ReadMessage()
					if errRead != nil {
						return
					}
					if ojson.GetBytes(raw, "type").String() != "response.create" {
						continue
					}
					mu.Lock()
					count := used[key]
					used[key]++
					mu.Unlock()
					if count > 0 {
						_ = conn.WriteMessage(websocket.TextMessage, []byte(quota))
						continue
					}
					for _, field := range []struct{ path, value string }{
						{"input.#(type==\"function_call\").call_id", "delegate-call"},
						{"input.#(type==\"function_call\").name", "mcp__t3_code__delegate_task"},
						{"input.#(type==\"function_call_output\").call_id", "delegate-call"},
						{"tools.#(name==\"mcp__t3_code__task_status\").type", "function"},
					} {
						if got := ojson.GetBytes(raw, field.path).String(); got != field.value {
							t.Errorf("account %s lost %s: got %q want %q", key, field.path, got, field.value)
						}
					}
					if !strings.Contains(ojson.GetBytes(raw, "input.#(type==\"function_call_output\").output").String(), "t3-task-123") {
						t.Error("T3 task ID lost during credential switch")
					}
					id := "response-" + key
					for _, frame := range []string{
						fmt.Sprintf(`{"type":"response.created","response":{"id":%q,"status":"in_progress"}}`, id),
						fmt.Sprintf(`{"type":"response.output_text.delta","response_id":%q,"delta":"account %s"}`, id, key),
						fmt.Sprintf(`{"type":"response.completed","response":{"id":%q,"status":"completed","output":[{"type":"message","role":"assistant","content":[{"type":"output_text","text":"done"}]}]}}`, id),
					} {
						if errWrite := conn.WriteMessage(websocket.TextMessage, []byte(frame)); errWrite != nil {
							return
						}
					}
				}
			}))
			defer upstream.Close()
			cfg := &config.Config{RequestRetry: 1, MaxRetryCredentials: 5,
				Codex: config.CodexConfig{ResponseSteering: steering, StreamBootstrapBuffering: true}}
			selector := coreauth.NewSessionAffinitySelectorWithConfig(coreauth.SessionAffinityConfig{
				Fallback: &coreauth.FillFirstSelector{}, TTL: 168 * time.Hour, RebindOn: "quota",
			})
			defer selector.Stop()
			cfg.Routing.SessionAffinity = true
			cfg.Routing.SessionAffinityRebindOn = "quota"
			cfg.Client.Codex.OptimizeMultiAgentV2 = true
			manager := coreauth.NewManager(nil, selector, nil)
			manager.SetConfig(cfg)
			manager.SetRetryConfig(1, 0, 5)
			executor := runtimeexecutor.NewCodexAutoExecutor(cfg)
			manager.RegisterExecutor(executor)
			model := fmt.Sprintf("t3-switch-five-%t", steering)
			for i := 0; i < 5; i++ {
				id := fmt.Sprintf("t3-switch-%t-%d", steering, i)
				_, err := manager.Register(context.Background(), &coreauth.Auth{ID: id, Provider: "codex", Status: coreauth.StatusActive,
					Attributes: map[string]string{"api_key": strconv.Itoa(i), "base_url": upstream.URL, "websockets": "true", "priority": strconv.Itoa(10 - i)}})
				if err != nil {
					t.Fatal(err)
				}
				registry.GetGlobalRegistry().RegisterClient(id, "codex", []*registry.ModelInfo{{ID: model}})
				defer registry.GetGlobalRegistry().UnregisterClient(id)
			}
			h := NewOpenAIResponsesAPIHandler(handlers.NewBaseAPIHandlers(&cfg.SDKConfig, manager))
			router := gin.New()
			router.GET("/v1/responses", h.ResponsesWebsocket)
			downstream := httptest.NewServer(router)
			defer downstream.Close()
			conn, _, err := websocket.DefaultDialer.Dial("ws"+strings.TrimPrefix(downstream.URL, "http")+"/v1/responses", http.Header{"Session-Id": []string{"t3-native-parent"}})
			if err != nil {
				t.Fatal(err)
			}
			defer func() { _ = conn.Close() }()
			for turn := 0; turn < 5; turn++ {
				raw := fmt.Sprintf(`{"type":"response.create","model":%q,"input":[{"type":"message","role":"user","content":"continue task %d"},{"type":"function_call","call_id":"delegate-call","name":"mcp__t3_code__delegate_task","arguments":"{\"task\":\"inspect\"}"},{"type":"function_call_output","call_id":"delegate-call","output":"{\"taskId\":\"t3-task-123\",\"status\":\"completed\"}"}],"tools":[{"type":"function","name":"mcp__t3_code__task_status","parameters":{"type":"object","properties":{"taskId":{"type":"string"}}}}]}`, model, turn)
				if err = conn.WriteMessage(websocket.TextMessage, []byte(raw)); err != nil {
					t.Fatal(err)
				}
				for {
					_ = conn.SetReadDeadline(time.Now().Add(8 * time.Second))
					_, frame, errRead := conn.ReadMessage()
					if errRead != nil {
						t.Fatalf("turn %d failed to switch accounts: %v", turn, errRead)
					}
					kind := ojson.GetBytes(frame, "type").String()
					if kind == "error" || kind == "response.failed" {
						t.Fatalf("turn %d returned failure: %s", turn, frame)
					}
					if kind == "response.completed" {
						if got, want := ojson.GetBytes(frame, "response.id").String(), fmt.Sprintf("response-%d", turn); got != want {
							t.Fatalf("response = %q want %q", got, want)
						}
						break
					}
				}
			}
			mu.Lock()
			defer mu.Unlock()
			if len(used) != 5 {
				t.Fatalf("used %d accounts, want five", len(used))
			}
		})
	}
}
