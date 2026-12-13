import * as esbuild from 'esbuild';

// main.js — Node-процесс (Playwright + SignalR); page.js — код страницы Instagram,
// тот же, что в расширении (../extension/src/page.ts), внедряется в каждую страницу.
await esbuild.build({
  entryPoints: { main: 'src/main.ts' },
  bundle: true,
  platform: 'node',
  format: 'esm',
  target: 'node22',
  outdir: 'dist',
  external: ['playwright', '@microsoft/signalr'],
  logLevel: 'info',
});
await esbuild.build({
  entryPoints: { page: 'src/page-entry.ts' },
  bundle: true,
  platform: 'browser',
  format: 'iife',
  target: 'chrome120',
  outdir: 'dist',
  logLevel: 'info',
});
