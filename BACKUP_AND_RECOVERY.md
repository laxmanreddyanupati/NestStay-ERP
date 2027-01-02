# Backup and recovery

For the installation in [DEPLOYMENT_GUIDE.md](DEPLOYMENT_GUIDE.md). In the commands, `$C` stands for:

```bash
cd /opt/neststay; C="sudo docker compose -f docker-compose.prod.yml --env-file .env.production"
```

`scripts/verify-production.sh` makes a backup, restores it, starts the app on the copy and compares a stored file, all with made-up data. No backup of your real database has been made or restored by these scripts yet.

## What is saved

Every night at `BACKUP_AT` (20:30 UTC, 02:00 in India), and before every update, `backup` writes a folder to `BACKUP_FOLDER`:

| File | Holds |
|---|---|
| `database.dump.enc` | Everything in the database |
| `files.tar.gz.enc` | Documents, photos and receipts, when `STORAGE_PROVIDER=Local` |
| `settings.env.enc` | `.env.production` |
| `SHA256SUMS` | Shows whether a file was damaged |

The files are encrypted with `BACKUP_PASSPHRASE`. **Keep the passphrase somewhere other than this server.** Nobody can open a backup without it.

The newest 14 backups stay, and so does the newest one of each of the last 12 months. Change this with `BACKUP_KEEP` and `BACKUP_KEEP_MONTHS`. Old backups are counted, not aged: if backups ever stop, none are removed.

With S3 storage, the bucket is not in the backup. Turn on versioning there and copy it to a second place.

### Copy it to another place

A backup on the same server is lost with the server. Copy the folder every night, for example:

```bash
# sudo crontab -e       21:30 UTC, an hour after the backup
30 21 * * * rclone copy /var/backups/neststay <remote>:neststay-backups --immutable
```

Give that key permission to add files but not to delete them. This step is yours to set up: NestStay does not know your storage account.

## Targets

These are proposals. Agree on them with the business, then test whether you meet them.

| | Proposed | Depends on |
|---|---|---|
| Most data you could lose (RPO) | 24 hours | The nightly backup. For less, run `backup now` more often or use PostgreSQL point-in-time recovery |
| Time to be back (RTO) | 4 hours on a new server, 1 hour on the same one | A prepared server, the passphrase at hand, and someone who has practised |

## Make a backup now

```bash
$C run --rm backup now
```

Platform > System health shows the time of the last good backup, and a warning after 26 hours.

## Restore

A restore **never replaces anything**. It fills a new database and a new folder, and you then switch the app to them.

```bash
$C run --rm restore                                   # lists the backups
$C stop web api
$C run --rm backup now                                # keeps what is there now, even if it is damaged
$C run --rm restore neststay-20270102T203000Z restored_0102
```

Set `DATABASE_NAME=restored_0102` and `FILES_FOLDER=restored_0102` in `.env.production`, then:

```bash
$C up -d && curl https://<app.example.com>/ready
```

To go back to the earlier data, change the two settings again. Keep the old database until you are sure, then remove it with `$C exec db dropdb -U postgres <old name>`.

What people entered after the backup is not in the restored copy. Compare the last receipts with your bank, and tell your staff which hours to enter again. Payments confirmed by Razorpay appear in Razorpay's dashboard.

## What to do when

| This happened | Do this |
|---|---|
| The new version has a fault | `deploy/release.sh <old version> --rollback`. Do not restore: you would lose data |
| A migration failed | The app is stopped and the old version can be started with `--rollback`. Send the message to a developer |
| A migration finished but the data is wrong | Restore the backup that `release.sh` made just before it, then start the old version |
| Someone deleted or changed records by mistake | Most things are archived, not deleted. Check the record and the audit log first. Otherwise restore a copy under a new name and read the old values there |
| The disk is full | Free space first. Then `$C up -d` |
| The server is lost | See below |
| A password or key was exposed | Change it at the provider and in `.env.production`, then `$C up -d api`. For `DATABASE_PASSWORD`, also run `ALTER ROLE neststay_app PASSWORD '…'` |

### A new server

1. Follow steps 1 to 3 and the download in step 4 of [DEPLOYMENT_GUIDE.md](DEPLOYMENT_GUIDE.md).
2. Copy the newest backup folder to `/var/backups/neststay`.
3. Get the settings back:

   ```bash
   read -rs BACKUP_PASSPHRASE && export BACKUP_PASSPHRASE
   openssl enc -d -aes-256-cbc -pbkdf2 -iter 600000 -pass env:BACKUP_PASSPHRASE -in settings.env.enc > .env.production && chmod 600 .env.production
   ```
4. Run `deploy/release.sh <the same version>`. It starts with an empty database.
5. Restore as above, switch the two settings, and change DNS.

## After going back to version 6

Version 6 does not note which property money belongs to. If you go back to it from version 7 and later update again, run this once after the update:

```bash
$C exec -T db psql -U postgres -d <DATABASE_NAME> < deploy/after-rollback.sql
```

It fills in only what is missing, and can be run twice.

## Practise

Once a month, restore the newest backup under a new name, start it on a test server and open a resident, a receipt and a document. Write down how long it took. A backup that has never been restored is only a hope.

## Render and Neon

These scripts are for your own server. Neon keeps a history for a limited time, which depends on your plan. Also make your own copy every week, and before every release:

```bash
pg_dump -Fc "<connection URL>" | openssl enc -aes-256-cbc -pbkdf2 -iter 600000 -salt -pass env:BACKUP_PASSPHRASE > neststay.dump.enc
```

Never keep a readable copy in the project folder, and least of all in a folder that OneDrive or another service copies.
