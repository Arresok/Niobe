# Niobe Sync Protocol v1.4.0 (`Niobe.Sync.Protocol`)

Спецификация обмена данными между **Niobe** (Windows), **Niobe.SyncServer** (Linux) и **Niobe Companion** (Android).

## 1. Аутентификация и E2EE

Общий секрет устройства: **`SyncSecret`** (генерируется сервером или в настройках ПК).

- **Ключ авторизации (`authKey`)**:
  - `SHA256_hex_lowercase("niobe-auth-v1:" + SyncSecret)`
  - Передаётся в HTTP-заголовке `X-Niobe-Key: <authKey>` или query-параметре `?key=<authKey>`.
- **Ключ E2EE (`aesKey`)**:
  - `SHA256_bytes("niobe-e2ee-v1:" + SyncSecret)` (32 байта / AES-256-GCM, тег 16 байт, nonce 12 байт).
  - Формат зашифрованного поля `SyncEnvelope.payload` (Base64): `[12B nonce][16B tag][ciphertext]`.

## 2. Эндпоинты `Niobe.SyncServer`

| Метод | Путь | Авторизация | Назначение |
|---|---|---|---|
| `GET` | `/health` | Нет | Проверка доступности `{ status, version, onlineDevices }` |
| `GET` | `/ws?key=...` | Да | WebSocket-канал событий |
| `GET` | `/api/devices` | Да | Список онлайн-устройств |
| `POST` | `/files/upload` | Да | Потоковая загрузка файла (`X-File-Name` UTF-8 URL-encoded, `X-Mime-Type`), возвращает `FileOfferPayload` |
| `GET` | `/files/{fileId}` | Да | Скачивание файла (`Range` поддерживается) |
| `POST` | `/api/test-notification` | Да | Отправка тестового уведомления всем подключённым клиентам |

## 3. Конверт `SyncEnvelope` (JSON camelCase)

```json
{
  "type": "notification",
  "messageId": "32hex",
  "fromDeviceId": "android-1",
  "fromDeviceName": "Pixel 8",
  "targetDeviceId": null,
  "timestampUtc": "2026-12-07T00:00:00Z",
  "encrypted": true,
  "payload": "<base64 AES-GCM или JSON>"
}
```

### Типы сообщений (`type`)

- `hello` (`encrypted: false`): `{ deviceId, deviceName, platform: "android", appVersion }`
- `devices` (`encrypted: false`): `{ devices: [{ deviceId, deviceName, platform, online, batteryPercent, isCharging, lastSeenUtc }] }`
- `device_status` (`encrypted: false`): `{ batteryPercent, isCharging }`
- `ping` / `pong` (`encrypted: false`): `{}` (каждые 25 с)
- `clipboard` (`encrypted: true`): `{ kind: "text"|"image", text?, imageBase64?, imageWidth, imageHeight, contentHash }`
- `notification` (`encrypted: true`): `{ notificationId, appPackage, appName, appIconBase64?, title, body, canReply, otpCode?, accentHex?, timestampUtc }`
- `notification_reply` (`encrypted: true`): `{ notificationId, replyText }`
- `notification_dismiss` (`encrypted: true`): `{ notificationId }`
- `file_offer` (`encrypted: true`): `{ fileId, fileName, sizeBytes, mimeType, downloadPath, sha256 }`
- `open_url` (`encrypted: true`): `{ url }`

## 4. QR-код привязки (`PairingQrPayload`)

```json
{
  "serverUrl": "http://100.64.0.10:7890",
  "localServerUrl": "http://192.168.1.50:7890",
  "syncSecret": "...",
  "version": "v1.4.0"
}
```
