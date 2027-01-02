import { createContext, useContext, useEffect, type ReactNode } from "react";
import { useWorkspace } from "../../app/workspace";
import type { AccountState, BrandInfo } from "../../lib/api";
import { usePrivateImage, useResource } from "../../lib/hooks";
import { Button, Icon } from "../../ui";

type Value = { state?: AccountState; reload: () => void };
const Context = createContext<Value>({ reload: () => {} });
export const AccountProvider = Context.Provider;
export const useAccount = () => useContext(Context);
// Both come with the signed-in person, and are asked for again only after a change.
export const useAccountState = (enabled: boolean, known?: AccountState | null) => useResource<AccountState>(enabled ? "account-state" : null, known);

// A business's own colours apply to the navigation and, in the light theme, to buttons. The server has checked that they can be read.
export function useBrand(enabled: boolean, known?: BrandInfo | null) {
  const brand = useResource<BrandInfo>(enabled ? "branding" : null, known), own = brand.data?.own ? brand.data : undefined;
  const logo = usePrivateImage(own?.logo ? "branding/logo" : null);
  useEffect(() => {
    if (!own) return;
    const root = document.documentElement;
    root.style.setProperty("--brand", own.color);
    root.style.setProperty("--brand-accent", own.accent);
    return () => { root.style.removeProperty("--brand"); root.style.removeProperty("--brand-accent"); };
  }, [own]);
  return { ...brand, own, logo };
}

// Shown above every page when something about the account needs attention.
export function AccountBanner({ page }: { page: string }) {
  const { state } = useAccount();
  const { owner, go } = useWorkspace();
  if (!state) return null;
  if (state.mode !== "Open") return <Banner tone="stop" text={state.message || "Some things are paused for this account at the moment."}>{owner && page !== "Subscription" && <Button onClick={() => go("Subscription")}>See your plan</Button>}{owner && page !== "Support" && <Button onClick={() => go("Support")}>Contact support</Button>}</Banner>;
  if (state.onboarding && page !== "Setup guide") return <Banner text="Your workspace is not fully set up yet."><Button onClick={() => go("Setup guide")}>Continue setup</Button></Banner>;
  if (state.message) return <Banner text={state.message}>{owner && page !== "Subscription" && <Button onClick={() => go("Subscription")}>See your plan</Button>}</Banner>;
  return null;
}
const Banner = ({ text, tone, children }: { text: string; tone?: "stop"; children: ReactNode }) =>
  <section className={tone ? "account-banner stop" : "account-banner"} aria-label="About your account"><Icon name="alert" size={16} /><span>{text}</span><div className="tools">{children}</div></section>;

// For a part of the product that the plan does not include.
export function NotIncluded({ name, children }: { name: string; children: ReactNode }) {
  const { owner, go } = useWorkspace();
  return <section className="card upgrade"><Icon name="star" size={22} /><div><h2>{name} is not part of your plan</h2><p>{children}</p></div>{owner ? <Button variant="primary" onClick={() => go("Subscription")}>Compare plans</Button> : <p className="quiet">The owner can change the plan.</p>}</section>;
}
