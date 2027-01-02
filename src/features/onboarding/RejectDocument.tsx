import { Dialog, Form, TextAreaField } from "../../ui";

export type Kind = { type: string; label: string; enabled: boolean; required: boolean; builtIn: boolean; collected: boolean };

// Asks for the reason before a document is turned down.
export default function RejectDocument({ name, close, reject }: { name: string; close: () => void; reject: (notes: string) => Promise<unknown> }) {
  return <Dialog title={`Reject ${name.toLowerCase()}?`} onClose={close}><Form submit="Reject document" danger onCancel={close} onSubmit={(v) => reject(v.notes)}><TextAreaField label="What is wrong with it" name="notes" maxLength={400} hint="They see this, so say what to send instead" /></Form></Dialog>;
}
