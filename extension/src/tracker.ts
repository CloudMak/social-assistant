// Кнопка «+ ИИ / ИИ ✓» у каждого чата в списке Instagram Direct.
// В списке нет id тредов, поэтому расширение запоминает «имя чата → id»:
// когда открыт /direct/t/<id>, активный элемент списка (aria-pressed=true) даёт имя.
// Если id чата ещё не известен, кнопка сначала открывает чат и берёт id из адреса.
import { TRACKED_KEY, remoteLog, type BackgroundRequest, type ContentResponse } from './protocol';
import { currentThreadId, itemTitle, query, threadItems } from './selectors';

export const THREAD_MAP_KEY = 'threadMap';
const BTN_ATTR = 'data-sa-track';

let tracked = new Set<string>();
let threadMap: Record<string, string> = {};

const STYLE = `
[${BTN_ATTR}]{position:absolute;right:12px;top:50%;transform:translateY(-50%);z-index:10;
  border:1px solid #dbdbdb;border-radius:12px;padding:2px 8px;font:12px system-ui;cursor:pointer;
  background:#fff;color:#262626;opacity:.9}
[${BTN_ATTR}]:hover{opacity:1}
[${BTN_ATTR}][data-on="1"]{background:#0095f6;border-color:#0095f6;color:#fff}
`;

function render(btn: HTMLButtonElement, title: string): void {
  const id = threadMap[title];
  const on = !!id && tracked.has(id);
  const state = on ? '1' : '0';
  if (btn.dataset.on === state) return; // не трогаем DOM без нужды, иначе MutationObserver зациклится
  btn.dataset.on = state;
  btn.textContent = on ? 'ИИ ✓' : '+ ИИ';
  btn.title = on ? 'Убрать из отслеживаемых' : 'Добавить в отслеживаемые: ИИ будет поддерживать диалог';
}

/** Запоминает id открытого чата по его имени в списке. */
async function learnCurrent(): Promise<void> {
  const id = currentThreadId();
  const active = query('activeThreadItem');
  if (!id || !active) return;
  const title = itemTitle(active);
  if (title && threadMap[title] !== id) {
    threadMap = { ...threadMap, [title]: id };
    await chrome.storage.local.set({ [THREAD_MAP_KEY]: threadMap });
  }
}

function decorate(): void {
  void learnCurrent();
  for (const item of threadItems()) {
    const title = itemTitle(item);
    if (!title) continue;
    let btn = item.querySelector<HTMLButtonElement>(`button[${BTN_ATTR}]`);
    if (!btn) {
      btn = document.createElement('button');
      btn.setAttribute(BTN_ATTR, '1');
      if (getComputedStyle(item).position === 'static') item.style.position = 'relative';
      btn.addEventListener('click', (e) => {
        e.preventDefault();
        e.stopPropagation();
        void toggle(item);
      });
      item.appendChild(btn);
    }
    render(btn, title);
  }
}

async function resolveThreadId(item: HTMLElement, title: string): Promise<string> {
  if (threadMap[title]) return threadMap[title];
  item.click(); // открываем чат, id появится в адресе
  for (let i = 0; i < 40; i++) {
    await new Promise((r) => setTimeout(r, 250));
    const active = query('activeThreadItem');
    const id = currentThreadId();
    if (id && active && itemTitle(active) === title) {
      await learnCurrent();
      return id;
    }
  }
  throw new Error('Не удалось узнать id чата: открой его вручную и нажми ещё раз');
}

async function toggle(item: HTMLElement): Promise<void> {
  const title = itemTitle(item);
  try {
    const threadId = await resolveThreadId(item, title);
    const req: BackgroundRequest = { cmd: 'track_toggle', toggle: { threadId, title, track: !tracked.has(threadId) } };
    const res = (await chrome.runtime.sendMessage(req)) as ContentResponse;
    if (!res.ok) alert(`Social Assistant: ${res.error}`);
  } catch (e) {
    remoteLog('warn', `toggle "${title}" failed: ${e instanceof Error ? e.message : String(e)}`);
    alert(`Social Assistant: ${e instanceof Error ? e.message : String(e)}`);
  }
}

export async function initTracker(): Promise<void> {
  const style = document.createElement('style');
  style.textContent = STYLE;
  document.head.appendChild(style);

  const stored = await chrome.storage.local.get([TRACKED_KEY, THREAD_MAP_KEY]);
  tracked = new Set((stored[TRACKED_KEY] as string[] | undefined) ?? []);
  threadMap = (stored[THREAD_MAP_KEY] as Record<string, string> | undefined) ?? {};
  chrome.storage.onChanged.addListener((changes, area) => {
    if (area !== 'local') return;
    if (changes[TRACKED_KEY]) tracked = new Set((changes[TRACKED_KEY].newValue as string[] | undefined) ?? []);
    if (changes[THREAD_MAP_KEY]) threadMap = (changes[THREAD_MAP_KEY].newValue as Record<string, string> | undefined) ?? {};
    decorate();
  });

  // Instagram — SPA, список перерисовывается: следим за DOM с троттлингом.
  let scheduled = false;
  new MutationObserver(() => {
    if (scheduled) return;
    scheduled = true;
    setTimeout(() => {
      scheduled = false;
      decorate();
    }, 300);
  }).observe(document.body, { childList: true, subtree: true });
  decorate();
}
