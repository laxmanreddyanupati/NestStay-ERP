import { lazy, Suspense, useEffect, useState } from "react";
import { send } from "../lib/api";
import { useResource } from "../lib/hooks";
import { Alert, Badge, Button, Card, Remote, Skeleton, useToast } from "../ui";

const Preferences = lazy(async () => ({ default: (await import("../features/communications")).PreferencesPanel }));
const binding = "neststay_push_device";
const path = "push/subscription";
type Device = { configured: boolean; subscribed: boolean; publicKey: string | null };
type InstallPrompt = Event & { prompt: () => Promise<void> };

export function Connection() {
  const [online, setOnline] = useState(navigator.onLine);
  const toast = useToast();
  useEffect(() => {
    const disconnected = () => setOnline(false);
    const connected = () => { setOnline(true); toast("Back online. Refresh to check the latest records."); };
    window.addEventListener("offline", disconnected);
    window.addEventListener("online", connected);
    if (window.isSecureContext && "serviceWorker" in navigator) {
      void navigator.serviceWorker.register("/sw.js", { updateViaCache: "none" }).catch(() => {});
    }
    return () => {
      window.removeEventListener("offline", disconnected);
      window.removeEventListener("online", connected);
    };
  }, [toast]);
  return online ? null : <div role="status" style={{ position: "fixed", inset: "auto 0 0", padding: 12, textAlign: "center", background: "var(--warn-bg)", color: "var(--warn)", zIndex: 99 }}>Offline · Changes cannot be saved. Reconnect before submitting.</div>;
}

export function useInstall() {
  const [prompt, setPrompt] = useState<InstallPrompt>();
  useEffect(() => {
    function offer(event: Event) { event.preventDefault(); setPrompt(event as InstallPrompt); }
    const installed = () => setPrompt(undefined);
    window.addEventListener("beforeinstallprompt", offer);
    window.addEventListener("appinstalled", installed);
    return () => { window.removeEventListener("beforeinstallprompt", offer); window.removeEventListener("appinstalled", installed); };
  }, []);
  return prompt && (() => { setPrompt(undefined); void prompt.prompt().catch(() => {}); });
}

async function fingerprint(device: PushSubscription) {
  const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(device.endpoint));
  return Array.from(new Uint8Array(digest)).join("-");
}

// Multiple users can be signed in on different tabs. Only release this session's binding.
export async function releaseDevice() {
  const key = sessionStorage.getItem(binding);
  if (!key) return;
  sessionStorage.removeItem(binding);
  try {
    const registration = await navigator.serviceWorker?.getRegistration();
    const device = await registration?.pushManager?.getSubscription();
    if (device && await fingerprint(device) === key) await device.unsubscribe();
  } catch { /* the server independently revokes the session */ }
}

export function NotificationPreferences() {
  const [open, setOpen] = useState(false);
  return <div className="stack">
    <Button icon="settings" aria-expanded={open} onClick={() => setOpen(!open)}>Notification preferences</Button>
    {open && <><PushPanel /><Suspense fallback={<Skeleton rows={2} />}><Preferences /></Suspense></>}
  </div>;
}

export function PushPanel() {
  const state = useResource<Device>(path);
  const canPush = window.isSecureContext && "serviceWorker" in navigator && "PushManager" in window && "Notification" in window;
  const [busy, setBusy] = useState(false), [error, setError] = useState("");
  const toast = useToast();
  async function toggle(device: Device) {
    setError(""); setBusy(true);
    try {
      if (device.subscribed) {
        await send("DELETE", path);
        await releaseDevice();
      } else {
        if (!device.publicKey || await Notification.requestPermission() !== "granted")
          throw new Error("Allow notifications in your browser’s site settings and try again.");
        const registration = await navigator.serviceWorker.getRegistration();
        if (!registration?.active) throw new Error("The app is still preparing this device. Reload and try again.");
        const manager = registration.pushManager;
        const previous = await manager.getSubscription();
        if (previous) await previous.unsubscribe();
        const subscription = await manager.subscribe({ userVisibleOnly: true, applicationServerKey: device.publicKey });
        try {
          const key = await fingerprint(subscription);
          await send("PUT", path, { endpoint: subscription.endpoint });
          sessionStorage.setItem(binding, key);
        } catch (e) { await subscription.unsubscribe(); throw e; }
      }
      toast(device.subscribed ? "Push turned off" : "Push enabled for this sign-in");
      state.reload();
    } catch (e) { setError(e instanceof DOMException ? "Push could not be set up on this device." : (e as Error).message); }
    finally { setBusy(false); }
  }
  return <Remote resource={state} rows={2}>{d =>
    <Card title="Browser notifications" level={3} action={<Badge>{d.subscribed ? "On" : "Off"}</Badge>}>
      <p className="quiet">{!d.configured ? "Web push is not configured." : !canPush ? "Use a supported browser over HTTPS. On iPhone, open the app from your Home Screen." : "Receive private alerts without message details. One sign-in at a time can receive alerts in this browser. Signing out stops them."}</p>
      {error && <Alert>{error}</Alert>}
      {(d.subscribed || (canPush && d.configured)) && <Button busy={busy || state.loading} onClick={() => void toggle(d)}>{d.subscribed ? "Turn off on this device" : "Allow push on this device"}</Button>}
    </Card>
  }</Remote>;
}
