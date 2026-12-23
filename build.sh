#!/bin/sh
# Builds the terminal player for macOS or Linux and installs it. Needs the .NET 10 SDK.
# Usage: ./build.sh [folder]   (default: ~/.local/bin)
set -e
cd "$(dirname "$0")"
dest="${1:-$HOME/.local/bin}"
command -v dotnet >/dev/null || { echo "The .NET 10 SDK is required: https://dotnet.microsoft.com/download" >&2; exit 1; }
mkdir -p "$dest"
out="$(mktemp -d)"
trap 'rm -rf "$out"' EXIT
dotnet publish ytm.csproj -c Release --use-current-runtime -o "$out" -v quiet -nologo
mv -f "$out/ytm" "$dest/ytm"
echo "Installed: $dest/ytm"
case ":$PATH:" in *":$dest:"*) ;; *) echo "Add $dest to your PATH to run it as: ytm" ;; esac
