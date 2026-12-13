// Браузер в контейнере вместо Chrome-расширения: Chromium под управлением Playwright
// с постоянным профилем (вход в Instagram сохраняется). К workflow-сервису подключается
// так же, как расширение: SignalR-хаб /hubs/extension, команды Command, события Event.
// Посмотреть на браузер и войти в Instagram: noVNC, http://localhost:6080/vnc.html.
import { existsSync, mkdirSync, readFileSync, renameSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { HttpTransportType, HubConnectionBuilder, HubConnectionState, LogLevel, type HubConnection } from '@microsoft/signalr';
import { chromium, type BrowserContext, type Page } from 'playwright';
import {
  HUB_COMMAND,
  HUB_EVENT,
  TRACKED_KEY,
  type Command,
  type ContentRequest,
  type ContentResponse,
  type ExtEvent,
  type LogEntry,
  type LogLevelName,
  type ReadAllMessagesArgs,
  type ReadMessagesArgs,
  type SendMessageArgs,
  type SetProxyArgs,
  type SetTrackedArgs,
  type TrackToggle,
} from '../../extension/src/protocol';

const env = (name: string, def = '') => process.env[name] || def;
const SERVER_URL = env('SERVER_URL', 'http://workflow:8080').replace(/\/$/, '');
const TOKEN = env('EXT_TOKEN');
const DATA_DIR = env('DATA_DIR', '/data');
const PROFILE_DIR = join(DATA_DIR, 'profile');
const STATE_FILE = join(DATA_DIR, 'state.json');
const HEADLESS = env('HEADLESS') === '1';
const INSTAGRAM = 'https://www.instagram.com';
const PAGE_SCRIPT = join(dirname(fileURLToPath(import.meta.url)), 'page.js');

// ---------- хранилище (то, что расширение держит в chrome.storage.local) ----------
mkdirSync(PROFILE_DIR, { recursive: true });
let state: Record<string, unknown> = existsSync(STATE_FILE) ? JSON.parse(readFileSync(STATE_FILE, 'utf8')) : {};
function setState(key: string, value: unknown): void {
  state = { ...state, [key]: value };
  writeFileSync(`${STATE_FILE}.tmp`, JSON.stringify(state, null, 2));
  renameSync(`${STATE_FILE}.tmp`, STATE_FILE);
}

// ---------- логи: в stdout и в workflow ----------
let connection: HubConnection | null = null;
const pendingLogs: LogEntry[] = [];
function log(level: LogLevelName, message: string, source: LogEntry['source'] = 'background'): void {
  console[level](`[${source}] ${message}`);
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

// ---------- браузер ----------
let context: BrowserContext;
const PROXY_KEY = 'instagramProxy';
let restarting = false;

/** Прокси из настроек веб-интерфейса (state.json) в формате Playwright. */
function proxyOption(): { server: string; username?: string; password?: string } | undefined {
  const raw = (state[PROXY_KEY] as string | undefined)?.trim();
  if (!raw) return undefined;
  const u = new URL(raw);
  return {
    server: `${u.protocol}//${u.host}`,
    username: u.username ? decodeURIComponent(u.username) : undefined,
    password: u.password ? decodeURIComponent(u.password) : undefined,
  };
}

async function launch(): Promise<void> {
  const proxy = proxyOption();
  log('info', proxy ? `proxy ${proxy.server}${proxy.username ? ' (with auth)' : ''}` : 'no proxy');
  context = await chromium.launchPersistentContext(PROFILE_DIR, {
    proxy,
    headless: HEADLESS,
    executablePath: env('CHROMIUM_PATH') || undefined,
    viewport: { width: 1280, height: 860 },
    locale: env('BROWSER_LOCALE', 'en-US'),
    timezoneId: env('TZ', 'Asia/Ho_Chi_Minh'),
    // Обычный браузер, а не «управляемый автоматикой»: без флага --enable-automation и navigator.webdriver.
    ignoreDefaultArgs: ['--enable-automation'],
    args: ['--disable-blink-features=AutomationControlled'],
  });
  await context.exposeBinding('saStorageGet', (_src, key: string) => state[key]);
  await context.exposeBinding('saStorageSet', (_src, key: string, value: unknown) => {
    setState(key, value);
    void broadcast(key, value);
  });
  await context.exposeBinding('saTrackToggle', (_src, toggle: TrackToggle) => onTrackToggle(toggle));
  await context.exposeBinding('saLog', (_src, level: LogLevelName, message: string) => log(level, message, 'content'));
  await context.addInitScript({ path: PAGE_SCRIPT });
  // Для проверок без Instagram: все его страницы подменяются сохранённой вёрсткой (см. test/page-test.mjs).
  const fixture = env('FIXTURE_HTML');
  if (fixture) {
    const body = readFileSync(fixture, 'utf8');
    await context.route(`${INSTAGRAM}/**`, (route) => route.fulfill({ status: 200, contentType: 'text/html; charset=utf-8', body }));
    log('warn', `FIXTURE_HTML is set: Instagram is replaced by ${fixture}`);
  }
  context.on('close', () => {
    if (restarting) return;
    log('error', 'browser closed, exiting');
    process.exit(1);
  });
  const page = workPage();
  if (!page.url().startsWith(INSTAGRAM)) {
    await page.goto(`${INSTAGRAM}/direct/inbox/`, { waitUntil: 'domcontentloaded' }).catch((e) => log('warn', `open Instagram failed: ${errText(e)}`));
  }
}

/** Все команды идут в одну вкладку: первую открытую. */
function workPage(): Page {
  const pages = context.pages();
  return pages[0] ?? (() => { throw new Error('no browser tab'); })();
}

/** Сообщить всем вкладкам, что значение в хранилище изменилось (кнопки «+ ИИ» перерисуются). */
async function broadcast(key: string, value: unknown): Promise<void> {
  await Promise.all(
    context.pages().map((p) => p.evaluate(([k, v]) => window.__sa?.changed(k, v), [key, value] as const).catch(() => {})),
  );
}

const NEED_LOGIN = 'Instagram: нужно войти в аккаунт в браузере контейнера (noVNC, http://localhost:6080/vnc.html)';
const isLoginPage = (url: string) => /\/accounts\/(login|signup|emailsignup)|\/challenge|\/two_factor/.test(url);

async function openUrl(url: string): Promise<Page> {
  const page = workPage();
  // Пока человек входит в Instagram, вкладку не трогаем: переход сбросил бы форму входа.
  if (isLoginPage(page.url())) throw new Error(NEED_LOGIN);
  if (page.url() !== url) await page.goto(url, { waitUntil: 'domcontentloaded', timeout: 60000 });
  if (isLoginPage(page.url())) throw new Error(NEED_LOGIN);
  await page.waitForFunction(() => !!window.__sa, undefined, { timeout: 30000 });
  return page;
}

async function askPage(page: Page, req: ContentRequest): Promise<unknown> {
  const res: ContentResponse = await page.evaluate((r) => window.__sa!.handle(r), req);
  if (!res.ok) throw Object.assign(new Error(res.error), { selector: res.selector });
  return res.data;
}

const threadUrl = (threadId: string) => `${INSTAGRAM}/direct/t/${encodeURIComponent(threadId)}/`;

async function execute(cmd: Command): Promise<unknown> {
  switch (cmd.type) {
    case 'ping':
      return { pong: true };
    case 'read_chats':
      return askPage(await openUrl(`${INSTAGRAM}/direct/inbox/`), { cmd: 'read_chats' });
    case 'read_messages': {
      const args = cmd.payload as ReadMessagesArgs;
      const data = (await askPage(await openUrl(threadUrl(args.threadId)), { cmd: 'read_messages', limit: args.limit })) as object;
      return { threadId: args.threadId, ...data };
    }
    case 'read_all_messages': {
      const args = cmd.payload as ReadAllMessagesArgs;
      const data = (await askPage(await openUrl(threadUrl(args.threadId)), { cmd: 'read_all_messages', max: args.max })) as object;
      return { threadId: args.threadId, ...data };
    }
    case 'send_message': {
      const args = cmd.payload as SendMessageArgs;
      return askPage(await openUrl(threadUrl(args.threadId)), { cmd: 'send_message', text: args.text });
    }
    case 'set_proxy': {
      const proxy = (cmd.payload as SetProxyArgs).proxy.trim();
      if (proxy === ((state[PROXY_KEY] as string | undefined) ?? '')) return { changed: false };
      setState(PROXY_KEY, proxy);
      // Прокси задаётся только при запуске Chromium: выходим, Docker (restart: unless-stopped) запустит заново.
      log('warn', 'proxy changed, restarting browser');
      restarting = true;
      setTimeout(() => void context.close().finally(() => process.exit(0)), 1000);
      return { changed: true };
    }
    case 'set_tracked': {
      const args = cmd.payload as SetTrackedArgs;
      setState(TRACKED_KEY, args.threadIds);
      await broadcast(TRACKED_KEY, args.threadIds);
      return { count: args.threadIds.length };
    }
    default:
      throw new Error(`Unknown command: ${(cmd as Command).type}`);
  }
}

// ---------- SignalR ----------
async function send(event: ExtEvent): Promise<void> {
  if (connection?.state !== HubConnectionState.Connected) throw new Error('Нет соединения с workflow-сервисом');
  await connection.invoke(HUB_EVENT, event);
}

let queue: Promise<void> = Promise.resolve();

async function onCommand(cmd: Command): Promise<void> {
  const started = Date.now();
  try {
    const payload = await execute(cmd);
    if (cmd.type !== 'ping') log('info', `${cmd.type} ok in ${Date.now() - started} ms`);
    await send({ type: 'result', correlationId: cmd.correlationId, ok: true, payload });
  } catch (e) {
    const error = errText(e);
    const selector = (e as { selector?: string }).selector;
    log('warn', `${cmd.type} failed in ${Date.now() - started} ms: ${error}`);
    await send({ type: 'result', correlationId: cmd.correlationId, ok: false, error }).catch(() => {});
    if (selector) await send({ type: 'selector_broken', payload: { selector, command: cmd.type, error } }).catch(() => {});
  }
}

async function onTrackToggle(toggle: TrackToggle): Promise<ContentResponse> {
  try {
    await send({ type: 'track_toggle', payload: toggle });
    const ids = new Set((state[TRACKED_KEY] as string[] | undefined) ?? []);
    if (toggle.track) ids.add(toggle.threadId);
    else ids.delete(toggle.threadId);
    setState(TRACKED_KEY, [...ids]);
    await broadcast(TRACKED_KEY, [...ids]);
    return { ok: true };
  } catch (e) {
    log('warn', `track_toggle failed: ${errText(e)}`);
    return { ok: false, error: errText(e) };
  }
}

async function connect(): Promise<void> {
  connection = new HubConnectionBuilder()
    .withUrl(`${SERVER_URL}/hubs/extension?access_token=${encodeURIComponent(TOKEN)}`, {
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
  connection.onreconnected(() => log('info', 'reconnected'));
  // После исчерпания автопереподключений (или обрыва до первого подключения) начинаем заново.
  connection.onclose(() => setTimeout(() => void start(), 5000));
  await start();
}

async function start(): Promise<void> {
  for (;;) {
    try {
      if (connection!.state === HubConnectionState.Disconnected) await connection!.start();
      log('info', `connected (browser), version ${process.env.npm_package_version ?? '0.1.0'}`);
      return;
    } catch (e) {
      console.warn(`[background] connect to ${SERVER_URL} failed, retry in 5s: ${errText(e)}`);
      await new Promise((r) => setTimeout(r, 5000));
    }
  }
}

if (!TOKEN) {
  console.error('EXT_TOKEN is not set');
  process.exit(1);
}
for (const sig of ['SIGTERM', 'SIGINT'] as const) {
  process.on(sig, () => {
    void context?.close().finally(() => process.exit(0));
  });
}
await launch();
await connect();
