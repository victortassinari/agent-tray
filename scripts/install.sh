#!/bin/bash
# Installs or updates Agent Tray on macOS or Linux, for this user only:
#   curl -fsSL https://raw.githubusercontent.com/victortassinari/agent-tray/main/scripts/install.sh | bash
# To install a package made with package.sh: install.sh <file>
set -euo pipefail
case $(uname -m) in arm64|aarch64) cpu=arm64;; x86_64) cpu=x64;; *) echo "This processor is not supported: $(uname -m)"; exit 1;; esac
case $(uname -s) in Darwin) file=agent-tray-osx-$cpu.zip;; Linux) file=agent-tray-linux-$cpu.tar.gz;; *) echo "Use install.ps1 on Windows."; exit 1;; esac
work=$(mktemp -d); trap 'rm -rf "$work"' EXIT
from=${1:-}
if [ -z "$from" ]; then
  from=$work/$file
  release=https://github.com/victortassinari/agent-tray/releases/latest/download
  curl -fL --progress-bar "$release/$file" -o "$from"
  curl -fsSL "$release/SHA256SUMS" -o "$work/SHA256SUMS"
  want=$(awk -v f="$file" '$2 == f || $2 == "*" f { print $1 }' "$work/SHA256SUMS")
  got=$( (sha256sum "$from" 2>/dev/null || shasum -a 256 "$from") | cut -d' ' -f1)
  [ -n "$want" ] && [ "$want" = "$got" ] || { echo "The download is damaged. Try again."; exit 1; }
fi
mkdir -p "$work/new" "$HOME/.local/bin"
if [ "$(uname -s)" = Darwin ]; then
  ditto -x -k "$from" "$work/new"
  new="$work/new/Agent Tray.app"; place="$HOME/Applications/Agent Tray.app"; bin="$place/Contents/MacOS"
else
  # A new server may have neither: the terminals live in tmux, and .NET needs ICU.
  missing=
  command -v tmux >/dev/null || missing="$missing tmux"
  ldconfig -p 2>/dev/null | grep -q libicuuc || ls /usr/lib*/libicuuc.so* /usr/lib/*/libicuuc.so* >/dev/null 2>&1 || missing="$missing icu"
  if [ -n "$missing" ]; then
    sudo=; [ "$(id -u)" = 0 ] || sudo=sudo
    if [ -n "$sudo" ] && ! sudo -n true 2>/dev/null && ! { [ -t 1 ] && command -v sudo >/dev/null; }; then
      echo "Missing:$missing. Install it with your package manager, and run this again."; exit 1
    fi
    echo "Installing:$missing"
    if command -v apt-get >/dev/null; then
      $sudo apt-get update -qq
      icu=$(apt-cache search --names-only '^libicu[0-9]+$' | cut -d' ' -f1 | sort -V | tail -1)
      $sudo env DEBIAN_FRONTEND=noninteractive apt-get install -yqq ${missing/icu/$icu} >/dev/null
    elif command -v dnf >/dev/null; then $sudo dnf install -yq ${missing/icu/libicu}
    elif command -v apk >/dev/null; then echo "Alpine is not supported: this package needs glibc."; exit 1
    elif command -v pacman >/dev/null; then $sudo pacman -Sy --noconfirm --needed $missing
    elif command -v zypper >/dev/null; then $sudo zypper -n install ${missing/icu/libicu}
    else echo "Missing:$missing. Install it with your package manager, and run this again."; exit 1; fi
  fi
  tar --no-same-owner --no-same-permissions -xzf "$from" -C "$work/new"
  new=$work/new/agent-tray; place=${XDG_DATA_HOME:-$HOME/.local/share}/agent-tray-app; bin=$place
fi
[ -x "$bin/atray" ] && "$bin/atray" quit >/dev/null 2>&1 && sleep 2 || true
mkdir -p "$(dirname "$place")"; rm -rf "${place:?}"; mv "$new" "$place"
ln -sf "$bin/atray" "$HOME/.local/bin/atray"
"$bin/atray" start
"$bin/atray" settings startup on
echo "Installed in $place. It starts with the computer; change it in the settings."
if [ "$(uname -s)" = Linux ] && [ -z "${DISPLAY:-}${WAYLAND_DISPLAY:-}" ]; then
  echo "No screen here? See it in a browser of yours: atray web"
  echo "Or from another computer with Agent Tray: atray connect <the SSH name of this one>"
fi
command -v atray >/dev/null || echo "Add ~/.local/bin to your PATH to use the atray command."
