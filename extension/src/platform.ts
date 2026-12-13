// Окружение, в котором работает код страницы Instagram (page.ts, tracker.ts):
// Chrome-расширение (content.ts) или контейнер с Playwright (browser/src/page-entry.ts).
import type { ContentResponse, LogLevelName, TrackToggle } from './protocol';

export interface Platform {
  /** Постоянное хранилище: ник, «имя чата → id», список отслеживаемых. */
  get<T>(key: string): Promise<T | undefined>;
  set(key: string, value: unknown): Promise<void>;
  /** Значение изменилось снаружи (например, workflow прислал новый список отслеживаемых). */
  onChange(cb: (key: string, value: unknown) => void): void;
  /** Кнопка «+ ИИ»: передать в workflow-сервис. */
  trackToggle(toggle: TrackToggle): Promise<ContentResponse>;
  /** Лог, пересылается в workflow-сервис. */
  log(level: LogLevelName, message: string): void;
}

let current: Platform | null = null;

export function setPlatform(p: Platform): void {
  current = p;
}

export function platform(): Platform {
  if (!current) throw new Error('platform is not set');
  return current;
}
