import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// Dev: `npm run dev` (port 5173), API proxas till dotnet-servern.
// Prod: `npm run build` -> frontend/dist, serveras av `dotnet run -- --serve`.
export default defineConfig({
  plugins: [react()],
  base: './',
  build: { outDir: 'dist' },
  server: {
    port: 5173,
    proxy: { '/api': 'http://localhost:5123' },
  },
});
