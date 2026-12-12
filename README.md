# SocialAssistant

Ассистент для поддержания диалогов в Instagram: отслеживает выбранные чаты, отвечает и пишет первым с помощью OpenAI, уведомляет владельца в Telegram.

Описание и технические детали: Notion, страница **SA**.

## Компоненты

| Папка | Что это |
|---|---|
| `src/SocialAssistant.Workflow` | .NET-сервис: цикл по чатам, логика, PostgreSQL, OpenAI, SignalR-хаб для расширения |
| `src/SocialAssistant.TelegramBot` | .NET-сервис: команды владельца и уведомления |
| `src/SocialAssistant.Contracts` | Общие сообщения и обёртка RabbitMQ |
| `extension` | Chrome-расширение (MV3): читает и пишет в Instagram Web, кнопки «+ ИИ» в списке чатов. Подключается только к workflow-сервису (SignalR), не к RabbitMQ |
| `infra/rabbitmq` | Плагины RabbitMQ (очереди между ботом и workflow) |

## Запуск (Mac)

1. Настройки:
   ```bash
   cp .env.example .env
   ```
   Заполнить пароли, `OPENAI_API_KEY`, `TELEGRAM_BOT_TOKEN`, `TELEGRAM_OWNER_CHAT_ID`.
   Свой chat id: напиши боту `/start`, бот запишет id в лог (`docker compose logs telegrambot`).
2. Сервисы:
   ```bash
   docker compose up -d --build
   ```
3. Расширение:
   ```bash
   cd extension && npm install && npm run build
   ```
   Chrome → `chrome://extensions` → режим разработчика → «Загрузить распакованное» → `extension/dist`.
   Адрес сервиса и `EXT_TOKEN` берутся из `.env` при сборке, настраивать ничего не нужно. Если менял `.env`, пересобери расширение.
4. Открыть instagram.com/direct, нажать «+ ИИ» у нужных чатов. По умолчанию включён dry-run: черновики приходят в Telegram. Отправка: `/dryrun off`.

## Команды Telegram

`/status`, `/chats`, `/track`, `/untrack`, `/broadcast`, `/interval 10s 10m`, `/pause`, `/resume`, `/dryrun on|off`, `/addq`, `/questions`.

## Проверка

```bash
dotnet test src/SocialAssistant.slnx
```
```bash
cd extension && npm run typecheck && npm run smoke
```
