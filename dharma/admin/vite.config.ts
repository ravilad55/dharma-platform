import { fileURLToPath, URL } from "node:url";
import react from "@vitejs/plugin-react";
import { defineConfig, loadEnv } from "vite";

export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, process.cwd(), "VITE_");
  // Development only: forwards /api to the local Dharma.Admin.Api so the browser makes
  // same-origin requests and no CORS configuration is needed.
  const proxyTarget = env.VITE_API_PROXY_TARGET || "http://localhost:5100";

  return {
    plugins: [react()],
    resolve: {
      alias: { "@": fileURLToPath(new URL("./src", import.meta.url)) },
    },
    server: {
      port: 5173,
      strictPort: true,
      proxy: { "/api": { target: proxyTarget, changeOrigin: true } },
    },
    test: {
      environment: "jsdom",
      globals: true,
      setupFiles: ["./src/test/setup.ts"],
      css: false,
      restoreMocks: true,
      // Workflow tests drive MUI dialogs with user-event in jsdom; with files running in parallel
      // a single test can exceed the 5 s default without anything being wrong.
      testTimeout: 20_000,
    },
  };
});
