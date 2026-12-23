export type Order = { orderId: string; keyId: string; amount: number; currency: string; number: string; notes: Record<string, string> };
type Checkout = new (options: Record<string, unknown>) => { open: () => void; on: (event: string, then: (e: { error?: { description?: string } }) => void) => void };
const SOURCE = "https://checkout.razorpay.com/v1/checkout.js";

function load() {
  return new Promise<Checkout>((done, fail) => {
    const ready = () => (window as unknown as { Razorpay?: Checkout }).Razorpay;
    if (ready()) return done(ready()!);
    const script = document.createElement("script");
    script.src = SOURCE;
    script.onload = () => (ready() ? done(ready()!) : fail(new Error("The payment window didn’t open. Try again.")));
    script.onerror = () => { script.remove(); fail(new Error("The payment window didn’t open. Check your connection and try again.")); };
    document.head.append(script);
  });
}

/** True once Razorpay has the money, false if the person closed the window. The API marks the invoice paid only when Razorpay's signed message arrives. */
export async function payWithRazorpay(order: Order, person: { fullName: string; email: string }): Promise<boolean> {
  const Razorpay = await load();
  return new Promise((done) => {
    new Razorpay({
      key: order.keyId, order_id: order.orderId, amount: Math.round(order.amount * 100), currency: order.currency, name: "India HCM", description: `Invoice ${order.number}`,
      prefill: { name: person.fullName, email: person.email }, notes: order.notes, theme: { color: "#0f766e" }, handler: () => done(true), modal: { ondismiss: () => done(false) },
    }).open();
  });
}
