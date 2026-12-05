param(
    [string]$Go = 'go',
    [string]$Version = '0.0.0-dev',
    [ValidateSet('x64', 'arm64')][string]$Arch = 'x64'
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$out = 'dist/windows'
$zip = "dist/mProx-windows-$Arch.zip"
Push-Location $repo
try {
    # Start clean so files from another architecture never end up in this package.
    $resolvedOutput = [IO.Path]::GetFullPath((Join-Path $repo $out))
    if (-not $resolvedOutput.StartsWith([IO.Path]::GetFullPath($repo) + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Build output must be inside the repository' }
    if (Test-Path -LiteralPath $resolvedOutput) { Remove-Item -LiteralPath $resolvedOutput -Recurse -Force }
    dotnet publish windows/mProx/mProx.csproj -c Release -p:Version=$Version -r "win-$Arch" --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $out --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed' }
    $env:GOOS = 'windows'; $env:GOARCH = @{ x64 = 'amd64'; arm64 = 'arm64' }[$Arch]; $env:CGO_ENABLED = '0'
    try { & $Go build -trimpath -ldflags "-X main.version=$Version" -o "$out/mprox-core.exe" ./cmd/mprox-core }
    finally { Remove-Item Env:GOOS, Env:GOARCH, Env:CGO_ENABLED -ErrorAction SilentlyContinue }
    if ($LASTEXITCODE -ne 0) { throw 'Core build failed' }
    Copy-Item -LiteralPath LICENSE -Destination "$out/LICENSE"
    foreach ($file in 'compatibility.csv', 'versions.json', 'README.md', 'VALIDATION.md', 'CODE-COMPATIBILITY.md') {
        Copy-Item -LiteralPath "windows/$file" -Destination "$out/$file"
    }
    $binaries = @('mProx.exe', 'mprox-core.exe')
    $hashes = $binaries | ForEach-Object { (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $out $_)).Hash.ToLowerInvariant() + '  ' + $_ }
    [System.IO.File]::WriteAllText((Join-Path $repo "$out/SHA256SUMS.txt"), ($hashes -join "`n") + "`n", [System.Text.UTF8Encoding]::new($false))
    $provenance = [ordered]@{
        version = $Version
        sourceCommit = (git rev-parse HEAD).Trim()
        sourceDirty = [bool](git status --porcelain --untracked-files=normal)
        builtAt = [DateTimeOffset]::UtcNow.ToString('O')
        runtime = "win-$Arch; self-contained .NET 9"
    } | ConvertTo-Json
    [System.IO.File]::WriteAllText((Join-Path $repo "$out/BUILD.json"), $provenance, [System.Text.UTF8Encoding]::new($false))
    $package = $binaries + @('LICENSE', 'compatibility.csv', 'versions.json', 'README.md', 'VALIDATION.md', 'CODE-COMPATIBILITY.md', 'SHA256SUMS.txt', 'BUILD.json')
    $packagePaths = $package | ForEach-Object { Join-Path $repo "$out/$_" }
    Compress-Archive -LiteralPath $packagePaths -DestinationPath (Join-Path $repo $zip) -Force
    Get-FileHash -Algorithm SHA256 -LiteralPath "$out/mProx.exe", "$out/mprox-core.exe", $zip
} finally { Pop-Location }
