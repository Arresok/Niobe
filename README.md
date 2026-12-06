# Niobe SyncServer (ветка `server`)

Отдельная ветка только с сервером синхронизации **Niobe.SyncServer** и общим протоколом **Niobe.Sync.Protocol** для развёртывания на Linux-ноутбуке (без Windows/WPF-файлов).

## Быстрый запуск на Linux одной командой

```bash
git clone -b server --single-branch https://github.com/Arresok/Niobe.git niobe-server
cd niobe-server/Niobe.SyncServer
docker compose up -d --build
docker compose logs -f
```

При первом старте сервер автоматически сгенерирует `SyncSecret`, выведет его в логи и сохранит в `Niobe.SyncServer/data/server-config.json`.

Подробная инструкция (Docker, прямой запуск под `.NET 9 Runtime`, `systemd` и Tailscale) — в [`Niobe.SyncServer/README.md`](Niobe.SyncServer/README.md).
