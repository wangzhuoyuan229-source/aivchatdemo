#!/usr/bin/env bash
set -euo pipefail

case "$(uname -m)" in
  arm64) rid=osx-arm64 ;;
  x86_64) rid=osx-x64 ;;
  *) echo "Unsupported macOS architecture" >&2; exit 1 ;;
esac

project="$(cd "$(dirname "$0")" && pwd)"
output="${1:-$project/publish/$rid}"
mkdir -p "$output"
output="$(cd "$output" && pwd)"
work="$(mktemp -d "${TMPDIR:-/tmp}/chatapp-lite-release.XXXXXX")"
app="$work/ChatApp Lite.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"

cd "$project"
dotnet publish ChatApp.UI/ChatApp.UI.csproj -c Release -r "$rid" --self-contained true \
  --artifacts-path "$work/build" -p:PublishSingleFile=true -p:EnableSingleFileAnalyzer=false -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false \
  -o "$app/Contents/MacOS" "${@:2}"

cp ChatApp.UI/Platforms/macOS/Info.plist "$app/Contents/Info.plist"
if [[ -f "$app/Contents/MacOS/AppIcon.icns" ]]; then
  mv "$app/Contents/MacOS/AppIcon.icns" "$app/Contents/Resources/"
else
  mv "$app/Contents/MacOS/Assets/AppIcon.icns" "$app/Contents/Resources/"
fi
if [[ -d "$app/Contents/MacOS/Assets" ]]; then
  mv "$app/Contents/MacOS/Assets" "$app/Contents/Resources/"
fi
find "$app/Contents/MacOS" -type f -name '*.dll' -exec chmod a-x {} +
while IFS= read -r -d '' binary; do
  codesign --force --sign - "$binary"
done < <(find "$app/Contents/MacOS" -type f \( -name '*.dylib' -o -name 'ChatApp.UI' \) -print0)
codesign --force --sign - "$app"
codesign --verify --deep --strict "$app"
archive="ChatApp-Lite-$rid.zip"
ditto -c -k --sequesterRsrc --keepParent "$app" "$output/$archive"
(cd "$output" && shasum -a 256 "$archive" > "$archive.sha256")
printf '%s\n' "$app" > "$output/bundle-path.txt"
