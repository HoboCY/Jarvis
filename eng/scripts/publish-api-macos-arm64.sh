#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
artifact_root="$repo_root/artifacts/services"
configuration="${JARVIS_BUILD_CONFIGURATION:-Release}"
publish_parent="${TMPDIR:-/tmp}/jarvis-api-publish"
if [[ -e "$publish_parent" ]]; then
  echo "A previous standalone API publish is still using $publish_parent; refusing to overlap publishes." >&2
  exit 1
fi
mkdir "$publish_parent"
publish_root="$publish_parent/source"

cleanup() {
  rm -rf "$publish_parent"
}
trap cleanup EXIT

if [[ "$(uname -s)" != "Darwin" ]]; then
  echo "publish-api-macos-arm64.sh requires macOS." >&2
  exit 2
fi

lock_snapshot() {
  while IFS= read -r lock_file; do
    shasum -a 256 "$repo_root/$lock_file"
  done < <(git -C "$repo_root" ls-files '*packages.lock.json' | sort)
}

lock_snapshot_before="$(lock_snapshot)"

mkdir -p "$publish_root/src" "$publish_root/eng"
credential_exclusions="$(node "$repo_root/eng/scripts/artifact-file-policy.mjs" --rsync-excludes)"
source_exclusions=(--exclude bin --exclude obj --exclude packages.lock.json)
while IFS= read -r pattern; do
  source_exclusions+=(--exclude "$pattern")
done <<< "$credential_exclusions"
rsync -a "${source_exclusions[@]}" "$repo_root/src/backend" "$publish_root/src/"
for root_file in Directory.Build.props Directory.Packages.props NuGet.config global.json; do
  cp "$repo_root/$root_file" "$publish_root/$root_file"
done
cp "$repo_root/eng/versions.json" "$publish_root/eng/versions.json"

pushd "$publish_root" >/dev/null
api_project="src/backend/Jarvis.Api/Jarvis.Api.csproj"
dotnet restore "$api_project" --runtime osx-arm64 --force-evaluate
dotnet restore "$api_project" --runtime osx-arm64 --locked-mode

api_output="$artifact_root/api"
rm -rf "$api_output"
mkdir -p "$api_output"
dotnet publish "$api_project" \
  --configuration "$configuration" --runtime osx-arm64 --self-contained true --no-restore \
  -p:PublishSingleFile=false -p:DebugType=None -o "$api_output"
popd >/dev/null

chmod +x "$api_output/Jarvis.Api"

lock_snapshot_after="$(lock_snapshot)"
if [[ "$lock_snapshot_before" != "$lock_snapshot_after" ]]; then
  echo "Publish changed a tracked packages.lock.json; isolated restore is broken." >&2
  diff -u <(printf '%s\n' "$lock_snapshot_before") <(printf '%s\n' "$lock_snapshot_after") >&2 || true
  exit 1
fi

echo "Published standalone Jarvis.Api darwin-arm64 binary under $api_output."
