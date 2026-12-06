import path from 'node:path';
import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';

export default defineConfig({
  plugins: [react()],
  resolve: {
    alias: {
      '@': path.resolve(__dirname, './src'),
    },
  },
  test: {
    environment: 'jsdom',
    globals: true,
    setupFiles: ['./src/testSetup.ts'],
    // Heavy jsdom suites (3D shell, sidebar flows) time out under the default
    // worker count on 12-core dev machines; cap parallelism to keep the 5s budget.
    maxWorkers: 6,
  },
});
