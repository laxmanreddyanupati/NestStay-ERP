#!/usr/bin/env bash
# Runs the browser tests against a private stack: a new database, a new API, the app, a fake mail server and a fake payment provider.
# Usage: scripts/e2e.sh [playwright arguments]    WORKERS=3 by default. Needs: docker compose --profile test up -d
set -euo pipefail
cd "$(dirname "$0")/.."
api=${E2E_API_PORT:-5150} web=${E2E_WEB_PORT:-5273} mail=${E2E_MAIL_PORT:-59025} bank=${E2E_BANK_PORT:-59026}
db=e2e_$(date +%s)_$$ logs=$(mktemp -d) pids=()
finish() {
  for pid in "${pids[@]}"; do kill "$pid" 2>/dev/null || true; done
  for port in "$api" "$web" "$mail" "$bank"; do netstat -ano 2>/dev/null | awk -v p=":$port" '$2 ~ p"$" && /LISTENING/ {print $5}' | sort -u | while read -r p; do taskkill //F //T //PID "$p" >/dev/null 2>&1 || kill "$p" 2>/dev/null || true; done; done
  docker compose exec -T postgres-test psql -qU postgres -c "DROP DATABASE IF EXISTS \"$db\" WITH (FORCE)" >/dev/null 2>&1 || true
}
trap finish EXIT
[ "${SKIP_BUILD:-}" ] || dotnet build src/NestStay.Api -c Release -v quiet --nologo >"$logs/build" 2>&1 || { grep error "$logs/build" | sort -u | head; exit 1; }
node e2e/mailbox.mjs "$mail" & pids+=($!)
node e2e/bank.mjs "$bank" & pids+=($!)
(cd src/NestStay.Api && ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS="http://127.0.0.1:$api" Database__Provider=PostgreSQL \
  ConnectionStrings__Default="Host=127.0.0.1;Port=55432;Username=postgres;Password=localtest;Database=$db" Storage__LocalRoot="$(cygpath -m "$logs" 2>/dev/null || echo "$logs")/files" \
  Cors__AllowedOrigin="http://127.0.0.1:$web" Mail__ApiKey=fake Mail__From=test@example.test Mail__ApiUrl="http://127.0.0.1:$mail/" PlatformAdmin__Email=platform@example.test PlatformAdmin__Password=Platform@12345 Payments__Razorpay__BaseUrl="http://127.0.0.1:$bank" Platform__Payments__KeyId=rzp_test_e2eplatform01 Platform__Payments__Secret=e2e-key-secret Platform__Payments__WebhookSecret=e2e-platform-webhook Automation__Enabled=false RateLimits__Accounts=1000 RateLimits__Public=1000 RateLimits__SignIn=5000 RateLimits__Integrations=2000 \
  exec dotnet bin/Release/net10.0/NestStay.Api.dll) >"$logs/api" 2>&1 & pids+=($!)
# A development-mode build keeps the demo sign-in shortcuts, and serves far faster than compiling on demand.
NODE_ENV=development VITE_API_URL="http://127.0.0.1:$api" npx vite build --mode development --outDir "$logs/app" --emptyOutDir >"$logs/web" 2>&1 || { tail -n 15 "$logs/web"; exit 1; }
npx vite preview --outDir "$logs/app" --host 127.0.0.1 --port "$web" --strictPort >>"$logs/web" 2>&1 & pids+=($!)
for _ in $(seq 1 40); do curl -m 1 -sf "http://127.0.0.1:$api/ready" >/dev/null && curl -m 5 -sf "http://127.0.0.1:$web" >/dev/null && ready=1 && break; sleep 0.5; done
[ "${ready:-}" ] || { echo "The test stack did not start"; for f in api web; do echo "== $f"; tail -n 15 "$logs/$f"; done; exit 1; }
E2E_API="http://127.0.0.1:$api/api/" E2E_WEB="http://127.0.0.1:$web" E2E_MAIL="http://127.0.0.1:$mail" E2E_BANK="http://127.0.0.1:$bank" NESTSTAY_E2E_RESIDENT_EMAIL=resident@example.test NESTSTAY_LOCAL_RESIDENT_TEST=1 \
  npx playwright test --workers="${WORKERS:-3}" "$@"
