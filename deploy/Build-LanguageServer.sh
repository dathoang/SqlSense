#!/usr/bin/env bash
# Builds the SqlSense language server (sqlsense-ls) as one self-contained executable: no .NET needed to run it.
#
#   deploy/Build-LanguageServer.sh [--install] [--rid linux-x64] [--skip-tests]
#
#   --install   copy it to ~/.local/share/sqlsense-ls and link ~/.local/bin/sqlsense-ls, where editors find it
#   --rid       target platform (default: this machine's): linux-x64, linux-arm64, osx-arm64, osx-x64, win-x64
#
# Needs the .NET 10 SDK (dotnet on PATH, or in ~/.dotnet).
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
install=false
tests=true
rid=""
while [ $# -gt 0 ]; do
  case "$1" in
    --install) install=true ;;
    --skip-tests) tests=false ;;
    --rid) rid="${2:?--rid needs a value}"; shift ;;
    -h|--help) sed -n '2,9p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; exit 0 ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
  shift
done

if ! command -v dotnet >/dev/null 2>&1 && [ -x "$HOME/.dotnet/dotnet" ]; then PATH="$HOME/.dotnet:$PATH"; fi
command -v dotnet >/dev/null 2>&1 || { echo "dotnet was not found. Install the .NET 10 SDK: https://dot.net/download" >&2; exit 1; }
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

if [ -z "$rid" ]; then
  case "$(uname -s)" in Linux) os=linux ;; Darwin) os=osx ;; *) os=win ;; esac
  case "$(uname -m)" in aarch64|arm64) arch=arm64 ;; *) arch=x64 ;; esac
  rid="$os-$arch"
fi

if $tests; then
  dotnet test "$root/tests/SqlSense.Core.Tests" --nologo -v quiet
  dotnet test "$root/tests/SqlSense.LanguageServer.Tests" --nologo -v quiet
fi

out="$root/dist/sqlsense-ls-$rid"
rm -rf "$out"
dotnet publish "$root/src/SqlSense.LanguageServer" -c Release -r "$rid" --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none \
  -o "$out" --nologo -v quiet
echo "Built $out"

if $install; then
  case "$rid" in win-*) echo "--install is for Linux and macOS; on Windows point the editor at $out/sqlsense-ls.exe" >&2; exit 1 ;; esac
  target="${XDG_DATA_HOME:-$HOME/.local/share}/sqlsense-ls"
  mkdir -p "$target" "$HOME/.local/bin"
  # Replace, don't overwrite: a running server keeps its old file.
  rm -rf "$target.new" && cp -R "$out" "$target.new" && rm -rf "$target" && mv "$target.new" "$target"
  ln -sfn "$target/sqlsense-ls" "$HOME/.local/bin/sqlsense-ls"
  echo "Installed $("$HOME/.local/bin/sqlsense-ls" --version) → $HOME/.local/bin/sqlsense-ls"
  case ":$PATH:" in *":$HOME/.local/bin:"*) ;; *) echo "Note: $HOME/.local/bin is not on PATH; add it, or give the editor the full path." ;; esac
fi
