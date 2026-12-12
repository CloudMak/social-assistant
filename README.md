# SocialAssistant

Ассистент для поддержания диалогов в Instagram: отслеживает выбранные чаты, отвечает и инициирует сообщения с помощью ИИ (OpenAI), уведомляет владельца в Telegram.

Стек: .NET, Docker, RabbitMQ (+ `rabbitmq_web_stomp`), Chrome Extension (MV3, `@stomp/stompjs`), OpenAI.

Компоненты:
- `TelegramBot` (.NET) — уведомления владельцу и команды (управление чатами, рассылки).
- `extension` (Chrome) — workflow: каждые 5–10 минут читает чаты в web-версии Instagram и пишет сообщения. Связь с RabbitMQ через Web STOMP, durable-очередь `/queue/ext.commands`, `ack: client-individual`.
- RabbitMQ — команды Bot → Extension (`ext.commands`), уведомления Extension → Bot (`bot.notifications`).

План: [docs/plan.md](docs/plan.md).
