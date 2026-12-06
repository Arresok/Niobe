# Niobe SyncServer (Linux)

Лёгкий сервер синхронизации для ноутбука на Linux: маршрутизирует зашифрованные уведомления, общий буфер обмена и передачу файлов (DropTray) между ПК, ноутбуком и Android.

## Быстрый запуск через Docker (рекомендуется)

```bash
cd Niobe.SyncServer
docker compose up -d --build
docker compose logs -f
```

При первом запуске сервер сам сгенерирует `SyncSecret`, выведет его в лог и сохранит в `./data/server-config.json`.

## Запуск напрямую без Docker (`.NET 9 Runtime`)

1. На ПК собери пакет под Linux:
   ```powershell
   dotnet publish c:\Niobe\Niobe.SyncServer\Niobe.SyncServer.csproj -c Release -r linux-x64 --self-contained false -o c:\Niobe\Niobe.SyncServer\dist-linux
   ```
2. Скопируй содержимое `dist-linux/` на ноутбук в `/opt/niobe-sync` и запусти:
   ```bash
   dotnet /opt/niobe-sync/Niobe.SyncServer.dll
   ```
3. Для автозапуска через `systemd` используй [niobe-sync.service](deploy/niobe-sync.service).

## Подключение из дома и из интернета

- **Дома по Wi-Fi:** укажи в поле «Локальный адрес» `http://<IP_ноутбука>:7890`.
- **Из интернета без белого IP:** установи **Tailscale** на ноутбук, ПК и телефон и укажи адрес `http://<tailscale-ip-ноутбука>:7890` (или настрой Cloudflare Tunnel / Nginx + HTTPS/WSS).

## Проверка работы

```bash
curl http://localhost:7890/health
```
