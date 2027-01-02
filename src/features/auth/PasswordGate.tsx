import type { ReactNode } from "react";
import { send, type SessionUser } from "../../lib/api";
import { Button, Card, Form, TextField } from "../../ui";

// A temporary password is known to whoever issued it, so nothing opens until it has been replaced.
export default function PasswordGate({ user, onChanged, onSignOut, children }: { user: SessionUser; onChanged: () => void; onSignOut: () => void; children: ReactNode }) {
  if (!user.mustChangePassword) return children;
  return (
    <main className="gate">
      <Card>
        <h1>Choose your password</h1>
        <p>Replace the temporary password you were given before you continue.</p>
        <Form submit="Save password" onSubmit={async (v) => {
          if (v.next !== v.confirm) throw new Error("Passwords do not match.");
          await send("POST", "auth/change-password", { currentPassword: v.current, newPassword: v.next });
          onChanged();
        }}>
          <TextField label="Temporary password" name="current" type="password" autoComplete="current-password" wide />
          <TextField label="New password" name="next" type="password" autoComplete="new-password" minLength={12} hint="At least 12 characters, with upper and lower case letters, a number and a symbol." wide />
          <TextField label="Confirm password" name="confirm" type="password" autoComplete="new-password" wide />
        </Form>
        <Button variant="link" onClick={onSignOut}>Sign out</Button>
      </Card>
    </main>
  );
}
