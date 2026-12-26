import { loadEnv } from 'vite';
import { defineConfig } from 'vitest/config';

export default defineConfig(({ mode }) => {
  /** Where `npm run dev` finds the server: one started by hand here, unless MAP_SERVER names another. */
  const server = loadEnv(mode, '.', 'MAP_').MAP_SERVER ?? 'http://127.0.0.1:8128';
  return {
    server: { proxy: { '/api': server, '/tiles': server, '/ws': { target: server, ws: true } } },
    build: { target: 'es2022', chunkSizeWarningLimit: 1200, rolldownOptions: { input: ['index.html', 'home.html'] } },
    test: { include: ['test/**/*.test.ts'] },
  };
});
