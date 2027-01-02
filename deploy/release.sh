#!/usr/bin/env bash
# deploy/release.sh <version>              build, back up, migrate, start and check
# deploy/release.sh <version> --rollback   start images that were built before. The database stays as it is
# The app is offline between the backup and the start, usually for under a minute.
set -euo pipefail
cd "$(dirname "$0")/.."
version=${1:?Give a version, for example 1.0.0}; mode=${2:-}
export ENV_FILE=${ENV_FILE:-.env.production}
[ -f "$ENV_FILE" ] || { echo "Copy deploy/env.production.example to $ENV_FILE and fill it in."; exit 1; }
if grep -nE '^[A-Za-z_]+=.*(<|CHANGE_ME)' "$ENV_FILE" | cut -d= -f1; then echo "These settings in $ENV_FILE still hold a placeholder."; exit 1; fi
before=$(sed -n 's/^RELEASE=//p' "$ENV_FILE")
# The value given here wins over the file, which is changed only after the new version answers.
export RELEASE=$version
run() { docker compose -f docker-compose.prod.yml --env-file "$ENV_FILE" "$@"; }
if [ "$mode" = --rollback ]; then
  for image in api web backup; do docker image inspect "neststay-$image:$version" >/dev/null 2>&1 || { echo "neststay-$image:$version is not on this server."; exit 1; }; done
else
  # Set SKIP_BUILD=1 when the images were built elsewhere and loaded onto this server.
  [ -n "${SKIP_BUILD:-}" ] || run build api web backup
  if [ -n "$(run ps -q db 2>/dev/null)" ] && [ -z "${SKIP_BACKUP:-}" ]; then
    run stop web api
    run run --rm --no-deps backup now
  fi
  run run --rm migrate || { echo "The migration failed. Nothing newer was started. See BACKUP_AND_RECOVERY.md before trying again."; exit 1; }
fi
run up -d --no-build --remove-orphans --wait --wait-timeout 180 || { echo "The new version did not become healthy:"; run logs --tail 30 api; echo "To go back: deploy/release.sh ${before:-<previous version>} --rollback"; exit 1; }
if [ -n "$before" ]; then sed -i "s/^RELEASE=.*/RELEASE=$version/" "$ENV_FILE"; else echo "RELEASE=$version" >>"$ENV_FILE"; fi
echo "NestStay $version is running.${before:+ To go back: deploy/release.sh $before --rollback}"
