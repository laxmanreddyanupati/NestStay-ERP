import { spawnSync } from "node:child_process";
// Vitest loads itself twice, and then fails, when Windows reports the drive letter in lower case.
const cwd = process.cwd().replace(/^[a-z]:/, (drive) => drive.toUpperCase());
process.exit(spawnSync(process.execPath, ["node_modules/vitest/vitest.mjs", "run", ...process.argv.slice(2)], { cwd, stdio: "inherit" }).status ?? 1);
