// Все селекторы Instagram Web в одном месте: DOM меняется, чинить здесь.
// Каждый селектор — список вариантов, используется первый сработавший.
// TODO: сверить с реальным DOM страницы instagram.com/direct/t/<id>/.

export const SELECTORS = {
  /** Ссылки на треды в списке слева (инбокс). */
  threadLink: ['a[href^="/direct/t/"]', 'div[role="listitem"] a[href*="/direct/t/"]'],

  /** Элемент списка чатов, куда вставляется кнопка «отслеживать» (ищется вверх от ссылки на тред). */
  threadListItem: ['div[role="listitem"]', 'li', 'div[role="button"]'],

  /** Заголовок открытого треда (имя собеседника). */
  threadTitle: [
    'div[role="main"] header h2',
    'div[role="main"] a[href^="/"][role="link"] span[dir="auto"]',
    'div[role="main"] h2 span',
  ],

  /** Контейнер ленты сообщений. */
  messageList: ['div[role="main"] div[role="grid"]', 'div[aria-label^="Messages in conversation"]', 'div[role="main"]'],

  /** Строка (одно сообщение) внутри ленты. */
  messageRow: ['div[role="row"]', 'div[role="gridcell"]'],

  /** Текст сообщения внутри строки. */
  messageText: ['div[dir="auto"]', 'span[dir="auto"]'],

  /** Поле ввода. */
  input: [
    'div[role="textbox"][contenteditable="true"]',
    'textarea[placeholder]',
    'div[contenteditable="true"]',
  ],
} as const;

export type SelectorName = keyof typeof SELECTORS;

export class SelectorError extends Error {
  constructor(public readonly selector: SelectorName) {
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

export async function waitFor(name: SelectorName, timeoutMs = 15000, root: ParentNode = document): Promise<HTMLElement> {
  const started = Date.now();
  while (Date.now() - started < timeoutMs) {
    const el = query(name, root);
    if (el) return el;
    await new Promise((r) => setTimeout(r, 250));
  }
  throw new SelectorError(name);
}
