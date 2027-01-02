# Performance report

Measured on 2027-01-02, on one laptop, with made-up data. **These figures compare versions and show where the limit is. They do not predict what a real server can carry.** Measure again on the server you choose.

## In short

- No request failed at any stage, from 10 to 250 people at once.
- Up to 100 people, 95 of 100 answers came within 0.35 seconds.
- At 250 people it still answers everything, but slowly: 5.3 seconds at p95. The database's two processors are then fully busy, so a faster database is the first thing to buy.
- When 40 people tried to take the same bed, invoice or stock at once, each was given out exactly once.

## How it was measured

| | |
|---|---|
| Computer | AMD Ryzen 7 8840U, 15.3 GB of memory, Windows 11, Docker Desktop. Other programs were open |
| API | The production image, 2 processors, 1 GB |
| Database | PostgreSQL 17, 2 processors, 1 GB, settings as in production |
| Data | 4,000 residents, 14,400 invoices, 12,600 payments and 22,504 other records in eight businesses |
| People | Half owners, a fifth staff, the rest residents. They open screens and save changes, with pauses |
| Length | 20 seconds for each stage |
| Command | `npm run test:load` |

The people, the API and the database shared one computer, without a real network or HTTPS between them.

## 10 to 250 people at once

| People | Requests/s | Average | Median | p95 | p99 | Failed | API processor, memory | Database processor, memory | Connections |
|---:|---:|---:|---:|---:|---:|---:|---|---|---:|
| 10 | 10.7 | 45 ms | 22 ms | 166 ms | 279 ms | 0 | 130%, 239 MB | 42%, 130 MB | 5 |
| 25 | 21.7 | 29 ms | 17 ms | 93 ms | 180 ms | 0 | 92%, 286 MB | 53%, 145 MB | 6 |
| 50 | 40.8 | 25 ms | 18 ms | 81 ms | 123 ms | 0 | 61%, 287 MB | 94%, 150 MB | 8 |
| 100 | 65.7 | 97 ms | 47 ms | 340 ms | 867 ms | 0 | 99%, 274 MB | 214%, 145 MB | 11 |
| 250 | 67.6 | 1,503 ms | 785 ms | 5,278 ms | 9,293 ms | 0 | 98%, 302 MB | 207%, 150 MB | 11 |

Ten people look slower than fifty because the first stage also warms everything up. 100% is one processor, so 200% is the limit of each container. At every stage there were no queries over 500 ms, no transactions undone and no deadlocks.

The slowest screens under load are the Action Center, the number beside it in the menu, and the finance overview. The Action Center sends 51 small queries.

## Everybody at once

40 people act in the same moment:

| They all | Allowed | Succeeded |
|---|---:|---:|
| Take the same bed | 1 | 1 |
| Reserve the same bed | 1 | 1 |
| Pay the same invoice, which has room for three payments | 3 | 3 |
| Send the same payment again | Saved once | 40 answers, saved once |
| Bill the same month | 1 | 1 |
| Use the same stock, enough for five | 5 | 5 |

There were no server errors, and no invoice was paid beyond its amount.

## What was made faster

| Change | Before | After |
|---|---|---|
| PostgreSQL no longer compiles each query first (`jit=off`) | p95 2,686 ms with 100 people | 492 ms |
| The API holds 10 database connections, not 80 | p95 2,018 ms with 100 people, 42.7 requests/s, 489 MB in the database | 340 ms, 65.7 requests/s, 145 MB |

The two rows are separate comparisons from different runs, so do not add them up.

**Why fewer connections are faster.** Two processors can run only a few queries at a time. With 80 connections, queries interrupt each other. With 10, they wait briefly and then run at full speed. Four to five connections for each database processor worked best:

| Connections, 100 people | 80 | 20 | 10 | 6 |
|---|---:|---:|---:|---:|
| p95 | 1,441 ms | 365 to 498 ms | 181 ms | 91 ms |

Production uses 10 unless `DATABASE_POOL` says otherwise. To prove that no request needs two connections, which could make the app stand still, every backend test was also run with a single connection. All passed.

## Tried and left out

| Idea | Why not |
|---|---|
| Preparing queries on the server, and one general plan for each | No measurable gain |
| Keeping money or occupancy figures in a cache | It could show a wrong amount or a bed that is taken |

## Large reports

One person, with the data above:

| Report | Time |
|---|---|
| Business analytics for a year | 0.2 s, and 0.6 s the first time |
| Usage | 0.04 s |
| Finance overview | 0.04 s |

## If it must carry more

1. Give the database more or faster processors, and raise `DATABASE_POOL` by about five for each.
2. Combine the Action Center's queries. PostgreSQL spends about three times as long planning queries as running them, because each carries the rules that keep businesses apart.
3. Run a second API. Scheduled work already runs only once when there are several. Files must then be in S3, and the limits on sign-in attempts, which each API now counts for itself, must be shared first.
