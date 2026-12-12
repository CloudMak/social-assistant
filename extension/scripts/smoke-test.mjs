// Смоук-тест без Chrome: подключается к workflow-сервису по SignalR как расширение,
// проверяет set_tracked при подключении, кнопку «+ ИИ» (track_toggle) и команды /interval и /pause из Telegram.
// Запуск: cd extension && npm run smoke   (нужны запущенные сервисы и ../.env)
import { HubConnectionBuilder, HttpTransportType, LogLevel } from '@microsoft/signalr';
import { existsSync, readFileSync } from 'node:fs';

const env = Object.fromEntries(
  (existsSync('../.env') ? readFileSync('../.env', 'utf8') : '')
    .split('\n')
    .filter((l) => l.includes('=') && !l.trim().startsWith('#'))
    .map((l) => [l.slice(0, l.indexOf('=')).trim(), l.slice(l.indexOf('=') + 1).trim()]),
);
const server = process.env.SERVER_URL ?? `http://localhost:${env.WORKFLOW_HOST_PORT || 5080}`;
const token = process.env.EXT_TOKEN ?? env.EXT_TOKEN ?? 'change-me-too';
const admin = `${env.RABBITMQ_USER ?? 'sa'}:${env.RABBITMQ_PASSWORD ?? 'change-me'}`;
const api = process.env.RABBIT_API ?? 'http://localhost:15672/api';
const auth = { Authorization: 'Basic ' + Buffer.from(admin).toString('base64'), 'content-type': 'application/json' };

const received = [];
const waitFor = async (pred, what, ms = 15000) => {
  const t = Date.now();
  while (Date.now() - t < ms) {
    const hit = received.find(pred);
    if (hit) return hit;
    await new Promise((r) => setTimeout(r, 200));
  }
  throw new Error(`timeout: ${what}`);
};

async function botCommand(name, args) {
  const r = await fetch(`${api}/exchanges/%2F/amq.default/publish`, {
    method: 'POST', headers: auth,
    body: JSON.stringify({ properties: { content_type: 'application/json' }, routing_key: 'bot.commands', payload: JSON.stringify({ name, args }), payload_encoding: 'string' }),
  });
  if (!r.ok) throw new Error(`publish failed ${r.status}`);
}

async function notifications() {
  const r = await fetch(`${api}/queues/%2F/bot.notifications/get`, {
    method: 'POST', headers: auth, body: JSON.stringify({ count: 50, ackmode: 'ack_requeue_false', encoding: 'auto' }),
  });
  return (await r.json()).map((m) => JSON.parse(m.payload).text);
}

// Неверный токен должен отклоняться.
const bad = new HubConnectionBuilder()
  .withUrl(`${server}/hubs/extension?access_token=wrong`, { transport: HttpTransportType.WebSockets, skipNegotiation: true })
  .configureLogging(LogLevel.None).build();
let badClosed = false;
bad.onclose(() => (badClosed = true));
await bad.start().catch(() => (badClosed = true));
await new Promise((r) => setTimeout(r, 1500));
if (!badClosed) throw new Error('connection with wrong token was not rejected');
console.log('✓ wrong token rejected');

await notifications(); // очистить
const conn = new HubConnectionBuilder()
  .withUrl(`${server}/hubs/extension?access_token=${encodeURIComponent(token)}`, { transport: HttpTransportType.WebSockets, skipNegotiation: true })
  .configureLogging(LogLevel.Warning).build();
conn.on('Command', (cmd) => {
  received.push(cmd);
});
await conn.start();
console.log('✓ connected as extension');

await waitFor((c) => c.type === 'set_tracked', 'set_tracked on connect');
console.log('✓ set_tracked on connect');

await conn.invoke('Event', { type: 'track_toggle', payload: { threadId: 'smoke123', title: 'Smoke', track: true } });
await waitFor((c) => c.type === 'set_tracked' && c.payload.threadIds.includes('smoke123'), 'set_tracked with smoke123');
console.log('✓ track_toggle → chat tracked');

await botCommand('interval', '10s 20s');
await botCommand('pause', '');
await new Promise((r) => setTimeout(r, 2000));
const texts = await notifications();
if (!texts.some((t) => t.includes('Отслеживается'))) throw new Error('no track notification: ' + JSON.stringify(texts));
if (!texts.some((t) => t.includes('Период: 10 с – 20 с'))) throw new Error('no interval reply: ' + JSON.stringify(texts));
console.log('✓ notifications:', texts);

const n = received.length;
await conn.invoke('Event', { type: 'track_toggle', payload: { threadId: 'smoke123', title: 'Smoke', track: false } });
await waitFor((c) => received.indexOf(c) >= n && c.type === 'set_tracked' && !c.payload.threadIds.includes('smoke123'), 'untrack');
console.log('✓ untrack');

const health = await (await fetch(`${server}/health`)).json();
if (!health.extensionConnected) throw new Error('health: extension not connected');
console.log('✓ /health:', health);

await botCommand('resume', '');
await conn.stop();
console.log('SMOKE OK');
