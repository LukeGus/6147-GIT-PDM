#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
source ./env.sh
die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }
[[ $EUID -eq 0 && "$ADDIN_UPDATE_DIR" == /* && "$ADDIN_UPDATE_DIR" != / ]] || die "Invalid publish target."
version="$1"
[[ "$version" =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]] || die "Invalid add-in version."

install -d -m 755 -o root -g root "$ADDIN_UPDATE_DIR"
exec 9>"$ADDIN_UPDATE_DIR/.publish.lock"
flock -x 9
stage="$(mktemp -d "$ADDIN_UPDATE_DIR/.stage.XXXXXX")"
trap 'rm -rf "$stage"' EXIT

if [[ -f "$ADDIN_UPDATE_DIR/latest.json" ]]; then
    current="$(jq -er '.version' "$ADDIN_UPDATE_DIR/latest.json")"
    [[ "$(printf '%s\n' "$version" "$current" | sort -V | tail -1)" == "$version" ]] ||
        die "The update feed already has a newer version."
fi

installer="6147-PDM-$version-Setup.exe"
machine="6147-PDM-$version-Machine.msi"
msi="6147-PDM-$version.msi"
for file in "$installer" "$machine" "$msi"; do
    [[ -s "$file" ]] || die "Missing $file."
    if [[ -f "$ADDIN_UPDATE_DIR/$file" ]]; then
        cmp -s "$file" "$ADDIN_UPDATE_DIR/$file" || die "Version $version was already published with different files."
    else
        install -m 644 "$file" "$stage/$file"
        cmp -s "$file" "$stage/$file" || die "Copy of $file did not match."
        mv -T "$stage/$file" "$ADDIN_UPDATE_DIR/$file"
    fi
done

hash="$(sha256sum "$installer" | cut -d ' ' -f 1)"
msi_hash="$(sha256sum "$msi" | cut -d ' ' -f 1)"
jq -n --arg version "$version" --arg installer "$installer" --arg sha256 "$hash" \
    --arg msi "$msi" --arg msiSha256 "$msi_hash" \
    '{version: $version, installer: $installer, sha256: $sha256, msi: $msi, msiSha256: $msiSha256}' > "$stage/latest.json"

cat > "$stage/index.html" <<EOF
<!doctype html>
<html lang="en">
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Get 6147 PDM</title>
<style>
body { color-scheme: dark; color: #eeeDE8; background: #1a1917; font: 1rem system-ui; margin: 0; }
main { box-sizing: border-box; margin: 0 auto; max-width: 42rem; padding: 2rem 1.25rem; }
a { color: #ffd105; }
</style>
<main>
<h1>Get 6147 PDM</h1>
<p>Version $version</p>
<h2>1. Machine setup (once per PC, needs admin)</h2>
<p>A PC admin runs this once on each PC. Skip it if 6147 PDM already works for someone on this PC.</p>
<p><a href="$machine">Download machine setup (.msi)</a></p>
<h2>2. 6147 PDM (each person)</h2>
<p>Close SOLIDWORKS, then run this from your own Windows account. No admin needed.</p>
<p><a href="$msi">Download 6147 PDM for Windows (.msi)</a></p>
</main>
</html>
EOF

chmod 644 "$stage/latest.json" "$stage/index.html"
mv -T "$stage/index.html" "$ADDIN_UPDATE_DIR/index.html"
mv -T "$stage/latest.json" "$ADDIN_UPDATE_DIR/latest.json"
printf 'Published 6147 PDM %s\n' "$version"
