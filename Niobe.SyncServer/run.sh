#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$SCRIPT_DIR"

if ! command -v dotnet >/dev/null 2>&1; then
  echo "Ошибка: .NET SDK не найден."
  echo "Установите .NET 9 SDK:"
  echo "  Ubuntu/Debian: sudo apt update && sudo apt install -y dotnet-sdk-9.0"
  echo "  Fedora:        sudo dnf install -y dotnet-sdk-9.0"
  echo "  Arch:          sudo pacman -S dotnet-sdk"
  echo "  Универсально:  curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 9.0"
  exit 1
fi

if ! dotnet --list-sdks | grep -qE '^9\.'; then
  echo "Требуется .NET 9 SDK. Установленные версии:"
  dotnet --list-sdks || true
  exit 1
fi

PORT="${NIOBE_SYNC_PORT:-7890}"
DATA_DIR="${NIOBE_SYNC_DATA_DIR:-$SCRIPT_DIR/data}"
mkdir -p "$DATA_DIR"

echo "Сборка Niobe.SyncServer (Release)..."
dotnet publish "$SCRIPT_DIR/Niobe.SyncServer.csproj" -c Release -o "$SCRIPT_DIR/publish" --nologo

export NIOBE_SYNC_PORT="$PORT"
export NIOBE_SYNC_DATA_DIR="$DATA_DIR"

echo "Запуск Niobe.SyncServer на порту $PORT..."
exec dotnet "$SCRIPT_DIR/publish/Niobe.SyncServer.dll"
