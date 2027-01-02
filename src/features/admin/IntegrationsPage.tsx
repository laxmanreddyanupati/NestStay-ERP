import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { send } from "../../lib/api";
import { moment, plural } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, Details, Dialog, Notice, PageHeader, Remote, Stat, Stats } from "../../ui";

type Integration = { key: string; name: string; configured: boolean; mode: string; connectivity: string; lastSuccess: string | null; lastTest: string | null; usage: number; pending: number; failures: number; attention: string | null; requirements: string; canTest: boolean };

export default function IntegrationsPage() {
  const state = useResource<Integration[]>("integrations");
  const { go } = useWorkspace();
  const [storage, setStorage] = useState(false);
  return <><PageHeader title="Integrations" sub="The outside services this workspace uses. Keys are set on the server and are never shown here." />
    <Remote resource={state}>{(items) => <>
      <Stats label="Integration status"><Stat label="Connected" value={`${items.filter((i) => i.configured).length} of ${items.length}`} /><Stat label="Waiting to be sent" value={items.reduce((n, i) => n + i.pending, 0)} /><Stat label="Problems in 7 days" value={items.reduce((n, i) => n + i.failures, 0)} tone={items.some((i) => i.failures) ? "warn" : undefined} /></Stats>
      <div className="grid two">{items.map((i) => <Card key={i.key} title={i.name} action={<Badge tone={i.configured ? "good" : "neutral"}>{i.configured ? "Connected" : "Not connected"}</Badge>}>
        {i.attention && <p className="late">{i.attention}</p>}
        <Details items={[["Mode", i.mode], ["Connection", i.connectivity], ["Last success", i.lastSuccess ? moment(i.lastSuccess) : "None recorded"], ["Used", i.usage], ["Waiting", i.pending], ["Problems in 7 days", i.failures]]} />
        <p className="quiet">{i.configured ? "" : "Needed: "}{i.requirements}</p>
        <div className="tools">{i.canTest && <Test item={i} done={state.reload} />}
          {i.key === "Payments" && <Button onClick={() => go("Online payments")}>Payment settings</Button>}
          {i.key === "Storage" && <Button onClick={() => setStorage(true)}>Check stored files</Button>}
          {["Email", "WhatsApp", "SMS", "Push"].includes(i.key) && i.failures > 0 && <Button onClick={() => go("Communications", { status: `${i.key} problems` })}>See problems</Button>}</div>
      </Card>)}</div>
    </>}</Remote>
    {storage && <Files close={() => setStorage(false)} />}
  </>;
}

function Test({ item, done }: { item: Integration; done: () => void }) {
  const [busy, setBusy] = useState(false), [result, setResult] = useState<{ ok: boolean; message: string }>();
  async function run() {
    setBusy(true); setResult(undefined);
    try { setResult(await send<{ ok: boolean; message: string }>("POST", `integrations/${item.key}/test`)); done(); }
    catch (e) { setResult({ ok: false, message: (e as Error).message }); }
    finally { setBusy(false); }
  }
  return <><Button busy={busy} aria-label={`Test connection: ${item.name}`} onClick={() => void run()}>Test connection</Button>{result && (result.ok ? <Notice>{result.message}</Notice> : <Alert>{result.message}</Alert>)}</>;
}

type Report = { provider: string; photos: number; bytes: number; documentBytes: number; documentLimit: number | null; categories: { name: string; files: number; bytes: number }[]; stored: { files: number; bytes: number; complete: boolean }; orphans: { count: number; bytes: number }; missing: { count: number }; scanning: boolean };
const size = (bytes: number) => bytes < 1024 * 1024 ? `${Math.ceil(bytes / 1024)} KB` : `${(bytes / 1024 / 1024).toFixed(1)} MB`;
function Files({ close }: { close: () => void }) {
  const report = useResource<Report>("integrations/storage");
  return <Dialog title="Stored files" eyebrow="This workspace" onClose={close} wide><Remote resource={report}>{(r) => <>
    <Stats label="File use"><Stat label="Documents" value={size(r.documentBytes)} note={r.documentLimit === null ? "no limit" : `of ${size(r.documentLimit)} allowed`} tone={r.documentLimit !== null && r.documentBytes > r.documentLimit * 0.8 ? "warn" : undefined} /><Stat label="All uploads" value={size(r.bytes)} /><Stat label="Photos" value={r.photos} /></Stats>
    {!!r.categories.length && <div className="table-scroll" role="region" aria-label="Files by kind" tabIndex={0}><table><thead><tr><th scope="col">Kind</th><th scope="col" className="numeric">Files</th><th scope="col" className="numeric">Size</th></tr></thead><tbody>{r.categories.map((c) => <tr key={c.name}><td data-label="Kind">{c.name}</td><td data-label="Files" className="numeric">{c.files}</td><td data-label="Size" className="numeric">{size(c.bytes)}</td></tr>)}</tbody></table></div>}
    {r.provider === "Database" ? <Notice>Files are kept in the database, so a file and its record cannot be separated.</Notice> :
      r.missing.count || r.orphans.count ? <Alert>{[r.missing.count && `${plural(r.missing.count, "record")} without a file`, r.orphans.count && `${plural(r.orphans.count, "file")} without a record (${size(r.orphans.bytes)})`].filter(Boolean).join(" and ")}. Nothing was changed. Ask whoever runs the server to check.</Alert> : <Notice>{`Every one of the ${r.stored.files} stored files matches a record.`}</Notice>}
    {!r.stored.complete && <p className="quiet">There are more files than one check reads, so missing files are not reported.</p>}
    <p className="quiet">{r.scanning ? "New files are scanned for viruses before they are kept." : "No virus scanner is connected. Files are checked for type and size only."}</p>
  </>}</Remote></Dialog>;
}
