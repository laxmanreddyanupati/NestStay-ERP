// Everybody presses the same button in the same moment. Exactly one may win where only one can.
import http from "k6/http";
import { check, sleep } from "k6";
import { Counter } from "k6/metrics";

const api = `${__ENV.API_URL}/api/`, people = Number(__ENV.USERS || 40), races = ["bed", "reservation", "payment", "retry", "billing", "stock"];
const won = Object.fromEntries(races.map((r) => [r, new Counter("won_" + r)])), broken = new Counter("server_errors");
// Each race starts after the one before, and its people wait for the same instant.
export const options = { setupTimeout: "60s", scenarios: Object.fromEntries(races.map((r, i) => [r, { executor: "per-vu-iterations", vus: people, iterations: 1, startTime: `${i * 7}s`, maxDuration: "60s", env: { RACE: r } }])),
  thresholds: { won_bed: ["count==1"], won_reservation: ["count==1"], won_payment: ["count==3"], won_retry: [`count==${people}`], won_billing: ["count==1"], won_stock: ["count==5"], server_errors: ["count==0"] } };
const head = (token, extra) => ({ headers: { "Content-Type": "application/json", Authorization: `Bearer ${token}`, ...extra } });
const day = new Date().toISOString().slice(0, 10), month = new Date(Date.now() + 31 * 864e5).toISOString().slice(0, 7);

export function setup() {
  const sign = (email) => http.post(api + "auth/login", JSON.stringify({ email, password: "LoadTest@12345" }), { headers: { "Content-Type": "application/json" } }).json("accessToken");
  const token = sign("load8@example.test"), post = (path, body) => { const r = http.post(api + path, JSON.stringify(body), head(token)); if (r.status >= 300) throw new Error(`${path} ${r.status} ${r.body}`); return r.json(); };
  const house = post("properties", { name: "Rush House", location: "City", gender: "Men" }).id, room = (number) => post("rooms", { propertyId: house, number, floor: 1, capacity: 1, rent: 3000, isAc: false }).id;
  const live = (name, phone, roomId) => post("residents", { name, phone, roomId, bed: 1, joinedOn: day, deposit: 0 }).id, payer = live("Payer", "7000000001", room("P1")), again = live("Again", "7000000002", room("P2"));
  const due = (id) => http.get(api + "invoices?page=1&pageSize=100&search=" + (id === payer ? "Payer" : "Again"), head(token)).json("items").find((i) => i.residentId === id).id;
  const item = post("stock", { propertyId: house, name: "Rush rice", category: "Food", unit: "kg", minimum: 0 }).id;
  post("stock/purchases", { propertyId: house, itemId: item, quantity: 10, amount: 500, payment: "Paid", method: "Cash" });
  return { token, house, bed: room("B1"), held: room("H1"), invoice: due(payer), other: due(again), item };
}

export default function (d) {
  const race = __ENV.RACE, lead = race === "reservation" && http.post(api + "bookings", JSON.stringify({ name: `Guest ${__VU}`, phone: String(7200000000 + __VU), propertyId: d.house, source: "Walk-in" }), head(d.token)).json("lead.id"), plan = race === "billing" && http.post(api + "billing/preview", JSON.stringify({ month, propertyId: d.house }), head(d.token)).json(), one = Math.ceil(Date.now() / 1000 + 1) * 1000; sleep((one - Date.now()) / 1000);
  const send = (path, body, extra) => http.post(api + path, JSON.stringify(body), head(d.token, extra)), n = __VU;
  const r = race === "bed" ? send("residents", { name: `Rush ${n}`, phone: String(7100000000 + n), roomId: d.bed, bed: 1, joinedOn: day, deposit: 0 })
    : race === "reservation" ? send(`bookings/${lead}/reserve`, { roomId: d.held, bed: 1 })
    // 3,000 is due: three payments of 1,000 fit, whoever they come from.
    : race === "payment" ? send("payments", { invoiceId: d.invoice, amount: 1000, method: "Cash", paidOn: day }, { "Idempotency-Key": `rush-${n}` })
    // One payment whose answer was lost, sent again by everybody: all are told it is saved, and it is saved once.
    : race === "retry" ? send("payments", { invoiceId: d.other, amount: 700, method: "Cash", paidOn: day }, { "Idempotency-Key": "rush-same" })
    : race === "billing" ? send("billing/confirm", { month, propertyId: d.house, expectedCount: plan.count, expectedTotal: plan.total })
    : send(`stock/use/${d.house}`, { items: [{ itemId: d.item, quantity: 2 }] }, { "Idempotency-Key": `use-${n}` });
  if (r.status < 300) won[race].add(1);
  if (r.status >= 500 || r.status === 0) { broken.add(1); console.error(race, r.status, String(r.body).slice(0, 200)); }
  check(r, { "wins or is told why": (x) => x.status < 300 || [400, 409, 429].includes(x.status) });
}
