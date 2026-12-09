# Niobe SyncServer (Linux)

Лёгкий сервер синхронизации для ноутбука на Linux: маршрутизирует зашифрованные уведомления, общий буфер обмена и передачу файлов (DropTray) между ПК, ноутбуком и Android.

## Запуск через .NET 9 SDK (без Docker)

### 1. Установите `.NET 9 SDK`
- **Ubuntu / Debian:**
  ```bash
  sudo apt update && sudo apt install -y dotnet-sdk-9.0
  ```
- **Fedora:** `sudo dnf install -y dotnet-sdk-9.0`
- **Arch Linux:** `sudo pacman -S dotnet-sdk`
- **Любой Linux (официальный скрипт Microsoft):**
  ```bash
  curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 9.0
  export PATH="$HOME/.dotnet:$PATH"
  ```

### 2. Скачайте ветку `server` и запустите

**Разовый/ручной запуск в терминале:**
```bash
git clone -b server --single-branch https://github.com/Arresok/Niobe.git niobe-server
cd niobe-server/Niobe.SyncServer
./run.sh
```
При первом запуске сервер автоматически сгенерирует `SyncSecret`, выведет его в консоль и сохранит в `data/server-config.json`.

**Автозапуск в фоне (`systemd --user`, без `sudo`):**
```bash
./install-service.sh
```
Скрипт соберёт сервер в `~/niobe-sync/app`, создаст пользовательский сервис `niobe-sync.service`, сразу запустит его и выведет локальный IP и `SyncSecret`.

---

## Подключение из дома и из интернета

- **Дома по Wi-Fi:** укажите в Niobe («Настройки → Синхронизация») в поле *Локальный адрес* `http://<IP_ноутбука>:7890`.
- **Из интернета без белого IP:** установите **Tailscale** на ноутбук, ПК и телефон и укажите *Адрес сервера* `http://<tailscale-ip-ноутбука>:7890` (или прокси через Nginx / Cloudflare Tunnel с HTTPS/WSS).

---

## Альтернатива: запуск через Docker (необязательно)

```bash
docker compose up -d --build
docker compose logs -f
```

---

## Общий E2EE Relay для множества пользователей (`multi` режим)

По умолчанию сервер работает с одним ключом (`NIOBE_SYNC_RELAY_MODE=single`). Чтобы обслуживать сразу многих пользователей (у каждого свой `SyncSecret` на ПК/телефоне, изолированные комнаты по `SHA256(SyncSecret)` и сквозное E2EE-шифрование):

```bash
NIOBE_SYNC_RELAY_MODE=multi dotnet /opt/niobe-sync/Niobe.SyncServer.dll
```
В этом режиме сервер не хранит и не расшифровывает пользовательские ключи — он просто маршрутизирует зашифрованные сообщения и файлы строго внутри комнаты каждого пользователя.

