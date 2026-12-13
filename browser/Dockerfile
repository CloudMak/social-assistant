# Chromium + Playwright + виртуальный экран (Xvfb) и noVNC, чтобы посмотреть на браузер и войти в Instagram.
# Сборка из корня репозитория: код страницы общий с расширением (extension/src).
FROM mcr.microsoft.com/playwright:v1.66.0-noble
RUN apt-get update \
 && apt-get install -y --no-install-recommends xvfb x11vnc novnc websockify \
 && rm -rf /var/lib/apt/lists/*
WORKDIR /app/browser
COPY browser/package.json browser/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY extension/src /app/extension/src
COPY browser/ ./
RUN npm run build
ENV DATA_DIR=/data
VOLUME /data
EXPOSE 6080
CMD ["/app/browser/start.sh"]
