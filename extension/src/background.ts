// Service worker: держит SignalR-соединение с workflow-сервисом и выполняет его команды.
// Расширение не ходит в RabbitMQ: всё общение только через workflow-сервис.
// Chrome 116+: обмен по WebSocket раз в <30 с не даёт service worker заснуть;
// сервер шлёт ping каждые 15 с. Будильник раз в минуту поднимает соединение, если SW всё же перезапускался.
import { HttpTransportType, HubConnectionBuilder, HubConnectionState, LogLevel, type HubConnection } from '@microsoft/signalr';
import {
  HUB_COMMAND,
  HUB_EVENT,
  TRACKED_KEY,
  type BackgroundRequest,
  type Command,
  type ContentRequest,
  type ContentResponse,
  type ExtEvent,
  type LogEntry,
  type LogLevelName,
  type ReadAllMessagesArgs,
  type ReadMessagesArgs,
  type SendMessageArgs,
  type SetTrackedArgs,
} from './protocol';

interface Config {
  serverUrl: string;
  token: string;
}

/** Подставляется при сборке из ../.env (build.mjs). Значения из настроек расширения важнее. */
declare const __SA_DEFAULTS__: Config;
const DEFAULT_CONFIG: Config = __SA_DEFAULTS__;
const INSTAGRAM = 'https://www.instagram.com';

let connection: HubConnection | null = null;
let starting = false;
let queue: Promise<void> = Promise.resolve();

// Логи копятся, пока нет соединения, и уходят в workflow после подключения.
const pendingLogs: LogEntry[] = [];
function log(level: LogLevelName, message: string, source: LogEntry['source'] = 'background'): void {
  if (source === 'background') console[level](`[SA] ${message}`);
  pendingLogs.push({ level, source, message: message.slice(0, 2000) });
  if (pendingLogs.length > 100) pendingLogs.shift();
  void flushLogs();
}
let flushing = false;
async function flushLogs(): Promise<void> {
  if (flushing) return; // два параллельных сброса отправили бы одну строку дважды
  flushing = true;
  try {
    while (pendingLogs.length && connection?.state === HubConnectionState.Connected) {
      await connection.invoke(HUB_EVENT, { type: 'log', payload: pendingLogs[0] } satisfies ExtEvent);
      pendingLogs.shift();
    }
  } catch {
    // нет соединения: отправим после переподключения
  } finally {
    flushing = false;
  }
}
const errText = (e: unknown) => (e instanceof Error ? e.message : String(e));
self.addEventListener('error', (e) => log('error', `uncaught: ${(e as ErrorEvent).message}`));
self.addEventListener('unhandledrejection', (e) => log('error', `unhandled rejection: ${errText((e as PromiseRejectionEvent).reason)}`));

async function loadConfig(): Promise<Config> {
  const stored = await chrome.storage.local.get(['serverUrl', 'token']);
  // Пустые поля в настройках не перекрывают значения из сборки.
  const set = Object.fromEntries(Object.entries(stored).filter(([, v]) => typeof v === 'string' && v.length > 0));
  return { ...DEFAULT_CONFIG, ...set } as Config;
}

async function connect(): Promise<void> {
  if (starting || (connection && connection.state !== HubConnectionState.Disconnected)) return;
  starting = true;
  try {
    const cfg = await loadConfig();
    if (!cfg.token) {
      log('warn', 'token is not set: rebuild with .env or open extension options');
      return;
    }
    connection = new HubConnectionBuilder()
      .withUrl(`${cfg.serverUrl.replace(/\/$/, '')}/hubs/extension?access_token=${encodeURIComponent(cfg.token)}`, {
        transport: HttpTransportType.WebSockets,
        skipNegotiation: true,
      })
      .withAutomaticReconnect({ nextRetryDelayInMilliseconds: () => 5000 })
      .configureLogging(LogLevel.Warning)
      .build();
    connection.serverTimeoutInMilliseconds = 60000;
    connection.keepAliveIntervalInMilliseconds = 15000;

    // Команды выполняются строго по одной: работаем в одной вкладке.
    connection.on(HUB_COMMAND, (cmd: Command) => {
      queue = queue.then(() => onCommand(cmd));
    });
    connection.onreconnected(() => {
      log('info', 'reconnected');
      void setConnected(true);
    });
    connection.onreconnecting(() => void setConnected(false));
    connection.onclose(() => void setConnected(false));

    await connection.start();
    await setConnected(true);
    log('info', `connected, version ${chrome.runtime.getManifest().version}`);
  } catch (e) {
    console.warn('[SA] connect failed, retry in 5s', e); // в workflow не отправить: соединения нет
    connection = null;
    setTimeout(() => void connect(), 5000);
  } finally {
    starting = false;
  }
}

async function setConnected(v: boolean): Promise<void> {
  await chrome.storage.session.set({ connected: v });
}

async function send(event: ExtEvent): Promise<void> {
  if (connection?.state !== HubConnectionState.Connected) throw new Error('Нет соединения с workflow-сервисом');
  await connection.invoke(HUB_EVENT, event);
}

async function onCommand(cmd: Command): Promise<void> {
  const started = Date.now();
  try {
    const payload = await execute(cmd);
    if (cmd.type !== 'ping') log('info', `${cmd.type} ok in ${Date.now() - started} ms`);
    await send({ type: 'result', correlationId: cmd.correlationId, ok: true, payload });
  } catch (e) {
    const error = errText(e);
    log('warn', `${cmd.type} failed in ${Date.now() - started} ms: ${error}`);
    const selector = (e as { selector?: string }).selector;
    await send({ type: 'result', correlationId: cmd.correlationId, ok: false, error }).catch(() => {});
    if (selector) await send({ type: 'selector_broken', payload: { selector, command: cmd.type, error } }).catch(() => {});
  }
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
    case 'read_all_messages': {
      const args = cmd.payload as ReadAllMessagesArgs;
      const tab = await openUrl(threadUrl(args.threadId));
      const data = (await askContent(tab, { cmd: 'read_all_messages', max: args.max })) as object;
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
    case 'set_proxy':
      return { ignored: true }; // прокси расширения — настройки самого Chrome
    default:
      throw new Error(`Unknown command: ${(cmd as Command).type}`);
  }
}

const threadUrl = (threadId: string) => `${INSTAGRAM}/direct/t/${encodeURIComponent(threadId)}/`;

/** Одна вкладка Instagram, в ней и работаем (закреплённая, если есть). */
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

/** Content script может быть ещё не готов: повторяем ping. Если вкладка открыта
 *  до установки/перезагрузки расширения, скрипта в ней нет — перезагружаем её один раз. */
async function askContent(tabId: number, req: ContentRequest): Promise<unknown> {
  const ping = async () => {
    for (let i = 0; i < 10; i++) {
      try {
        await chrome.tabs.sendMessage(tabId, { cmd: 'ping' } satisfies ContentRequest);
        return true;
      } catch {
        await new Promise((r) => setTimeout(r, 500));
      }
    }
    return false;
  };
  if (!(await ping())) {
    log('info', `content script missing in tab ${tabId}, reloading tab`);
    await chrome.tabs.reload(tabId);
    await waitTabComplete(tabId);
    await ping();
  }
  const res = (await chrome.tabs.sendMessage(tabId, req)) as ContentResponse;
  if (!res.ok) throw Object.assign(new Error(res.error), { selector: res.selector });
  return res.data;
}

// Кнопка «+ ИИ» в списке чатов: сразу меняем локальный список (оптимистично)
// и сообщаем workflow-сервису; он сохранит в БД и пришлёт итоговый список через set_tracked.
chrome.runtime.onMessage.addListener((req: BackgroundRequest, _sender, sendResponse) => {
  if (req.cmd === 'log') {
    log(req.level, req.message, 'content');
    return false;
  }
  if (req.cmd !== 'track_toggle') return false;
  void (async () => {
    try {
      const { toggle } = req;
      await send({ type: 'track_toggle', payload: toggle });
      const stored = await chrome.storage.local.get(TRACKED_KEY);
      const ids = new Set<string>((stored[TRACKED_KEY] as string[] | undefined) ?? []);
      if (toggle.track) ids.add(toggle.threadId);
      else ids.delete(toggle.threadId);
      await chrome.storage.local.set({ [TRACKED_KEY]: [...ids] });
      sendResponse({ ok: true });
    } catch (e) {
      log('warn', `track_toggle failed: ${errText(e)}`);
      sendResponse({ ok: false, error: errText(e) });
    }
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
  if (area === 'local' && (changes.serverUrl || changes.token)) {
    void connection?.stop().then(() => {
      connection = null;
      return connect();
    });
  }
});
void connect();
