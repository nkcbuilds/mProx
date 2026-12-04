package main

import (
	"strings"
	"testing"
)

func TestSupervisorCancellation(t *testing.T) {
	for _, input := range []string{"", "stop\n", "ignored\nstop\n", "ignored\n"} {
		cancelled := 0
		watchSupervisor(strings.NewReader(input), func() { cancelled++ })
		if cancelled != 1 {
			t.Fatalf("input %q cancelled %d times", input, cancelled)
		}
	}
}
