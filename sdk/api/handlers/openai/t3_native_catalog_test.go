package openai

import (
	"fmt"
	"net/http/httptest"
	"sync/atomic"
	"testing"

	"github.com/MoeForge/moego/ojson"
	"github.com/gin-gonic/gin"
	"github.com/router-for-me/CLIProxyAPI/v8/internal/config"
	"github.com/router-for-me/CLIProxyAPI/v8/internal/registry"
	"github.com/router-for-me/CLIProxyAPI/v8/sdk/api/handlers"
)

func TestT3NativeProxyModelDiscovery(t *testing.T) {
	gin.SetMode(gin.TestMode)
	const model = "t3-proxy-only-model"
	registry.GetGlobalRegistry().RegisterClient("t3-catalog-test", "codex", []*registry.ModelInfo{{ID: model}})
	defer registry.GetGlobalRegistry().UnregisterClient("t3-catalog-test")
	cfg := &config.Config{}
	cfg.Client.Codex.OptimizeMultiAgentV2 = true
	h := NewOpenAIAPIHandler(handlers.NewBaseAPIHandlers(&cfg.SDKConfig, nil))
	router := gin.New()
	var requests atomic.Int32
	router.GET("/v1/models", func(c *gin.Context) {
		requests.Add(1)
		if c.GetHeader("Authorization") != "Bearer catalog-test-client" {
			t.Error("native model catalog did not authenticate with the local proxy key")
		}
		h.OpenAIModels(c)
	})
	server := httptest.NewServer(router)
	defer server.Close()
	client := startT3NativeClient(t, t.TempDir(), `model_provider="t3proxy"`, `features.api_key_model_discovery=true`,
		fmt.Sprintf(`model_providers.t3proxy={name="T3 Proxy",base_url=%q,model_catalog_url=%q,wire_api="responses",requires_openai_auth=false,supports_websockets=true,experimental_bearer_token="catalog-test-client"}`, server.URL+"/v1", server.URL+"/v1/models"))
	response := client.rpc(t, "model/list", map[string]any{})
	for _, entry := range ojson.GetBytes(response, "data").Array() {
		if entry.Get("model").String() == model {
			t.Logf("Proxy catalog reached native model/list via %d request(s)", requests.Load())
			return
		}
	}
	t.Fatalf("proxy-only model missing from native model/list; catalog requests=%d", requests.Load())
}
