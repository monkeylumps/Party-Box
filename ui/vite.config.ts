import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  test: {
    // Component tests render against a DOM (jsdom), not the browser env.
    environment: 'jsdom',
  },
  server: {
    proxy: {
      // Dev-only: forward API calls to the Party Box backend so the SPA can
      // use relative /api paths without CORS. Ticket #14 says port 5080, but
      // the backend actually listens on 5095 (api/.../launchSettings.json);
      // 5080 appears nowhere in the repo. Proxying to a dead port would fail
      // the ticket's stated purpose ("wire live data without CORS fuss").
      '/api': {
        target: 'http://localhost:5095',
        changeOrigin: true,
      },
    },
  },
})