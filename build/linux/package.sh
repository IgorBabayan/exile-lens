#!/usr/bin/env bash
# Builds a portable tarball and an AppImage from a self-contained publish folder.
# Usage: package.sh <version> <rid> <publish-dir> <output-dir>
set -euo pipefail

VERSION="$1"
RID="$2"
PUBLISH="$3"
OUT="$4"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
mkdir -p "$OUT"

# Portable archive
tar -C "$PUBLISH" -czf "$OUT/ExileLens-$VERSION-$RID.tar.gz" .

# AppImage
case "$RID" in
  linux-x64) ARCH=x86_64 ;;
  linux-arm64) ARCH=aarch64 ;;
  *) echo "Unsupported RID $RID" >&2; exit 1 ;;
esac

# Reverse-DNS application id: names the .desktop file and the AppStream component (appstreamcli requires both to match).
APP_ID=io.github.igorbabayan.exilelens

APPDIR="$(mktemp -d)/ExileLens.AppDir"
mkdir -p "$APPDIR/usr/bin" "$APPDIR/usr/share/icons/hicolor/256x256/apps" "$APPDIR/usr/share/metainfo" "$APPDIR/usr/share/applications"
cp -a "$PUBLISH"/. "$APPDIR/usr/bin/"
cp "$ROOT/src/ExileLens.App/Assets/icon.png" "$APPDIR/usr/share/icons/hicolor/256x256/apps/exile-lens.png"
cp "$ROOT/src/ExileLens.App/Assets/icon.png" "$APPDIR/exile-lens.png"

cat > "$APPDIR/usr/share/applications/$APP_ID.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Exile Lens
Comment=Item price checks and map modifier analysis for Path of Exile 1 & 2
Exec=ExileLens
Icon=exile-lens
Categories=Game;
Terminal=false
StartupWMClass=ExileLens
EOF
# appimagetool reads the root copy; AppStream validation needs it under usr/share/applications.
ln -s "usr/share/applications/$APP_ID.desktop" "$APPDIR/$APP_ID.desktop"

cat > "$APPDIR/AppRun" <<'EOF'
#!/bin/sh
HERE="$(dirname "$(readlink -f "$0")")"
exec "$HERE/usr/bin/ExileLens" "$@"
EOF

# AppStream metadata (appimagetool looks for <desktop file name>.appdata.xml).
cat > "$APPDIR/usr/share/metainfo/$APP_ID.appdata.xml" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<component type="desktop-application">
  <id>$APP_ID</id>
  <metadata_license>MIT</metadata_license>
  <project_license>MIT</project_license>
  <name>Exile Lens</name>
  <summary>Item price checks and map modifier analysis for Path of Exile</summary>
  <description>
    <p>Exile Lens inspects copied Path of Exile 1 and 2 items, checks their market price and highlights dangerous map modifiers.</p>
  </description>
  <launchable type="desktop-id">$APP_ID.desktop</launchable>
  <url type="homepage">https://github.com/IgorBabayan/exile-lens</url>
  <developer id="io.github.igorbabayan">
    <name>Exile Lens contributors</name>
  </developer>
  <content_rating type="oars-1.1" />
  <releases>
    <release version="$VERSION" date="$(date -u +%Y-%m-%d)" />
  </releases>
</component>
EOF

# dotnet publish leaves owner-only modes (0744) on its outputs; AppImages run as other users, so
# everything must be world-readable and anything executable must be 0755 (appimagetool warns otherwise).
chmod -R u=rwX,go=rX "$APPDIR"
chmod 0755 "$APPDIR/AppRun" "$APPDIR/usr/bin/ExileLens"

TOOL="$(mktemp -d)/appimagetool"
curl -fsSL -o "$TOOL" "https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-$ARCH.AppImage"
chmod +x "$TOOL"
# --appimage-extract-and-run avoids needing FUSE on CI runners.
ARCH="$ARCH" "$TOOL" --appimage-extract-and-run "$APPDIR" "$OUT/ExileLens-$VERSION-$RID.AppImage"
