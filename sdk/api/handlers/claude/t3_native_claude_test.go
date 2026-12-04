package claude

import (
	"context"
	"fmt"
	"net/http"
	"net/http/httptest"
	"os"
	"os/exec"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	"github.com/gin-gonic/gin"
	"github.com/router-for-me/CLIProxyAPI/v8/internal/config"
	"github.com/router-for-me/CLIProxyAPI/v8/internal/registry"
	runtimeexecutor "github.com/router-for-me/CLIProxyAPI/v8/internal/runtime/executor"
	"github.com/router-for-me/CLIProxyAPI/v8/sdk/api/handlers"
	coreauth "github.com/router-for-me/CLIProxyAPI/v8/sdk/cliproxy/auth"
)

// Exercise the installed Claude harness through Messages -> Codex translation,
// with local fake credentials and quota errors; no provider account is accessed.
func TestT3NativeClaudeThroughCodexPool(t *testing.T) {
	binary := os.Getenv("T3_CLAUDE_TEST_BINARY")
	if binary == "" {
		t.Skip("set T3_CLAUDE_TEST_BINARY to test native Claude Code")
	}
	gin.SetMode(gin.TestMode)
	const model = "gpt-6.1-sol"
	var failed, completed atomic.Int32
	upstream := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Header.Get("Authorization") == "Bearer exhausted" {
			failed.Add(1)
			w.Header().Set("Content-Type", "application/json")
			w.WriteHeader(http.StatusTooManyRequests)
			_, _ = fmt.Fprint(w, `{"error":{"type":"usage_limit_reached","resets_in_seconds":3600}}`)
			return
		}
		completed.Add(1)
		w.Header().Set("Content-Type", "text/event-stream")
		item := `{"type":"message","id":"msg-claude","role":"assistant","phase":"final","content":[{"type":"output_text","text":"t3-claude-ok"}]}`
		for _, event := range []string{
			`{"type":"response.created","response":{"id":"resp-claude","model":"gpt-6.1-sol","status":"in_progress"}}`,
			`{"type":"response.output_item.added","output_index":0,"item":{"type":"message","id":"msg-claude","role":"assistant","content":[]}}`,
			`{"type":"response.content_part.added","output_index":0,"content_index":0,"part":{"type":"output_text","text":""}}`,
			`{"type":"response.output_text.delta","output_index":0,"content_index":0,"delta":"t3-claude-ok"}`,
			`{"type":"response.output_item.done","output_index":0,"item":` + item + `}`,
			`{"type":"response.completed","response":{"id":"resp-claude","model":"gpt-6.1-sol","status":"completed","output":[` + item + `],"usage":{"input_tokens":10,"output_tokens":5,"total_tokens":15}}}`,
		} {
			_, _ = fmt.Fprintf(w, "data: %s\n\n", event)
		}
	}))
	defer upstream.Close()
	cfg := &config.Config{RequestRetry: 1, MaxRetryCredentials: 5, Codex: config.CodexConfig{StreamBootstrapBuffering: true}}
	manager := coreauth.NewManager(nil, &coreauth.FillFirstSelector{}, nil)
	manager.SetConfig(cfg)
	manager.SetRetryConfig(1, 0, 5)
	manager.RegisterExecutor(runtimeexecutor.NewCodexExecutor(cfg))
	for i, key := range []string{"exhausted", "healthy"} {
		id := "t3-claude-" + key
		if _, err := manager.Register(context.Background(), &coreauth.Auth{ID: id, Provider: "codex", Status: coreauth.StatusActive,
			Attributes: map[string]string{"api_key": key, "base_url": upstream.URL, "priority": fmt.Sprint(10 - i)}}); err != nil {
			t.Fatal(err)
		}
		registry.GetGlobalRegistry().RegisterClient(id, "codex", []*registry.ModelInfo{{ID: model}})
		defer registry.GetGlobalRegistry().UnregisterClient(id)
	}
	h := NewClaudeCodeAPIHandler(handlers.NewBaseAPIHandlers(&cfg.SDKConfig, manager))
	router := gin.New()
	router.POST("/v1/messages", h.ClaudeMessages)
	router.POST("/v1/messages/count_tokens", h.ClaudeCountTokens)
	server := httptest.NewServer(router)
	defer server.Close()
	home := t.TempDir()
	ctx, cancel := context.WithTimeout(context.Background(), 45*time.Second)
	defer cancel()
	command := exec.CommandContext(ctx, binary, "-p", "Reply with the completion text.", "--model", model, "--output-format", "json", "--strict-mcp-config", "--no-session-persistence")
	command.Dir = home
	command.Env = append(os.Environ(), "CLAUDE_CONFIG_DIR="+home, "ANTHROPIC_BASE_URL="+server.URL, "ANTHROPIC_AUTH_TOKEN=native-test-client", "ANTHROPIC_API_KEY=",
		"ANTHROPIC_DEFAULT_HAIKU_MODEL="+model, "ANTHROPIC_DEFAULT_SONNET_MODEL="+model, "ANTHROPIC_DEFAULT_OPUS_MODEL="+model,
		"CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC=1", "DISABLE_AUTOUPDATER=1")
	output, err := command.CombinedOutput()
	if err != nil {
		t.Fatalf("native Claude failed: %v; %.900s", err, output)
	}
	if !strings.Contains(string(output), "t3-claude-ok") || failed.Load() == 0 || completed.Load() == 0 {
		t.Fatalf("missing completion or quota failover: rejected=%d completed=%d output=%.900s", failed.Load(), completed.Load(), output)
	}
	t.Logf("Native Claude Code consumed translated Codex streaming output after quota failover (%d rejected, %d completed)", failed.Load(), completed.Load())
}
