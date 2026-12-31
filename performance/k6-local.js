import http from "k6/http";
import { check, sleep } from "k6";
import { Trend, Counter } from "k6/metrics";

const api = __ENV.API_URL || "http://127.0.0.1:5069";
const email = __ENV.TEST_EMAIL || "owner@neststay.local";
const password = __ENV.TEST_PASSWORD || "NestStay@123";
const loginMs = new Trend("login_ms", true);
const dashboardMs = new Trend("dashboard_ms", true);
const conflicts = new Counter("expected_conflicts");

export const options = {
  scenarios: { local_step: { executor: "ramping-vus", startVUs: 1, stages: [
    { duration: "30s", target: 1 }, { duration: "30s", target: 10 },
    { duration: "30s", target: 15 }, { duration: "30s", target: 50 },
    { duration: "30s", target: 100 }, { duration: "30s", target: 0 }
  ], gracefulRampDown: "10s" } },
  thresholds: {
    http_req_failed: ["rate<0.01"],
    login_ms: ["p(95)<500"],
    dashboard_ms: ["p(95)<2000"],
    http_req_duration: ["p(95)<2000"]
  }
};

export default function () {
  const started = Date.now();
  const login = http.post(`${api}/api/auth/login`, JSON.stringify({ email, password }), { headers: { "Content-Type": "application/json" }, tags: { endpoint: "login" } });
  loginMs.add(Date.now() - started);
  const ok = check(login, { "login succeeded": r => r.status === 200 });
  if (!ok) { sleep(1); return; }
  const token = login.json("accessToken");
  const dashStarted = Date.now();
  const dashboard = http.get(`${api}/api/dashboard`, { headers: { Authorization: `Bearer ${token}` }, tags: { endpoint: "dashboard" } });
  dashboardMs.add(Date.now() - dashStarted);
  check(dashboard, { "dashboard succeeded": r => r.status === 200 });
  const rooms = http.get(`${api}/api/rooms`, { headers: { Authorization: `Bearer ${token}` }, tags: { endpoint: "rooms" } });
  check(rooms, { "rooms succeeded": r => r.status === 200 || r.status === 403 });
  if (dashboard.status === 409) conflicts.add(1);
  sleep(1);
}
