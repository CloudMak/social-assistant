// Веб-интерфейс SocialAssistant: без сборки, только fetch к /api.
const $ = (sel) => document.querySelector(sel);
const esc = (s) => String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);
const fmt = (t) => (t ? new Date(t).toLocaleString('ru-RU', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' }) : '—');
const igLink = (c) => `<a href="https://www.instagram.com/direct/t/${encodeURIComponent(c.threadId)}/" target="_blank" rel="noopener">${esc(c.title || c.threadId)}</a>`;

async function api(method, path, body) {
  const res = await fetch(`/api${path}`, {
    method,
    headers: body ? { 'content-type': 'application/json' } : {},
    body: body ? JSON.stringify(body) : undefined,
  });
  const text = await res.text();
  const data = text ? JSON.parse(text) : null;
  if (!res.ok) throw new Error(data?.error || data?.title || `${res.status} ${res.statusText}`);
  return data;
}

let toastTimer;
function toast(message, isError = false) {
  const el = $('#toast');
  el.textContent = message;
  el.className = `toast${isError ? ' error' : ''}`;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => el.classList.add('hidden'), isError ? 8000 : 3000);
}

/** Кнопка блокируется на время запроса; ошибки — во всплывающем сообщении. */
async function busy(button, fn) {
  const label = button?.textContent;
  if (button) { button.disabled = true; button.textContent = '…'; }
  try {
    return await fn();
  } catch (e) {
    toast(e.message, true);
  } finally {
    if (button) { button.disabled = false; button.textContent = label; }
  }
}

// ---------- вкладки ----------
document.querySelectorAll('nav button').forEach((b) =>
  b.addEventListener('click', () => {
    document.querySelectorAll('nav button').forEach((x) => x.classList.toggle('active', x === b));
    document.querySelectorAll('main > section').forEach((s) => s.classList.toggle('hidden', s.id !== `tab-${b.dataset.tab}`));
    ({ contacts: loadChats, settings: loadSettings, commands: loadQuestions, log: loadSent })[b.dataset.tab]();
  }),
);

// ---------- статус ----------
async function loadStatus() {
  try {
    const s = await api('GET', '/status');
    const pill = (text, cls = '') => `<span class="pill ${cls}">${text}</span>`;
    $('#status').innerHTML = [
      pill(s.browserConnected ? 'браузер подключён' : 'браузер не подключён', s.browserConnected ? 'ok' : 'bad'),
      pill(s.settings.paused ? 'пауза' : 'работает', s.settings.paused ? 'warn' : 'ok'),
      pill(s.settings.dryRun ? 'dry-run: черновики' : 'отправка включена', s.settings.dryRun ? '' : 'warn'),
      pill(`цикл ${s.settings.intervalMinSeconds}–${s.settings.intervalMaxSeconds} с`),
      pill(`отслеживается: ${s.trackedChats}`),
      pill(`за сутки: ${s.sentToday} отправлено, ${s.draftsToday} черновиков`),
      s.busy ? pill('выполняется…', 'warn') : '',
    ].join('');
  } catch (e) {
    $('#status').innerHTML = `<span class="pill bad">${esc(e.message)}</span>`;
  }
}

// ---------- контакты ----------
let chats = [];
let selected = null;

async function loadChats() {
  chats = await api('GET', `/chats?all=${$('#show-all').checked}`);
  $('#chats tbody').innerHTML =
    chats
      .map(
        (c) => `<tr data-id="${c.id}" class="${c.isActive ? '' : 'inactive'} ${selected?.id === c.id ? 'selected' : ''}">
      <td>${igLink(c)}${c.isActive ? '' : ' <small>(убран)</small>'}</td>
      <td>${c.messages}</td><td>${c.facts}</td>
      <td>${fmt(c.lastCheckedAt)}</td><td>${fmt(c.lastActionAt)}</td>
      <td class="last">${c.lastMessage ? `${c.lastMessage.fromMe ? 'Я: ' : ''}${esc(c.lastMessage.text)}` : ''}</td>
      <td><button class="small" data-open="${c.id}">Открыть</button></td></tr>`,
      )
      .join('') || '<tr><td colspan="7">Нет контактов. Нажмите «+ ИИ» у чата в браузере или добавьте ссылку выше.</td></tr>';
  if (selected) {
    const fresh = chats.find((c) => c.id === selected.id);
    if (fresh) selected = fresh;
  }
}

$('#chats').addEventListener('click', (e) => {
  if (e.target.closest('a')) return;
  const id = e.target.closest('tr[data-id]')?.dataset.id;
  if (id) openDetail(chats.find((c) => c.id === Number(id)));
});
$('#show-all').addEventListener('change', loadChats);

$('#track-form').addEventListener('submit', (e) => {
  e.preventDefault();
  busy(e.submitter, async () => {
    await api('POST', '/chats/track', { input: $('#track-input').value });
    $('#track-input').value = '';
    toast('Добавлено в наблюдение');
    await loadChats();
  });
});

async function openDetail(chat) {
  selected = chat;
  $('#detail').classList.remove('hidden');
  $('#detail-title').innerHTML = igLink(chat);
  document.querySelectorAll('#chats tr').forEach((tr) => tr.classList.toggle('selected', Number(tr.dataset.id) === chat.id));
  await Promise.all([loadFacts(), loadMessages(), loadChatSent()]);
  $('#detail').scrollIntoView({ behavior: 'smooth', block: 'start' });
}

async function loadFacts() {
  const facts = await api('GET', `/chats/${selected.id}/facts`);
  $('#facts').innerHTML =
    facts
      .map(
        (f) => `<li data-id="${f.id}"><span>${esc(f.fact)}</span>
        <button class="small" data-edit>Изменить</button><button class="small danger" data-del>Удалить</button></li>`,
      )
      .join('') || '<li><small>Фактов пока нет. «Проанализировать контакт» выделит их из всей переписки.</small></li>';
}

$('#facts').addEventListener('click', async (e) => {
  const li = e.target.closest('li[data-id]');
  if (!li) return;
  const id = li.dataset.id;
  if (e.target.matches('[data-del]')) {
    await busy(e.target, () => api('DELETE', `/facts/${id}`));
    await loadFacts();
  } else if (e.target.matches('[data-edit]')) {
    const span = li.querySelector('span');
    li.innerHTML = `<input value="${esc(span.textContent)}"><button class="small primary" data-save>Сохранить</button><button class="small" data-cancel>Отмена</button>`;
    li.querySelector('input').focus();
  } else if (e.target.matches('[data-save]')) {
    await busy(e.target, () => api('PUT', `/facts/${id}`, { fact: li.querySelector('input').value }));
    await loadFacts();
  } else if (e.target.matches('[data-cancel]')) {
    await loadFacts();
  }
});

$('#fact-form').addEventListener('submit', (e) => {
  e.preventDefault();
  busy(e.submitter, async () => {
    await api('POST', `/chats/${selected.id}/facts`, { fact: $('#fact-input').value });
    $('#fact-input').value = '';
    await loadFacts();
  });
});

async function loadMessages() {
  const msgs = await api('GET', `/chats/${selected.id}/messages?take=200`);
  $('#msg-count').textContent = `(последние ${msgs.length} из ${selected.messages})`;
  const box = $('#messages');
  box.innerHTML =
    msgs
      .map(
        (m, i) =>
          (m.sentAt && m.sentAt !== msgs[i - 1]?.sentAt ? `<div class="stamp">${fmt(m.sentAt)}</div>` : '') +
          `<div class="msg ${m.fromMe ? 'me' : ''}">${esc(m.text)}</div>`,
      )
      .join('') || '<small>Сообщений нет</small>';
  box.scrollTop = box.scrollHeight;
}

const sentItem = (s, withChat) =>
  `<li><span class="tag ${s.dryRun ? 'draft' : 'sent'}">${s.dryRun ? 'черновик' : 'отправлено'}</span><span class="tag">${esc(s.kind)}</span>
   ${withChat ? `<b>${esc(s.title)}</b>: ` : ''}${esc(s.text)} <time>${fmt(s.sentAt)}</time>
   ${s.branch ? `<div class="branch">↳ ${esc(s.branch)}</div>` : ''}</li>`;

async function loadChatSent() {
  const sent = await api('GET', `/chats/${selected.id}/sent`);
  $('#chat-sent').innerHTML = sent.map((s) => sentItem(s, false)).join('') || '<li><small>Пока ничего</small></li>';
}

$('#detail').addEventListener('click', async (e) => {
  const act = e.target.dataset?.act;
  if (!act || !selected) return;
  const id = selected.id;
  if (act === 'close') {
    selected = null;
    $('#detail').classList.add('hidden');
    document.querySelectorAll('#chats tr').forEach((tr) => tr.classList.remove('selected'));
  } else if (act === 'exec' || act === 'scratch') {
    await execute(e.target, id, act === 'scratch');
  } else if (act === 'analyze') {
    await busy(e.target, async () => {
      toast('Читаю всю переписку и выделяю факты, это может занять несколько минут…');
      const r = await api('POST', `/chats/${id}/analyze`);
      toast(`Прочитано сообщений: ${r.messages}. Новых фактов: ${r.facts.length}`);
      await loadChats();
      await Promise.all([loadFacts(), loadMessages()]);
    });
  } else if (act === 'reset') {
    await busy(e.target, () => api('POST', `/chats/${id}/reset`));
    toast('Состояние сброшено: следующий проход сработает как первый');
    await loadChats();
  } else if (act === 'untrack') {
    if (!confirm(`Убрать «${selected.title}» из наблюдения?`)) return;
    await busy(e.target, () => api('POST', `/chats/${id}/untrack`));
    await loadChats();
  }
});

// ---------- Execute ----------
const OUTCOME = { preview: 'предпросмотр', draft: 'черновик', sent: 'отправлено', skipped: 'пропуск', error: 'ошибка' };

async function execute(button, chatId, fromScratch) {
  const test = $('#exec-test').checked;
  if (!test && !confirm('Test выключен: сообщения реально уйдут собеседникам в Instagram (даже при dry-run). Продолжить?')) return;
  await busy(button, async () => {
    const box = $('#results');
    box.classList.remove('hidden');
    box.innerHTML = '<small>Выполняется… (браузер читает чаты, ИИ пишет)</small>';
    const results = await api('POST', '/execute', { chatId, fromScratch, test });
    box.innerHTML =
      `<b>${fromScratch ? 'Execute from scratch' : 'Execute'}${test ? ' · Test' : ''}</b> <small>${new Date().toLocaleTimeString('ru-RU')}</small>` +
      (results
        .map(
          (r) => `<div class="result"><span class="tag ${r.outcome}">${OUTCOME[r.outcome] ?? r.outcome}</span>
          ${r.kind ? `<span class="tag">${esc(r.kind)}</span>` : ''}<b>${esc(r.title)}</b>:
          ${r.text ? esc(r.text) : `<small>${esc(r.reason)}</small>`}
          ${r.branch ? `<div class="branch">↳ ${esc(r.branch)}</div>` : ''}</div>`,
        )
        .join('') || '<div class="result"><small>Нет отслеживаемых контактов</small></div>');
    await loadChats();
    if (selected) await Promise.all([loadMessages(), loadChatSent()]);
  });
  loadStatus();
}

$('#exec-all').addEventListener('click', (e) => execute(e.target, null, false));
$('#scratch-all').addEventListener('click', (e) => execute(e.target, null, true));

// ---------- настройки ----------
const settingsForm = $('#settings-form');

async function loadSettings() {
  const s = await api('GET', '/settings');
  for (const [k, v] of Object.entries(s)) {
    const el = settingsForm.elements[k];
    if (!el) continue;
    if (el.type === 'checkbox') el.checked = v;
    else el.value = v;
  }
}

settingsForm.addEventListener('submit', (e) => {
  e.preventDefault();
  const body = {};
  for (const el of settingsForm.elements) {
    if (!el.name) continue;
    body[el.name] = el.type === 'checkbox' ? el.checked : el.type === 'number' ? Number(el.value) : el.value;
  }

  busy(e.submitter, async () => {
    await api('PUT', '/settings', body);
    $('#settings-saved').classList.remove('hidden');
    setTimeout(() => $('#settings-saved').classList.add('hidden'), 2000);
    loadStatus();
  });
});

// ---------- команды ----------
async function patchSettings(button, patch, message) {
  await busy(button, async () => {
    const s = await api('GET', '/settings');
    await api('PUT', '/settings', { ...s, ...patch });
    toast(message);
  });
  loadStatus();
}

$('#cmd-pause').addEventListener('click', (e) => patchSettings(e.target, { paused: true }, '⏸ Пауза'));
$('#cmd-resume').addEventListener('click', (e) => patchSettings(e.target, { paused: false }, '▶️ Работаю'));
$('#cmd-dry-on').addEventListener('click', (e) => patchSettings(e.target, { dryRun: true }, '📝 Dry-run включён: только черновики'));
$('#cmd-dry-off').addEventListener('click', (e) => {
  if (confirm('Выключить dry-run? Сообщения начнут уходить собеседникам в Instagram.'))
    patchSettings(e.target, { dryRun: false }, '✉️ Dry-run выключен: сообщения отправляются');
});
$('#cmd-ping').addEventListener('click', (e) =>
  busy(e.target, async () => toast(`Браузер ответил за ${(await api('POST', '/ping')).ms} мс`)),
);
$('#cmd-ai').addEventListener('click', (e) =>
  busy(e.target, async () => {
    const r = await api('POST', '/ai-check');
    toast(`OpenAI (${r.model}) ответил за ${r.ms} мс: ${r.answer}`);
  }),
);
$('#cmd-exec-all').addEventListener('click', (e) => {
  document.querySelector('nav button[data-tab="contacts"]').click();
  execute(e.target, null, false);
});
$('#cmd-scratch-all').addEventListener('click', (e) => {
  document.querySelector('nav button[data-tab="contacts"]').click();
  execute(e.target, null, true);
});

$('#broadcast-form').addEventListener('submit', (e) => {
  e.preventDefault();
  const text = $('#broadcast-text').value;
  if (!confirm('Запустить рассылку всем отслеживаемым?')) return;
  busy(e.submitter, async () => {
    await api('POST', '/broadcast', { text });
    $('#broadcast-text').value = '';
    toast('📣 Рассылка запущена, отчёт придёт в Telegram');
  });
});

async function loadQuestions() {
  const qs = await api('GET', '/questions');
  $('#questions').innerHTML =
    qs.map((q) => `<li data-id="${q.id}"><span>${esc(q.text)}</span><button class="small danger" data-del>Удалить</button></li>`).join('') ||
    '<li><small>Список пуст</small></li>';
}

$('#questions').addEventListener('click', async (e) => {
  const li = e.target.closest('li[data-id]');
  if (!li || !e.target.matches('[data-del]')) return;
  await busy(e.target, () => api('DELETE', `/questions/${li.dataset.id}`));
  await loadQuestions();
});

$('#question-form').addEventListener('submit', (e) => {
  e.preventDefault();
  busy(e.submitter, async () => {
    await api('POST', '/questions', { text: $('#question-input').value });
    $('#question-input').value = '';
    await loadQuestions();
  });
});

// ---------- журнал ----------
async function loadSent() {
  const sent = await api('GET', '/sent');
  $('#sent').innerHTML = sent.map((s) => sentItem(s, true)).join('') || '<li><small>Пока ничего</small></li>';
}

// ---------- старт ----------
loadStatus();
loadChats().catch((e) => toast(e.message, true));
setInterval(loadStatus, 10000);
