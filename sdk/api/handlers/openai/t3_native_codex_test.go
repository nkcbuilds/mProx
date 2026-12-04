package openai

import (
	"bufio"
	"context"
	"fmt"
	"io"
	"net/http"
	"net/http/httptest"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/MoeForge/moego/json"
	"github.com/MoeForge/moego/ojson"
	"github.com/gin-gonic/gin"
	"github.com/gorilla/websocket"
	"github.com/router-for-me/CLIProxyAPI/v8/internal/config"
	"github.com/router-for-me/CLIProxyAPI/v8/internal/registry"
	runtimeexecutor "github.com/router-for-me/CLIProxyAPI/v8/internal/runtime/executor"
	"github.com/router-for-me/CLIProxyAPI/v8/sdk/api/handlers"
	coreauth "github.com/router-for-me/CLIProxyAPI/v8/sdk/cliproxy/auth"
)

// This opt-in test runs the actual installed Codex app-server. Only its model
// backend is simulated; no stored user credentials or paid APIs are involved.
func TestT3NativeCodexToolForkResumeAcrossAccounts(t *testing.T) {
	binary := os.Getenv("T3_CODEX_TEST_BINARY")
	if binary == "" {
		t.Skip("set T3_CODEX_TEST_BINARY to exercise the installed Codex runtime")
	}
	gin.SetMode(gin.TestMode)
	const model = "gpt-6.1-sol"
	var mu sync.Mutex
	used := map[string]int{}
	toolIssued := false
	toolOutputSeen := false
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
			if ojson.GetBytes(raw, "generate").Type == ojson.False {
				_ = conn.WriteMessage(websocket.TextMessage, []byte(`{"type":"response.created","response":{"id":"prewarm","status":"in_progress"}}`))
				_ = conn.WriteMessage(websocket.TextMessage, []byte(`{"type":"response.completed","response":{"id":"prewarm","status":"completed","output":[]}}`))
				continue
			}
			mu.Lock()
			count := used[key]
			used[key]++
			if count >= 2 {
				mu.Unlock()
				_ = conn.WriteMessage(websocket.TextMessage, []byte(`{"type":"error","status":429,"error":{"type":"usage_limit_reached","resets_in_seconds":3600}}`))
				continue
			}
			issueTool := !toolIssued
			toolIssued = true
			for _, item := range ojson.GetBytes(raw, "input").Array() {
				output := item.Get("output").String()
				if (item.Get("type").String() == "function_call_output" || item.Get("type").String() == "custom_tool_call_output") && strings.Contains(output, "native-tool-ok") && !strings.Contains(output, "Script failed") {
					toolOutputSeen = true
				}
			}
			mu.Unlock()
			id := fmt.Sprintf("native-%s-%d", key, count)
			item := `{"type":"message","id":"message-final","role":"assistant","phase":"final","content":[{"type":"output_text","text":"Native runtime completed."}]}`
			if issueTool {
				code := `text("native-tool-ok")`
				encoded, _ := json.Marshal(code)
				item = fmt.Sprintf(`{"type":"custom_tool_call","id":"fc-native","call_id":"native-call-1","namespace":"functions","name":"exec","input":%s}`, encoded)
			}
			frames := []string{
				fmt.Sprintf(`{"type":"response.created","response":{"id":%q,"status":"in_progress"}}`, id),
				fmt.Sprintf(`{"type":"response.output_item.added","output_index":0,"item":%s}`, item),
				fmt.Sprintf(`{"type":"response.output_item.done","output_index":0,"item":%s}`, item),
				fmt.Sprintf(`{"type":"response.completed","response":{"id":%q,"status":"completed","output":[%s],"usage":{"input_tokens":30,"output_tokens":10,"total_tokens":40,"input_tokens_details":{"cached_tokens":0}}}}`, id, item),
			}
			for _, frame := range frames {
				if errWrite := conn.WriteMessage(websocket.TextMessage, []byte(frame)); errWrite != nil {
					return
				}
			}
		}
	}))
	defer upstream.Close()
	cfg := &config.Config{RequestRetry: 1, MaxRetryCredentials: 5, Codex: config.CodexConfig{ResponseSteering: true, StreamBootstrapBuffering: true}}
	cfg.Client.Codex.OptimizeMultiAgentV2 = true
	manager := coreauth.NewManager(nil, &coreauth.FillFirstSelector{}, nil)
	manager.SetConfig(cfg)
	manager.SetRetryConfig(1, 0, 5)
	manager.RegisterExecutor(runtimeexecutor.NewCodexAutoExecutor(cfg))
	for i := 0; i < 5; i++ {
		id := fmt.Sprintf("native-test-auth-%d", i)
		if _, err := manager.Register(context.Background(), &coreauth.Auth{ID: id, Provider: "codex", Status: coreauth.StatusActive,
			Attributes: map[string]string{"api_key": fmt.Sprint(i), "priority": fmt.Sprint(10 - i), "base_url": upstream.URL, "websockets": "true"}}); err != nil {
			t.Fatal(err)
		}
		registry.GetGlobalRegistry().RegisterClient(id, "codex", []*registry.ModelInfo{{ID: model}})
		defer registry.GetGlobalRegistry().UnregisterClient(id)
	}
	router := gin.New()
	router.Use(func(c *gin.Context) {
		if c.Request.Header.Get("X-Api-Key") != "native-test-client" {
			c.AbortWithStatus(http.StatusUnauthorized)
			return
		}
		c.Next()
	})
	h := NewOpenAIResponsesAPIHandler(handlers.NewBaseAPIHandlers(&cfg.SDKConfig, manager))
	router.GET("/v1/responses", h.ResponsesWebsocket)
	router.POST("/v1/responses", h.Responses)
	downstream := httptest.NewServer(router)
	defer downstream.Close()
	home := t.TempDir()
	provider := fmt.Sprintf(`{name="T3 Proxy test",base_url=%q,wire_api="responses",requires_openai_auth=false,supports_websockets=true,http_headers={"X-Api-Key"="native-test-client"}}`, downstream.URL+"/v1")
	ctx, cancel := context.WithTimeout(context.Background(), 45*time.Second)
	defer cancel()
	command := exec.CommandContext(ctx, binary, "app-server", "-c", `model_provider="t3proxy_test"`, "-c", "model_providers.t3proxy_test="+provider, "-c", `model="gpt-6.1-sol"`, "-c", `features.plugins=false`)
	command.Env = append(os.Environ(), "CODEX_HOME="+home)
	stdin, err := command.StdinPipe()
	if err != nil {
		t.Fatal(err)
	}
	stdout, err := command.StdoutPipe()
	if err != nil {
		t.Fatal(err)
	}
	stderr, err := command.StderrPipe()
	if err != nil {
		t.Fatal(err)
	}
	if err = command.Start(); err != nil {
		t.Fatal(err)
	}
	defer func() { _ = stdin.Close(); cancel(); _ = command.Wait() }()
	go func() { _, _ = io.Copy(io.Discard, stderr) }()
	lines := make(chan []byte, 256)
	go func() {
		defer close(lines)
		scanner := bufio.NewScanner(stdout)
		scanner.Buffer(make([]byte, 65536), 8*1024*1024)
		for scanner.Scan() {
			lines <- append([]byte(nil), scanner.Bytes()...)
		}
	}()
	next := func() []byte {
		t.Helper()
		select {
		case line, ok := <-lines:
			if !ok {
				t.Fatal("native Codex app-server exited")
			}
			return line
		case <-ctx.Done():
			t.Fatal("native Codex app-server timed out")
			return nil
		}
	}
	seq := 0
	rpc := func(method string, params any) []byte {
		t.Helper()
		seq++
		raw, _ := json.Marshal(map[string]any{"id": seq, "method": method, "params": params})
		if _, errWrite := fmt.Fprintln(stdin, string(raw)); errWrite != nil {
			t.Fatal(errWrite)
		}
		for {
			line := next()
			if ojson.GetBytes(line, "id").Int() != int64(seq) {
				continue
			}
			if e := ojson.GetBytes(line, "error"); e.Exists() {
				t.Fatalf("%s: %s", method, e.Raw)
			}
			return []byte(ojson.GetBytes(line, "result").Raw)
		}
	}
	rpc("initialize", map[string]any{"clientInfo": map[string]string{"name": "t3_proxy_test", "version": "0.1"}, "capabilities": map[string]bool{"experimentalApi": true}})
	_, _ = fmt.Fprintln(stdin, `{"method":"initialized"}`)
	started := rpc("thread/start", map[string]any{"cwd": filepath.ToSlash(home), "model": model, "approvalPolicy": "never", "sandbox": "read-only"})
	thread := ojson.GetBytes(started, "thread.id").String()
	if thread == "" {
		t.Fatal("native runtime did not return thread ID")
	}
	turn := func(id string) {
		t.Helper()
		rpc("turn/start", map[string]any{"threadId": id, "input": []map[string]string{{"type": "text", "text": "Continue the task."}}})
		for {
			line := next()
			if ojson.GetBytes(line, "method").String() == "turn/completed" {
				if status := ojson.GetBytes(line, "params.turn.status").String(); status != "completed" {
					t.Fatalf("native turn ended %q: %s", status, line)
				}
				break
			}
		}
	}
	turn(thread)
	forked := rpc("thread/fork", map[string]any{"threadId": thread})
	fork := ojson.GetBytes(forked, "thread.id").String()
	if fork == "" || fork == thread {
		t.Fatal("native fork did not create an independent thread")
	}
	turn(fork)
	rpc("thread/resume", map[string]any{"threadId": thread})
	turn(thread)
	mu.Lock()
	defer mu.Unlock()
	if !toolOutputSeen {
		t.Fatal("actual native tool output was not returned through the proxy")
	}
	if len(used) < 2 {
		t.Fatalf("native workflow used %d accounts; expected quota-driven switching", len(used))
	}
	t.Logf("Native code-mode tool output, fork, and resumed parent completed across %d simulated accounts", len(used))
}
