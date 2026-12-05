#!/usr/bin/env bash
set -euo pipefail

: "${TAG:?Release tag is required}"
: "${REPO:?Repository is required}"
: "${GH_TOKEN:?GitHub Actions token is required}"
: "${GITHUB_ACTOR:?GitHub actor is required}"
[[ "$TAG" =~ ^v[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]] || { echo 'Invalid release tag' >&2; exit 1; }
cd "${1:?Package directory is required}"

sha256sum -c SHA256SUMS.txt
source_sha=''
for arch in x64 arm64; do
  metadata=$(unzip -p "mProx-windows-${arch}.zip" BUILD.json)
  jq -e --arg version "${TAG#v}" --arg runtime "win-${arch}; self-contained .NET 9" \
    '.version == $version and .runtime == $runtime and .sourceDirty == false and (.sourceCommit | test("^[0-9a-f]{40}$"))' \
    <<< "$metadata" >/dev/null
  sha=$(jq -r .sourceCommit <<< "$metadata")
  [[ -z "$source_sha" || "$source_sha" == "$sha" ]] || { echo 'Architecture source commits differ' >&2; exit 1; }
  source_sha=$sha
done

registry="ghcr.io/${REPO,,}-windows"
reference="${registry}:${TAG}"
printf '%s' "$GH_TOKEN" | oras login ghcr.io --username "$GITHUB_ACTOR" --password-stdin
trap 'oras logout ghcr.io >/dev/null 2>&1 || true' EXIT
oras push --image-spec v1.0 --artifact-type application/vnd.mprox.windows.bundle.v1 "$reference" \
  --annotation "org.opencontainers.image.source=https://github.com/${REPO}" \
  --annotation "org.opencontainers.image.url=https://github.com/${REPO}/releases/tag/${TAG}" \
  --annotation "org.opencontainers.image.title=mProx portable Windows downloads" \
  --annotation "org.opencontainers.image.description=Windows x64 and ARM64 ZIP bundles. Download and extract from GitHub Releases, or pull with ORAS. This artifact is not a runnable container." \
  --annotation "org.opencontainers.image.version=${TAG}" \
  --annotation "org.opencontainers.image.revision=${source_sha}" \
  --annotation 'org.opencontainers.image.licenses=MIT' \
  mProx-windows-x64.zip:application/zip mProx-windows-arm64.zip:application/zip SHA256SUMS.txt:text/plain

# Confirm the registry received exactly the files published in Releases.
oras manifest fetch "$reference" > registry-manifest.json
for file in mProx-windows-x64.zip mProx-windows-arm64.zip SHA256SUMS.txt; do
  digest="sha256:$(sha256sum "$file" | cut -d ' ' -f1)"
  jq -e --arg file "$file" --arg digest "$digest" \
    'any(.layers[]; .annotations["org.opencontainers.image.title"] == $file and .digest == $digest)' \
    registry-manifest.json >/dev/null
done
oras tag "$reference" "${TAG#v}"
printf 'Published Windows bundle: %s\n' "$reference"
