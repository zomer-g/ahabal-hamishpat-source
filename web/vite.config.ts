/// <reference types="vitest/config" />
import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

import { devApi } from "./dev-api";

// The SPA is served by the in-process Kestrel host inside the WPF shell, so the
// build lands directly in the shell's wwwroot. Nothing is ever deployed to a web server.
export default defineConfig({
  // devApi serves /api from fixtures under `vite dev` only, so the interface can be looked
  // at without a smart card. `apply: "serve"` keeps it out of every build.
  plugins: [react(), devApi()],
  build: {
    outDir: "../src/Ahabal.Shell/wwwroot",
    emptyOutDir: true,
    sourcemap: true,
  },
  server: {
    port: 5183,
    strictPort: true,
  },
  test: {
    environment: "jsdom",
    globals: true,
    setupFiles: ["./src/test/setup.ts"],
    // Times are shown in the computer's own zone, and the tests are written in Israel's.
    // The CI runner's clock is UTC, where "09:05+03:00" reads as 06:05.
    env: { TZ: "Asia/Jerusalem" },
  },
});
