#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
APP_DIR="$HOME/niobe-sync/app"
DATA_DIR="$HOME/niobe-sync/data"
PORT="${NIOBE_SYNC_PORT:-7890}"

if ! command -v dotnet >/dev/null 2>&1 || ! dotnet --list-sdks | grep -qE '^9\.'; then
  echo "Ошибка: установите .NET 9 SDK (dotnet-sdk-9.0) и повторите."
  exit 1
fi

mkdir -p "$APP_DIR" "$DATA_DIR"
echo "Публикация Niobe.SyncServer в $APP_DIR..."
dotnet publish "$SCRIPT_DIR/Niobe.SyncServer.csproj" -c Release -o "$APP_DIR" --nologo

DOTNET_BIN="$(command -v dotnet)"
UNIT_DIR="$HOME/.config/systemd/user"
UNIT_FILE="$UNIT_DIR/niobe-sync.service"
mkdir -p "$UNIT_DIR"

cat > "$UNIT_FILE" <<EOF
[Unit]
Description=Niobe Sync Server (WebSocket Hub & File Relay)
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
WorkingDirectory=$APP_DIR
ExecStart=$DOTNET_BIN $APP_DIR/Niobe.SyncServer.dll
Environment=NIOBE_SYNC_PORT=$PORT
Environment=NIOBE_SYNC_DATA_DIR=$DATA_DIR
Restart=always
RestartSec=3

[Install]
WantedBy=default.target
EOF

systemctl --user daemon-reload
systemctl --user enable --now niobe-sync.service

if command -v loginctl >/dev/null 2>&1; then
  loginctl enable-linger "$USER" 2>/dev/null || true
fi

sleep 2
echo ""
echo "Проверка /health:"
curl -fsS "http://127.0.0.1:$PORT/health" || true
echo ""

LAN_IP="$(hostname -I 2>/dev/null | awk '{print $1}' || true)"
echo ""
echo "Сервер запущен и добавлен в автозагрузку (systemd --user)!"
echo "Локальный адрес: http://${LAN_IP:-<IP_ноутбука>}:$PORT"
if [ -f "$DATA_DIR/server-config.json" ]; then
  echo "Файл ключа ($DATA_DIR/server-config.json):"
  cat "$DATA_DIR/server-config.json"
  echo ""
fi
echo "Просмотр логов: journalctl --user -u niobe-sync -f"
