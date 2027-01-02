#!/usr/bin/env bash
# Load tests the production image against a throwaway PostgreSQL. Usage: scripts/load-test.sh [users...]
# Each stage reports speed, errors, CPU, memory, database connections, slow queries and failed transactions. Then people collide on purpose.
# IMAGE=name tests another image, for example an earlier release to compare with.
# NAME=name names the containers and network, so a second copy can run.
# Everything runs in its own Docker network and is removed afterwards.
set -euo pipefail
cd "$(dirname "$0")/.."
stages=("$@"); [ $# -gt 0 ] || stages=(10 25 50 100 250)
name=${NAME:-neststay-load} image=${IMAGE:-neststay-api:local} out=${OUT:-performance/results}; mkdir -p "$out"
export MSYS_NO_PATHCONV=1
finish() { docker rm -f "$name-api" "$name-db" >/dev/null 2>&1 || true; docker network rm "$name" >/dev/null 2>&1 || true; }
trap finish EXIT; finish
docker image inspect "$image" >/dev/null 2>&1 || docker build -q -f src/NestStay.Api/Dockerfile -t "$image" . >/dev/null
docker network create "$name" >/dev/null
docker run -d --name "$name-db" --network "$name" --cpus 2 --memory 1g -e POSTGRES_PASSWORD=load -e POSTGRES_DB=load postgres:17-alpine -c jit=off -c log_min_duration_statement=500 >/dev/null
for _ in $(seq 1 40); do docker exec "$name-db" psql -U postgres -d load -c 'select 1' >/dev/null 2>&1 && break; sleep 0.5; done
docker run -d --name "$name-api" --network "$name" --cpus 2 --memory 1g -e Database__Provider=PostgreSQL -e "ConnectionStrings__Default=Host=$name-db;Database=load;Username=postgres;Password=load;Maximum Pool Size=${POOL:-10}" \
  -e Jwt__Key=load-test-only-key-0123456789-abcdefghij -e Cors__AllowedOrigin=https://load.example.test -e Database__AutoMigrate=true -e Automation__Enabled=false -e RateLimits__Accounts=1000 -e RateLimits__SignIn=5000 -e RateLimits__Integrations=2000 -e Logging__LogLevel__Default=Warning "$image" >/dev/null
ready() { docker run --rm --network "$name" curlimages/curl -sf -m 2 "http://$name-api:10000/$1" "${@:2}"; }
await() { up=; for _ in $(seq 1 30); do ready ready >/dev/null 2>&1 && up=1 && break; sleep 1; done; [ "$up" ] || { docker logs "$name-api" 2>&1 | tail -20; exit 1; }; }
await
# Let the API create the password hash, then reuse it for the seeded owners.
ready api/auth/signup -X POST -H 'Content-Type: application/json' -d '{"name":"Seed","workspace":"Seed","email":"seed@example.test","password":"LoadTest@12345"}'
hash=$(docker exec "$name-db" psql -U postgres -d load -tAc "SELECT \"PasswordHash\" FROM \"AspNetUsers\" WHERE \"Email\"='seed@example.test'")
docker exec -i "$name-db" psql -qU postgres -d load -v ON_ERROR_STOP=1 -v hash="$hash" <performance/seed.sql
# The seed writes money the way an older version did, without its property. An image from before version 7 has no such column.
docker exec -i "$name-db" psql -qU postgres -d load <deploy/after-rollback.sql >/dev/null 2>&1 || true
db() { docker exec "$name-db" psql -U postgres -d load -tAc "$1"; }
# The API gives workspaces that were added straight to the database their subscription when it starts.
docker restart "$name-api" >/dev/null; await
docker exec "$name-db" psql -U postgres -d load -tAc 'SELECT (SELECT count(*) FROM "Residents") || $$ residents, $$ || (SELECT count(*) FROM "Invoices") || $$ invoices, $$ || (SELECT count(*) FROM "Payments") || $$ payments, $$ || (SELECT count(*) FROM "Records") || $$ records$$'
failed=0
for users in "${stages[@]}"; do
  rolled=$(db "SELECT xact_rollback || ' ' || deadlocks FROM pg_stat_database WHERE datname='load'"); slow=$(docker logs "$name-db" 2>&1 | grep -c 'duration:' || true); : >"$out/$users.use"
  (while :; do echo "$(docker stats --no-stream --format '{{.CPUPerc}} {{.MemUsage}}' "$name-api" "$name-db" | awk '{print $1, $2}' | tr '\n' ' ') $(db "SELECT count(*) FROM pg_stat_activity WHERE datname='load'")"; done >>"$out/$users.use" 2>/dev/null) & watch=$!
  docker run --rm -i --network "$name" -e API_URL="http://$name-api:10000" -e USERS="$users" -e SECONDS="${SECONDS_PER_STAGE:-20}" grafana/k6 run --quiet --summary-export=/dev/stderr - <performance/load.js 2>"$out/$users.raw" >"$out/$users.txt" || failed=1
  sed -n '/^{/,/^}/{s/^}.*/}/;p}' "$out/$users.raw" >"$out/$users.json"; rm "$out/$users.raw"
  kill "$watch" 2>/dev/null; wait "$watch" 2>/dev/null || true
  node -e 'const m=JSON.parse(require("fs").readFileSync(process.argv[1])).metrics,r=n=>Math.round(n);const d=m["http_req_duration{kind:work}"]??m.http_req_duration;console.log(`${process.argv[2].padStart(4)} users: ${m.http_reqs.rate.toFixed(1)} requests/s, median ${r(d.med)} ms, p95 ${r(d["p(95)"])} ms, p99 ${r(d["p(99)"])} ms, failed ${m.checks.fails} of ${m.checks.passes+m.checks.fails}. Slowest by p95: ${Object.keys(m).filter(k=>/^[a-z_]+$/.test(k)&&m[k]["p(95)"]>0&&!/^(http|iteration|group)/.test(k)).map(k=>[k,r(m[k]["p(95)"])]).sort((a,b)=>b[1]-a[1]).slice(0,5).map(x=>x.join(" ")+" ms").join(", ")}`)' "$out/$users.json" "$users"
  # Docker counts 100% for each processor, and each container may use two. The busiest moment of the stage.
  awk -v u="$users" '{gsub(/%/, ""); for (i = 1; i <= 2; i++) { c = $(i * 2 - 1); m = $(i * 2); v = m + 0; if (m ~ /GiB/) v *= 1024; if (c + 0 > cpu[i]) cpu[i] = c + 0; if (v > mem[i]) mem[i] = v } if ($5 > con) con = $5} END {printf "            busiest: API %d%% CPU, %d MB; database %d%% CPU, %d MB; %d connections\n", cpu[1], mem[1], cpu[2], mem[2], con}' "$out/$users.use"
  now=$(db "SELECT xact_rollback || ' ' || deadlocks FROM pg_stat_database WHERE datname='load'"); echo "            queries over 500 ms: $(($(docker logs "$name-db" 2>&1 | grep -c 'duration:' || true) - slow)); transactions undone: $((${now% *} - ${rolled% *})); deadlocks: $((${now#* } - ${rolled#* }))"
done
# Everybody presses the same button in the same moment. performance/rush.js says who may win.
if [ -z "${NO_RUSH:-}" ]; then
  docker run --rm -i --network "$name" -e API_URL="http://$name-api:10000" -e USERS="${RUSH:-40}" grafana/k6 run --quiet --summary-export=/dev/stderr - <performance/rush.js 2>"$out/rush.raw" >"$out/rush.txt" || failed=1
  sed -n '/^{/,/^}/{s/^}.*/}/;p}' "$out/rush.raw" >"$out/rush.json"; grep -o 'level=error.*' "$out/rush.raw" | head -5 || true
  node -e 'const m=JSON.parse(require("fs").readFileSync(process.argv[1])).metrics,w=k=>m["won_"+k]?.count??0;console.log(process.argv[2]+" people at once: one bed "+w("bed")+" of 1, one reservation "+w("reservation")+" of 1, payments that fit "+w("payment")+" of 3, one payment resent: "+w("retry")+" answered, billing runs "+w("billing")+" of 1, stock uses that fit "+w("stock")+" of 5, server errors "+(m.server_errors?.count??0))' "$out/rush.json" "${RUSH:-40}"
  db 'SELECT $$After the rush: $$ || (SELECT count(*) FROM "Residents" WHERE "Name" LIKE $$Rush %$$ AND "Status" = $$Active$$) || $$ resident in the bed, $$ || (SELECT sum(p."Amount") FROM "Payments" p JOIN "Invoices" i ON i."Id" = p."InvoiceId" JOIN "Residents" r ON r."Id" = i."ResidentId" WHERE r."Name" = $$Payer$$) || $$ paid of 3000, $$ || (SELECT sum(p."Amount") FROM "Payments" p JOIN "Invoices" i ON i."Id" = p."InvoiceId" JOIN "Residents" r ON r."Id" = i."ResidentId" WHERE r."Name" = $$Again$$) || $$ recorded for the resent 700, $$ || (SELECT sum(b."Left") FROM "StockBatches" b JOIN "StockItems" s ON s."Id" = b."ItemId" WHERE s."Name" = $$Rush rice$$) || $$ kg of rice left$$'
fi
# The largest reports, one at a time: five calls each, in milliseconds.
token=$(ready api/auth/login -X POST -H 'Content-Type: application/json' -d '{"email":"load1@example.test","password":"LoadTest@12345"}' | node -pe 'JSON.parse(require("fs").readFileSync(0)).accessToken')
year=$(date -u +%Y); for path in "analytics?from=$((year - 1))-01-01&to=$((year - 1))-12-31&compare=previous" usage finance/overview; do
  printf '%s:' "${path%%\?*}"; for _ in 1 2 3 4 5; do docker run --rm --network "$name" curlimages/curl -s -o /dev/null -w ' %{http_code} %{time_total}s' -H "Authorization: Bearer $token" "http://$name-api:10000/api/$path"; done; echo
done
# The money still adds up after thousands of overlapping writes.
docker exec "$name-db" psql -U postgres -d load -tAc 'SELECT count(*) || $$ invoices paid beyond their amount$$ FROM (SELECT i."Id" FROM "Invoices" i JOIN "Payments" p ON p."InvoiceId" = i."Id" GROUP BY i."Id", i."Amount" HAVING sum(p."Amount") > i."Amount") x'
exit "$failed"
