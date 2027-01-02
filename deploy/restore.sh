#!/bin/sh
# restore.sh <backup name> <new name>
# Puts the database into a new database and the files into a new folder of that name. Stops if either exists.
set -eu
set -o pipefail
umask 077
[ $# = 2 ] || { echo "Usage: restore <backup name> <new name>. Backups:"; ls -1 /backups | grep '^neststay-' || true; exit 2; }
from=/backups/$1 to=$2
echo "$to" | grep -qE '^[a-z][a-z0-9_]{0,40}$' || { echo "Use small letters, numbers and _ for the new name."; exit 2; }
[ -d "$from" ] || { echo "There is no backup called $1."; exit 1; }
[ ! -e "/data/$to" ] || { echo "The folder $to exists already. Nothing was changed."; exit 1; }
[ "$(psql -d postgres -tAc "SELECT count(*) FROM pg_database WHERE datname = '$to'")" = 0 ] || { echo "The database $to exists already. Nothing was changed."; exit 1; }
(cd "$from" && sha256sum -c SHA256SUMS >/dev/null) || { echo "The backup is damaged."; exit 1; }
open() { openssl enc -d -aes-256-cbc -pbkdf2 -iter 600000 -pass env:BACKUP_PASSPHRASE -in "$1"; }

open "$from/database.dump.enc" >/tmp/database.dump || { echo "The passphrase does not open this backup."; exit 1; }
createdb -O "$APP_ROLE" "$to"
psql -q -d postgres -c "REVOKE CONNECT ON DATABASE \"$to\" FROM PUBLIC"
pg_restore -d "$to" --no-owner --no-privileges --role="$APP_ROLE" --exit-on-error /tmp/database.dump
rm -f /tmp/database.dump
if [ -f "$from/files.tar.gz.enc" ]; then
  mkdir "/data/$to"
  open "$from/files.tar.gz.enc" | tar -C "/data/$to" -xzf -
  chown -R 1654:1654 "/data/$to"
fi
echo "Restored $1. To use it, set DATABASE_NAME=$to and FILES_FOLDER=$to, then start the app again."
