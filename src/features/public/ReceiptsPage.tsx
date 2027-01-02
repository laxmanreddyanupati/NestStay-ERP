import { useEffect, useState } from "react";
import { openSecret, openSecretFile, saveBlob } from "../../lib/api";
import { day, inr, month } from "../../lib/format";
import { Alert, Badge, Button, Card, EmptyState, Skeleton } from "../../ui";

export default function ReceiptsPage({ value: token }: { value: string }) {
  const [data, setData] = useState<{ name: string; payments: { id: number; amount: number; method: string; paidOn: string; month: string }[]; settlement?: { id: number; checkoutOn: string; charges: number; payable: number; refundable: number } | null; refunds?: { id: number; source: string; amount: number; status: string; paidOn: string | null }[] }>();
  const [error, setError] = useState("");
  const secret = { header: "X-Receipt-Token", token };
  useEffect(() => { openSecret<typeof data>("public/receipts", { header: "X-Receipt-Token", token }).then(setData).catch((e) => setError(e.message)); }, [token]);
  const save = (path: string, name: string) => void openSecretFile(`public/receipts/${path}`, secret).then((b) => saveBlob(b, name)).catch((e) => setError(e.message));
  return <main className="join"><header><span className="brand-mark" aria-hidden="true">N</span><h1>Your payment receipts</h1></header>
    {error && <Alert>{error}</Alert>}{!data && !error && <Skeleton />}
    {data && <Card title={data.name}>{data.payments.length ? <ul className="queue">{data.payments.map((p) => <li key={p.id}><div><strong>{inr(p.amount)}</strong><small>{day(p.paidOn)} · {p.method} · rent for {month(p.month)}</small></div><Button onClick={() => save(String(p.id), `receipt-${p.id}.pdf`)}>Download receipt</Button></li>)}</ul> : <EmptyState icon="receipt" title="No payments were recorded" />}</Card>}
    {data?.settlement && <Card title="Final settlement" action={<Button onClick={() => save(`settlements/${data.settlement!.id}`, `settlement-${data.settlement!.id}.pdf`)}>Download settlement</Button>}><p>Checked out on {day(data.settlement.checkoutOn)}. {data.settlement.payable > 0 ? `${inr(data.settlement.payable)} was to be paid.` : `${inr(data.settlement.refundable)} was to be returned.`}</p></Card>}
    {!!data?.refunds?.length && <Card title="Refunds"><ul className="queue">{data.refunds.map((r) => <li key={r.id}><div><strong>{inr(r.amount)}</strong><small>From the {r.source.toLowerCase()}{r.paidOn && `, paid ${day(r.paidOn)}`}</small></div><Badge tone={r.status === "Paid" ? "good" : r.status === "Rejected" ? "danger" : "warn"}>{r.status === "Requested" ? "Waiting for approval" : r.status}</Badge></li>)}</ul></Card>}
  </main>;
}
