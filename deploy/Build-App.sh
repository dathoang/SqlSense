#!/usr/bin/env bash
# Builds SqlSense Studio (the desktop app) as a Native AOT executable: no .NET needed to run it, starts in a fraction
# of a second.
#
#   deploy/Build-App.sh [--install] [--skip-tests]
#
#   --install   copy it to ~/.local/share/sqlsense-studio, link ~/.local/bin/sqlsense-studio and add a launcher entry
#
# Needs the .NET 10 SDK (dotnet on PATH, or in ~/.dotnet) and a C toolchain for the final link: clang, or gcc
# (Debian/Ubuntu: build-essential). Native AOT can't cross-compile, so build on the platform the app is for.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
install=false
tests=true
while [ $# -gt 0 ]; do
  case "$1" in
    --install) install=true ;;
    --skip-tests) tests=false ;;
    -h|--help) sed -n '2,10p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; exit 0 ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
  shift
done

if ! command -v dotnet >/dev/null 2>&1 && [ -x "$HOME/.dotnet/dotnet" ]; then PATH="$HOME/.dotnet:$PATH"; fi
command -v dotnet >/dev/null 2>&1 || { echo "dotnet was not found. Install the .NET 10 SDK: https://dot.net/download" >&2; exit 1; }
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

case "$(uname -s)" in Linux) os=linux ;; Darwin) os=osx ;; *) echo "Use 'dotnet publish src/SqlSense.App -c Release -r win-x64' on Windows." >&2; exit 1 ;; esac
case "$(uname -m)" in aarch64|arm64) arch=arm64 ;; *) arch=x64 ;; esac
rid="$os-$arch"

# The SDK links with clang by default; gcc does the same job where only that is installed.
linker=()
if [ "$os" = linux ] && ! command -v clang >/dev/null 2>&1; then
  command -v gcc >/dev/null 2>&1 || { echo "Native AOT needs clang or gcc for the final link (Debian/Ubuntu: sudo apt install build-essential)." >&2; exit 1; }
  linker=(-p:CppCompilerAndLinker=gcc -p:LinkerFlavor=bfd)
fi

if $tests; then
  dotnet test "$root/tests/SqlSense.Core.Tests" --nologo -v quiet
  dotnet test "$root/tests/SqlSense.Data.Tests" --nologo -v quiet
  dotnet test "$root/tests/SqlSense.App.Tests" --nologo -v quiet
fi

out="$root/dist/sqlsense-studio-$rid"
rm -rf "$out"
# ${linker[@]+…}: an empty array is an "unbound variable" to the bash 3.2 that macOS ships.
dotnet publish "$root/src/SqlSense.App" -c Release -r "$rid" ${linker[@]+"${linker[@]}"} -o "$out" --nologo -v quiet
# Debug symbols are three times the size of the program; they stay in the build folder, not in the package.
find "$out" -maxdepth 1 \( -name '*.dbg' -o -name '*.pdb' -o -name '*.dSYM' \) -exec rm -rf {} +
echo "Built $out ($(du -sh "$out" | cut -f1))"

if $install; then
  data="${XDG_DATA_HOME:-$HOME/.local/share}"
  target="$data/sqlsense-studio"
  mkdir -p "$data/applications" "$HOME/.local/bin"
  # Replace, don't overwrite: a running app keeps its old files.
  rm -rf "$target.new" && cp -R "$out" "$target.new" && rm -rf "$target" && mv "$target.new" "$target"
  ln -sfn "$target/SqlSense.App" "$HOME/.local/bin/sqlsense-studio"
  if [ "$os" = linux ]; then
    cat > "$data/applications/sqlsense-studio.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=SqlSense Studio
Comment=SQL Server query tool with SqlSense suggestions and formatting
Exec=$target/SqlSense.App %F
Terminal=false
Categories=Development;Database;
MimeType=application/sql;text/x-sql;
StartupWMClass=SqlSense.App
DESKTOP
  fi
  echo "Installed → $HOME/.local/bin/sqlsense-studio"
fi
