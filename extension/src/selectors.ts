// Все селекторы Instagram Web в одном месте: DOM меняется, чинить здесь.
// Сверено с реальной вёрсткой instagram.com/direct (декабрь 2026):
// - чат в списке: div[role=button] с аватаркой и несколькими span[dir=auto], первый — имя;
//   активный помечен aria-pressed="true"; ссылок /direct/t/<id> в списке НЕТ;
// - у каждого сообщения есть кнопка aria-label="React to message from <ник>";
// - поле ввода: div[role=textbox][contenteditable][data-lexical-editor].

export const SELECTORS = {
  /** Кандидаты в элементы списка чатов (дальше фильтр isThreadItem). */
  threadItemCandidate: ['div[role="button"][tabindex="0"]'],
  /** Открытый сейчас чат в списке. */
  activeThreadItem: ['div[role="button"][aria-pressed="true"]'],
  /** Кнопка реакции у сообщения: по ней находим сообщения и их авторов. */
  messageAuthorButton: ['[aria-label^="React to message from "]'],
  /** Текст внутри сообщения / имя внутри элемента списка. */
  text: ['span[dir="auto"]', 'div[dir="auto"]'],
  /** Поле ввода. */
  input: ['div[role="textbox"][contenteditable="true"]', 'div[contenteditable="true"][data-lexical-editor]'],
  /** Лента открытого чата. */
  main: ['[role="main"]', 'main'],
} as const;

export const AUTHOR_LABEL_PREFIX = 'React to message from ';

export type SelectorName = keyof typeof SELECTORS;

export class SelectorError extends Error {
  constructor(public readonly selector: string) {
    super(`Selector "${selector}" did not match`);
  }
}

export function queryAll(name: SelectorName, root: ParentNode = document): HTMLElement[] {
  for (const s of SELECTORS[name]) {
    const found = Array.from(root.querySelectorAll<HTMLElement>(s));
    if (found.length > 0) return found;
  }
  return [];
}

export function query(name: SelectorName, root: ParentNode = document): HTMLElement | null {
  return queryAll(name, root)[0] ?? null;
}

export async function waitFor<T>(what: string, probe: () => T | null | undefined, timeoutMs = 15000): Promise<T> {
  const started = Date.now();
  while (Date.now() - started < timeoutMs) {
    const v = probe();
    if (v) return v;
    await new Promise((r) => setTimeout(r, 250));
  }
  throw new SelectorError(what);
}

/** Элемент списка чатов: кнопка шириной со строку списка, с аватаркой и минимум двумя строками текста. */
export function isThreadItem(el: HTMLElement): boolean {
  // Список чатов и переписка лежат в одном <main>; список — внутри role="navigation" ("Thread list").
  if (!el.closest('[role="navigation"]')) return false;
  const r = el.getBoundingClientRect();
  return r.width >= 250 && r.height >= 50 && r.height <= 110 && !!el.querySelector('img') && queryAll('text', el).length >= 2;
}

export function threadItems(): HTMLElement[] {
  return queryAll('threadItemCandidate').filter(isThreadItem);
}

export function itemTitle(item: HTMLElement): string {
  return query('text', item)?.innerText.trim() ?? '';
}

/** id треда из адреса страницы. */
export function currentThreadId(): string | null {
  return location.pathname.match(/\/direct\/t\/([^/?#]+)/)?.[1] ?? null;
}
