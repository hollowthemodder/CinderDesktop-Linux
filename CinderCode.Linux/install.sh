#!/usr/bin/env bash
set -euo pipefail

APP_DIR="$HOME/.local/share/CinderCode"
BIN_DIR="$HOME/.local/bin"
DESKTOP_DIR="$HOME/.local/share/applications"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

mkdir -p "$APP_DIR" "$BIN_DIR" "$DESKTOP_DIR"
cp "$SCRIPT_DIR/CinderCode" "$APP_DIR/CinderCode"
chmod +x "$APP_DIR/CinderCode"
if [ -f "$SCRIPT_DIR/icon.png" ]; then
  cp "$SCRIPT_DIR/icon.png" "$APP_DIR/icon.png"
fi

ln -sf "$APP_DIR/CinderCode" "$BIN_DIR/cindercode"

cat > "$DESKTOP_DIR/cindercode.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Cinder Code
Comment=AI coding workspace & desktop assistant
Exec=$APP_DIR/CinderCode
Icon=$APP_DIR/icon.png
Terminal=false
Categories=Development;IDE;Utility;
StartupWMClass=CinderCode
EOF

missing_libs=()
if command -v ldconfig >/dev/null 2>&1; then
  cache=$(ldconfig -p 2>/dev/null || true)
  for lib in libfontconfig.so.1 libfreetype.so.6 libX11.so.6 libICE.so.6 libSM.so.6; do
    if ! printf '%s\n' "$cache" | grep -q "$lib"; then
      missing_libs+=("$lib")
    fi
  done
fi

if [ ${#missing_libs[@]} -gt 0 ]; then
  echo "Warning: missing shared libraries required by Avalonia/SkiaSharp: ${missing_libs[*]}"
  echo "Install them for your distro:"
  echo "  Arch:          sudo pacman -S fontconfig freetype2 libx11 libice libsm libxext libxrandr libxrender libxi libxcursor mesa ttf-dejavu"
  echo "  Ubuntu/Debian: sudo apt install libfontconfig1 libfreetype6 libx11-6 libice6 libsm6 libxext6 libxrandr2 libxrender1 libxi6 libxcursor1 libgl1 fonts-dejavu-core"
  echo "  Fedora:        sudo dnf install fontconfig freetype libX11 libICE libSM libXext libXrandr libXrender libXi libXcursor mesa-libGL dejavu-sans-fonts"
fi

echo "Installed Cinder Code to $APP_DIR"
case ":$PATH:" in
  *":$BIN_DIR:"*) echo "Run with: cindercode" ;;
  *) echo "Run with: $BIN_DIR/cindercode (or add ~/.local/bin to PATH)" ;;
esac
