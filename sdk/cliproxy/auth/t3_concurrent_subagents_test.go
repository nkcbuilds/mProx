package auth

import (
	"context"
	"fmt"
	"net/http"
	"sync"
	"testing"
	"time"

	cliproxyexecutor "github.com/router-for-me/CLIProxyAPI/v8/sdk/cliproxy/executor"
	cliproxysession "github.com/router-for-me/CLIProxyAPI/v8/sdk/cliproxy/session"
)

func TestT3ConcurrentSubagentIdentityAndAffinity(t *testing.T) {
	selector := NewSessionAffinitySelectorWithConfig(SessionAffinityConfig{Fallback: &RoundRobinSelector{}, TTL: time.Hour, RebindOn: "quota"})
	defer selector.Stop()
	auths := []*Auth{{ID: "t3-account-a", Provider: "codex"}, {ID: "t3-account-b", Provider: "codex"}, {ID: "t3-account-c", Provider: "codex"}}
	type parent struct{ session, model, auth string }
	parents := []parent{{session: "t3-parent-a", model: "gpt-6.1-sol"}, {session: "t3-parent-b", model: "gpt-6.1-luna"}}
	for i := range parents {
		picked, err := selector.Pick(context.Background(), "codex", parents[i].model, cliproxyexecutor.Options{
			Headers: http.Header{"Session-Id": []string{parents[i].session}}, OriginalRequest: []byte(`{"input":"identical prompt"}`), Metadata: map[string]any{},
		}, auths)
		if err != nil {
			t.Fatal(err)
		}
		parents[i].auth = picked.ID
	}
	identities := make(chan string, 64)
	failures := make(chan string, 64)
	var work sync.WaitGroup
	for _, root := range parents {
		for child := 0; child < 32; child++ {
			work.Add(1)
			go func(root parent, child int) {
				defer work.Done()
				thread := fmt.Sprintf("%s-child-%d", root.session, child)
				headers := http.Header{"Session-Id": []string{root.session}, "Thread-Id": []string{thread}, "X-Openai-Subagent": []string{"collab_spawn"},
					"X-Codex-Turn-Metadata": []string{fmt.Sprintf(`{"session_id":%q,"thread_id":%q,"agent_name":%q,"parent_thread_id":%q,"subagent_kind":"thread_spawn"}`, root.session, thread, fmt.Sprintf("/root/child_%d", child), root.session)}}
				info, ok := cliproxysession.ExtractSessionInfo(headers, nil, nil)
				if !ok || !info.IsSubagent || info.ParentSessionID != "codex:"+root.session {
					failures <- "child relationship lost"
					return
				}
				identities <- info.SessionID
				for turn := 0; turn < 4; turn++ {
					picked, err := selector.Pick(context.Background(), "codex", root.model, cliproxyexecutor.Options{Headers: headers, OriginalRequest: []byte(`{"input":"identical prompt"}`), Metadata: map[string]any{}}, auths)
					if err != nil {
						failures <- err.Error()
						return
					}
					if picked.ID != root.auth {
						failures <- fmt.Sprintf("%s selected %s, want parent account %s", thread, picked.ID, root.auth)
						return
					}
				}
			}(root, child)
		}
	}
	work.Wait()
	close(failures)
	close(identities)
	for failure := range failures {
		t.Error(failure)
	}
	unique := map[string]bool{}
	for identity := range identities {
		if unique[identity] {
			t.Errorf("native child identity collided: %s", identity)
		}
		unique[identity] = true
	}
	if len(unique) != 64 {
		t.Fatalf("distinct subagent identities=%d, want 64", len(unique))
	}
	t.Log("64 concurrent child identities retained separate parents and stable account affinity over 256 requests")
}
