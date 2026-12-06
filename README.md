# Niobe SyncServer (ветка `server`)

Отдельная ветка с сервером синхронизации **Niobe.SyncServer** и общим протоколом **Niobe.Sync.Protocol** для запуска на Linux-ноутбуке через `.NET 9 SDK` (без Docker и без Windows/WPF-файлов).

## Быстрый старт на Linux (.NET 9 SDK)

1. **Установите `.NET 9 SDK`** (если ещё не установлен):
   - **Ubuntu / Debian:** `sudo apt update && sudo apt install -y dotnet-sdk-9.0`
   - **Fedora:** `sudo dnf install -y dotnet-sdk-9.0`
   - **Arch:** `sudo pacman -S dotnet-sdk`

2. **Склонируйте ветку `server` и запустите сервер:**
   ```bash
   git clone -b server --single-branch https://github.com/Arresok/Niobe.git niobe-server
   cd niobe-server/Niobe.SyncServer
   ./run.sh
   ```
   *(Или установите как фоновый автозапускаемый сервис: `./install-service.sh`.)*

При первом запуске сервер сгенерирует `SyncSecret`, выведет его в консоль и сохранит в `data/server-config.json`.

Подробная инструкция (Tailscale, порт, логи и альтернативный вариант через Docker) — в [`Niobe.SyncServer/README.md`](Niobe.SyncServer/README.md).
