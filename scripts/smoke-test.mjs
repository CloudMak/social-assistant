// Смоук-тест без Chrome: подключается к RabbitMQ как расширение (Web STOMP),
// проверяет set_tracked после старта и обработку кнопки «+ ИИ», затем команду /interval.
// Запуск: cd extension && node ../scripts/smoke-test.mjs  (нужен docker compose up и .env)
import { Client } from '@stomp/stompjs';

const env = process.env;
const login = env.RABBITMQ_EXT_USER ?? 'ext';
const passcode = env.RABBITMQ_EXT_PASSWORD ?? 'change-me-too';
const admin = `${env.RABBITMQ_USER ?? 'sa'}:${env.RABBITMQ_PASSWORD ?? 'change-me'}`;
const api = 'http://localhost:15672/api';
const auth = { Authorization: 'Basic ' + Buffer.from(admin).toString('base64'), 'content-type': 'application/json' };

const received = [];
const client = new Client({ brokerURL: 'ws://localhost:15674/ws', connectHeaders: { login, passcode, host: '/' }, reconnectDelay: 0 });
const waitFor = async (pred, what, ms = 15000) => {
  const t = Date.now();
  while (Date.now() - t < ms) {
    const hit = received.find(pred);
    if (hit) return hit;
    await new Promise((r) => setTimeout(r, 200));
  }
  throw new Error(`timeout: ${what}`);
};
const send = (ev) => client.publish({ destination: '/queue/ext.events', body: JSON.stringify(ev), headers: { 'content-type': 'application/json' } });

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

await new Promise((resolve, reject) => {
  client.onConnect = resolve;
  client.onStompError = (f) => reject(new Error(f.headers.message));
  client.onWebSocketError = () => reject(new Error('websocket error'));
  client.activate();
});
client.subscribe('/queue/ext.commands', (m) => { received.push(JSON.parse(m.body)); m.ack(); }, { ack: 'client-individual' });
console.log('✓ connected as extension');

await notifications(); // очистить
send({ type: 'extension_started', payload: { version: 'smoke' } });
await waitFor((c) => c.type === 'set_tracked', 'set_tracked after start');
console.log('✓ set_tracked after extension_started');

send({ type: 'track_toggle', payload: { threadId: 'smoke123', title: 'Smoke', track: true } });
await waitFor((c) => c.type === 'set_tracked' && c.payload.threadIds.includes('smoke123'), 'set_tracked with smoke123');
console.log('✓ track_toggle → chat tracked');

await botCommand('interval', '10s 20s');
await botCommand('pause', '');
await new Promise((r) => setTimeout(r, 2000));
const texts = await notifications();
if (!texts.some((t) => t.includes('Отслеживается'))) throw new Error('no track notification: ' + JSON.stringify(texts));
if (!texts.some((t) => t.includes('Период: 10 с – 20 с'))) throw new Error('no interval reply: ' + JSON.stringify(texts));
console.log('✓ notifications:', texts);

send({ type: 'track_toggle', payload: { threadId: 'smoke123', title: 'Smoke', track: false } });
await waitFor((c) => c.type === 'set_tracked' && !c.payload.threadIds.includes('smoke123') && received.indexOf(c) > 1, 'untrack');
console.log('✓ untrack');
await botCommand('resume', '');
await client.deactivate();
console.log('SMOKE OK');
