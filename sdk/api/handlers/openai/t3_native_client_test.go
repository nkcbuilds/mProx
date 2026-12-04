package openai

import (
	"bufio"
	"context"
	"fmt"
	"io"
	"os"
	"os/exec"
	"sync"
	"testing"
	"time"

	"github.com/MoeForge/moego/json"
	"github.com/MoeForge/moego/ojson"
)

type t3NativeClient struct {
	ctx      context.Context
	input    io.WriteCloser
	mu       sync.Mutex
	sequence int
	pending  map[int]chan []byte
	events   chan []byte
	done     chan struct{}
}

func startT3NativeClient(t *testing.T, home string, overrides ...string) *t3NativeClient {
	t.Helper()
	binary := os.Getenv("T3_CODEX_TEST_BINARY")
	if binary == "" {
		t.Skip("set T3_CODEX_TEST_BINARY to test the installed native Codex app-server")
	}
	ctx, cancel := context.WithTimeout(context.Background(), 60*time.Second)
	args := []string{"app-server", "-c", `features.plugins=false`}
	for _, override := range overrides {
		args = append(args, "-c", override)
	}
	command := exec.CommandContext(ctx, binary, args...)
	command.Env = append(os.Environ(), "CODEX_HOME="+home)
	input, err := command.StdinPipe()
	if err != nil {
		cancel()
		t.Fatal(err)
	}
	output, err := command.StdoutPipe()
	if err != nil {
		cancel()
		t.Fatal(err)
	}
	command.Stderr = io.Discard
	if err = command.Start(); err != nil {
		cancel()
		t.Fatal(err)
	}
	client := &t3NativeClient{ctx: ctx, input: input, pending: make(map[int]chan []byte), events: make(chan []byte, 512), done: make(chan struct{})}
	t.Cleanup(func() { _ = input.Close(); cancel(); _ = command.Wait() })
	go func() {
		defer close(client.done)
		scanner := bufio.NewScanner(output)
		scanner.Buffer(make([]byte, 65536), 8*1024*1024)
		for scanner.Scan() {
			raw := append([]byte(nil), scanner.Bytes()...)
			id := int(ojson.GetBytes(raw, "id").Int())
			if ojson.GetBytes(raw, "method").String() == "" && id != 0 {
				client.mu.Lock()
				target := client.pending[id]
				delete(client.pending, id)
				client.mu.Unlock()
				if target != nil {
					target <- raw
				}
				continue
			}
			select {
			case client.events <- raw:
			case <-ctx.Done():
				return
			}
		}
	}()
	client.rpc(t, "initialize", map[string]any{"clientInfo": map[string]string{"name": "t3_proxy_compatibility", "version": "0.1"}, "capabilities": map[string]bool{"experimentalApi": true}})
	client.mu.Lock()
	_, err = fmt.Fprintln(input, `{"method":"initialized"}`)
	client.mu.Unlock()
	if err != nil {
		t.Fatal(err)
	}
	return client
}

func (c *t3NativeClient) rpc(t *testing.T, method string, params any) []byte {
	t.Helper()
	c.mu.Lock()
	c.sequence++
	id := c.sequence
	response := make(chan []byte, 1)
	c.pending[id] = response
	raw, err := json.Marshal(map[string]any{"id": id, "method": method, "params": params})
	if err == nil {
		_, err = fmt.Fprintln(c.input, string(raw))
	}
	c.mu.Unlock()
	if err != nil {
		t.Fatal(err)
	}
	select {
	case reply := <-response:
		if failure := ojson.GetBytes(reply, "error"); failure.Exists() {
			t.Fatalf("native %s failed: %s", method, failure.Raw)
		}
		return []byte(ojson.GetBytes(reply, "result").Raw)
	case <-c.done:
		t.Fatalf("native app-server exited during %s", method)
	case <-c.ctx.Done():
		t.Fatalf("native app-server timed out during %s", method)
	}
	return nil
}

func (c *t3NativeClient) next(t *testing.T) []byte {
	t.Helper()
	select {
	case event := <-c.events:
		return event
	case <-c.done:
		t.Fatal("native app-server exited")
	case <-c.ctx.Done():
		t.Fatal("native app-server event timeout")
	}
	return nil
}
