import * as esbuild from 'esbuild';
import { cpSync, existsSync, mkdirSync, readFileSync } from 'node:fs';

// Настройки по умолчанию берутся из ../.env, чтобы расширение работало без ручной настройки.
// dist/ не коммитится, так что пароль остаётся только в локальной сборке.
function readEnv(path) {
  if (!existsSync(path)) return {};
  return Object.fromEntries(
    readFileSync(path, 'utf8')
      .split('\n')
      .map((l) => l.trim())
      .filter((l) => l && !l.startsWith('#') && l.includes('='))
      .map((l) => [l.slice(0, l.indexOf('=')), l.slice(l.indexOf('=') + 1)]),
  );
}
const env = readEnv('../.env');
const defaults = {
  brokerUrl: env.EXT_BROKER_URL || 'ws://localhost:15674/ws',
  login: env.RABBITMQ_EXT_USER || 'ext',
  passcode: env.RABBITMQ_EXT_PASSWORD || '',
};
if (!defaults.passcode) console.warn('[build] ../.env not found or RABBITMQ_EXT_PASSWORD empty: set password in extension options');

const watch = process.argv.includes('--watch');
mkdirSync('dist', { recursive: true });
cpSync('static', 'dist', { recursive: true });

const ctx = await esbuild.context({
  entryPoints: {
    background: 'src/background.ts',
    content: 'src/content.ts',
    options: 'src/options.ts',
  },
  bundle: true,
  format: 'esm',
  target: 'chrome120',
  outdir: 'dist',
  sourcemap: 'inline',
  logLevel: 'info',
  define: { __SA_DEFAULTS__: JSON.stringify(defaults) },
});

if (watch) {
  await ctx.watch();
} else {
  await ctx.rebuild();
  await ctx.dispose();
}
