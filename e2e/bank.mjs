// Stands in for Razorpay in browser tests. It answers the same calls with invented data and moves no money.
import { createServer } from "node:http";
import { createHmac } from "node:crypto";
const SECRET = "e2e-key-secret", orders = new Map(), payments = new Map(), refunds = new Map();
let count = 0;
const next = (kind) => `${kind}_e2e${String(++count).padStart(8, "0")}`;
createServer((request, response) => {
  let body = "";
  request.on("data", (part) => { body += part; });
  request.on("end", () => {
    const answer = (status, value) => { response.writeHead(status, { "Content-Type": "application/json" }); response.end(JSON.stringify(value)); };
    const input = body ? JSON.parse(body) : {}, [, first, kind, id, action] = request.url.split("?")[0].split("/");
    // What a resident does on the provider's own page. The signature is what the provider gives the browser.
    if (first === "test") {
      const payment = next("pay"), amount = orders.get(input.order);
      payments.set(payment, { id: payment, order_id: input.order, amount, currency: "INR", status: input.status ?? "captured", error_description: null });
      return answer(200, { paymentId: payment, signature: createHmac("sha256", SECRET).update(`${input.order}|${payment}`).digest("hex") });
    }
    if (!Buffer.from((request.headers.authorization ?? "").split(" ")[1] ?? "", "base64").toString().endsWith(`:${SECRET}`)) return answer(401, {});
    if (kind === "orders" && !id) { const order = next("order"); orders.set(order, input.amount); return answer(200, { id: order }); }
    if (kind === "orders") return answer(200, { items: [...payments.values()].filter((p) => p.order_id === id) });
    if (kind === "payments" && !id) return answer(200, { items: [] });
    if (kind === "payments" && action === "refund") {
      const key = request.headers["x-refund-idempotency"];
      if (!refunds.has(key)) refunds.set(key, { id: next("rfnd"), payment_id: id, amount: input.amount, status: "processed" });
      return answer(200, refunds.get(key));
    }
    if (kind === "payments" && payments.has(id)) { if (action === "capture") payments.get(id).status = "captured"; return answer(200, payments.get(id)); }
    answer(400, {});
  });
}).listen(Number(process.argv[2]), "127.0.0.1");
