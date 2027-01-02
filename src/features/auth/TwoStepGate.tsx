import type { SessionUser } from "../../lib/api";
import { Button, PageHeader } from "../../ui";
import { TwoStep } from "./Security";

// People who run the platform can reach every customer's account, so a password alone is never enough. The server refuses
// everything else until this is done.
export function TwoStepGate({ user, onChanged, onSignOut }: { user: SessionUser; onChanged: () => void; onSignOut: () => void }) {
  return <main className="gate"><PageHeader title="Set up two-step verification" sub="Platform accounts need it. Nothing opens until it is on." /><TwoStep on={false} email={user.email ?? ""} changed={onChanged} /><Button variant="link" onClick={onSignOut}>Sign out</Button></main>;
}
