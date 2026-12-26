import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir: 'e2e', fullyParallel: true, workers: 5, timeout: 30_000, reporter: 'line',
  // A button that never comes fails soon, not after the whole 30 s.
  use: { actionTimeout: 8000, baseURL: 'http://127.0.0.1:4179', launchOptions: { args: ['--enable-unsafe-swiftshader'] } },
  projects: [
    { name: 'phone', use: { viewport: { width: 390, height: 844 }, hasTouch: true } },
    { name: 'desktop', use: { viewport: { width: 1920, height: 1080 } } },
  ],
  webServer: { command: 'npx vite preview --outDir dist-e2e --host 127.0.0.1 --port 4179 --strictPort', url: 'http://127.0.0.1:4179', reuseExistingServer: false },
});
