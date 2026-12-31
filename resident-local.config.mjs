import {defineConfig} from "@playwright/test";
import {mkdirSync,writeFileSync} from "node:fs";
import {resolve} from "node:path";
import {pathToFileURL} from "node:url";
// OneDrive files may be reported as symlinks and skipped by Playwright discovery.
const testDir="./node_modules/.cache/resident-e2e";
mkdirSync(testDir,{recursive:true});
writeFileSync(testDir+"/resident.spec.js","import "+JSON.stringify(pathToFileURL(resolve("e2e/resident-services.spec.ts")).href)+";\n");
export default defineConfig({
 testDir,testMatch:"**/*.spec.js",timeout:120000,expect:{timeout:15000},workers:1,
 outputDir:"test-results/resident-browser",
 use:{channel:"chrome",headless:true,baseURL:"http://localhost:5179",trace:"retain-on-failure"},
 webServer:{command:"npm run dev -- --port 5179 --strictPort",url:"http://localhost:5179",env:{VITE_API_URL:"http://localhost:5069"},reuseExistingServer:false}
});
