# План

## Этап 0. Доступ к Instagram (блокер)
- Перевести аккаунт в Creator (бесплатно, ФЛ подходит).
- Создать Meta App, продукт «Instagram API with Instagram Login», Standard Access (свой аккаунт — без App Review и Business Verification).
- Проверить: чтение переписок, отправка в 24-часовом окне, webhook на входящие.

## Этап 1. Каркас
- Solution: `SocialAssistant.Contracts`, `.Workflow`, `.TelegramBot`, `.Instagram` (клиент API), `.Ai`, `.Data`.
- docker-compose: rabbitmq, postgres, workflow, telegrambot.
- MassTransit + RabbitMQ, EF Core + Postgres.

## Этап 2. Telegram-бот
- Команды: `/chats`, `/track`, `/untrack`, `/broadcast`, `/pause`.
- Приём уведомлений из очереди.

## Этап 3. Instagram-интеграция
- Webhook входящих сообщений → сохранение в БД.
- Синхронизация истории через Conversations API.
- Отправка с учётом 24-часового окна.

## Этап 4. Workflow и ИИ
- Цикл (Quartz/BackgroundService): отслеживаемые чаты → новые сообщения → решение (ответ / комментарий / вопрос).
- Детектор личных вопросов → уклончивый ответ + уведомление в TG.
- Профиль собеседника: накопление фактов из переписки.
- Генерация вопросов: по контексту (20 сообщений), по событиям (Хошимин), из списка.

## Этап 5. Рассылки
- `/broadcast` → уникальное сообщение каждому отслеживаемому, отправка с рандомной задержкой.

## Этап 6. Эксплуатация
- Логи, ретраи, лимиты, «человечные» задержки, режим dry-run (черновик в TG вместо отправки).
