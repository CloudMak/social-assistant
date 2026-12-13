// Content script расширения: подключает код страницы (page.ts) к chrome.* API.
import { handleRequest, startPage } from './page';
import { setPlatform } from './platform';
import type { BackgroundRequest, ContentRequest, ContentResponse } from './protocol';

setPlatform({
  async get<T>(key: string) {
    return (await chrome.storage.local.get(key))[key] as T | undefined;
  },
  async set(key, value) {
    await chrome.storage.local.set({ [key]: value });
  },
  onChange(cb) {
    chrome.storage.onChanged.addListener((changes, area) => {
      if (area !== 'local') return;
      for (const [key, c] of Object.entries(changes)) cb(key, c.newValue);
    });
  },
  async trackToggle(toggle) {
    return (await chrome.runtime.sendMessage({ cmd: 'track_toggle', toggle } satisfies BackgroundRequest)) as ContentResponse;
  },
  log(level, message) {
    console[level](`[SA] ${message}`);
    chrome.runtime.sendMessage({ cmd: 'log', level, message } satisfies BackgroundRequest).catch(() => {});
  },
});

chrome.runtime.onMessage.addListener((req: ContentRequest, _sender, sendResponse) => {
  void handleRequest(req).then(sendResponse);
  return true; // ответ асинхронный
});

void startPage();
