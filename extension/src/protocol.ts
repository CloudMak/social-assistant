// Формат сообщений между workflow-сервисом и расширением (SignalR-хаб /hubs/extension).
// Должен совпадать с SocialAssistant.Contracts (C#).

/** Сервер → расширение. */
export const HUB_COMMAND = 'Command';
/** Расширение → сервер. */
export const HUB_EVENT = 'Event';

export type CommandType = 'ping' | 'read_chats' | 'read_messages' | 'read_all_messages' | 'send_message' | 'set_tracked' | 'set_proxy';

export interface Command {
  type: CommandType;
  correlationId: string;
  payload?: unknown;
}

export interface ReadMessagesArgs {
  threadId: string;
  limit: number;
}

/** Вся история чата (до max сообщений): лента прокручивается вверх до начала. */
export interface ReadAllMessagesArgs {
  threadId: string;
  max: number;
}

export interface SendMessageArgs {
  threadId: string;
  text: string;
}

/** Полный список отслеживаемых тредов: workflow присылает при старте расширения и после каждого изменения. */
export interface SetTrackedArgs {
  threadIds: string[];
}

/** Прокси для Instagram (настройка в веб-интерфейсе). Пусто — без прокси. Расширение его игнорирует. */
export interface SetProxyArgs {
  proxy: string;
}

/** Нажатие кнопки у чата в списке: добавить/убрать из отслеживаемых. */
export interface TrackToggle {
  threadId: string;
  title: string;
  track: boolean;
}

export interface ChatInfo {
  threadId: string;
  title: string;
}

export interface ChatMessage {
  fromMe: boolean;
  text: string;
  /** Время сообщения (ISO, UTC) по разделителю с датой в ленте; нет — если разделителя выше не видно. */
  sentAt?: string;
}

export interface ReadMessagesResult {
  threadId: string;
  title: string;
  messages: ChatMessage[];
}

/** Ответ на команду (type = "result") или самостоятельное событие расширения. */
export interface ExtEvent {
  type: 'result' | 'selector_broken' | 'extension_started' | 'track_toggle' | 'log';
  correlationId?: string;
  ok?: boolean;
  error?: string;
  payload?: unknown;
}

/** Сообщения между background и content script. */
export type ContentRequest =
  | { cmd: 'ping' }
  | { cmd: 'read_chats' }
  | { cmd: 'read_messages'; limit: number }
  | { cmd: 'read_all_messages'; max: number }
  | { cmd: 'send_message'; text: string };

/** content script → background. */
export type BackgroundRequest =
  | { cmd: 'track_toggle'; toggle: TrackToggle }
  | { cmd: 'log'; level: LogLevelName; message: string };

export type LogLevelName = 'info' | 'warn' | 'error';

/** Лог расширения: пересылается в workflow-сервис (docker compose logs workflow). */
export interface LogEntry {
  level: LogLevelName;
  source: 'background' | 'content';
  message: string;
}

/** Ключ хранилища со списком отслеживаемых threadId. */
export const TRACKED_KEY = 'trackedThreadIds';

export type ContentResponse =
  | { ok: true; data?: unknown }
  | { ok: false; error: string; selector?: string };
