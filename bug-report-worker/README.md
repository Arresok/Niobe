# Niobe Bug Report Worker (Cloudflare → Telegram)

Этот лёгкий Cloudflare Worker принимает баг-репорты из приложения Niobe и пересылает их тебе в Telegram (вместе со скриншотом и `error.log`), скрывая токен бота от пользователей.

## Настройка за 3 минуты

### 1. Создай Telegram-бота и узнай свой Chat ID
1. Открой [@BotFather](https://t.me/BotFather) в Telegram, отправь `/newbot` и скопируй выданный токен (`TELEGRAM_BOT_TOKEN`).
2. Открой [@userinfobot](https://t.me/userinfobot) (или напиши боту и посмотри `getUpdates`) — скопируй свой числовой ID (`TELEGRAM_CHAT_ID`). Можно также указать ID группы/канала, куда добавлен бот.
3. Обязательно нажми **Start** у своего нового бота, иначе он не сможет писать тебе первым.

### 2. Разверни Worker в Cloudflare (бесплатно)
1. Зайди в [Cloudflare Dashboard](https://dash.cloudflare.com/) → **Workers & Pages** → **Create** → **Create Worker** (или **Start with Hello World!**).
2. Назови воркер, например `niobe-bug-report`, нажми **Deploy**, затем **Edit code**.
3. Замени весь код на содержимое файла `worker.js` из этой папки и нажми **Deploy**.
4. Перейди во вкладку **Settings** → **Variables and Secrets** → **Add**:
   - `TELEGRAM_BOT_TOKEN` — токен от `@BotFather` (отметь как **Secret**).
   - `TELEGRAM_CHAT_ID` — твой числовой Chat ID (или ID группы).
5. Скопируй URL воркера (вида `https://niobe-bug-report.<твой-субдомен>.workers.dev`).

*(Альтернатива через CLI: `npx wrangler deploy`, затем `npx wrangler secret put TELEGRAM_BOT_TOKEN` и `npx wrangler secret put TELEGRAM_CHAT_ID`.)*

### 3. Пропиши URL в Niobe
Открой `Niobe/Services/BugReportService.cs` и вставь скопированный URL в константу:
```csharp
public const string DefaultEndpointUrl = "https://niobe-bug-report.<твой-субдомен>.workers.dev";
```
После пересборки (`dotnet publish`) все пользователи смогут отправлять баги с главной панели Niobe напрямую тебе в Telegram.

### 4. Включи кнопку «✅ Выполнено» и команду `/done` в Telegram (1 раз)
Чтобы при нажатии кнопки `✅ Выполнено` (или ответе командой `/done` на репорт) бот удалял все сообщения репорта целиком, один раз открой в браузере ссылку (подставив свой токен и URL воркера):
```text
https://api.telegram.org/bot<TELEGRAM_BOT_TOKEN>/setWebhook?url=https://niobe-bug-report.<твой-субдомен>.workers.dev/telegram-webhook
```
Браузер должен вернуть `{"ok":true,"result":true,"description":"Webhook was set"}`.
