param([string]$Go = 'go')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
Push-Location $repo
try {
    dotnet publish windows/T3Proxy/T3Proxy.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist/windows --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed' }
    & $Go build -trimpath -o dist/windows/t3proxy-core.exe ./cmd/t3proxy-core
    if ($LASTEXITCODE -ne 0) { throw 'Core build failed' }
    Copy-Item -LiteralPath LICENSE -Destination dist/windows/LICENSE
    Copy-Item -LiteralPath windows/compatibility.csv -Destination dist/windows/compatibility.csv
    Copy-Item -LiteralPath windows/upstream.json -Destination dist/windows/upstream.json
    Copy-Item -LiteralPath windows/README.md -Destination dist/windows/README.md
    Copy-Item -LiteralPath windows/VALIDATION.md -Destination dist/windows/VALIDATION.md
    Copy-Item -LiteralPath windows/CODE-COMPATIBILITY.md -Destination dist/windows/CODE-COMPATIBILITY.md
    $binaries = @('T3Proxy.exe', 't3proxy-core.exe')
    $hashes = $binaries | ForEach-Object { (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path 'dist/windows' $_)).Hash.ToLowerInvariant() + '  ' + $_ }
    [System.IO.File]::WriteAllText((Join-Path $repo 'dist/windows/SHA256SUMS.txt'), ($hashes -join "`n") + "`n", [System.Text.UTF8Encoding]::new($false))
    $provenance = [ordered]@{
        sourceCommit = (git rev-parse HEAD).Trim()
        sourceDirty = [bool](git status --porcelain --untracked-files=normal)
        builtAt = [DateTimeOffset]::UtcNow.ToString('O')
        runtime = 'win-x64; self-contained .NET 9'
    } | ConvertTo-Json
    [System.IO.File]::WriteAllText((Join-Path $repo 'dist/windows/BUILD.json'), $provenance, [System.Text.UTF8Encoding]::new($false))
    $package = @('T3Proxy.exe', 't3proxy-core.exe', 'LICENSE', 'compatibility.csv', 'upstream.json', 'README.md', 'VALIDATION.md', 'CODE-COMPATIBILITY.md', 'SHA256SUMS.txt', 'BUILD.json')
    $packagePaths = $package | ForEach-Object { Join-Path $repo ('dist/windows/' + $_) }
    Compress-Archive -LiteralPath $packagePaths -DestinationPath (Join-Path $repo 'dist/T3Proxy-windows-x64.zip') -Force
    Get-FileHash -Algorithm SHA256 -LiteralPath dist/windows/T3Proxy.exe,dist/windows/t3proxy-core.exe,dist/T3Proxy-windows-x64.zip
} finally { Pop-Location }
