// Content script: читает и пишет в DOM Instagram Web по запросу background.
import { remoteLog, type ChatInfo, type ChatMessage, type ContentRequest, type ContentResponse } from './protocol';
import {
  AUTHOR_LABEL_PREFIX,
  SelectorError,
  currentThreadId,
  itemTitle,
  query,
  queryAll,
  threadItems,
  waitFor,
} from './selectors';
import { THREAD_MAP_KEY, initTracker } from './tracker';

void initTracker();

const OWN_USERNAME_KEY = 'ownUsername';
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

/** Чаты из списка, для которых id уже известен (id узнаётся при открытии чата). */
async function readChats(): Promise<ChatInfo[]> {
  await waitFor('threadItem', () => threadItems()[0]);
  const map = ((await chrome.storage.local.get(THREAD_MAP_KEY))[THREAD_MAP_KEY] ?? {}) as Record<string, string>;
  return threadItems()
    .map((i) => itemTitle(i))
    .filter((t) => map[t])
    .map((t) => ({ threadId: map[t], title: t }));
}

interface RawMessage {
  author: string;
  text: string;
  centerX: number;
}

/** Сообщения в ленте в порядке документа. Автор — из aria-label кнопки реакции. */
function scanMessages(main: HTMLElement): RawMessage[] {
  const rows = new Map<HTMLElement, string>();
  for (const btn of queryAll('messageAuthorButton', main)) {
    const author = btn.getAttribute('aria-label')!.slice(AUTHOR_LABEL_PREFIX.length).trim();
    let p: HTMLElement | null = btn;
    for (let d = 0; d < 10 && p; d++) {
      p = p.parentElement;
      if (p && queryAll('text', p).some((t) => t.innerText.trim())) {
        if (!rows.has(p)) rows.set(p, author);
        break;
      }
    }
  }
  // Вложенные дубли: оставляем самые внутренние строки.
  const list = [...rows.keys()].filter((r) => ![...rows.keys()].some((o) => o !== r && r.contains(o)));
  list.sort((a, b) => (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING ? -1 : 1));

  const out: RawMessage[] = [];
  for (const row of list) {
    const textEl = queryAll('text', row).find((t) => t.innerText.trim());
    if (!textEl) continue;
    const text = textEl.innerText.trim();
    const author = rows.get(row)!;
    const prev = out[out.length - 1];
    if (prev && prev.author === author && prev.text === text) continue;
    const r = textEl.getBoundingClientRect();
    out.push({ author, text, centerX: r.left + r.width / 2 });
  }
  return out;
}

/** Свой ник: сохранённый, иначе тот, чьи сообщения в среднем правее (свои пузыри справа). */
async function ownUsername(msgs: RawMessage[], main: HTMLElement): Promise<string | null> {
  const stored = (await chrome.storage.local.get(OWN_USERNAME_KEY))[OWN_USERNAME_KEY] as string | undefined;
  if (stored) return stored;
  const byAuthor = new Map<string, number[]>();
  for (const m of msgs) byAuthor.set(m.author, [...(byAuthor.get(m.author) ?? []), m.centerX]);
  const rect = main.getBoundingClientRect();
  const center = rect.left + rect.width / 2;
  let best: string | null = null;
  let bestX = -Infinity;
  for (const [a, xs] of byAuthor) {
    const avg = xs.reduce((s, x) => s + x, 0) / xs.length;
    if (avg > bestX) [best, bestX] = [a, avg];
  }
  if (!best || bestX <= center) return null;
  // Запоминаем, только если в чате есть и чужие сообщения — тогда определение надёжно.
  if (byAuthor.size >= 2) await chrome.storage.local.set({ [OWN_USERNAME_KEY]: best });
  return best;
}

async function readMessages(limit: number): Promise<{ title: string; messages: ChatMessage[] }> {
  const main = await waitFor('main', () => query('main'));
  await waitFor('input', () => query('input')); // чат прогрузился
  await sleep(1500); // даём ленте догрузиться
  const raw = scanMessages(main);
  const me = await ownUsername(raw, main);
  const active = query('activeThreadItem');
  const authors = [...new Set(raw.map((m) => m.author))];
  remoteLog('info', `read_messages: ${raw.length} messages, authors [${authors.join(', ')}], me=${me ?? '?'}`);
  return {
    title: active ? itemTitle(active) : '',
    messages: raw.slice(-limit).map((m) => ({ fromMe: m.author === me, text: m.text })),
  };
}

async function sendMessage(text: string): Promise<{ sent: true }> {
  if (!currentThreadId()) throw new Error('Not on a thread page');
  const input = await waitFor('input', () => query('input'));
  input.focus();
  await sleep(rand(400, 1200));

  // Посимвольный ввод: insertText понимает редактор Lexical.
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
    if ((query('input')?.innerText ?? '').trim().length === 0) return { sent: true };
  }
  throw new Error('Message was typed but not sent (input not cleared)');
}
