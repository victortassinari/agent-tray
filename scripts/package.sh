#!/bin/bash
# Builds the macOS or Linux package, with .NET inside: package.sh <osx-arm64|osx-x64|linux-x64|linux-arm64> [folder]
set -euo pipefail
rid=$1; root=$(cd "$(dirname "$0")/.." && pwd); out=${2:-$root/dist}; name=agent-tray-$rid
work=$out/$name; rm -rf "${work:?}"; mkdir -p "$work"
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")
case $rid in osx-*) app="$work/Agent Tray.app"; bin="$app/Contents/MacOS";; *) app=; bin=$work/agent-tray;; esac
for p in Unix Cli Web Window; do
  dotnet publish "$root/src/AgentTray.$p" -c Release -r "$rid" --self-contained true -p:DebugType=none -m:2 -v:q --nologo -o "$bin"
done
cp "$root/LICENSE" "$root/THIRD-PARTY-LICENSES.md" "$bin/" 2>/dev/null || true
if [ -z "$app" ]; then
  tar --owner=0 --group=0 --numeric-owner -C "$work" -czf "$out/$name.tar.gz" agent-tray
  echo "$out/$name.tar.gz"; exit
fi
mkdir -p "$app/Contents/Resources"
icons=$(mktemp -d)/agent-tray.iconset; mkdir "$icons"
for s in 16 32 128 256; do
  sips -z $s $s "$root/assets/agent-tray.png" --out "$icons/icon_${s}x$s.png" >/dev/null
  [ $s = 256 ] || sips -z $((s * 2)) $((s * 2)) "$root/assets/agent-tray.png" --out "$icons/icon_${s}x$s@2x.png" >/dev/null
done
iconutil -c icns "$icons" -o "$app/Contents/Resources/agent-tray.icns"
cat > "$app/Contents/Info.plist" <<P
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleIdentifier</key><string>com.github.victortassinari.agent-tray</string>
  <key>CFBundleName</key><string>Agent Tray</string>
  <key>CFBundleExecutable</key><string>AgentTray</string>
  <key>CFBundleIconFile</key><string>agent-tray</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$version</string>
  <key>CFBundleVersion</key><string>$version</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>LSUIElement</key><true/>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSAppleEventsUsageDescription</key><string>Agent Tray opens, hides and shows the windows of Terminal where your agents run.</string>
</dict></plist>
P
# Not signed by a registered developer: this only says that the files are whole, which Apple silicon demands.
codesign --force --deep --sign - "$app"
ditto -c -k --keepParent "$app" "$out/$name.zip"
echo "$out/$name.zip"
