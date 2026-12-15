import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// The .NET backend serves the built UI from wwwroot; in dev, Vite proxies API calls to it.
export default defineConfig({
  plugins: [react()],
  build: {
    outDir: '../ModMaker.Server/wwwroot',
    emptyOutDir: true,
    chunkSizeWarningLimit: 1500,
    // The 3D library changes rarely: in a file of its own it stays cached when the app's own code changes.
    rollupOptions: { output: { manualChunks: (id: string) => (id.includes('node_modules/three') ? 'three' : id.includes('node_modules') ? 'vendor' : undefined) } },
  },
  server: {
    port: 5173,
    proxy: {
      '/api': { target: 'http://127.0.0.1:5088', changeOrigin: false },
    },
  },
})
