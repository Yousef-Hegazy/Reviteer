import path from 'node:path';
import { defineConfig, type Plugin } from 'vite';
import react from '@vitejs/plugin-react';
import tailwindcss from '@tailwindcss/vite';

// style-src keeps 'unsafe-inline' deliberately: sonner and Radix scroll-lock inject <style> elements at runtime and React
// uses style attributes (viewport sizing); a hash/nonce cannot cover those. Scripts stay strictly 'self'.
const STRICT_CSP =
  "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; font-src 'self' data:; worker-src 'self' blob:; connect-src 'self'; object-src 'none'; base-uri 'none'; form-action 'none';";

function buildOnlyCspPlugin(): Plugin {
  return {
    name: 'reviteer-build-only-csp',
    apply: 'build',
    transformIndexHtml() {
      return [
        {
          tag: 'meta',
          attrs: {
            'http-equiv': 'Content-Security-Policy',
            content: STRICT_CSP,
          },
          injectTo: 'head-prepend',
        },
      ];
    },
  };
}

export default defineConfig({
  plugins: [react(), tailwindcss(), buildOnlyCspPlugin()],
  resolve: {
    alias: {
      '@': path.resolve(import.meta.dirname, './src'),
    },
  },
  base: './',
  build: {
    outDir: '../Reviteer.Desktop/wwwroot',
    emptyOutDir: true,
  },
});
