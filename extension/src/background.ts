// Service worker: держит STOMP-соединение с RabbitMQ и выполняет команды workflow-сервиса.
// Chrome 116+: обмен по WebSocket раз в <30 с не даёт service worker заснуть,
// поэтому heartbeat 20 с. Будильник раз в минуту поднимает соединение, если SW всё же перезапускался.
import { Client, type IMessage } from '@stomp/stompjs';
import {
  COMMANDS_QUEUE,
  EVENTS_QUEUE,
  type Command,
  type ContentRequest,
  type ContentResponse,
  type ExtEvent,
  type BackgroundRequest,
  type ReadMessagesArgs,
  type SendMessageArgs,
  type SetTrackedArgs,
  TRACKED_KEY,
} from './protocol';

interface Config {
  brokerUrl: string;
  login: string;
  passcode: string;
}

/** Подставляется при сборке из ../.env (build.mjs). Значения из настроек расширения важнее. */
declare const __SA_DEFAULTS__: Config;
const DEFAULT_CONFIG: Config = __SA_DEFAULTS__;
const INSTAGRAM = 'https://www.instagram.com';

let client: Client | null = null;

async function loadConfig(): Promise<Config> {
  const stored = await chrome.storage.local.get(['brokerUrl', 'login', 'passcode']);
  // Пустые поля в настройках не перекрывают значения из сборки.
  const set = Object.fromEntries(Object.entries(stored).filter(([, v]) => typeof v === 'string' && v.length > 0));
  return { ...DEFAULT_CONFIG, ...set } as Config;
}

async function connect(): Promise<void> {
  if (client?.active) return;
  const cfg = await loadConfig();
  if (!cfg.passcode) {
    console.warn('[SA] RabbitMQ password is not set: open extension options');
    return;
  }

  client = new Client({
    brokerURL: cfg.brokerUrl,
    connectHeaders: { login: cfg.login, passcode: cfg.passcode, host: '/' },
    heartbeatIncoming: 20000,
    heartbeatOutgoing: 20000,
    reconnectDelay: 5000,
    onConnect: () => {
      console.info('[SA] connected');
      void chrome.storage.session.set({ connected: true });
      client!.subscribe(COMMANDS_QUEUE, onCommand, { ack: 'client-individual', 'prefetch-count': '1' });
      publish({ type: 'extension_started', payload: { version: chrome.runtime.getManifest().version } });
    },
    onWebSocketClose: () => void chrome.storage.session.set({ connected: false }),
    onStompError: (frame) => console.error('[SA] STOMP error', frame.headers.message, frame.body),
  });
  client.activate();
}

function publish(event: ExtEvent): void {
  client?.publish({
    destination: EVENTS_QUEUE,
    body: JSON.stringify(event),
    headers: { 'content-type': 'application/json', persistent: 'true' },
  });
}

// Команды выполняются строго по одной (prefetch-count 1).
// ack после публикации результата, в том числе ошибочного: повтор решает workflow-сервис,
// чтобы не отправить сообщение собеседнику дважды. Если соединение оборвалось до ack,
// RabbitMQ доставит команду повторно.
async function onCommand(msg: IMessage): Promise<void> {
  let cmd: Command;
  try {
    cmd = JSON.parse(msg.body) as Command;
  } catch {
    msg.ack();
    return;
  }

  try {
    const payload = await execute(cmd);
    publish({ type: 'result', correlationId: cmd.correlationId, ok: true, payload });
  } catch (e) {
    const error = e instanceof Error ? e.message : String(e);
    const selector = (e as { selector?: string }).selector;
    publish({ type: 'result', correlationId: cmd.correlationId, ok: false, error });
    if (selector) publish({ type: 'selector_broken', payload: { selector, command: cmd.type, error } });
  }
  msg.ack();
}

async function execute(cmd: Command): Promise<unknown> {
  switch (cmd.type) {
    case 'ping':
      return { pong: true };
    case 'read_chats': {
      const tab = await openUrl(`${INSTAGRAM}/direct/inbox/`);
      return askContent(tab, { cmd: 'read_chats' });
    }
    case 'read_messages': {
      const args = cmd.payload as ReadMessagesArgs;
      const tab = await openUrl(threadUrl(args.threadId));
      const data = (await askContent(tab, { cmd: 'read_messages', limit: args.limit })) as object;
      return { threadId: args.threadId, ...data };
    }
    case 'send_message': {
      const args = cmd.payload as SendMessageArgs;
      const tab = await openUrl(threadUrl(args.threadId));
      return askContent(tab, { cmd: 'send_message', text: args.text });
    }
    case 'set_tracked': {
      const args = cmd.payload as SetTrackedArgs;
      await chrome.storage.local.set({ [TRACKED_KEY]: args.threadIds });
      return { count: args.threadIds.length };
    }
    default:
      throw new Error(`Unknown command: ${(cmd as Command).type}`);
  }
}

const threadUrl = (threadId: string) => `${INSTAGRAM}/direct/t/${encodeURIComponent(threadId)}/`;

/** Одна закреплённая вкладка Instagram, в ней и работаем. */
async function openUrl(url: string): Promise<number> {
  const tabs = await chrome.tabs.query({ url: `${INSTAGRAM}/*` });
  let tab = tabs.find((t) => t.pinned) ?? tabs[0];
  if (!tab?.id) {
    tab = await chrome.tabs.create({ url, pinned: true, active: false });
  } else if (tab.url !== url) {
    await chrome.tabs.update(tab.id, { url });
  } else {
    return tab.id;
  }
  await waitTabComplete(tab.id!);
  return tab.id!;
}

function waitTabComplete(tabId: number, timeoutMs = 30000): Promise<void> {
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => {
      chrome.tabs.onUpdated.removeListener(listener);
      reject(new Error('Tab load timeout'));
    }, timeoutMs);
    const listener = (id: number, info: chrome.tabs.TabChangeInfo) => {
      if (id === tabId && info.status === 'complete') {
        clearTimeout(timer);
        chrome.tabs.onUpdated.removeListener(listener);
        resolve();
      }
    };
    chrome.tabs.onUpdated.addListener(listener);
  });
}

/** Content script может быть ещё не готов: повторяем ping. */
async function askContent(tabId: number, req: ContentRequest): Promise<unknown> {
  for (let i = 0; i < 20; i++) {
    try {
      await chrome.tabs.sendMessage(tabId, { cmd: 'ping' } satisfies ContentRequest);
      break;
    } catch {
      await new Promise((r) => setTimeout(r, 500));
    }
  }
  const res = (await chrome.tabs.sendMessage(tabId, req)) as ContentResponse;
  if (!res.ok) throw Object.assign(new Error(res.error), { selector: res.selector });
  return res.data;
}

// Кнопка «отслеживать» в списке чатов: сразу меняем локальный список (оптимистично)
// и сообщаем workflow-сервису; он сохранит в БД и пришлёт итоговый список через set_tracked.
chrome.runtime.onMessage.addListener((req: BackgroundRequest, _sender, sendResponse) => {
  if (req.cmd !== 'track_toggle') return false;
  void (async () => {
    if (!client?.connected) {
      sendResponse({ ok: false, error: 'Нет соединения с RabbitMQ' });
      return;
    }
    const { toggle } = req;
    const stored = await chrome.storage.local.get(TRACKED_KEY);
    const ids = new Set<string>((stored[TRACKED_KEY] as string[] | undefined) ?? []);
    if (toggle.track) ids.add(toggle.threadId);
    else ids.delete(toggle.threadId);
    await chrome.storage.local.set({ [TRACKED_KEY]: [...ids] });
    publish({ type: 'track_toggle', payload: toggle });
    sendResponse({ ok: true });
  })();
  return true;
});

chrome.alarms.create('keepalive', { periodInMinutes: 1 });
chrome.alarms.onAlarm.addListener((a) => {
  if (a.name === 'keepalive') void connect();
});
chrome.runtime.onStartup.addListener(() => void connect());
chrome.runtime.onInstalled.addListener(() => void connect());
chrome.storage.onChanged.addListener((changes, area) => {
  if (area === 'local' && (changes.brokerUrl || changes.login || changes.passcode)) {
    void client?.deactivate().then(() => {
      client = null;
      return connect();
    });
  }
});
void connect();
