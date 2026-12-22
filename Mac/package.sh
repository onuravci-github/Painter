#!/bin/bash
# Builds Painter.app for Apple Silicon and Intel and packs it (run on a Mac):  Mac/package.sh [output folder]
# Result: Painter-<version>-Mac-<arm64|x64>.dmg (for people) and .zip + .sha256 (for the in-app update).
#
# SIGN_ID         name of a code-signing certificate; without one the app is signed "ad hoc".
# NOTARY_PROFILE  with an Apple "Developer ID Application" certificate: the name saved by "xcrun notarytool store-credentials".
#                 Turns on what Apple asks for and has the app checked by Apple, so it opens without a warning.
# Nothing is downloaded except NuGet packages; the AI models are downloaded by the app when a user asks for them.
set -euo pipefail
cd "$(dirname "$0")"
out="${1:-../Dist/Mac}"; mkdir -p "$out"; out="$(cd "$out" && pwd)"
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' ../Painter.csproj | head -1)
work=$(mktemp -d); trap 'rm -rf "$work"' EXIT

# icon in all sizes from the README's picture
icon=../docs/painter-icon.png
mkdir "$work/Painter.iconset"
for s in 16 32 128 256 512; do
  sips -z $s $s "$icon" --out "$work/Painter.iconset/icon_${s}x${s}.png" >/dev/null
  if [ $s -lt 512 ]; then sips -z $((s*2)) $((s*2)) "$icon" --out "$work/Painter.iconset/icon_${s}x${s}@2x.png" >/dev/null; fi
done
iconutil -c icns "$work/Painter.iconset" -o "$work/Painter.icns"

# only for notarization: Apple's hardened runtime, and what .NET (compiling while running) needs under it
cat > "$work/entitlements.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict><key>com.apple.security.cs.allow-jit</key><true/></dict></plist>
PLIST
if [ -n "${NOTARY_PROFILE:-}" ] && [ -z "${SIGN_ID:-}" ]; then echo "NOTARY_PROFILE needs SIGN_ID" >&2; exit 1; fi
sign() {  # sign <file or app> [more options, used for notarization only]
  local what="$1"; shift
  if [ -n "${NOTARY_PROFILE:-}" ]; then codesign --force --options runtime --timestamp -s "$SIGN_ID" "$@" "$what"
  else codesign --force -s "${SIGN_ID:--}" "$what"; fi
}

for arch in arm64 x64; do
  dotnet publish Painter.Mac.csproj -c Release -r osx-$arch --self-contained true -p:PublishSingleFile=true -p:DebugType=none -o "$work/$arch" -nologo -v quiet
  rm -rf "$work/$arch"/*.dSYM "$work/$arch"/*.pdb "$work/$arch"/*.dll   # (the ONNX package also leaves its Windows library there)
  app="$work/pack-$arch/Painter.app"; mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
  cp -R "$work/$arch/" "$app/Contents/MacOS/"
  cp "$work/Painter.icns" "$app/Contents/Resources/"; sed "s/@VERSION@/$version/g" Info.plist > "$app/Contents/Info.plist"; plutil -lint "$app/Contents/Info.plist"
  chmod +x "$app/Contents/MacOS/Painter"
  # libraries first, then the app around them (Apple Silicon needs at least an ad-hoc signature)
  find "$app/Contents/MacOS" -name '*.dylib' -print0 | while IFS= read -r -d '' lib; do sign "$lib"; done
  sign "$app" --entitlements "$work/entitlements.plist"
  codesign --verify --strict "$app"
  if [ -n "${NOTARY_PROFILE:-}" ]; then
    ditto -c -k --keepParent "$app" "$work/notary-$arch.zip"
    xcrun notarytool submit "$work/notary-$arch.zip" --keychain-profile "$NOTARY_PROFILE" --wait
    xcrun stapler staple "$app"   # fails if Apple refused the app, and with it this script
  fi
  name="Painter-$version-Mac-$arch"
  ditto -c -k --keepParent "$app" "$out/$name.zip"
  (cd "$out" && shasum -a 256 "$name.zip" > "$name.zip.sha256")
  ln -s /Applications "$work/pack-$arch/Applications"
  # hdiutil sometimes answers "Resource busy" on build machines while the system looks into the new image: try again
  for try in 1 2 3 4 5 6 7 8; do
    if hdiutil create -ov -volname "Painter $version" -size "$(( $(du -sm "$work/pack-$arch" | cut -f1) * 5 / 4 + 60 ))m" -srcfolder "$work/pack-$arch" -format UDZO "$out/$name.dmg"; then break; fi
    if [ "$try" = 8 ]; then echo "The disk image could not be made" >&2; exit 1; fi
    sleep $((try * 3))
  done
done
ls -lh "$out"
