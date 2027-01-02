import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { download, get, send } from "../../lib/api";
import { moment, plural } from "../../lib/format";
import { useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, CheckField, EmptyState, Form, Notice, PageHeader, Remote, SelectField, Stat, Stats, TextField, useToast } from "../../ui";
import DataTable, { type Row } from "../../ui/DataTable";

type Field = { key: string; label: string; required: boolean; sample: string };
type Kind = { key: string; title: string; help: string; fields: Field[] };
type Preview = { id: number; kind: string; title: string; fileName: string; status: string; rowCount: number; fields: Omit<Field, "sample">[]; headers: string[]; mapping: Record<string, string>; missing: string[]; ready: number; duplicates: number; errors: number; alreadyImported: string | null; rows: { row: number; state: string; message: string; values: Record<string, string> }[] };
type Batch = Row & { kind: string; fileName: string; status: string; rowCount: number; imported: number; skipped: number; failed: number; user: string; createdAt: string };

export default function ImportPage() {
  const { revision, changed, reloadProperties, entry } = useWorkspace();
  const kinds = useResource<Kind[]>("imports/kinds");
  const [kind, setKind] = useState(entry.status ?? "properties");
  const [preview, setPreview] = useState<Preview>();
  const [error, setError] = useState("");
  const toast = useToast();
  const save = (path: string, name: string) => { setError(""); void download(path, name).catch((e) => setError(e.message)); };
  const title = (key: string) => kinds.data?.find((k) => k.key === key)?.title ?? key;
  return (
    <>
      <PageHeader title="Import data" sub="Bring your properties, rooms and residents from Excel or CSV. You see every row before anything is saved." />
      {error && <Alert>{error}</Alert>}
      <Remote resource={kinds}>{(list) => {
        const spec = list.find((k) => k.key === kind)!;
        return preview ? <Check preview={preview} update={setPreview} cancel={() => setPreview(undefined)} save={save} done={(message) => { setPreview(undefined); toast(message); changed(); reloadProperties(); }} /> : (
          <div className="grid two">
            <Card title="1. Choose what to import"><ol className="queue">{list.map((k, i) => <li key={k.key}><div><strong>{i + 1}. {k.title}</strong><small>{k.help}</small></div><Button variant={k.key === kind ? "primary" : "secondary"} aria-pressed={k.key === kind} aria-label={`${k.key === kind ? "Chosen" : "Choose"}: ${k.title.toLowerCase()}`} onClick={() => setKind(k.key)}>{k.key === kind ? "Chosen" : "Choose"}</Button></li>)}</ol><p className="quiet">Follow this order the first time. Rooms need their property, and residents need their rooms.</p></Card>
            <Card title={`2. Upload ${spec.title.toLowerCase()}`}>
              <p>Start from the template, or use your own file and match its columns in the next step.</p>
              <div className="actions"><Button onClick={() => save(`imports/templates/${kind}`, `neststay-${kind}.xlsx`)}>Excel template</Button><Button onClick={() => save(`imports/templates/${kind}?format=csv`, `neststay-${kind}.csv`)}>CSV template</Button></div>
              <Form submit="Check file" onSubmit={async (_, form) => { form.append("kind", kind); setPreview(await send<Preview>("POST", "imports", form)); changed(); }}><TextField label="File" name="file" type="file" accept=".xlsx,.csv" hint="Excel (.xlsx) or CSV, up to 3,000 rows and 5 MB" wide /></Form>
              <p className="quiet">Needed: {spec.fields.filter((f) => f.required).map((f) => f.label.toLowerCase()).join(", ")}.</p>
            </Card>
          </div>
        );
      }}</Remote>
      <Card title="Import history"><DataTable<Batch> path="imports" label="Import history" icon="file" search="Search imports" revision={revision} filters={[{ key: "status", label: "Filter result", all: "All imports", options: ["Completed", "Uploaded", "Discarded"] }]} empty={{ title: "Nothing imported yet" }}
        columns={[{ key: "createdAt", label: "When", render: (r) => moment(r.createdAt) }, { key: "kind", label: "What", render: (r) => title(r.kind) }, { key: "fileName", label: "File" }, { key: "imported", label: "Imported", numeric: true }, { key: "skipped", label: "Already here", numeric: true }, { key: "failed", label: "Problems", numeric: true }, { key: "status", label: "Status", render: (r) => <Badge tone={r.status === "Completed" ? "good" : "neutral"}>{r.status === "Uploaded" ? "Not finished" : r.status}</Badge> }]}
        actions={(r) => <>{r.status === "Uploaded" && <Button variant="link" aria-label={`Continue ${r.fileName}`} onClick={() => void get<Preview>(`imports/${r.id}`).then((next) => { setPreview(next); window.scrollTo(0, 0); }).catch((e) => setError(e.message))}>Continue</Button>}{r.status === "Completed" && r.skipped + r.failed > 0 && <Button variant="link" aria-label={`Problem rows of ${r.fileName}`} onClick={() => save(`imports/${r.id}/errors`, `import-${r.id}-problems.csv`)}>Problem rows</Button>}</>} /></Card>
    </>
  );
}

function Check({ preview: p, update, cancel, save, done }: { preview: Preview; update: (p: Preview) => void; cancel: () => void; save: (path: string, name: string) => void; done: (message: string) => void }) {
  const [matching, setMatching] = useState(p.missing.length > 0);
  const problems = p.duplicates + p.errors;
  return (
    <Card title={`Check ${p.fileName}`} action={<Badge tone="neutral">{p.title}</Badge>}>
      {p.missing.length > 0 && <Alert>Choose the columns for: {p.missing.join(", ").toLowerCase()}.</Alert>}
      {p.alreadyImported && <Notice>This exact file was imported on {moment(p.alreadyImported)}.</Notice>}
      {matching ? (
        <Form submit="Use these columns" onCancel={p.missing.length ? undefined : () => setMatching(false)} onSubmit={async (v) => { const next = await send<Preview>("PUT", `imports/${p.id}/mapping`, v); update(next); setMatching(next.missing.length > 0); }}>
          {p.fields.map((f) => <SelectField key={f.key} label={f.label} name={f.key} optional={!f.required} placeholder="Not in this file" defaultValue={p.mapping[f.key] ?? ""} options={p.headers} />)}
        </Form>
      ) : <>
        <Stats label="Result of the check"><Stat label="Ready to import" value={p.ready} /><Stat label="Already here" value={p.duplicates} note="left as they are" /><Stat label="With problems" value={p.errors} tone={p.errors ? "warn" : undefined} /></Stats>
        <div className="actions"><Button onClick={() => setMatching(true)}>Change columns</Button>{problems > 0 && <Button onClick={() => save(`imports/${p.id}/errors`, `import-${p.id}-problems.csv`)}>Download problem rows</Button>}</div>
        {p.rows.length ? <div className="table-scroll preview-list" role="region" aria-label="Rows in this file" tabIndex={0}><table><caption className="sr-only">Rows in this file</caption><thead><tr><th scope="col">Row</th><th scope="col">Result</th>{p.fields.filter((f) => p.mapping[f.key]).map((f) => <th scope="col" key={f.key}>{f.label}</th>)}</tr></thead><tbody>{p.rows.map((r) => <tr key={r.row}><td data-label="Row">{r.row}</td><td data-label="Result"><Badge>{r.state}</Badge> {r.message}</td>{p.fields.filter((f) => p.mapping[f.key]).map((f) => <td key={f.key} data-label={f.label}>{r.values[f.key] || "—"}</td>)}</tr>)}</tbody></table></div> : <EmptyState title="No rows to show" />}
        {p.rowCount > p.rows.length && <p className="quiet">Showing {p.rows.length} of {plural(p.rowCount, "row")}, problems first.</p>}
        <Form submit={`Import ${plural(p.ready, "row")}`} disabled={!p.ready} onSubmit={async (v) => { const r = await send<{ imported: number; skipped: number; failed: number }>("POST", `imports/${p.id}/confirm`, { skipErrors: v.skipErrors === "on", repeat: v.repeat === "on" }); done(`${plural(r.imported, "row")} imported${r.skipped ? `, ${r.skipped} already here` : ""}${r.failed ? `, ${r.failed} left out` : ""}`); }}>
          {p.errors > 0 && <CheckField label={`Leave out the ${plural(p.errors, "row")} with problems`} name="skipErrors" required />}
          {p.alreadyImported && <CheckField label="Import this file again" name="repeat" required />}
        </Form>
      </>}
      <div className="actions"><Button variant="link" onClick={() => void send("POST", `imports/${p.id}/discard`).catch(() => {}).then(() => done("Import discarded. Nothing was saved."))}>Discard this file</Button><Button variant="link" onClick={cancel}>Finish later</Button></div>
    </Card>
  );
}
