# Niobe Companion — Android (ветка `mobile`)

Android-клиент для **Niobe SyncServer** (`server`) и десктопного **Niobe** (`main`).

## Что умеет приложение

- **Все уведомления с телефона на ПК**: перехват через `NotificationListenerService` (иконка приложения, заголовок, текст, автоопределение OTP-кодов, быстрые ответы `RemoteInput` прямо из тоста на ПК и синхронное закрытие).
- **Общий буфер обмена**: авто-приём текста и картинок с ПК, а также отправка буфера телефона одной кнопкой из приложения, уведомления сервиса или плитки быстрых настроек («Буфер → Niobe»).
- **DropTray (быстрая передача файлов)**: выбор файлов из приложения или системное меню **«Поделиться → Отправить в Niobe»** (`SEND` / `SEND_MULTIPLE`); входящие с ПК сохраняются в `Downloads/Niobe`.
- **QR-привязка**: считывает QR-код из **Настройки → Синхронизация** на ПК в один клик.

## Где скачать готовый `.apk`

При каждом пуше в ветку `mobile` GitHub Actions workflow [`.github/workflows/build-apk.yml`](.github/workflows/build-apk.yml) автоматически собирает `.apk`:

1. Откройте вкладку **Actions** репозитория `Arresok/Niobe`: `https://github.com/Arresok/Niobe/actions`
2. Откройте последний запуск **`Build Niobe Companion APK`**
3. Скачайте артефакт **`NiobeCompanion-debug-apk`** (`app-debug.apk`) и установите на Android.

Спецификация протокола и E2EE-шифрования описана в [`PROTOCOL.md`](PROTOCOL.md).
