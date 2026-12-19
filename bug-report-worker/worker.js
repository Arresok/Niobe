const RATE_LIMIT_WINDOW_MS = 10 * 60 * 1000;
const RATE_LIMIT_MAX_REQUESTS = 5;
const MAX_BODY_BYTES = 2_600_000;
const rateBuckets = new Map();

export default {
  async fetch(request, env) {
    const url = new URL(request.url);

    if (request.method === "OPTIONS") {
      return new Response(null, { status: 204, headers: corsHeaders() });
    }

    if (request.method === "POST" && url.pathname === "/telegram-webhook") {
      return handleTelegramWebhook(request, env);
    }

    if (request.method !== "POST") {
      return jsonResponse({ ok: false, error: "Method not allowed" }, 405);
    }

    if (request.headers.get("X-Niobe-Client") !== "NiobeDesktop") {
      return jsonResponse({ ok: false, error: "Forbidden client" }, 403);
    }

    if (!env.TELEGRAM_BOT_TOKEN || !env.TELEGRAM_CHAT_ID) {
      return jsonResponse({ ok: false, error: "Worker secrets are not configured" }, 500);
    }

    const clientIp = request.headers.get("CF-Connecting-IP") || "unknown";
    if (!checkRateLimit(clientIp)) {
      return jsonResponse({ ok: false, error: "Слишком много отчётов, попробуйте через несколько минут." }, 429);
    }

    const contentLen = Number(request.headers.get("content-length") || "0");
    if (contentLen > MAX_BODY_BYTES) {
      return jsonResponse({ ok: false, error: "Payload too large" }, 413);
    }

    let rawText;
    try {
      rawText = await request.text();
    } catch {
      return jsonResponse({ ok: false, error: "Failed to read request body" }, 400);
    }

    if (rawText.length > MAX_BODY_BYTES) {
      return jsonResponse({ ok: false, error: "Payload too large" }, 413);
    }

    let payload;
    try {
      payload = JSON.parse(rawText);
    } catch {
      return jsonResponse({ ok: false, error: "Invalid JSON" }, 400);
    }

    const title = String(payload.title || "").trim().slice(0, 140);
    const description = String(payload.description || "").trim().slice(0, 2500);
    const category = String(payload.category || "Баг").trim().slice(0, 40);
    const contact = String(payload.contact || "").trim().slice(0, 100);
    const appVersion = String(payload.appVersion || "unknown").trim().slice(0, 40);
    const osVersion = String(payload.osVersion || "unknown").trim().slice(0, 100);
    const diagnostics = String(payload.diagnostics || "").trim().slice(0, 1200);
    const errorLog = String(payload.errorLog || "").trim().slice(0, 20000);
    const screenshotBase64 = String(payload.screenshotBase64 || "").trim();

    if (!title && !description) {
      return jsonResponse({ ok: false, error: "Empty report" }, 400);
    }

    const lines = [
      `<b>🐞 Niobe Bug Report</b> · <code>${escapeHtml(category)}</code>`,
      title ? `<b>Заголовок:</b> ${escapeHtml(title)}` : "",
      description ? `\n<b>Описание:</b>\n${escapeHtml(description)}` : "",
      contact ? `\n<b>Контакт:</b> ${escapeHtml(contact)}` : "",
      `\n<b>Версия:</b> <code>v${escapeHtml(appVersion)}</code> | <b>ОС:</b> <code>${escapeHtml(osVersion)}</code>`,
      diagnostics ? `\n<pre>${escapeHtml(diagnostics)}</pre>` : ""
    ].filter(Boolean);

    const messageText = lines.join("\n").slice(0, 4000);
    const botBase = `https://api.telegram.org/bot${env.TELEGRAM_BOT_TOKEN}`;

    const msgRes = await fetch(`${botBase}/sendMessage`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        chat_id: env.TELEGRAM_CHAT_ID,
        text: messageText,
        parse_mode: "HTML",
        disable_web_page_preview: true,
        reply_markup: {
          inline_keyboard: [[{ text: "✅ Выполнено", callback_data: "done:self" }]]
        }
      })
    });

    if (!msgRes.ok) {
      const errBody = await msgRes.text().catch(() => "");
      return jsonResponse({ ok: false, error: `Telegram sendMessage failed (${msgRes.status}): ${errBody}` }, 502);
    }

    const msgJson = await msgRes.json().catch(() => null);
    const mainId = msgJson?.result?.message_id;
    const sentIds = [];
    if (Number.isInteger(mainId) && mainId > 0) {
      sentIds.push(mainId);
    }

    if (screenshotBase64) {
      try {
        const bytes = decodeBase64(screenshotBase64);
        if (bytes.length > 0 && bytes.length <= 2_000_000) {
          const form = new FormData();
          form.append("chat_id", env.TELEGRAM_CHAT_ID);
          if (mainId) form.append("reply_to_message_id", String(mainId));
          form.append("photo", new Blob([bytes], { type: "image/jpeg" }), "screenshot.jpg");
          const photoRes = await fetch(`${botBase}/sendPhoto`, { method: "POST", body: form });
          if (photoRes.ok) {
            const photoJson = await photoRes.json().catch(() => null);
            const photoId = photoJson?.result?.message_id;
            if (Number.isInteger(photoId) && photoId > 0) sentIds.push(photoId);
          }
        }
      } catch {
        // Non-fatal: text report was already delivered
      }
    }

    if (errorLog) {
      try {
        const form = new FormData();
        form.append("chat_id", env.TELEGRAM_CHAT_ID);
        if (mainId) form.append("reply_to_message_id", String(mainId));
        form.append("document", new Blob([errorLog], { type: "text/plain;charset=utf-8" }), "error.log");
        const docRes = await fetch(`${botBase}/sendDocument`, { method: "POST", body: form });
        if (docRes.ok) {
          const docJson = await docRes.json().catch(() => null);
          const docId = docJson?.result?.message_id;
          if (Number.isInteger(docId) && docId > 0) sentIds.push(docId);
        }
      } catch {
        // Non-fatal
      }
    }

    if (mainId && sentIds.length > 1) {
      try {
        await fetch(`${botBase}/editMessageReplyMarkup`, {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({
            chat_id: env.TELEGRAM_CHAT_ID,
            message_id: mainId,
            reply_markup: {
              inline_keyboard: [[{ text: "✅ Выполнено", callback_data: `done:${sentIds.join(",")}` }]]
            }
          })
        });
      } catch {
        // Non-fatal
      }
    }

    return jsonResponse({ ok: true }, 200);
  }
};

async function handleTelegramWebhook(request, env) {
  if (!env.TELEGRAM_BOT_TOKEN || !env.TELEGRAM_CHAT_ID) {
    return jsonResponse({ ok: false, error: "Worker secrets are not configured" }, 500);
  }

  if (env.TELEGRAM_WEBHOOK_SECRET) {
    const provided = request.headers.get("X-Telegram-Bot-Api-Secret-Token") || "";
    if (provided !== String(env.TELEGRAM_WEBHOOK_SECRET)) {
      return jsonResponse({ ok: false, error: "Unauthorized webhook" }, 401);
    }
  }

  let update;
  try {
    update = await request.json();
  } catch {
    return jsonResponse({ ok: true }, 200);
  }

  const botBase = `https://api.telegram.org/bot${env.TELEGRAM_BOT_TOKEN}`;
  const targetChatId = String(env.TELEGRAM_CHAT_ID).trim();

  const cb = update?.callback_query;
  if (cb && typeof cb.data === "string" && cb.data.startsWith("done:")) {
    const cbChatId = String(cb.message?.chat?.id ?? "").trim();
    if (cbChatId !== targetChatId) {
      return jsonResponse({ ok: true }, 200);
    }

    const ids = new Set();
    if (Number.isInteger(cb.message?.message_id) && cb.message.message_id > 0) {
      ids.add(cb.message.message_id);
    }
    for (const part of cb.data.slice(5).split(",")) {
      const n = Number(part.trim());
      if (Number.isInteger(n) && n > 0) ids.add(n);
    }

    await fetch(`${botBase}/answerCallbackQuery`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        callback_query_id: cb.id,
        text: "✅ Репорт засчитан выполненным"
      })
    }).catch(() => {});

    await deleteTelegramMessages(botBase, targetChatId, Array.from(ids));
    return jsonResponse({ ok: true }, 200);
  }

  const msg = update?.message;
  if (msg && typeof msg.text === "string" && /^\/done(@\S+)?(\s|$)/i.test(msg.text.trim())) {
    const msgChatId = String(msg.chat?.id ?? "").trim();
    if (msgChatId !== targetChatId) {
      return jsonResponse({ ok: true }, 200);
    }

    const reply = msg.reply_to_message;
    if (reply && Number.isInteger(reply.message_id) && reply.message_id > 0) {
      const ids = new Set([reply.message_id]);
      if (Number.isInteger(msg.message_id) && msg.message_id > 0) {
        ids.add(msg.message_id);
      }
      const btnData = reply.reply_markup?.inline_keyboard?.[0]?.[0]?.callback_data;
      if (typeof btnData === "string" && btnData.startsWith("done:")) {
        for (const part of btnData.slice(5).split(",")) {
          const n = Number(part.trim());
          if (Number.isInteger(n) && n > 0) ids.add(n);
        }
      }
      await deleteTelegramMessages(botBase, targetChatId, Array.from(ids));
    }
    return jsonResponse({ ok: true }, 200);
  }

  return jsonResponse({ ok: true }, 200);
}

async function deleteTelegramMessages(botBase, chatId, messageIds) {
  if (!messageIds.length) return;

  try {
    const res = await fetch(`${botBase}/deleteMessages`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ chat_id: chatId, message_ids: messageIds })
    });
    if (res.ok) return;
  } catch {
    // Fallback to per-message deletion below
  }

  for (const id of messageIds) {
    await fetch(`${botBase}/deleteMessage`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ chat_id: chatId, message_id: id })
    }).catch(() => {});
  }
}

function checkRateLimit(ip) {
  const now = Date.now();
  const prev = rateBuckets.get(ip);
  if (!prev || now - prev.windowStart > RATE_LIMIT_WINDOW_MS) {
    rateBuckets.set(ip, { windowStart: now, count: 1 });
    return true;
  }
  if (prev.count >= RATE_LIMIT_MAX_REQUESTS) {
    return false;
  }
  prev.count += 1;
  return true;
}

function decodeBase64(base64) {
  const clean = base64.replace(/^data:image\/[a-zA-Z0-9+.-]+;base64,/, "");
  const bin = atob(clean);
  const bytes = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) {
    bytes[i] = bin.charCodeAt(i);
  }
  return bytes;
}

function escapeHtml(text) {
  return String(text)
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;");
}

function corsHeaders() {
  return {
    "Access-Control-Allow-Origin": "*",
    "Access-Control-Allow-Methods": "POST, OPTIONS",
    "Access-Control-Allow-Headers": "Content-Type, X-Niobe-Client"
  };
}

function jsonResponse(obj, status) {
  return new Response(JSON.stringify(obj), {
    status,
    headers: { "Content-Type": "application/json; charset=utf-8", ...corsHeaders() }
  });
}
