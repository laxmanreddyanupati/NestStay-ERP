import { useState } from "react";
import { useWorkspace } from "../../app/workspace";
import { publicUrl, send } from "../../lib/api";
import { useResource } from "../../lib/hooks";
import { Alert, Badge, Button, Card, CheckField, Details, Form, Notice, PageHeader, Remote, TextField, useToast } from "../../ui";
import { CopyLink } from "../stays/common";

type Settings = { provider: string; keyId: string; live: boolean; enabled: boolean; hasSecret: boolean; hasWebhookSecret: boolean; readable: boolean; webhookPath: string | null };
export default function GatewayPage() {
  const { go } = useWorkspace();
  const settings = useResource<Settings>("payment-gateway");
  const [result, setResult] = useState<{ ok: boolean; message: string }>();
  const toast = useToast();
  return <><PageHeader title="Online payments" sub="Let residents pay from their portal. A payment counts only after the provider confirms it."><Button onClick={() => go("Reconciliation", { status: "Online" })}>See online payments</Button></PageHeader>
    <Remote resource={settings}>{(s) => { const url = s.webhookPath && publicUrl(s.webhookPath.replace(/^\/api\//, "")); return <>
      {!s.readable && <Alert>The saved secrets cannot be used here. Enter them again.</Alert>}
      <div className="grid two"><Card title={`${s.provider} account`} action={<Badge tone={s.enabled ? "good" : "neutral"}>{s.enabled ? (s.live ? "On, live" : "On, test mode") : "Off"}</Badge>}>
        <Form submit="Save" onSubmit={async (v) => { await send("PUT", "payment-gateway", { keyId: v.keyId, secret: v.secret, webhookSecret: v.webhookSecret, enabled: !!v.enabled }); setResult(undefined); toast("Online payment settings saved"); settings.reload(); }}>
          <TextField label="Key id" name="keyId" maxLength={60} defaultValue={s.keyId} placeholder="rzp_test_…" autoComplete="off" wide /><TextField label="Key secret" name="secret" type="password" maxLength={200} autoComplete="new-password" hint={s.hasSecret ? "Saved. Leave empty to keep it." : undefined} optional={s.hasSecret} wide /><TextField label="Webhook secret" name="webhookSecret" type="password" maxLength={200} autoComplete="new-password" hint={s.hasWebhookSecret ? "Saved. Leave empty to keep it." : "You choose this when you add the webhook."} optional={s.hasWebhookSecret} wide />
          <CheckField label="Residents can pay online" name="enabled" value="yes" defaultChecked={s.enabled} /></Form>
        {s.hasSecret && <Button onClick={() => { setResult(undefined); void send<{ ok: boolean; message: string }>("POST", "payment-gateway/check").then(setResult).catch((e) => setResult({ ok: false, message: e.message })); }}>Check the saved keys</Button>}
        {result && (result.ok ? <Notice>{result.message}</Notice> : <Alert>{result.message}</Alert>)}</Card>
        <Card title="Webhook">{url ? <div className="result-link"><p>Add this address in your {s.provider} dashboard, with the same webhook secret.</p><code>{url}</code><CopyLink url={url} /><Details items={[["Events to send", "payment.captured, payment.failed, order.paid, refund.processed, refund.failed"]]} /></div> : <p className="quiet">Save your keys first. The address to add in your {s.provider} dashboard then appears here.</p>}</Card></div>
    </>; }}</Remote></>;
}
