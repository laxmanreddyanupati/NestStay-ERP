#!/usr/bin/env bash
# Builds once, then runs the backend tests in parallel groups. Each test has its own database.
# Usage: scripts/test-backend.sh [groups] [extra dotnet test filter]
set -euo pipefail
cd "$(dirname "$0")/.."
groups=${1:-6}
filter=${2:-}
out=$(mktemp -d)
[ "${SKIP_BUILD:-}" ] || dotnet build tests/NestStay.Tests -c Release -v quiet --nologo >"$out/build.log" 2>&1 || { grep -E "error" "$out/build.log" | sort -u | head -30; exit 1; }
# Theory cases are listed as "Name(args)"; group by method so every case runs exactly once.
dotnet test tests/NestStay.Tests -c Release --no-build --list-tests ${filter:+--filter "$filter"} 2>/dev/null | sed -n 's/^    \(Workflows\.[A-Za-z0-9_]*.*\)/\1/p' >"$out/cases"
sed 's/(.*//' "$out/cases" | sort -u >"$out/tests"
cases=$(wc -l <"$out/cases") total=$(wc -l <"$out/tests")
[ "$total" -gt 0 ] || { echo "No tests matched"; exit 1; }
# On PostgreSQL the migrations run once, into a database that every test then copies. Set NO_TEMPLATE=1 to migrate for each test instead.
if [ "${NESTSTAY_TEST_PROVIDER:-}" != SqlServer ] && [ -z "${NO_TEMPLATE:-}" ] && [ -z "${NESTSTAY_TEST_CONNECTION:-}" ]; then
  export NESTSTAY_TEST_TEMPLATE="neststay_template_$$"
  trap 'docker compose exec -T postgres-test psql -qU postgres -c "DROP DATABASE IF EXISTS \"$NESTSTAY_TEST_TEMPLATE\" WITH (FORCE)" >/dev/null 2>&1 || true' EXIT
  ASPNETCORE_ENVIRONMENT=Development Jwt__Key=only-used-to-start-the-migration-0123456789 Database__Provider=PostgreSQL ConnectionStrings__Default="Host=127.0.0.1;Port=55432;Username=postgres;Password=localtest;Database=$NESTSTAY_TEST_TEMPLATE" \
    dotnet src/NestStay.Api/bin/Release/net10.0/NestStay.Api.dll --migrate >"$out/template.log" 2>&1 || { echo "The migrations failed"; tail -n 15 "$out/template.log"; exit 1; }
fi
for ((i = 0; i < groups; i++)); do
  expression=$(awk -v n="$groups" -v i="$i" 'NR % n == i { printf "%sFullyQualifiedName=%s", (c++ ? "|" : ""), $0 }' "$out/tests")
  [ -n "$expression" ] && dotnet test tests/NestStay.Tests -c Release --no-build --filter "$expression" >"$out/$i.log" 2>&1 &
done
wait
grep -hE -A7 "^  Failed |^\s+\[FAIL\]" "$out"/[0-9]*.log | grep -vE "^\s+at (Microsoft|System|lambda|Xunit)|^--$" || true
read -r failed passed skipped < <(cat "$out"/[0-9]*.log | grep -oE "Failed: +[0-9]+, Passed: +[0-9]+, Skipped: +[0-9]+" | awk -F'[:,]' '{f+=$2; p+=$4; s+=$6} END {print f+0, p+0, s+0}')
echo "Passed $passed, failed $failed, skipped $skipped (of $cases listed cases in $total test methods)"
# A group that crashed prints no summary, so the cases must also add up.
if [ $((passed + failed + skipped)) -lt "$cases" ]; then
  echo "Some tests did not finish:"; for log in "$out"/[0-9]*.log; do grep -q "Passed: " "$log" || { echo "== $log"; tail -n 8 "$log"; }; done; exit 1
fi
[ "$failed" -eq 0 ]
