// Код страницы Instagram Web: читает и пишет в DOM по командам.
// Работает и в Chrome-расширении (content.ts), и в контейнере с Playwright (browser/).
import { platform } from './platform';
import { parseStamp } from './timestamps';
import type { ChatInfo, ChatMessage, ContentRequest, ContentResponse } from './protocol';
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

const OWN_USERNAME_KEY = 'ownUsername';
const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));
const rand = (min: number, max: number) => Math.floor(min + Math.random() * (max - min));

/** Запуск на странице: кнопки «+ ИИ» в списке чатов. */
export function startPage(): Promise<void> {
  return initTracker();
}

/** Команда → ответ; ошибки селекторов помечаются, чтобы workflow уведомил о поломке. */
export async function handleRequest(req: ContentRequest): Promise<ContentResponse> {
  try {
    return { ok: true, data: await handle(req) };
  } catch (e) {
    return e instanceof SelectorError
      ? { ok: false, error: e.message, selector: e.selector }
      : { ok: false, error: e instanceof Error ? e.message : String(e) };
  }
}

async function handle(req: ContentRequest): Promise<unknown> {
  switch (req.cmd) {
    case 'ping':
      return { url: location.href };
    case 'read_chats':
      return readChats();
    case 'read_messages':
      return readMessages(req.limit);
    case 'read_all_messages':
      return readAllMessages(req.max);
    case 'send_message':
      return sendMessage(req.text);
  }
}

/** Чаты из списка, для которых id уже известен (id узнаётся при открытии чата). */
async function readChats(): Promise<ChatInfo[]> {
  await waitFor('threadItem', () => threadItems()[0]);
  const map = (await platform().get<Record<string, string>>(THREAD_MAP_KEY)) ?? {};
  return threadItems()
    .map((i) => itemTitle(i))
    .filter((t) => map[t])
    .map((t) => ({ threadId: map[t], title: t }));
}

interface RawMessage {
  author: string;
  text: string;
  centerX: number;
  /** Время из ближайшего разделителя с датой выше (ISO), если он есть. */
  sentAt?: string;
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

  // Разделители с датой: короткий текст, разбирается как дата, не внутри сообщения.
  const stamps: { el: HTMLElement; at: Date }[] = [];
  for (const el of queryAll('text', main)) {
    if (el.querySelector('span[dir="auto"], div[dir="auto"]')) continue;
    if (list.some((r) => r.contains(el))) continue;
    const at = parseStamp(el.innerText);
    if (at) stamps.push({ el, at });
  }
  const before = (a: Node, b: Node) => !!(a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING);

  const out: RawMessage[] = [];
  for (const row of list) {
    const textEl = queryAll('text', row).find((t) => t.innerText.trim());
    if (!textEl) continue;
    const text = textEl.innerText.trim();
    const author = rows.get(row)!;
    const prev = out[out.length - 1];
    if (prev && prev.author === author && prev.text === text) continue;
    const r = textEl.getBoundingClientRect();
    const stamp = stamps.filter((st) => before(st.el, row)).pop();
    out.push({ author, text, centerX: r.left + r.width / 2, sentAt: stamp?.at.toISOString() });
  }
  return out;
}

/** Свой ник: сохранённый, иначе тот, чьи сообщения в среднем правее (свои пузыри справа). */
async function ownUsername(msgs: RawMessage[], main: HTMLElement): Promise<string | null> {
  const stored = await platform().get<string>(OWN_USERNAME_KEY);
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
  if (byAuthor.size >= 2) await platform().set(OWN_USERNAME_KEY, best);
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
  const lastAt = raw[raw.length - 1]?.sentAt;
  platform().log('info', `read_messages: ${raw.length} messages, authors [${authors.join(', ')}], me=${me ?? '?'}, last at ${lastAt ?? '?'}`);
  return {
    title: active ? itemTitle(active) : '',
    messages: raw.slice(-limit).map((m) => ({ fromMe: m.author === me, text: m.text, sentAt: m.sentAt })),
  };
}

/** Прокручиваемый контейнер ленты: ближайший предок сообщения с overflow auto/scroll. */
function findScroller(main: HTMLElement): HTMLElement | null {
  let p = query('messageAuthorButton', main)?.parentElement ?? null;
  while (p && p !== document.body) {
    const st = getComputedStyle(p);
    if (/(auto|scroll)/.test(st.overflowY) && p.scrollHeight > p.clientHeight + 10) return p;
    p = p.parentElement;
  }
  return null;
}

/** Вся история: прокручиваем ленту вверх, пока подгружаются новые сообщения (или набралось max). */
async function readAllMessages(max: number): Promise<{ title: string; messages: ChatMessage[] }> {
  const main = await waitFor('main', () => query('main'));
  await waitFor('input', () => query('input'));
  await sleep(1500);
  const scroller = findScroller(main);
  let count = queryAll('messageAuthorButton', main).length;
  if (scroller) {
    // Отрицательное значение — «до упора вверх» и для обычной ленты, и для column-reverse.
    for (let i = 0, stable = 0; i < 300 && stable < 3 && count < max; i++) {
      scroller.scrollTop = -scroller.scrollHeight;
      await sleep(rand(1200, 2200)); // как человек, и даём Instagram подгрузить
      const n = queryAll('messageAuthorButton', main).length;
      stable = n === count ? stable + 1 : 0;
      count = n;
    }
  }
  const raw = scanMessages(main);
  const me = await ownUsername(raw, main);
  const active = query('activeThreadItem');
  platform().log('info', `read_all_messages: ${raw.length} messages${scroller ? '' : ' (no scroll container)'}, me=${me ?? '?'}`);
  return {
    title: active ? itemTitle(active) : '',
    messages: raw.slice(-max).map((m) => ({ fromMe: m.author === me, text: m.text, sentAt: m.sentAt })),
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
