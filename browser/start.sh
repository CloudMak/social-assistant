#!/bin/sh
# Виртуальный экран :99 → VNC (только внутри контейнера) → noVNC на 6080 → Node-процесс с браузером.
set -e
rm -f /tmp/.X99-lock
# Chromium оставляет блокировку профиля, если контейнер остановили жёстко.
rm -f /data/profile/SingletonLock /data/profile/SingletonCookie /data/profile/SingletonSocket
Xvfb :99 -screen 0 1280x900x24 -nolisten tcp &
export DISPLAY=:99
if [ -n "$VNC_PASSWORD" ]; then
  x11vnc -storepasswd "$VNC_PASSWORD" /tmp/vncpass >/dev/null
  VNC_AUTH="-rfbauth /tmp/vncpass"
else
  VNC_AUTH="-nopw"
fi
x11vnc -display :99 -forever -shared -localhost -rfbport 5900 -quiet $VNC_AUTH &
websockify --web /usr/share/novnc 6080 localhost:5900 >/dev/null 2>&1 &
exec node /app/browser/dist/main.js
