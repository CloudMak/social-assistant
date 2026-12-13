# SocialAssistant

Ассистент для поддержания диалогов в Instagram: отслеживает выбранные чаты, отвечает и пишет первым с помощью OpenAI, уведомляет владельца в Telegram.

Описание и технические детали: Notion, страница **SA**.

## Компоненты

| Папка | Что это |
|---|---|
| `src/SocialAssistant.Workflow` | .NET-сервис: цикл по чатам, логика, PostgreSQL, OpenAI, SignalR-хаб для расширения |
| `src/SocialAssistant.TelegramBot` | .NET-сервис: команды владельца и уведомления |
| `src/SocialAssistant.Contracts` | Общие сообщения и обёртка RabbitMQ |
| `browser` | Основной способ работы с Instagram: Chromium под управлением Playwright в контейнере, с noVNC для входа. Подключается к workflow по SignalR так же, как расширение |
| `extension` | Код страницы Instagram (`src/page.ts`, `src/selectors.ts`, `src/tracker.ts`) — общий для `browser` и расширения — и запасной вариант: Chrome-расширение (MV3) |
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
3. Вход в Instagram (один раз): открыть http://localhost:6080/vnc.html → Connect, в браузере контейнера войти в Instagram. Сессия сохраняется в томе `browserdata`.
4. В том же окне открыть instagram.com/direct и нажать «+ ИИ» у нужных чатов. По умолчанию включён dry-run: черновики приходят в Telegram. Отправка: `/dryrun off`.

Пока браузер контейнера работает с Instagram, не трогай его вкладку в noVNC: команды идут в первую вкладку.
Chrome-расширение при этом нужно выключить: к workflow подключается кто-то один (последний подключившийся).

Обновление: `git pull` и `docker compose up -d --build` — расширение пересобирать не нужно.

### Запасной вариант: Chrome-расширение

```bash
docker compose stop browser
cd extension && npm install && npm run build
```
Chrome → `chrome://extensions` → режим разработчика → «Загрузить распакованное» → `extension/dist`. Адрес сервиса и `EXT_TOKEN` берутся из `.env` при сборке.

## Прод: vl-app-prod-1 и CI/CD

`.github/workflows/deploy.yml`: тесты на каждый push/PR, push в `main` → SSH на сервер, `git checkout <sha>` и `docker compose up -d --build`.

Один раз на сервере (Docker с compose-плагином, пользователь в группе `docker`):
```bash
sudo git clone https://github.com/CloudMak/social-assistant.git /opt/social-assistant && sudo chown -R $USER /opt/social-assistant
```
```bash
cd /opt/social-assistant && cp .env.example .env && nano .env && docker compose up -d --build
```
Секреты репозитория (Settings → Secrets and variables → Actions): `DEPLOY_HOST`, `DEPLOY_USER`, `DEPLOY_SSH_KEY` (приватный ключ, публичный — в `~/.ssh/authorized_keys` на сервере), `DEPLOY_PATH` (если не `/opt/social-assistant`). Порты слушают только 127.0.0.1: веб-интерфейс и noVNC — через `ssh -L 5080:localhost:5080 -L 6080:localhost:6080 vl-app-prod-1`.

Прокси для Instagram — в веб-интерфейсе, «Настройки → Прокси для Instagram» (`http://логин:пароль@хост:порт` или `socks5://хост:порт`). После сохранения браузер-контейнер перезапускается с новым прокси.

## Веб-интерфейс

http://localhost:5080 — контакты и факты, «Проанализировать контакт» (все сообщения чата → факты через ИИ), Execute / Execute from scratch для всех или одного (from scratch — без проверок тишины, лимитов и «уже ответил»; галочка Test — только показать текст, без неё сообщения уходят в Instagram даже при dry-run; у каждого результата видно, какая ветка схемы сработала), настройки (пауза между чатами, интервал, персона, стиль, длина сообщения, схема, новости для замечаний — веб-поиск не больше N раз в день с кэшем на T часов, тихие часы, лимит в сутки), команды бота и тесты. Пароль — `UI_PASSWORD` в `.env` (логин любой).

## Команды Telegram

`/status`, `/chats`, `/track`, `/untrack`, `/broadcast`, `/interval 10s 10m`, `/pause`, `/resume`, `/dryrun on|off`, `/addq`, `/questions`.

## Проверка

```bash
dotnet test src/SocialAssistant.slnx
```
```bash
cd extension && npm run typecheck && npm run smoke
```
```bash
cd browser && npm install && npm run build && npm test
```
`npm test` проверяет код страницы на сохранённой вёрстке (`browser/test/fixtures/thread.html`), без доступа к Instagram.
