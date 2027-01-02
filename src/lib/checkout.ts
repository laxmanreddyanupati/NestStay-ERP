// Opens the payment provider's own window. Card and UPI details never reach this app.
export type Checkout = { id: number; amount: number; amountInPaise: number; currency: string; provider: string; script: string; keyId: string; providerOrderId: string };
export type Proof = { paymentId: string; signature: string };
type Answer = { razorpay_payment_id: string; razorpay_signature: string };
type Razorpay = new (options: object) => { open: () => void };

const loading = new Map<string, Promise<void>>();
function load(src: string) {
  const current = loading.get(src) ?? new Promise<void>((resolve, reject) => {
    const script = document.createElement("script");
    script.src = src;
    script.onload = () => resolve();
    script.onerror = () => { loading.delete(src); script.remove(); reject(new Error("The payment window could not be opened. You have not been charged. Check your connection and try again.")); };
    document.head.append(script);
  });
  loading.set(src, current);
  return current;
}

// Resolves with the provider's signed answer, or nothing when the person closes the window.
export async function payWithProvider(order: Checkout, description = "Rent and charges"): Promise<Proof | undefined> {
  await load(order.script);
  const Window = (window as unknown as { Razorpay?: Razorpay }).Razorpay;
  if (!Window) throw new Error("The payment window could not be opened. You have not been charged.");
  return new Promise((resolve) => new Window({
    key: order.keyId, amount: order.amountInPaise, currency: order.currency, order_id: order.providerOrderId, name: "NestStay", description,
    handler: (r: Answer) => resolve({ paymentId: r.razorpay_payment_id, signature: r.razorpay_signature }), modal: { ondismiss: () => resolve(undefined) },
  }).open());
}
