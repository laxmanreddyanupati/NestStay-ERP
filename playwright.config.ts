import { defineConfig } from "@playwright/test";
import { mkdirSync, readdirSync, writeFileSync } from "node:fs";
import { resolve } from "node:path";

// OneDrive cloud files can appear as symlinks, which Playwright skips during discovery.
let testDir = "./e2e";
if (
  readdirSync(testDir, { withFileTypes: true }).some(
    (entry) => entry.name.endsWith(".spec.ts") && !entry.isFile(),
  )
) {
  testDir = "./node_modules/.cache/neststay-e2e";
  mkdirSync(testDir, { recursive: true });
  const imports = readdirSync("./e2e")
    .filter((name) => name.endsWith(".spec.ts"))
    .map((name) => "import " + JSON.stringify(resolve("e2e", name)))
    .join("\n");
  writeFileSync(testDir + "/owner.spec.ts", imports);
}
export default defineConfig({
  testDir,
  testMatch: "**/*.spec.ts",
  timeout: 90000,
  use: {
    baseURL: "http://localhost:5173",
    channel: "chrome",
    viewport: { width: 1440, height: 960 },
  },
  webServer: {
    command: "npm run dev -- --port 5173 --strictPort",
    url: "http://localhost:5173",
    reuseExistingServer: true,
  },
});
