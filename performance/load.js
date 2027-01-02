// Mixed work by signed-in owners (half), staff (a fifth) and residents (the rest): mostly reading, some writing. One stage per run, so results do not blend.
// Run it through scripts/load-test.sh, which provides a throwaway stack with data.
import http from "k6/http";
import { check, sleep } from "k6";
import { Trend } from "k6/metrics";

const api = `${__ENV.API_URL}/api/`, users = Number(__ENV.USERS), seconds = Number(__ENV.SECONDS || 25);
const actions = ["dashboard", "action_center", "residents", "search", "invoices", "records", "badge", "payment", "record", "bed_board", "bookings", "booking_board", "vacancies", "profile", "finance", "accounts", "account", "billing_preview", "ageing", "cashbook", "work", "assets", "stock", "my_work", "portal", "portal_news", "portal_request"];
const times = Object.fromEntries(actions.map((a) => [a, new Trend(a, true)]));
export const options = {
  scenarios: { steady: { executor: "constant-vus", vus: users, duration: `${seconds}s`, gracefulStop: "10s" } }, setupTimeout: "60s", summaryTrendStats: ["avg", "med", "p(95)", "p(99)", "max"],
  thresholds: { http_req_failed: ["rate<0.01"], "http_req_duration{kind:work}": ["p(95)<1000"], checks: ["rate>0.99"] },
};
const json = (token, extra) => ({ headers: { "Content-Type": "application/json", ...(token ? { Authorization: `Bearer ${token}` } : {}), ...extra }, tags: { kind: "work" } });

const signIn = (email) => http.post(api + "auth/login", JSON.stringify({ email, password: "LoadTest@12345" }), json()).json("accessToken");
export function setup() {
  const spaces = [1, 2, 3, 4, 5, 6, 7, 8], portal = users > 50 ? [1, 2, 3, 4, 5, 6, 7, 8, 9, 10] : [1, 2];
  return { owners: spaces.map((n) => work(`load${n}@example.test`)), staff: spaces.map((n) => work(`manager${n}@example.test`)), residents: spaces.flatMap((n) => portal.map((r) => ({ token: signIn(`resident${r}-${n}@example.test`) }))) };
}
function work(email) {
  const token = signIn(email);
  const property = http.get(api + "properties", json(token)).json()[0].id;
  return { token, property, residents: http.get(api + "residents?status=Active&page=1&pageSize=100", json(token)).json("items").map((r) => r.id), invoices: http.get(api + "invoices?status=Due&page=1&pageSize=100", json(token)).json("items").map((i) => i.id) };
}

function call(name, method, path, me, body, extra) {
  const response = http.request(method, api + path, body ? JSON.stringify(body) : null, json(me.token, extra));
  times[name].add(response.timings.duration);
  check(response, { "succeeded": (r) => r.status >= 200 && r.status < 300 });
}

function resident(me) {
  const pick = Math.random();
  if (pick < 0.7) call("portal", "GET", "resident/dashboard", me);
  else if (pick < 0.95) call("portal_news", "GET", "notifications/mine", me);
  else call("portal_request", "POST", "resident/requests/complaints", me, { data: { subject: "Load", category: "Plumbing", priority: "Low", details: "Test" } });
  sleep(0.5 + Math.random());
}

export default function (people) {
  // People do not all arrive in the same instant.
  if (__ITER === 0) sleep(Math.random() * 4);
  const who = __VU % 10, list = who < 5 ? people.owners : who < 7 ? people.staff : people.residents, me = list[Math.floor(__VU / 2) % list.length];
  if (who >= 7) return resident(me);
  if (who >= 5 && Math.random() < 0.15) { call("my_work", "GET", "my-work", me); return sleep(0.5 + Math.random()); }
  const pick = Math.random() * 1.94, day = new Date().toISOString().slice(0, 10);
  if (pick < 0.12) call("dashboard", "GET", "dashboard", me);
  else if (pick < 0.27) call("action_center", "GET", "dashboard/action-center", me);
  else if (pick < 0.42) call("residents", "GET", `residents?page=${1 + Math.floor(Math.random() * 10)}&pageSize=25&sort=name`, me);
  else if (pick < 0.54) call("search", "GET", `residents?page=1&search=${["asha", "ravi", "90000", "12"][Math.floor(Math.random() * 4)]}`, me);
  else if (pick < 0.68) call("invoices", "GET", "invoices?page=1&pageSize=25&status=Overdue&sort=balance&dir=desc", me);
  else if (pick < 0.80) call("records", "GET", "records/complaints?page=1&status=Unresolved", me);
  else if (pick < 0.88) call("badge", "GET", "notifications/summary", me);
  else if (pick < 0.94) call("payment", "POST", "payments", me, { invoiceId: me.invoices[Math.floor(Math.random() * me.invoices.length)], amount: 1, method: "Cash", paidOn: day }, { "Idempotency-Key": `${__VU}-${__ITER}-${Date.now()}` });
  else if (pick >= 1.9) call("stock", "GET", "stock?page=1&status=Low", me);
  else if (pick >= 1.86) call("assets", "GET", "assets?page=1&pageSize=24", me);
  else if (pick >= 1.76) call("work", "GET", "work?page=1&view=open", me);
  else if (pick >= 1.7) call("cashbook", "GET", "cashbook?page=1", me);
  else if (pick >= 1.66) call("ageing", "GET", "finance/reports/ageing?page=1", me);
  else if (pick >= 1.62) call("billing_preview", "POST", "billing/preview", me, { month: new Date(Date.now() + 31 * 864e5).toISOString().slice(0, 7) });
  else if (pick >= 1.54) call("account", "GET", `accounts/${me.residents[Math.floor(Math.random() * me.residents.length)]}`, me);
  else if (pick >= 1.47) call("accounts", "GET", "accounts?page=1&pageSize=25&status=Due&sort=due&dir=desc", me);
  else if (pick >= 1.4) call("finance", "GET", "finance/overview", me);
  else if (pick >= 1.3) call("bed_board", "GET", "beds/board?page=1&pageSize=24", me);
  else if (pick >= 1.2) call("bookings", "GET", "bookings?page=1&pageSize=10&status=Open", me);
  else if (pick >= 1.14) call("booking_board", "GET", "bookings/board", me);
  else if (pick >= 1.08) call("vacancies", "GET", "vacancies?days=90", me);
  else if (pick >= 1) call("profile", "GET", `residents/${me.residents[Math.floor(Math.random() * me.residents.length)]}/profile`, me);
  else call("record", "POST", "records/laundry", me, { propertyId: me.property, data: { subject: "Load", date: day, details: "Test" } });
  sleep(0.5 + Math.random());
}
