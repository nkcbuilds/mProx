package openai

import (
	"context"
	"fmt"
	"net/http"
	"net/http/httptest"
	"strings"
	"sync"
	"sync/atomic"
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

func TestT3NativeModelSwitchAndConcurrentForks(t *testing.T) {
	gin.SetMode(gin.TestMode)
	models := []string{"gpt-6.1-sol", "gpt-6.1-luna"}
	var mu sync.Mutex
	usage := map[string]int{}
	observed := map[string]bool{}
	var sequence atomic.Int32
	var active atomic.Int32
	parallelReady := make(chan struct{})
	upstream := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		credential := strings.TrimPrefix(r.Header.Get("Authorization"), "Bearer ")
		connection := sequence.Add(1)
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
			if ojson.GetBytes(raw, "generate").Type == ojson.False {
				id := fmt.Sprintf("warm-%d", connection)
				_ = conn.WriteMessage(websocket.TextMessage, []byte(fmt.Sprintf(`{"type":"response.created","response":{"id":%q,"status":"in_progress"}}`, id)))
				_ = conn.WriteMessage(websocket.TextMessage, []byte(fmt.Sprintf(`{"type":"response.completed","response":{"id":%q,"status":"completed","output":[]}}`, id)))
				continue
			}
			model := ojson.GetBytes(raw, "model").String()
			mu.Lock()
			count := usage[credential]
			usage[credential]++
			observed[model] = true
			mu.Unlock()
			if count >= 2 {
				_ = conn.WriteMessage(websocket.TextMessage, []byte(`{"type":"error","status":429,"error":{"type":"usage_limit_reached","resets_in_seconds":3600}}`))
				continue
			}
			id := fmt.Sprintf("response-%d-%d", connection, count)
			_ = conn.WriteMessage(websocket.TextMessage, []byte(fmt.Sprintf(`{"type":"response.created","response":{"id":%q,"status":"in_progress"}}`, id)))
			if strings.Contains(string(raw), "concurrent-fork-") {
				if active.Add(1) == 2 {
					close(parallelReady)
				}
				select {
				case <-parallelReady:
				case <-time.After(8 * time.Second):
					t.Error("forks never reached upstream concurrently")
					return
				}
			}
			item := fmt.Sprintf(`{"type":"message","id":%q,"role":"assistant","phase":"final","content":[{"type":"output_text","text":"model completed"}]}`, "msg-"+id)
			for _, frame := range []string{
				fmt.Sprintf(`{"type":"response.output_item.added","output_index":0,"item":%s}`, item),
				fmt.Sprintf(`{"type":"response.output_item.done","output_index":0,"item":%s}`, item),
				fmt.Sprintf(`{"type":"response.completed","response":{"id":%q,"status":"completed","output":[%s],"usage":{"input_tokens":5,"output_tokens":3,"total_tokens":8}}}`, id, item),
			} {
				if errWrite := conn.WriteMessage(websocket.TextMessage, []byte(frame)); errWrite != nil {
					return
				}
			}
		}
	}))
	defer upstream.Close()
	cfg := &config.Config{RequestRetry: 1, MaxRetryCredentials: 5, Codex: config.CodexConfig{ResponseSteering: true, StreamBootstrapBuffering: true}}
	cfg.Client.Codex.OptimizeMultiAgentV2 = true
	cfg.Routing.SessionAffinity = true
	cfg.Routing.SessionAffinityRebindOn = "quota"
	selector := coreauth.NewSessionAffinitySelectorWithConfig(coreauth.SessionAffinityConfig{Fallback: &coreauth.FillFirstSelector{}, TTL: time.Hour, RebindOn: "quota"})
	defer selector.Stop()
	manager := coreauth.NewManager(nil, selector, nil)
	manager.SetConfig(cfg)
	manager.SetRetryConfig(1, 0, 5)
	manager.RegisterExecutor(runtimeexecutor.NewCodexAutoExecutor(cfg))
	for i := 0; i < 5; i++ {
		id := fmt.Sprintf("model-switch-auth-%d", i)
		if _, err := manager.Register(context.Background(), &coreauth.Auth{ID: id, Provider: "codex", Status: coreauth.StatusActive,
			Attributes: map[string]string{"api_key": fmt.Sprint(i), "priority": fmt.Sprint(10 - i), "base_url": upstream.URL, "websockets": "true"}}); err != nil {
			t.Fatal(err)
		}
		registry.GetGlobalRegistry().RegisterClient(id, "codex", []*registry.ModelInfo{{ID: models[0]}, {ID: models[1]}})
		defer registry.GetGlobalRegistry().UnregisterClient(id)
	}
	base := handlers.NewBaseAPIHandlers(&cfg.SDKConfig, manager)
	router := gin.New()
	router.Use(func(c *gin.Context) {
		if c.GetHeader("Authorization") != "Bearer switching-test-client" {
			c.AbortWithStatus(http.StatusUnauthorized)
			return
		}
		c.Next()
	})
	h := NewOpenAIResponsesAPIHandler(base)
	router.GET("/v1/responses", h.ResponsesWebsocket)
	router.POST("/v1/responses", h.Responses)
	router.GET("/v1/models", NewOpenAIAPIHandler(base).OpenAIModels)
	server := httptest.NewServer(router)
	defer server.Close()
	home := t.TempDir()
	client := startT3NativeClient(t, home, `model_provider="t3proxy"`, `features.api_key_model_discovery=true`, fmt.Sprintf(`model_providers.t3proxy={name="T3 Proxy",base_url=%q,model_catalog_url=%q,wire_api="responses",requires_openai_auth=false,supports_websockets=true,experimental_bearer_token="switching-test-client"}`, server.URL+"/v1", server.URL+"/v1/models"))
	started := client.rpc(t, "thread/start", map[string]any{"cwd": home, "model": models[0], "approvalPolicy": "never", "sandbox": "read-only"})
	parent := ojson.GetBytes(started, "thread.id").String()
	if parent == "" {
		t.Fatal("missing native parent thread")
	}
	startTurn := func(thread, model, text string) string {
		t.Helper()
		result := client.rpc(t, "turn/start", map[string]any{"threadId": thread, "model": model, "input": []map[string]string{{"type": "text", "text": text}}})
		id := ojson.GetBytes(result, "turn.id").String()
		if id == "" {
			t.Fatal("missing native turn ID")
		}
		return id
	}
	waitTurns := func(expected map[string]string) {
		t.Helper()
		for len(expected) > 0 {
			event := client.next(t)
			if ojson.GetBytes(event, "method").String() != "turn/completed" {
				continue
			}
			turn := ojson.GetBytes(event, "params.turn.id").String()
			thread, ok := expected[turn]
			if !ok {
				continue
			}
			if got := ojson.GetBytes(event, "params.threadId").String(); got != thread {
				t.Fatalf("completion routed to %q, want %q", got, thread)
			}
			if status := ojson.GetBytes(event, "params.turn.status").String(); status != "completed" {
				t.Fatalf("native turn failed: %s", event)
			}
			delete(expected, turn)
		}
	}
	for i, model := range []string{models[0], models[1], models[0]} {
		id := startTurn(parent, model, fmt.Sprintf("model-switch-%d", i))
		waitTurns(map[string]string{id: parent})
	}
	forks := make([]string, 2)
	for i := range forks {
		response := client.rpc(t, "thread/fork", map[string]any{"threadId": parent})
		forks[i] = ojson.GetBytes(response, "thread.id").String()
		if forks[i] == "" || forks[i] == parent {
			t.Fatal("invalid native fork identity")
		}
	}
	expected := map[string]string{}
	for i, fork := range forks {
		id := startTurn(fork, models[i], fmt.Sprintf("concurrent-fork-%d", i))
		expected[id] = fork
	}
	waitTurns(expected)
	mu.Lock()
	defer mu.Unlock()
	if len(observed) != 2 || len(usage) < 2 || active.Load() != 2 {
		t.Fatalf("coverage incomplete: models=%v accounts=%d concurrent=%d", observed, len(usage), active.Load())
	}
	t.Logf("Two models, three parent turns and two concurrent native forks passed across %d simulated credentials", len(usage))
}
