// Content script: читает и пишет в DOM Instagram Web по запросу background.
import type { ChatInfo, ChatMessage, ContentRequest, ContentResponse } from './protocol';
import { SelectorError, query, queryAll, waitFor } from './selectors';
import { initTracker } from './tracker';

void initTracker();

const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));
const rand = (min: number, max: number) => Math.floor(min + Math.random() * (max - min));

chrome.runtime.onMessage.addListener((req: ContentRequest, _sender, sendResponse) => {
  handle(req)
    .then((data) => sendResponse({ ok: true, data } satisfies ContentResponse))
    .catch((e: unknown) => {
      const res: ContentResponse =
        e instanceof SelectorError
          ? { ok: false, error: e.message, selector: e.selector }
          : { ok: false, error: e instanceof Error ? e.message : String(e) };
      sendResponse(res);
    });
  return true; // ответ асинхронный
});

async function handle(req: ContentRequest): Promise<unknown> {
  switch (req.cmd) {
    case 'ping':
      return { url: location.href };
    case 'read_chats':
      return readChats();
    case 'read_messages':
      return readMessages(req.limit);
    case 'send_message':
      return sendMessage(req.text);
  }
}

async function readChats(): Promise<ChatInfo[]> {
  await waitFor('threadLink');
  const seen = new Map<string, ChatInfo>();
  for (const a of queryAll('threadLink') as HTMLAnchorElement[]) {
    const m = a.getAttribute('href')?.match(/\/direct\/t\/([^/?#]+)/);
    if (!m || seen.has(m[1])) continue;
    const title = (a.innerText || '').replace(/(ИИ ✓|\+ ИИ)/g, '').split('\n').map((s) => s.trim()).find(Boolean) ?? '';
    seen.set(m[1], { threadId: m[1], title });
  }
  return [...seen.values()];
}

function threadTitle(): string {
  return query('threadTitle')?.innerText.trim() ?? '';
}

async function readMessages(limit: number): Promise<{ title: string; messages: ChatMessage[] }> {
  const list = await waitFor('messageList');
  await sleep(1500); // даём ленте догрузиться
  const listRect = list.getBoundingClientRect();
  const center = listRect.left + listRect.width / 2;

  const messages: ChatMessage[] = [];
  for (const row of queryAll('messageRow', list)) {
    const textEl = queryAll('messageText', row).find((el) => el.innerText.trim().length > 0);
    if (!textEl) continue; // фото, стикеры, служебные строки
    const text = textEl.innerText.trim();
    // Свои сообщения выровнены вправо: центр пузыря правее центра ленты.
    const r = textEl.getBoundingClientRect();
    const fromMe = r.left + r.width / 2 > center;
    const prev = messages[messages.length - 1];
    if (prev && prev.text === text && prev.fromMe === fromMe) continue; // вложенные дубли
    messages.push({ fromMe, text });
  }
  return { title: threadTitle(), messages: messages.slice(-limit) };
}

async function sendMessage(text: string): Promise<{ sent: true }> {
  const input = await waitFor('input');
  input.focus();
  await sleep(rand(400, 1200));

  // Посимвольный ввод: insertText понимают редакторы на React/Lexical.
  for (const ch of text) {
    document.execCommand('insertText', false, ch);
    await sleep(rand(40, 160));
  }
  await sleep(rand(300, 900));

  const enter = { key: 'Enter', code: 'Enter', keyCode: 13, which: 13, bubbles: true, cancelable: true };
  input.dispatchEvent(new KeyboardEvent('keydown', enter));
  input.dispatchEvent(new KeyboardEvent('keyup', enter));

  // Проверка: поле очистилось.
  for (let i = 0; i < 20; i++) {
    await sleep(250);
    const current = query('input');
    const value = current instanceof HTMLTextAreaElement ? current.value : current?.innerText ?? '';
    if (value.trim().length === 0) return { sent: true };
  }
  throw new Error('Message was typed but not sent (input not cleared)');
}
