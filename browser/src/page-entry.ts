// Внедряется Playwright в каждую страницу (addInitScript): тот же код страницы, что в расширении,
// но хранилище и связь с workflow идут через функции Node-процесса (exposeBinding в main.ts).
import { handleRequest, startPage } from '../../extension/src/page';
import { setPlatform } from '../../extension/src/platform';
import type { ContentRequest, ContentResponse, LogLevelName, TrackToggle } from '../../extension/src/protocol';

declare global {
  interface Window {
    saStorageGet(key: string): Promise<unknown>;
    saStorageSet(key: string, value: unknown): Promise<void>;
    saTrackToggle(toggle: TrackToggle): Promise<ContentResponse>;
    saLog(level: LogLevelName, message: string): Promise<void>;
    __sa?: {
      handle(req: ContentRequest): Promise<ContentResponse>;
      changed(key: string, value: unknown): void;
    };
  }
}

if (window.top === window && location.hostname.endsWith('instagram.com')) {
  const listeners: Array<(key: string, value: unknown) => void> = [];
  setPlatform({
    get: async <T>(key: string) => (await window.saStorageGet(key)) as T | undefined,
    set: (key, value) => window.saStorageSet(key, value),
    onChange: (cb) => void listeners.push(cb),
    trackToggle: (toggle) => window.saTrackToggle(toggle),
    log: (level, message) => void window.saLog(level, message).catch(() => {}),
  });
  window.__sa = {
    handle: handleRequest,
    changed: (key, value) => listeners.forEach((cb) => cb(key, value)),
  };
  const start = () => void startPage();
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start, { once: true });
  else start();
}
