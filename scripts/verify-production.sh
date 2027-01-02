#!/usr/bin/env bash
# Runs docker-compose.prod.yml on this machine with made-up data and a self-signed certificate: release, HTTPS, headers,
# isolation, restart, encrypted backup, restore into a new database, upgrade and rollback. Removes everything it made.
# SKIP_BUILD=1 uses the images of the last run. KEEP=1 leaves it running at https://localhost for a browser check, and prints how to remove it.
set -euo pipefail
cd "$(dirname "$0")/.."
export MSYS_NO_PATHCONV=1 COMPOSE_PROJECT_NAME=neststay-prodtest
tmp=$(mktemp -d) passed=0 json='Content-Type: application/json' site=https://localhost
win() { cygpath -m "$1" 2>/dev/null || echo "$1"; }
export ENV_FILE="$(win "$tmp/env.production")"
compose() { RELEASE=${RELEASE:-t1} docker compose -f docker-compose.prod.yml --env-file "$ENV_FILE" --profile migrate --profile restore "$@"; }
finish() { if [ "${KEEP:-}" ]; then echo "Left running. Remove: docker compose -p $COMPOSE_PROJECT_NAME down -v"; return; fi; compose down -v --remove-orphans >/dev/null 2>&1 || true; }
trap finish EXIT
ok() { passed=$((passed + 1)); echo "  ok  $1 (${SECONDS}s)"; }
die() { echo "FAILED  $1"; compose logs --tail 15 api web 2>&1 | cut -c1-300; exit 1; }
field() { node -pe 'const v='"$1"'(JSON.parse(require("fs").readFileSync(0,"utf8")));v'; }
ask() { curl -4sk "$@"; }
code() { ask -o "$(win "$tmp/body")" -w '%{http_code}' "$@"; }

mkdir -p "$tmp/certs/live/localhost" "$tmp/acme" "$tmp/backups"
docker run --rm -v "$(win "$tmp/certs"):/c" --entrypoint sh alpine/openssl -c 'openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj /CN=localhost -addext subjectAltName=DNS:localhost -keyout /c/live/localhost/privkey.pem -out /c/live/localhost/fullchain.pem' 2>/dev/null
cat >"$tmp/env.production" <<SETTINGS
RELEASE=
SITE_DOMAIN=localhost
DATABASE_PASSWORD=<openssl rand -hex 32>
POSTGRES_ADMIN_PASSWORD=verifyadmin0123456789
JWT_KEY=verify-only-key-0123456789-abcdefghijkl
BACKUP_PASSPHRASE=verifypassphrase0123456789
BACKUP_FOLDER=$(win "$tmp/backups")
CERTIFICATES=$(win "$tmp/certs")
ACME_WEBROOT=$(win "$tmp/acme")
HTTP_BIND=127.0.0.1:${HTTP_PORT:-58080}
HTTPS_BIND=127.0.0.1:443
SETTINGS

echo "Release"
bash deploy/release.sh t1 >"$tmp/log" 2>&1 && die "accepted a placeholder"; grep -q DATABASE_PASSWORD "$tmp/log" && ! grep -q "openssl rand" "$tmp/log" || die "placeholder message"
sed -i 's/^DATABASE_PASSWORD=.*/DATABASE_PASSWORD=verifyapp0123456789/' "$tmp/env.production"
ok "a setting that still holds a placeholder stops the release, and its value is not printed"
bash deploy/release.sh t1 >"$tmp/log" 2>&1 || { tail -n 30 "$tmp/log"; die "release"; }
ok "builds, migrates once and starts: $(tail -n 1 "$tmp/log")"
[ "$(code $site/ready)$(code $site/health)$(code $site/api/residents)$(code $site/metrics)" = 200200401404 ] || die "addresses"
ok "the API answers behind Nginx, and metrics are not public"

echo "Safety"
curl -s -o "$(win "$tmp/body")" -w '%{http_code} %{redirect_url}' "http://127.0.0.1:${HTTP_PORT:-58080}/x" | grep -q '^308 https://localhost/x' || die "redirect"; ok "HTTP goes to HTTPS"
ask -D - -o "$(win "$tmp/body")" $site/ | tr -d '\r' >"$tmp/h"
for h in content-security-policy strict-transport-security x-content-type-options x-frame-options referrer-policy permissions-policy 'cache-control: no-cache'; do grep -qi "^$h" "$tmp/h" || die "missing $h"; done
grep -qi '^server: nginx$' "$tmp/h" || die "shows its version"
asset=$(grep -oE '/assets/[^"]+\.js' "$tmp/body" | head -n 1); ask -D - -o "$(win "$tmp/js")" "$site$asset" | grep -qi immutable || die "asset caching"; [ "$(code $site/assets/old.js)" = 404 ] || die "a missing file returns the page"
ok "security headers are set, the page is always checked and its files are cached"
ask -H 'Host: app.example.test' -D - -o "$(win "$tmp/body")" $site/api/auth/otp/status | tr -d '\r' >"$tmp/h"; [ "$(grep -ci '^strict-transport-security' "$tmp/h")" = 1 ] && [ "$(grep -ci '^x-content-type-options' "$tmp/h")" = 1 ] || die "API headers"; ok "the API sends its own headers once"
inspect() { docker inspect -f "$2" "$(compose ps -q "$1")"; }
[ "$(docker port "$(compose ps -q db)" | wc -l)$(docker port "$(compose ps -q api)" | wc -l)" = 00 ] || die "published ports"
[ "$(docker network inspect -f '{{.Internal}}' ${COMPOSE_PROJECT_NAME}_inside)" = true ] || die "database network"; ok "only Nginx can be reached, and the database has no way out"
[ "$(compose exec -T api id -u)" = 1654 ] && [ "$(inspect api '{{.HostConfig.ReadonlyRootfs}} {{.HostConfig.Memory}} {{.HostConfig.RestartPolicy.Name}} {{index .HostConfig.LogConfig.Config "max-size"}}')" = "true 1073741824 unless-stopped 10m" ] || die "container settings"
[ "$(compose exec -T db psql -U postgres -tAc "SELECT rolsuper FROM pg_roles WHERE rolname='neststay_app'")" = f ] || die "app role"; [ "$(compose exec -T db psql -U postgres -tAc 'SHOW jit')" = off ] || die jit
ok "the app is not root, cannot change its own files, has limits, and is not a database administrator"
for bad in Otp__Provider=Mock Jwt__Key=short Storage__Persistent=false; do compose run --rm --no-deps -e $bad api >/dev/null 2>&1 && die "accepted $bad"; done; ok "refuses mock sign-in codes, a weak key and a disk nobody called persistent"

compose exec -T web nginx -s reload >/dev/null 2>&1 && sleep 1 && [ "$(code $site/ready)" = 200 ] || die "reload"; ok "Nginx loads a renewed certificate without a stop"

echo "Data"
who='"email":"owner@example.test","password":"Verify@123456"'
ask -f $site/api/auth/signup -H "$json" -d "{\"name\":\"O\",\"workspace\":\"W\",$who}" >/dev/null || die signup
ask $site/api/auth/login -H "$json" -d "{$who}" >"$tmp/s"; token=$(field '(s=>s.accessToken)' <"$tmp/s"); as() { ask -H "Authorization: Bearer $token" "$@"; }
property=$(as $site/api/properties -H "$json" -d '{"name":"Court","location":"City","gender":"Men"}' | field '(x=>x.id)')
room=$(as $site/api/rooms -H "$json" -d "{\"propertyId\":$property,\"number\":\"1\",\"floor\":1,\"capacity\":3,\"rent\":5000,\"isAc\":false}" | field '(x=>x.id)')
resident=$(as $site/api/residents -H "$json" -d "{\"name\":\"Asha\",\"phone\":\"9\",\"roomId\":$room,\"bed\":1,\"joinedOn\":\"$(date -u +%F)\",\"deposit\":2000}" | field '(x=>x.id)')
printf '%%PDF-1.7\n%s' "$(head -c 2000 /dev/urandom | base64)" >"$tmp/id.pdf"
document=$(as "$site/api/resident-documents/resident/$resident" -F "file=@$(win "$tmp/id.pdf");type=application/pdf" -F documentType=Identity | field '(x=>x.id)')
head -c 13000000 /dev/zero >"$tmp/big"; [ "$(as -o "$(win "$tmp/body")" -w '%{http_code}' "$site/api/resident-documents/resident/$resident" -F "file=@$(win "$tmp/big")" -F documentType=Identity)" = 413 ] || die "size limit"; ok "records and files are saved, and a file that is too large is refused"
same() { as $site/api/resident-documents/$document/download | cmp -s - "$tmp/id.pdf" && as $site/api/residents | grep -q Asha; }
answers() { for _ in $(seq 1 90); do [ "$(code $site/ready)" = 200 ] && return; sleep 0.5; done; die "did not come back"; }
compose exec -T api bash -c 'kill -9 1' 2>/dev/null || true; docker kill -s KILL "$(compose ps -q api)" >/dev/null 2>&1 || true
# Docker does not restart what a person kills, so the process is ended from inside by making it crash.
compose up -d --no-build api >/dev/null 2>&1; answers; same || die "data after a stop"; ok "nothing is lost when the API is killed"

echo "Backup, restore, upgrade and rollback"
compose run --rm --no-deps backup now >"$tmp/log" 2>&1 || { cat "$tmp/log"; die backup; }
name=$(ls "$tmp/backups" | tail -n 1); head -c 8 "$tmp/backups/$name/database.dump.enc" | grep -q Salted__ || die "not encrypted"; grep -rqa "PGDMP\|verifyapp" "$tmp/backups/$name" && die "readable backup"
[ "$(ls "$tmp/backups/$name" | wc -l)" = 4 ] || die "backup contents"; compose exec -T api cat /status/last-backup | grep -q "^$(date -u +%Y-%m)" || die status
ok "the backup holds the database, files and settings, encrypted, and the app knows its time"
as -X PATCH $site/api/admin/properties/$property -H "$json" -d '{"name":"Changed later","location":"City","gender":"Men"}' >/dev/null
compose run --rm --no-deps restore "$name" back1 >"$tmp/log" 2>&1 || { cat "$tmp/log"; die restore; }
compose run --rm --no-deps restore "$name" back1 >"$tmp/log" 2>&1 && die "restored over something"; grep -q "Nothing was changed" "$tmp/log" || die "restore message"
compose run --rm --no-deps -e BACKUP_PASSPHRASE=wrong restore "$name" back2 >/dev/null 2>&1 && die "opened with a wrong passphrase"
ok "it restores into a new database and folder, never over another, and only with its passphrase"
printf 'FILES_FOLDER=back1\n' >>"$tmp/env.production"; grep -q '^DATABASE_NAME' "$tmp/env.production" || echo DATABASE_NAME=back1 >>"$tmp/env.production"
compose up -d --no-build api >/dev/null 2>&1; answers; same || die "restored data"; as $site/api/properties | grep -q '"Court"' || die "restored state"; ok "the app runs on the restored copy, with the same session and files"
for image in api web backup; do docker tag neststay-$image:t1 neststay-$image:t2; done
SKIP_BUILD=1 bash deploy/release.sh t2 >"$tmp/log" 2>&1 || { tail -n 30 "$tmp/log"; die upgrade; }
[ "$(ls "$tmp/backups" | wc -l)" -ge 2 ] && inspect api '{{.Config.Image}}' | grep -q :t2 && same || die "after upgrade"; ok "an upgrade makes a backup first and keeps the data"
bash deploy/release.sh t1 --rollback >"$tmp/log" 2>&1 || { tail -n 30 "$tmp/log"; die rollback; }; inspect api '{{.Config.Image}}' | grep -q :t1 && same || die "after rollback"; ok "the previous version starts again with the same data"
for m in 01 02 03; do for d in 01 15; do mkdir "$tmp/backups/neststay-2026${m}${d}T000000Z"; done; done; mkdir "$tmp/backups/not-ours"
compose run --rm --no-deps -e BACKUP_KEEP=1 -e BACKUP_KEEP_MONTHS=3 backup tidy >/dev/null 2>&1; ls "$tmp/backups" | tr '\n' ' ' >"$tmp/kept"; grep -q "20260315" "$tmp/kept" && grep -q "20260215" "$tmp/kept" && grep -q not-ours "$tmp/kept" && ! grep -qE "20260101|20260115|20260201|20260301" "$tmp/kept" || die "kept $(cat "$tmp/kept")"; ok "old backups are thinned to the chosen number, and nothing else is removed"
code $site/api/public/registration?secret=abc123 >/dev/null; compose logs web 2>/dev/null | grep -qE "secret=|/api/" && die "addresses in the log"; ok "Nginx does not log addresses, which can hold a private link"
echo "$passed checks passed"
