import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import tailwindcss from '@tailwindcss/vite';
import { optionalTftSources, optionalTftOutput, optionalTftBundle } from './tft-ui-packaging';

export default defineConfig({
  plugins: [optionalTftSources(), react(), tailwindcss(), optionalTftBundle()],
  base: './',
  server: {
    port: 5173,
    strictPort: true,
  },
  build: {
    outDir: '../OwlRec.App/wwwroot',
    emptyOutDir: true,
    rollupOptions: { output: optionalTftOutput },
  },
});
