param([string]$Go = 'go', [string]$Version = '0.0.0-dev')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
Push-Location $repo
try {
    dotnet publish windows/mProx/mProx.csproj -c Release -p:Version=$Version -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist/windows --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed' }
    & $Go build -trimpath -ldflags "-X main.version=$Version" -o dist/windows/mprox-core.exe ./cmd/mprox-core
    if ($LASTEXITCODE -ne 0) { throw 'Core build failed' }
    Copy-Item -LiteralPath LICENSE -Destination dist/windows/LICENSE
    Copy-Item -LiteralPath windows/compatibility.csv -Destination dist/windows/compatibility.csv
    Copy-Item -LiteralPath windows/versions.json -Destination dist/windows/versions.json
    Copy-Item -LiteralPath windows/README.md -Destination dist/windows/README.md
    Copy-Item -LiteralPath windows/VALIDATION.md -Destination dist/windows/VALIDATION.md
    Copy-Item -LiteralPath windows/CODE-COMPATIBILITY.md -Destination dist/windows/CODE-COMPATIBILITY.md
    $binaries = @('mProx.exe', 'mprox-core.exe')
    $hashes = $binaries | ForEach-Object { (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path 'dist/windows' $_)).Hash.ToLowerInvariant() + '  ' + $_ }
    [System.IO.File]::WriteAllText((Join-Path $repo 'dist/windows/SHA256SUMS.txt'), ($hashes -join "`n") + "`n", [System.Text.UTF8Encoding]::new($false))
    $provenance = [ordered]@{
        version = $Version
        sourceCommit = (git rev-parse HEAD).Trim()
        sourceDirty = [bool](git status --porcelain --untracked-files=normal)
        builtAt = [DateTimeOffset]::UtcNow.ToString('O')
        runtime = 'win-x64; self-contained .NET 9'
    } | ConvertTo-Json
    [System.IO.File]::WriteAllText((Join-Path $repo 'dist/windows/BUILD.json'), $provenance, [System.Text.UTF8Encoding]::new($false))
    $package = @('mProx.exe', 'mprox-core.exe', 'LICENSE', 'compatibility.csv', 'versions.json', 'README.md', 'VALIDATION.md', 'CODE-COMPATIBILITY.md', 'SHA256SUMS.txt', 'BUILD.json')
    $packagePaths = $package | ForEach-Object { Join-Path $repo ('dist/windows/' + $_) }
    Compress-Archive -LiteralPath $packagePaths -DestinationPath (Join-Path $repo 'dist/mProx-windows-x64.zip') -Force
    Get-FileHash -Algorithm SHA256 -LiteralPath dist/windows/mProx.exe,dist/windows/mprox-core.exe,dist/mProx-windows-x64.zip
} finally { Pop-Location }
