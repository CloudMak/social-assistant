// Проверка кода страницы (dist/page.js) на сохранённой вёрстке Instagram без доступа к Instagram:
// запросы к www.instagram.com подменяются файлом-снимком. Запуск: npm test [-- snapshot.html]
// Снимок по умолчанию — test/fixtures/thread.html (упрощённая копия реальной вёрстки, декабрь 2026).
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright';

const here = dirname(fileURLToPath(import.meta.url));
const fixture = readFileSync(process.argv[2] ?? join(here, 'fixtures/thread.html'), 'utf8');
const THREAD = 'https://www.instagram.com/direct/t/111/';

const browser = await chromium.launch({ executablePath: process.env.CHROMIUM_PATH || undefined });
const context = await browser.newContext({ viewport: { width: 1280, height: 860 } });
await context.route('https://www.instagram.com/**', (route) =>
  route.fulfill({ status: 200, contentType: 'text/html; charset=utf-8', body: fixture }),
);

const state = {};
const toggles = [];
const logs = [];
await context.exposeBinding('saStorageGet', (_s, k) => state[k]);
await context.exposeBinding('saStorageSet', (_s, k, v) => void (state[k] = v));
await context.exposeBinding('saTrackToggle', (_s, t) => (toggles.push(t), { ok: true }));
await context.exposeBinding('saLog', (_s, level, message) => void logs.push(`${level}: ${message}`));
await context.addInitScript({ path: join(here, '../dist/page.js') });

const page = await context.newPage();
await page.goto(THREAD);
await page.waitForFunction(() => !!window.__sa);
const ask = (req) => page.evaluate((r) => window.__sa.handle(r), req);
let failed = 0;
async function check(name, fn) {
  try {
    await fn();
    console.log(`ok   ${name}`);
  } catch (e) {
    failed++;
    console.log(`FAIL ${name}: ${e.message}`);
  }
}

await check('кнопки «+ ИИ» у чатов в списке', async () => {
  await page.waitForSelector('[data-sa-track]', { timeout: 5000 });
  const n = await page.locator('[data-sa-track]').count();
  assert.equal(n, await page.locator('[data-fixture="item"]').count());
});

await check('id открытого чата запомнен по имени', async () => {
  assert.deepEqual(state.threadMap, { Alice: '111' });
});

await check('read_messages: сообщения, порядок, свои/чужие', async () => {
  const res = await ask({ cmd: 'read_messages', limit: 30 });
  assert.ok(res.ok, res.error);
  assert.equal(res.data.title, 'Alice');
  const local = (iso) => (iso ? new Date(iso).toLocaleString('en-GB', { dateStyle: 'short', timeStyle: 'short' }) : iso);
  assert.deepEqual(
    res.data.messages.map((m) => ({ ...m, sentAt: local(m.sentAt) })),
    [
      { fromMe: false, text: 'Hi! How are you?', sentAt: '01/12/2026, 09:00' },
      { fromMe: true, text: 'Great, thanks. And you?', sentAt: '01/12/2026, 09:00' },
      { fromMe: false, text: 'Fine. Going to the beach tomorrow', sentAt: '03/12/2026, 18:30' },
    ],
  );
  assert.equal(state.ownUsername, 'me_user');
});

await check('read_all_messages: лента прокручена вверх, старые сообщения подгружены', async () => {
  const res = await ask({ cmd: 'read_all_messages', max: 1000 });
  assert.ok(res.ok, res.error);
  assert.deepEqual(res.data.messages.map((m) => m.text), [
    'Hello! Nice to meet you',
    'Nice to meet you too',
    'Hi! How are you?',
    'Great, thanks. And you?',
    'Fine. Going to the beach tomorrow',
  ]);
  assert.deepEqual(res.data.messages.map((m) => m.fromMe), [false, true, false, true, false]);
});

await check('read_chats: чаты с известным id', async () => {
  const res = await ask({ cmd: 'read_chats' });
  assert.ok(res.ok, res.error);
  assert.deepEqual(res.data, [{ threadId: '111', title: 'Alice' }]);
});

await check('send_message: текст введён и отправлен', async () => {
  const res = await ask({ cmd: 'send_message', text: 'Have fun!' });
  assert.ok(res.ok, res.error);
  assert.equal(await page.evaluate(() => window.__sent), 'Have fun!');
});

await check('кнопка «+ ИИ» отправляет track_toggle', async () => {
  await page.locator('[data-sa-track]').first().click();
  assert.deepEqual(toggles, [{ threadId: '111', title: 'Alice', track: true }]);
});

await check('сломанный селектор помечается', async () => {
  await page.evaluate(() => document.querySelector('[role="textbox"]').remove());
  const res = await ask({ cmd: 'send_message', text: 'x' }).catch((e) => ({ ok: false, error: e.message }));
  assert.equal(res.ok, false);
  assert.equal(res.selector, 'input');
});

await browser.close();
if (logs.length) console.log(logs.map((l) => `     log ${l}`).join('\n'));
console.log(failed ? `${failed} failed` : 'all passed');
process.exit(failed ? 1 : 0);
