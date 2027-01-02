#!/bin/sh
# backup.sh now        makes one backup
# backup.sh nightly    makes one every day at BACKUP_AT (UTC), and at once when the last one is more than a day old
set -eu
set -o pipefail
umask 077
seal() { openssl enc -aes-256-cbc -pbkdf2 -iter 600000 -salt -pass env:BACKUP_PASSPHRASE; }

once() {
  name=neststay-$(date -u +%Y%m%dT%H%M%SZ) part=/backups/.$name
  # Left by a backup that was interrupted. It was never complete.
  rm -rf /backups/.neststay-*
  mkdir -p "$part"
  # The database first: a file added meanwhile is then an extra file, not a missing one.
  pg_dump -Fc "$DATABASE_NAME" >/tmp/database.dump
  pg_restore --list /tmp/database.dump >/dev/null
  seal </tmp/database.dump >"$part/database.dump.enc"
  rm -f /tmp/database.dump
  if [ -d "/data/$FILES_FOLDER" ]; then tar -C "/data/$FILES_FOLDER" -czf - . | seal >"$part/files.tar.gz.enc"; fi
  if [ -f /config/env.production ]; then seal </config/env.production >"$part/settings.env.enc"; fi
  (cd "$part" && sha256sum ./*.enc >SHA256SUMS)
  mv "$part" "/backups/$name"
  date -u +%Y-%m-%dT%H:%M:%SZ >/status/last-backup.new; chmod 644 /status/last-backup.new; mv /status/last-backup.new /status/last-backup
  echo "Backup $name: $(du -sh "/backups/$name" | cut -f1)"
  tidy
}

# Keeps the newest BACKUP_KEEP and the newest of each of the last BACKUP_KEEP_MONTHS months. It counts backups and not days,
# so if backups ever stop, the old ones stay. It removes only folders with the exact name it gives them.
tidy() {
  ls -1 /backups | grep -E '^neststay-[0-9]{8}T[0-9]{6}Z$' | sort -r |
    awk -v newest="$BACKUP_KEEP" -v months="$BACKUP_KEEP_MONTHS" '{ m = substr($0, 10, 6); keep = NR <= newest; if (!(m in seen)) { seen[m] = 1; if (++n <= months) keep = 1 } if (!keep) print }' |
    while read -r old; do rm -rf "/backups/$old"; echo "Removed old backup $old"; done
}

seconds() { echo "$1" | awk -F: '{ print $1 * 3600 + $2 * 60 + $3 }'; }
case ${1:-now} in
  now) once ;;
  tidy) tidy ;;
  nightly)
    trap 'exit 0' TERM INT
    [ -n "$(find /status/last-backup -mmin -1500 2>/dev/null)" ] || once || echo "BACKUP FAILED"
    while :; do
      wait=$(( ($(seconds "$BACKUP_AT:00") - $(seconds "$(date -u +%H:%M:%S)") + 86400) % 86400 ))
      sleep $((wait + 1)) & wait $!
      # A failure is shown under System health, because the time of the last good backup stops moving.
      ( once ) || echo "BACKUP FAILED"
    done ;;
  *) echo "Use now, tidy or nightly"; exit 2 ;;
esac
