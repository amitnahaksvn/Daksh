import react from "@vitejs/plugin-react";
import { defineConfig } from "vitest/config";
import path from "node:path";

export default defineConfig({
  plugins: [react()],
  resolve: { alias: { "@": path.resolve(__dirname, "src") } },
  test: { environment: "jsdom", setupFiles: ["./vitest.setup.ts"], globals: true, include: ["src/**/*.test.{ts,tsx}"],
    // `npm run test:coverage` fails the build when the Connectors page drops below 95%.
    coverage: { provider: "v8", include: ["src/app/(app)/connectors/ConnectorsClient.tsx"], thresholds: { statements: 95, branches: 95, functions: 95, lines: 95 } },
  },
});
