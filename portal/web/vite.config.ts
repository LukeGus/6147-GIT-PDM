import { defineConfig } from "vitest/config";
import react from "@vitejs/plugin-react";

export default defineConfig(({ command, mode }) => {
  const portal = process.env.PORTAL_URL;
  if (command === "serve" && mode !== "test" && !portal)
    throw new Error("Set PORTAL_URL from the deployment config before starting the dev server.");
  return {
    plugins: [react()],
    server: {
      proxy: portal ? { "/api": { target: portal, changeOrigin: true } } : undefined,
    },
    build: {
      target: "es2022",
      chunkSizeWarningLimit: 800,
      rollupOptions: {
        output: {
          manualChunks(id) {
            if (id.includes("node_modules/three")) return "three";
            if (id.includes("node_modules/react") || id.includes("node_modules/scheduler")) return "react";
            return undefined;
          },
        },
      },
    },
    test: {
      environment: "jsdom",
      setupFiles: ["src/test-setup.ts"],
      include: ["src/**/*.test.{ts,tsx}"],
    },
  };
});
