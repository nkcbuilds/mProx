package main

import (
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/router-for-me/CLIProxyAPI/v8/internal/config"
)

func TestT3DesktopProfile(t *testing.T) {
	raw, err := os.ReadFile("../../windows/profile.t3.yaml")
	if err != nil {
		t.Fatal(err)
	}
	path := filepath.Join(t.TempDir(), "config.yaml")
	content := strings.NewReplacer("{{CLIENT_KEY}}", strings.Repeat("c", 64), "{{MANAGEMENT_KEY}}", strings.Repeat("m", 64), "{{AUTH_DIR}}", "C:/test/auths").Replace(string(raw))
	if err = os.WriteFile(path, []byte(content), 0600); err != nil {
		t.Fatal(err)
	}
	cfg, err := config.LoadConfig(path)
	if err != nil {
		t.Fatal(err)
	}
	if cfg.Host != "127.0.0.1" || cfg.Port != 8317 || cfg.RemoteManagement.AllowRemote || !cfg.RemoteManagement.DisableControlPanel {
		t.Fatal("profile must expose only a local API without the old web panel")
	}
	if !cfg.Routing.SessionAffinity || cfg.Routing.SessionAffinityRebindOn != "quota" || cfg.Routing.SessionAffinityTTL != "168h" {
		t.Fatal("profile lost its stable session routing")
	}
	if cfg.Routing.SessionAffinitySubagents == nil || !*cfg.Routing.SessionAffinitySubagents {
		t.Fatal("subagents must retain their parent binding")
	}
	if !cfg.Codex.ResponseSteering || !cfg.Codex.StreamBootstrapBuffering || !cfg.Client.Codex.OptimizeMultiAgentV2 {
		t.Fatal("Codex protocol compatibility settings were not loaded")
	}
	if cfg.DisableCooling || !cfg.SaveCooldownStatus || !cfg.UsageStatisticsEnabled || cfg.RequestLog {
		t.Fatal("cooldown, usage, or private logging settings were not loaded")
	}
	if cfg.MaxRetryCredentials != 5 || cfg.MaxRetryInterval != 0 || cfg.RequestRetry != 1 || cfg.AuthDir != "C:/test/auths" {
		t.Fatal("retry or credential directory settings were not loaded")
	}
}
