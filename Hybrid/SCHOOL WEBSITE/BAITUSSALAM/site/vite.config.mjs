import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
export default defineConfig({
  base: '/',
  publicDir: false,
  plugins: [react()],
  build: {
    outDir: process.env.NAYATOLA_BUILD_DIR || process.env.ALFOUAD_BUILD_DIR || 'dist',
    emptyOutDir: true
  },
  server: {
    host: '127.0.0.1',
    proxy: process.env.DEV_PHP_ORIGIN ? {
      '/api': {
        target: process.env.DEV_PHP_ORIGIN,
        changeOrigin: false
      },
      '/uploads': {
        target: process.env.DEV_PHP_ORIGIN,
        changeOrigin: false
      }
    } : undefined
  }
});
