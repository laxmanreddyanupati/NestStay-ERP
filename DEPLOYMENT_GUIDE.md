# Deployment guide

How to run NestStay on your own Linux server, and how to release a new version there or on Render.

`scripts/verify-production.sh` runs everything in "Install" to "Update and go back" on one computer with made-up data. The steps that need a real server, domain or certificate have not been run: firewall, DNS, Let's Encrypt and the move from Neon.

## What you get

| Container | Job | Can be reached from |
|---|---|---|
| `web` | Nginx: HTTPS, the app's files, and the way to the API | The internet, ports 80 and 443 |
| `api` | The API and all scheduled work | `web` only |
| `db` | PostgreSQL 17 | `api` and `backup` only. It has no internet access |
| `backup` | An encrypted copy every night | Nobody |
| `migrate`, `restore` | Run once when you ask, then stop | Nobody |

All of them restart after a failure or a reboot, have memory limits and keep at most 50 MB of logs each. The API runs without root rights and cannot change its own files.

## Before you start

| Need | Recommended |
|---|---|
| Server | Ubuntu 24.04 or Debian 12, 2 processors, 4 GB memory, 40 GB disk |
| Software | Docker Engine 26 or later with the Compose plugin, Git, Certbot |
| Domain | One name for the app, such as `app.example.com`. The API uses the same name |
| A place outside this server | For copies of the backups and of two secrets |

Run **one** API container. Sign-in limits, request counts and the 30-second plan cache are kept in its memory.

## Install

Replace every value in `<…>`.

**1. Firewall.** Allow only SSH, HTTP and HTTPS.

```bash
sudo ufw allow OpenSSH && sudo ufw allow 80/tcp && sudo ufw allow 443/tcp && sudo ufw enable
```

Docker opens its published ports without asking `ufw`. Only `web` publishes ports here, so keep it that way.

**2. DNS.** Add an `A` record from `<app.example.com>` to the server's address. Add an `AAAA` record only if the server answers on IPv6.

**3. Certificate.** Nothing may be using port 80 yet.

```bash
sudo mkdir -p /var/www/certbot
sudo certbot certonly --standalone -d <app.example.com>
```

**4. Code and settings.**

```bash
sudo mkdir -p /opt/neststay /var/backups/neststay && sudo chown "$USER" /opt/neststay
git clone <repository> /opt/neststay && cd /opt/neststay
cp deploy/env.production.example .env.production && chmod 600 .env.production
nano .env.production
```

Use a different `openssl rand -hex 32` for each password. **Copy `BACKUP_PASSPHRASE` and `JWT_KEY` to a password manager now.** Without the first, no backup can be opened. Without the second, stored payment keys cannot be read.

**5. Start.** This builds the images, creates the tables and waits until the app is healthy.

```bash
sudo bash deploy/release.sh 7.0.0
```

**6. First platform administrator.** Put `PlatformAdmin__Email` and `PlatformAdmin__Password` in `.env.production`, then run:

```bash
sudo docker compose -f docker-compose.prod.yml --env-file .env.production up -d api
```

Sign in, change the password and turn on two-step verification, which the platform pages require. Then remove both lines and run the command again.

**7. Certificate renewal.** Certbot renews by itself. From now on it must use the running Nginx, which has to load the new file:

```bash
sudo certbot certonly --webroot -w /var/www/certbot -d <app.example.com> --force-renewal \
  --deploy-hook "docker compose -f /opt/neststay/docker-compose.prod.yml --env-file /opt/neststay/.env.production exec -T web nginx -s reload"
sudo certbot renew --dry-run
```

**8. Check.**

| Check | Expect |
|---|---|
| `curl https://<app.example.com>/ready` | 200. The API reaches its database |
| `curl -I http://<app.example.com>` | 308 to HTTPS |
| `curl -I https://<app.example.com>/metrics` | 404. Figures are not public |
| `docker compose … ps` | `db`, `api` and `web` are healthy |
| Platform > System health, next day | A backup less than 26 hours old |
| Wrong password from your phone, then Platform > Audit | Your phone's address, not Nginx's |

The last check matters for sign-in limits. The API trusts one proxy in front of it. If you put another one, such as Cloudflare, in front of Nginx, every visitor appears to have the same address. Ask a developer to set that up first.

## Settings

Everything is in `.env.production`. Run `docker compose … up -d api` after a change. Run `release.sh` instead if you changed `SITE_DOMAIN` or `VITE_LANDING`, because they are built into the app.

| Setting | Notes |
|---|---|
| `JWT_KEY` | Changing it signs everyone out. You must also enter the Razorpay keys again and people must turn push on again |
| `DATABASE_HOST`, `DATABASE_PORT`, `DATABASE_USER`, `DATABASE_ADMIN` | To use a PostgreSQL server of your own. Create the app's role and database first, as `deploy/init-db.sh` does, and set `jit = off` for the database |
| `STORAGE_PROVIDER` | `Local` keeps files on this server. `S3` needs a private bucket |
| `API_MEMORY`, `DATABASE_MEMORY` | For a larger server |
| `DATABASE_POOL` | Connections the API may hold, 10 unless set. Use about five for each processor of the database. More made busy times slower in [the measurements](PERFORMANCE_REPORT.md) |
| Email, SMS, WhatsApp, payments, push, scanning | [INTEGRATION_SETUP.md](INTEGRATION_SETUP.md). All are off until filled in |
| Plans and subscription payments | [SAAS_CONFIGURATION_GUIDE.md](SAAS_CONFIGURATION_GUIDE.md) |

`.env.example` lists every setting the API knows. In production the API refuses to start with a short key, mock sign-in codes, local storage that nobody confirmed as permanent, or an unfinished migration.

## Update and go back

```bash
cd /opt/neststay && git pull
sudo bash deploy/release.sh 7.1.0
```

The script builds first, while the old version still runs. Then it stops the app, makes a backup, migrates, starts the new version and waits for it. The app is offline from the backup to the start, usually under a minute for a small database. Read [RELEASE_NOTES.md](RELEASE_NOTES.md) before each update.

If the new version does not work:

```bash
sudo bash deploy/release.sh 7.0.0 --rollback
```

This starts the earlier images again. **The database stays as it is**, and nothing entered since the update is lost. It works because migrations only add to the database. [BACKUP_AND_RECOVERY.md](BACKUP_AND_RECOVERY.md) explains what to do if the data itself is damaged.

## Migrations

Starting the app never changes the tables in production. An app that finds an unfinished migration stops, names it and changes nothing.

`release.sh` runs them as a step of its own. To do it by hand, back up first, then:

```bash
sudo docker compose -f docker-compose.prod.yml --env-file .env.production stop web api
sudo docker compose -f docker-compose.prod.yml --env-file .env.production run --rm backup now
RELEASE=<new version> sudo -E docker compose -f docker-compose.prod.yml --env-file .env.production run --rm migrate
```

Run only one at a time. A migration that fails is undone as far as its own step, and the earlier version can be started again.

To rehearse it with a copy of your data, restore a backup under a new name and point `DATABASE_NAME` at it for the `migrate` command.

## Render and Neon

`render.yaml` describes the present hosting: the API as a container, the app as a static site, and PostgreSQL at Neon.

> **Until now, every push to `main` was deployed by Render at once.** `render.yaml` now says `autoDeployTrigger: "off"`, but Render reads that only with the next blueprint sync. Turn off **Auto-Deploy** for both services in the Render dashboard **before** you push this version.

1. Back up the Neon database, and check that the file can be restored. Neon's own restore point is a useful second copy.
2. Change the database password at Neon. It must be new when this release goes live. Put the new connection string in Render.
3. Run the migration once, from a computer with the new image:

   ```bash
   docker run --rm -e ASPNETCORE_ENVIRONMENT=Production -e Database__Provider=PostgreSQL -e Database__AutoMigrate=true \
     -e ConnectionStrings__Default -e Jwt__Key -e Cors__AllowedOrigin=https://<app> neststay-api:<version> --migrate
   ```

   Set `ConnectionStrings__Default` and `Jwt__Key` in the shell first, so that they are not written in the command.
4. Turn off query compilation, which makes this app slower: `ALTER DATABASE <name> SET jit = off;`
5. Deploy the API, check `/ready`, sign in, then deploy the app.

Use Neon's direct host, not the pooled one:

```text
Host=<host>;Port=5432;Database=<database>;Username=<role>;Password=<secret>;SSL Mode=VerifyFull;Channel Binding=Require;Maximum Pool Size=5
```

Do not use `Storage__Provider=Local` on Render: its disk is erased on every deploy. A free instance sleeps after about 15 minutes, and scheduled work waits until someone opens the app.

### Move from Neon to your own server

Use the same `JWT_KEY` as on Render, or the stored payment keys cannot be read.

```bash
pg_dump -Fc --no-owner "<Neon connection URL>" > neon.dump          # with the Render API stopped
C="sudo docker compose -f docker-compose.prod.yml --env-file .env.production"
$C exec -T db createdb -U postgres -O neststay_app neststay_live
$C exec -T db pg_restore -U postgres -d neststay_live --no-owner --no-privileges --role=neststay_app --exit-on-error < neon.dump
```

Set `DATABASE_NAME=neststay_live` and run `release.sh`. Compare a few residents, balances and documents with the old site, then change DNS. Delete `neon.dump` afterwards, because it holds personal data.

## Watch it

| Where | What |
|---|---|
| `/health` | The process runs |
| `/ready` | The database answers. Point an uptime monitor here |
| Platform > System health | Database, scheduled jobs, waiting and failed messages, integrations, storage, last backup, recent errors |
| `/metrics` | Requests, errors and times, for a platform administrator who signed in with two steps |
| `docker compose … logs api` | One line for each request with its `correlationId`, and every error |
| `docker compose … logs db` | Queries slower than one second, without their values |
| `docker stats`, `df -h` | Memory and disk |

Logs never hold names, messages, tokens or codes. Docker replaces the oldest after 50 MB for each container. To keep them longer, send them to a log service.

**Every month:** install system updates, run `docker compose … pull db`, release again so that the images are rebuilt with security updates, and restore a backup as a test.

## If something is wrong

| You see | Do this |
|---|---|
| "These settings … still hold a placeholder" | Fill in the settings it names |
| "The new version did not become healthy" | Read the lines below it, then go back with the command it prints |
| "pending migration(s)" | Use `release.sh`, or the steps under Migrations |
| `/health` is 200 but `/ready` is 503 | The database is not reachable. `28P01` in the log means a wrong password |
| 502 from Nginx | `docker compose … ps` and `logs api`. The API is starting or has stopped |
| Browser says the certificate has expired | `sudo certbot renew`, then reload Nginx as in step 7 |
| "BACKUP FAILED" in `logs backup` | Usually a full disk. `df -h` |
| The API restarts again and again, with exit code 137 | It needs more memory. Raise `API_MEMORY` |
| "Cannot reach the NestStay API" in the app on Render | `VITE_API_URL` and `Cors__AllowedOrigin` |
| A person reports an error | Search the logs for the code they were shown |
