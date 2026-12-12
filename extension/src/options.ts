const fields = ['brokerUrl', 'login', 'passcode'] as const;
const el = (id: string) => document.getElementById(id) as HTMLInputElement;

async function init(): Promise<void> {
  const stored = await chrome.storage.local.get([...fields]);
  for (const f of fields) el(f).value = (stored[f] as string | undefined) ?? '';
  el('passcode').placeholder = 'из .env при сборке, если пусто';
  const { connected } = await chrome.storage.session.get('connected');
  el('conn').textContent = connected ? 'Соединение: есть' : 'Соединение: нет';

  el('save').addEventListener('click', async () => {
    const values = Object.fromEntries(fields.map((f) => [f, el(f).value.trim()]));
    await chrome.storage.local.set(values);
    el('status').textContent = 'Сохранено';
    setTimeout(() => (el('status').textContent = ''), 2000);
  });
}

void init();
