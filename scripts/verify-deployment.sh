#!/usr/bin/env bash
# Checks the production image end to end with made-up data: migration guard, startup, hardening, file persistence,
# and that a backup restores into a working system. Everything it creates is removed afterwards.
set -euo pipefail
cd "$(dirname "$0")/.."
export MSYS_NO_PATHCONV=1
null=/dev/null; command -v cygpath >/dev/null && null=NUL
n=neststay-verify tmp=$(mktemp -d) port=58081 api=http://127.0.0.1:58081/api json='Content-Type: application/json' passed=0
# A dotted name is treated as a hosted database, which is what the guard protects.
db=db.hosted.test
finish() { docker rm -f $n-api $n-db >/dev/null 2>&1 || true; docker volume rm $n-files >/dev/null 2>&1 || true; docker network rm $n >/dev/null 2>&1 || true; }
trap finish EXIT; finish
ok() { passed=$((passed + 1)); echo "  ok  $1"; }
die() { echo "FAILED  $1"; docker logs --tail 15 $n-api 2>&1 | cut -c1-400; exit 1; }
sql() { docker exec -i $n-db psql -qU postgres -d "$1" -v ON_ERROR_STOP=1 -tAc "$2"; }
field() { node -pe 'const v='"$1"'(JSON.parse(require("fs").readFileSync(0,"utf8")));v'; }
settings=(-e Database__Provider=PostgreSQL -e Jwt__Key=verify-only-key-0123456789-abcdefghijkl -e Cors__AllowedOrigin=https://app.example.test -e Automation__Enabled=false -e Storage__Provider=Local -e Storage__LocalRoot=/data -e Storage__Persistent=true)
connect() { echo "ConnectionStrings__Default=Host=$db;Database=$1;Username=postgres;Password=verify"; }
start() { docker rm -f $n-api >/dev/null 2>&1 || true; docker run -d --name $n-api --network $n -p 127.0.0.1:$port:10000 -v $n-files:/data "${settings[@]}" -e "$(connect "$1")" neststay-api:local >/dev/null; for _ in $(seq 1 60); do curl -sf -m 1 http://127.0.0.1:$port/ready >/dev/null && return; sleep 0.3; done; die "API did not become ready"; }
as() { curl -s -H "Authorization: Bearer $token" "$@"; }

[ "${SKIP_BUILD:-}" ] || docker build -q -f src/NestStay.Api/Dockerfile -t neststay-api:local . >/dev/null
docker network create $n >/dev/null
docker volume create $n-files >/dev/null; docker run --rm -v $n-files:/data alpine chown 1654 /data
docker run -d --name $n-db --network $n --network-alias $db -e POSTGRES_PASSWORD=verify -e POSTGRES_DB=live postgres:17-alpine >/dev/null
for _ in $(seq 1 60); do docker exec $n-db psql -U postgres -d live -c 'select 1' >/dev/null 2>&1 && break; sleep 0.3; done

echo "Migrations"
docker run --rm --network $n "${settings[@]}" -e "$(connect live)" neststay-api:local >"$tmp/refused" 2>&1 && die "started with pending migrations"
grep -q "nothing was changed" "$tmp/refused" || die "no explanation for pending migrations"
[ "$(sql live "SELECT count(*) FROM information_schema.tables WHERE table_schema='public'")" = 0 ] || die "a refused start changed the database"
ok "refuses to start, and changes nothing, when a hosted database has pending migrations"
docker run --rm --network $n "${settings[@]}" -e "$(connect live)" neststay-api:local --migrate >"$tmp/refused" 2>&1 && die "--migrate changed a hosted database without permission"
grep -q "nothing was changed" "$tmp/refused" || die "no explanation from --migrate"
[ "$(sql live "SELECT count(*) FROM information_schema.tables WHERE table_schema='public'")" = 0 ] || die "a refused --migrate changed the database"
docker run --rm --network $n "${settings[@]}" -e "$(connect live)" -e Database__AutoMigrate=true neststay-api:local --migrate >/dev/null 2>&1 || die "--migrate"
ok "--migrate needs Database__AutoMigrate=true for a hosted database, then applies $(sql live 'SELECT count(*) FROM "__EFMigrationsHistory"') migrations and exits"
for bad in Otp__Provider=Mock Storage__Provider=Nowhere Storage__Persistent=false Jwt__Key=short; do docker run --rm --network $n "${settings[@]}" -e "$(connect live)" -e $bad neststay-api:local >/dev/null 2>&1 && die "accepted $bad"; done
ok "refuses mock OTP, unknown storage, a disk nobody called persistent, and a weak signing key"

echo "Running image"
start live
[ "$(docker exec $n-api id -u)" != 0 ] || die "runs as root"; ok "runs without root"
[ "$(sql live 'SELECT count(*) FROM "AspNetUsers"')" = 0 ] || die "created demo accounts"; ok "creates no demo accounts"
code() { curl -s -o $null -w '%{http_code}' "$@"; }
[ "$(code http://127.0.0.1:$port/swagger/index.html)$(code http://127.0.0.1:$port/metrics)$(code $api/residents)" = 401401401 ] || die "private pages: $(code http://127.0.0.1:$port/swagger/index.html) $(code http://127.0.0.1:$port/metrics) $(code $api/residents)"; ok "API docs, metrics and data need sign-in"
curl -s -D - -o $null -H 'Origin: https://evil.example' $api/auth/otp/status | tr -d '\r' >"$tmp/headers"
grep -qi '^x-content-type-options: nosniff' "$tmp/headers" && grep -qi '^x-frame-options: DENY' "$tmp/headers" && ! grep -qi 'access-control-allow-origin' "$tmp/headers" || die "headers"; ok "security headers present, other origins refused"

echo "Data and files"
email=owner@example.test pass=Verify@123456
curl -sf $api/auth/signup -H "$json" -d "{\"name\":\"O\",\"workspace\":\"W\",\"email\":\"$email\",\"password\":\"$pass\"}"
login() { curl -sf $api/auth/login -H "$json" -d "{\"email\":\"$email\",\"password\":\"$pass\"}"; }
login >"$tmp/session"; token=$(field '(s=>s.accessToken)' <"$tmp/session"); refresh=$(field '(s=>s.refreshToken)' <"$tmp/session")
property=$(as $api/properties -H "$json" -d '{"name":"Court","location":"City","gender":"Men"}' | field '(x=>x.id)')
room=$(as $api/rooms -H "$json" -d "{\"propertyId\":$property,\"number\":\"1\",\"floor\":1,\"capacity\":3,\"rent\":5000,\"isAc\":false}" | field '(x=>x.id)')
resident=$(as $api/residents -H "$json" -d "{\"name\":\"Asha\",\"phone\":\"9\",\"roomId\":$room,\"bed\":1,\"joinedOn\":\"$(date -u +%F)\",\"deposit\":2000}" | field '(x=>x.id)')
invoice=$(as $api/invoices | field '(x=>x[0].id)')
payment=$(as $api/payments -H "$json" -d "{\"invoiceId\":$invoice,\"amount\":1200,\"method\":\"UPI\",\"paidOn\":\"$(date -u +%F)\"}" | field '(x=>x.id)')
printf '%%PDF-1.7\n%s' "$(head -c 3000 /dev/urandom | base64)" >"$tmp/id.pdf"
document=$(as "$api/resident-documents/resident/$resident" -F "file=@$(cygpath -m "$tmp/id.pdf" 2>/dev/null || echo "$tmp/id.pdf");type=application/pdf" -F documentType=Identity | field '(x=>x.id)')
as $api/payments/$payment/receipt >"$tmp/receipt.pdf"
as $api/imports/templates/residents >"$tmp/template.xlsx"; [ "$(head -c 2 "$tmp/template.xlsx")" = PK ] || die "Excel template"; ok "Excel templates work in the image, which has no fonts installed"
slug=verify-court; as -X PUT $api/properties/$property/profile -H "$json" -d "{\"description\":\"Home\",\"phone\":\"9876543210\",\"city\":\"City\",\"slug\":\"$slug\",\"isPublished\":true}" >/dev/null
curl -s $api/public/stays/$slug | grep -q '"available":2' || die "public page"; curl -s $api/public/stays/$slug | grep -q Asha && die "public page names a resident"; ok "a published page is public and names nobody"
docker logs $n-api >"$tmp/log" 2>&1; grep '"Route"' "$tmp/log" | tail -n 1 | node -e 'const l=JSON.parse(require("fs").readFileSync(0));if(!l.State.Route||!l.State.CorrelationId)process.exit(1)' || die "logs are not structured"
grep -qE "$pass|Asha|$email|$slug" "$tmp/log" && die "logs contain personal data or a raw path"; ok "logs are JSON with correlation ids, and no personal data or raw paths"
start live
as $api/resident-documents/$document/download | cmp -s - "$tmp/id.pdf" || die "file lost on restart"; ok "files survive replacing the container"

echo "Backup and restore"
docker exec $n-db pg_dump -U postgres -Fc live >"$tmp/live.dump"
docker exec $n-db createdb -U postgres restored
docker exec -i $n-db pg_restore -U postgres -d restored --exit-on-error <"$tmp/live.dump" || die "restore"
sums() { docker exec -i $n-db psql -qU postgres -d "$1" -tA <<'SQL'
SELECT format('SELECT %L, count(*), md5(coalesce(string_agg(t::text, %L ORDER BY t::text), %L)) FROM %I t', tablename, '|', '', tablename) FROM pg_tables WHERE schemaname = 'public' ORDER BY tablename \gexec
SQL
}
sums live >"$tmp/a"; sums restored >"$tmp/b"; cmp -s "$tmp/a" "$tmp/b" || die "restored data differs"
ok "all $(wc -l <"$tmp/a") tables restore with identical contents ($(stat -c %s "$tmp/live.dump") byte backup)"
diff <(docker exec $n-db pg_dump -U postgres -s live | grep -vE '^\\(un)?restrict') <(docker exec $n-db pg_dump -U postgres -s restored | grep -vE '^\\(un)?restrict') >/dev/null || die "restored schema differs"; ok "indexes and constraints restore identically"
start restored
token=$(curl -sf $api/auth/refresh -H "$json" -d "{\"refreshToken\":\"$refresh\"}" | field '(s=>s.accessToken)') || die "session"; ok "an existing sign-in continues on the restored system"
as $api/resident-documents/$document/download | cmp -s - "$tmp/id.pdf" && as $api/payments/$payment/receipt | cmp -s - "$tmp/receipt.pdf" || die "restored files differ"; ok "documents and receipts open with identical contents"
[ "$(as $api/invoices | field '(x=>x[0].balance)')" = 3800 ] || die "balance"
[ "$(as $api/residents/$resident/profile | field '(x=>x.stays.length+x.stays[0].room)')" = 11 ] || die "stay history"; ok "stay history survives a restore"
again=$(as $api/payments -H "$json" -d "{\"invoiceId\":$invoice,\"amount\":3800,\"method\":\"Cash\",\"paidOn\":\"$(date -u +%F)\"}" | field '(x=>x.id)'); [ "$again" -gt "$payment" ] || die "new records"; ok "balances are right and new records can be added"
echo "$passed checks passed"
