// Кнопка «отслеживать / не отслеживать» у каждого чата в списке Instagram Direct.
// Список отслеживаемых хранится в chrome.storage.local (TRACKED_KEY), источник истины — БД workflow-сервиса.
import { TRACKED_KEY, type BackgroundRequest, type ContentResponse } from './protocol';
import { SELECTORS, queryAll } from './selectors';

const BTN_ATTR = 'data-sa-track';
let tracked = new Set<string>();

const STYLE = `
[${BTN_ATTR}]{position:absolute;right:8px;top:50%;transform:translateY(-50%);z-index:10;
  border:1px solid #dbdbdb;border-radius:12px;padding:2px 8px;font:12px system-ui;cursor:pointer;
  background:#fff;color:#262626;opacity:.85}
[${BTN_ATTR}]:hover{opacity:1}
[${BTN_ATTR}][data-on="1"]{background:#0095f6;border-color:#0095f6;color:#fff}
`;

function threadIdOf(a: HTMLAnchorElement): string | null {
  return a.getAttribute('href')?.match(/\/direct\/t\/([^/?#]+)/)?.[1] ?? null;
}

function containerOf(a: HTMLAnchorElement): HTMLElement {
  for (const s of SELECTORS.threadListItem) {
    const el = a.closest<HTMLElement>(s);
    if (el) return el;
  }
  return a;
}

function render(btn: HTMLButtonElement, threadId: string): void {
  const on = tracked.has(threadId);
  btn.dataset.on = on ? '1' : '0';
  btn.textContent = on ? 'ИИ ✓' : '+ ИИ';
  btn.title = on ? 'Убрать из отслеживаемых' : 'Добавить в отслеживаемые: ИИ будет поддерживать диалог';
}

function decorate(): void {
  for (const a of queryAll('threadLink') as HTMLAnchorElement[]) {
    const threadId = threadIdOf(a);
    if (!threadId) continue;
    const host = containerOf(a);
    let btn = host.querySelector<HTMLButtonElement>(`button[${BTN_ATTR}]`);
    if (!btn) {
      btn = document.createElement('button');
      btn.setAttribute(BTN_ATTR, threadId);
      if (getComputedStyle(host).position === 'static') host.style.position = 'relative';
      btn.addEventListener('click', (e) => {
        e.preventDefault();
        e.stopPropagation();
        void toggle(threadId, a);
      });
      host.appendChild(btn);
    }
    render(btn, threadId);
  }
}

async function toggle(threadId: string, a: HTMLAnchorElement): Promise<void> {
  const title = (a.innerText || '').split('\n').map((s) => s.trim()).find(Boolean) ?? '';
  const req: BackgroundRequest = { cmd: 'track_toggle', toggle: { threadId, title, track: !tracked.has(threadId) } };
  const res = (await chrome.runtime.sendMessage(req)) as ContentResponse;
  if (!res.ok) alert(`Social Assistant: ${res.error}`);
}

export async function initTracker(): Promise<void> {
  const style = document.createElement('style');
  style.textContent = STYLE;
  document.head.appendChild(style);

  const stored = await chrome.storage.local.get(TRACKED_KEY);
  tracked = new Set((stored[TRACKED_KEY] as string[] | undefined) ?? []);
  chrome.storage.onChanged.addListener((changes, area) => {
    if (area === 'local' && changes[TRACKED_KEY]) {
      tracked = new Set((changes[TRACKED_KEY].newValue as string[] | undefined) ?? []);
      decorate();
    }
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
