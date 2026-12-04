// mprox-core runs the proxy SDK under the mProx desktop supervisor.
// Model catalogs come from the copies embedded at build time, so the core
// does not poll the original CLIProxyAPI project's catalog servers.
package main

import (
	"bufio"
	"context"
	"errors"
	"flag"
	"fmt"
	"io"
	"os"
	"os/signal"
	"strings"
	"syscall"

	"github.com/router-for-me/CLIProxyAPI/v8/internal/buildinfo"
	"github.com/router-for-me/CLIProxyAPI/v8/internal/config"
	"github.com/router-for-me/CLIProxyAPI/v8/internal/logging"
	"github.com/router-for-me/CLIProxyAPI/v8/internal/registry"
	_ "github.com/router-for-me/CLIProxyAPI/v8/internal/translator"
	sdkAuth "github.com/router-for-me/CLIProxyAPI/v8/sdk/auth"
	"github.com/router-for-me/CLIProxyAPI/v8/sdk/cliproxy"
)

// version is set at build time with -ldflags "-X main.version=...".
var version = "dev"

func main() { os.Exit(run()) }

func run() int {
	path := flag.String("config", "", "Path to the private mProx configuration")
	supervised := flag.Bool("supervised", false, "Stop on supervisor stdin EOF or a stop command")
	flag.Parse()
	logging.SetupBaseLogger()
	buildinfo.Version = "mprox-" + version
	registry.SetLocalModelCatalogs(true)
	if *path == "" {
		fmt.Fprintln(os.Stderr, "--config is required")
		return 2
	}
	cfg, err := config.LoadConfig(*path)
	if err != nil {
		fmt.Fprintln(os.Stderr, "Cannot load proxy configuration:", err)
		return 1
	}
	sdkAuth.RegisterTokenStore(sdkAuth.NewFileTokenStore())
	ctx, cancel := signal.NotifyContext(context.Background(), syscall.SIGINT, syscall.SIGTERM)
	defer cancel()
	if *supervised {
		go watchSupervisor(os.Stdin, cancel)
	}
	service, err := cliproxy.NewBuilder().WithConfig(cfg).WithConfigPath(*path).Build()
	if err != nil {
		fmt.Fprintln(os.Stderr, "Cannot initialize proxy:", err)
		return 1
	}
	if err = service.Run(ctx); err != nil && !errors.Is(err, context.Canceled) {
		fmt.Fprintln(os.Stderr, "Proxy stopped:", err)
		return 1
	}
	return 0
}

func watchSupervisor(input io.Reader, cancel context.CancelFunc) {
	defer cancel()
	scanner := bufio.NewScanner(input)
	for scanner.Scan() {
		if strings.TrimSpace(scanner.Text()) == "stop" {
			return
		}
	}
}
