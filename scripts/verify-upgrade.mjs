// Upgrades a database that an older version filled, and proves that nothing in it changed. Uses throwaway local databases and removes them.
// Usage: node scripts/verify-upgrade.mjs <folder of the old version> [postgres|sqlserver]
// Get the old version out of its image:  docker create --name old neststay-api:<old>; docker cp old:/app ./old; docker rm old
// Needs: dotnet build src/NestStay.Api -c Release, and docker compose --profile test up -d
import { execFileSync, spawn } from "node:child_process";
import { mkdtempSync, readFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";

const [oldFolder, provider = "postgres"] = process.argv.slice(2), pg = provider === "postgres";
const old = resolve(oldFolder), now = resolve("src/NestStay.Api/bin/Release/net10.0"), name = `upgrade_${Date.now()}`, port = pg ? 5161 : 5162, api = `http://127.0.0.1:${port}/api/`;
const files = mkdtempSync(join(tmpdir(), "upgrade-"));
const env = { ...process.env, ASPNETCORE_ENVIRONMENT: "Development", ASPNETCORE_URLS: `http://127.0.0.1:${port}`, Automation__Enabled: "false", Storage__LocalRoot: files, Mail__ApiKey: "", Jwt__Key: "only-for-the-upgrade-check-0123456789-abcdef",
  Database__Provider: pg ? "PostgreSQL" : "SqlServer", ConnectionStrings__Default: pg ? `Host=127.0.0.1;Port=55432;Username=postgres;Password=localtest;Database=${name}` : `Server=localhost;Integrated Security=true;TrustServerCertificate=true;Database=${name}` };
const sql = (text, database = name) => (pg
  ? execFileSync("docker", ["compose", "exec", "-T", "postgres-test", "psql", "-qtAX", "-F", "\t", "-v", "ON_ERROR_STOP=1", "-U", "postgres", "-d", database], { input: text, encoding: "utf8" })
  : execFileSync("sqlcmd", ["-S", "localhost", "-E", "-C", "-b", "-I", "-h", "-1", "-W", "-s", "\t", "-d", database, "-Q", "SET NOCOUNT ON; " + text], { encoding: "utf8" })).split(/\r?\n/).filter(Boolean).map((l) => l.split("\t"));
const q = (s) => (pg ? `"${s}"` : `[${s}]`);
let app, passed = 0; const ok = (text) => { passed++; console.log(`  ok  ${text}`); }, must = (fine, text) => { if (!fine) throw new Error(text); };
const migrate = (folder) => execFileSync("dotnet", ["NestStay.Api.dll", "--migrate"], { cwd: folder, env, encoding: "utf8" });
async function start(folder) {
  let log = ""; app = spawn("dotnet", ["NestStay.Api.dll"], { cwd: folder, env }); app.stdout.on("data", (d) => (log += d)); app.stderr.on("data", (d) => (log += d));
  for (let i = 0; i < 80; i++) { if (await fetch(`http://127.0.0.1:${port}/ready`).then((r) => r.ok, () => false)) return; await new Promise((r) => setTimeout(r, 250)); }
  throw new Error("did not start: " + log.slice(-800));
}
const stop = () => new Promise((done) => { if (!app) return done(); app.once("exit", done); app.kill(); app = undefined; });
let token;
async function call(method, path, body) {
  const r = await fetch(api + path, { method, headers: { "Content-Type": "application/json", ...(token && { Authorization: `Bearer ${token}` }) }, body: body && JSON.stringify(body) }), text = await r.text();
  must(r.ok, `${method} ${path}: ${r.status} ${text.slice(0, 300)}`); return text ? JSON.parse(text) : undefined;
}
const who = { email: "owner@upgrade.test", password: "Upgrade@12345" }, signIn = async () => { token = undefined; token = (await call("POST", "auth/login", who)).accessToken; };
const day = (n) => new Date(Date.now() + 330 * 60_000 + n * 86_400_000).toISOString().slice(0, 10);

// Every column the old version knew, for every table. Amounts that only gained decimals are compared at the old precision.
let columns;
function fingerprint() {
  columns ??= sql(`SELECT c.table_name, c.column_name, c.data_type FROM information_schema.columns c JOIN information_schema.tables t ON t.table_name = c.table_name AND t.table_schema = c.table_schema WHERE t.table_type = 'BASE TABLE' AND c.table_schema = '${pg ? "public" : "dbo"}' AND c.table_name <> '__EFMigrationsHistory' ORDER BY c.table_name, c.ordinal_position`
    .replace(/information_schema\.(\w+)/g, (_, t) => (pg ? `information_schema.${t}` : `INFORMATION_SCHEMA.${t.toUpperCase()}`)).replace(/\b(table_name|column_name|data_type|table_schema|table_type|ordinal_position)\b/g, (c) => (pg ? c : c.toUpperCase())));
  const tables = new Map(); for (const [t, c] of columns) tables.set(t, [...(tables.get(t) ?? []), c]);
  const keys = pg ? [] : sql("SELECT TABLE_NAME, COLUMN_NAME FROM INFORMATION_SCHEMA.KEY_COLUMN_USAGE WHERE CONSTRAINT_NAME LIKE 'PK[_]%' ORDER BY TABLE_NAME, ORDINAL_POSITION");
  const one = (t, cs) => { const list = cs.map((c) => (c === "UnitCost" ? `CAST(${q(c)} AS ${pg ? "numeric" : "decimal"}(18,4)) AS ${q(c)}` : q(c))).join(",");
    return pg ? `SELECT '${t}', count(*), md5(coalesce(string_agg(x::text, '|' ORDER BY x::text), '')) FROM (SELECT ${list} FROM ${q(t)}) x`
      : `SELECT '${t}', (SELECT COUNT(*) FROM ${q(t)}), CONVERT(varchar(64), HASHBYTES('SHA2_256', CAST((SELECT ${list} FROM ${q(t)} ORDER BY ${keys.filter((k) => k[0] === t).map((k) => q(k[1])).join(",") || "1"} FOR JSON PATH, INCLUDE_NULL_VALUES) AS nvarchar(max))), 2)`; };
  const all = [...tables].map(([t, cs]) => one(t, cs)), rows = []; // In parts, because a Windows command line has a limit.
  while (all.length) rows.push(...sql(all.splice(0, pg ? 500 : 12).join(" UNION ALL ")));
  return new Map(rows.map(([t, n, h]) => [t, `${n} ${h}`]));
}
const changed = (a, b) => [...a].filter(([t, v]) => b.get(t) !== v).map(([t]) => t);

try {
  sql(`CREATE DATABASE ${name}`, pg ? "postgres" : "master"); migrate(old); await start(old);
  await call("POST", "auth/signup", { name: "Owner", workspace: "Upgrade", ...who }); await signIn();
  const house = (n) => call("POST", "properties", { name: n, location: "City", gender: "Men" }), room = (propertyId) => call("POST", "rooms", { propertyId, number: "1", floor: 1, capacity: 3, rent: 5000, isAc: false });
  const first = await house("First"), second = await house("Second"), a = await room(first.id), b = await room(second.id);
  const asha = await call("POST", "residents", { name: "Asha", phone: "9000000001", roomId: a.id, bed: 1, joinedOn: day(-20), deposit: 2000 }), ravi = await call("POST", "residents", { name: "Ravi", phone: "9000000002", roomId: b.id, bed: 1, joinedOn: day(-20), deposit: 0 });
  const salt = await call("POST", "stock", { propertyId: first.id, name: "Salt", category: "Food", unit: "kg", minimum: 1 });
  await call("POST", "stock/purchases", { propertyId: first.id, itemId: salt.id, quantity: 7, amount: 100, payment: "Paid", method: "Cash" });
  const pay = (residentId, amount, reference) => call("POST", "receipts", { residentId, amount, method: "UPI", receivedOn: day(0), reference });
  await call("POST", "receipts", { residentId: asha.id, amount: 1000, method: "UPI", receivedOn: day(-5), reference: "BEFORE" });
  await pay(ravi.id, 700.55, "RAVI");
  await call("POST", `residents/${asha.id}/transfer`, { roomId: b.id, bed: 2, rent: 5500 });
  await pay(asha.id, 250.25, "AFTER");
  // A booking deposit, taken before the person moved in.
  sql(`UPDATE ${q("Ledger")} SET ${q("OccurredOn")} = '${day(-30)}' WHERE ${q("ResidentId")} = ${asha.id}`);
  const views = async () => JSON.stringify([await call("GET", "finance/overview"), await call("GET", "residents"), await call("GET", "invoices"), await call("GET", "payments"), await call("GET", "stock")], (k, v) => (["propertyId", "asOf", "generatedAt"].includes(k) ? undefined : v));
  const screens = await views(); await stop();
  const before = fingerprint(), rows = [...before.values()].reduce((s, v) => s + Number(v.split(" ")[0]), 0);

  migrate(now); const after = fingerprint(), differs = changed(before, after);
  must(!differs.length, `changed: ${differs}`); ok(`${provider}: ${before.size} tables and ${rows} rows are exactly as the old version left them`);
  const place = (table, where) => sql(`SELECT ${q("PropertyId")} FROM ${q(table)} WHERE ${where}`).map((r) => Number(r[0])).join();
  const of = (id) => `${q("ResidentId")} = ${id}`, ref = (r) => `${q("Reference")} = '${r}'`;
  must(place("Receipts", ref("BEFORE")) === String(first.id) && place("Receipts", ref("AFTER")) === String(second.id) && place("Receipts", ref("RAVI")) === String(second.id), "receipts are in the wrong property");
  must(place("Invoices", of(asha.id)).split(",")[0] === String(first.id), "invoice in the wrong property: " + place("Invoices", of(asha.id)));
  must([...new Set(place("Ledger", of(asha.id)).split(","))].join() === String(first.id), "deposit in the wrong property: " + place("Ledger", of(asha.id)));
  for (const t of ["Invoices", "Receipts", "Ledger", "Refunds"]) must(sql(`SELECT count(*) FROM ${q(t)} WHERE ${q("PropertyId")} IS NULL`)[0][0] === "0", `${t} without a property`);
  ok("money belongs to the property where the person lived at the time, also after a move and before moving in");
  must(!/Applying/.test(migrate(now)), "migrated twice"); await start(now); await signIn();
  const shown = await views(); must(shown === screens, "a screen shows something else: " + [...shown].findIndex((c, i) => c !== screens[i])); ok("the same password signs in, and balances, lists and stock read the same");
  await stop();

  await start(old); await signIn(); await pay(asha.id, 111.11, "ROLLED-BACK"); await stop(); ok("the old version still works on the upgraded database");
  if (pg) { sql(readFileSync("deploy/after-rollback.sql", "utf8")); must(place("Receipts", ref("ROLLED-BACK")) === String(second.id) && place("Receipts", ref("BEFORE")) === String(first.id), "after-rollback.sql"); ok("after-rollback.sql fills in only what the old version wrote"); }
  await start(now); await signIn(); await pay(asha.id, 222.22, "AGAIN"); await stop(); must(place("Receipts", ref("AGAIN")) === String(second.id), "new receipt"); ok("upgrading again continues normally");
  console.log(`${passed} checks passed`);
} catch (e) { console.log("FAILED  " + e.message.slice(0, 900)); process.exitCode = 1; }
finally { await stop(); try { sql(pg ? `DROP DATABASE IF EXISTS ${name} WITH (FORCE)` : `ALTER DATABASE ${name} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE ${name}`, pg ? "postgres" : "master"); } catch (e) { console.log("could not remove " + name); } }
