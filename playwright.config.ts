import { defineConfig } from "@playwright/test";
import { mkdirSync, readdirSync, writeFileSync } from "node:fs";
import { resolve } from "node:path";

// OneDrive cloud files can appear as symlinks, which Playwright skips during discovery.
let testDir = "./e2e";
const specs = readdirSync(testDir, { withFileTypes: true }).filter((entry) => entry.name.endsWith(".spec.ts"));
if (specs.some((entry) => !entry.isFile())) {
  testDir = "./node_modules/.cache/neststay-e2e";
  mkdirSync(testDir, { recursive: true });
  for (const { name } of specs) writeFileSync(`${testDir}/${name}`, `import ${JSON.stringify(resolve("e2e", name))};\n`);
}
export default defineConfig({
  testDir, testMatch: "**/*.spec.ts", timeout: 60_000, expect: { timeout: 10_000 }, fullyParallel: true, outputDir: "test-results", globalSetup: resolve("e2e/platform-setup.ts"),
  // scripts/e2e.sh starts everything and sets the addresses.
  use: { actionTimeout: 15_000, baseURL: process.env.E2E_WEB ?? "http://localhost:5173", channel: "chrome", viewport: { width: 1440, height: 960 }, trace: "retain-on-failure" },
});
