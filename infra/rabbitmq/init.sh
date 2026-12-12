#!/bin/sh
# Однократная настройка RabbitMQ через management API:
# очереди и пользователь Chrome-расширения с ограниченными правами.
set -eu
API="http://rabbitmq:15672/api"
AUTH="$RABBITMQ_USER:$RABBITMQ_PASSWORD"

until curl -sf -u "$AUTH" "$API/overview" >/dev/null; do
  echo "waiting for rabbitmq..."; sleep 2
done

for q in ext.commands ext.events bot.commands bot.notifications; do
  curl -sf -u "$AUTH" -X PUT -H 'content-type: application/json' \
    -d '{"durable":true,"auto_delete":false,"arguments":{}}' "$API/queues/%2F/$q" >/dev/null
  echo "queue $q ok"
done

curl -sf -u "$AUTH" -X PUT -H 'content-type: application/json' \
  -d "{\"password\":\"$RABBITMQ_EXT_PASSWORD\",\"tags\":\"\"}" "$API/users/$RABBITMQ_EXT_USER" >/dev/null
# configure: только свои очереди; write: default exchange (STOMP /queue/*); read: только ext.commands
curl -sf -u "$AUTH" -X PUT -H 'content-type: application/json' \
  -d '{"configure":"^ext\\.(commands|events)$","write":"^amq\\.default$","read":"^ext\\.commands$"}' \
  "$API/permissions/%2F/$RABBITMQ_EXT_USER" >/dev/null
echo "user $RABBITMQ_EXT_USER ok"
