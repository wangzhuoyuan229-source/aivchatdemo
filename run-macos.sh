#!/bin/bash
set -euo pipefail

cd "$(dirname "$0")"
project=ChatApp.UI
bundle="$PWD/$project/bin/macOS/ChatAppLite.app"
contents="$bundle/Contents"

mkdir -p "$contents/MacOS" "$contents/Resources"
dotnet build "$project/ChatApp.UI.csproj" -c Release -o "$contents/MacOS" --nologo
cp "$project/Platforms/macOS/Info.plist" "$contents/Info.plist"
cp "$project/Assets/AppIcon.icns" "$contents/Resources/AppIcon.icns"

# LaunchServices owns the GUI process even after the invoking terminal exits.
if [[ -n "${CHATAPP_LITE_DATA_DIR:-}" ]]; then
    open --env "CHATAPP_LITE_DATA_DIR=$CHATAPP_LITE_DATA_DIR" "$bundle"
else
    open "$bundle"
fi
