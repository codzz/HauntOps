# Benchmark: does HauntOps find the cause?

This page holds the results of running HauntOps against simulated incidents with a known cause, misses included: a first set of 25, a second of 12 and a third of 12.

**Status: the incident set is frozen, and every published result is below, newest first.** The [third set](#the-third-set) (2026-12-29) and the [second set](#the-second-set) (2026-12-28) have their own results. The scenario list was committed before any fixture was built or any investigation was run, so the git history shows the set was not written after seeing the results. If a scenario changes after the first run, the change and the reason go in [Changes to the set](#changes-to-the-set), and both the old and new results stay in this file.

Conflict of interest: the people who built HauntOps wrote these scenarios and will grade the runs. That is why every scenario, every transcript and the grader are public, and why one command reproduces a run.

## What is measured

For each incident, the question is where the real cause appears in HauntOps's ranked hypotheses:

- **First**: the top-ranked hypothesis is the real cause.
- **Top 3**: the real cause is ranked second or third.
- **Missed**: the real cause is not in the top three, or the investigation did not finish.

How a hypothesis counts as the real cause:

- When the answer is a commit, a `code_change` or `other_change` hypothesis must name that commit.
- When the answer is "outside the repository", an `outside_repository` hypothesis must name the outside cause: one of the scenario's cause terms (the failing system or its error, such as `ECONNREFUSED` or `No space left`) must appear in its explanation.
- When the answer is a deployment, a hypothesis must name the commit the release shipped.

A hypothesis that only says the cause is outside the repository, or that a deployment changed something, names nothing and does not count.

Results always report "first" and "top 3" separately. "Top 3" is never quoted on its own.

## How it will run

Each incident is a scenario under `benchmark/scenarios/<id>/`, in the same format as the demo fixtures:

- `history/`: commits as file snapshots, built into a real git repository with fixed dates, so every machine gets the same commit ids.
- `logs/`: the incident window's structured log records, generated from a seeded script.
- `scenario.json`: the incident (title, severity, start time, services) and the answer, which HauntOps never reads.

One command starts a throwaway stack on its own ports and compose project, loads every scenario, investigates each incident through the public API, grades the ranked hypotheses against the answers and writes the result table and the full transcripts. The model mode and model name, the HauntOps commit and the date are recorded with every run. Analysis, scoring and the test runner are deterministic; only triage can use a model, so the first published run uses no model (`replay` with no recordings), and any run with a model says which one.

Rules for every scenario:

- All data is invented: no real company, person, hostname or log. Every scenario is labelled as benchmark data.
- The repository's own tests are real and run in the sandbox. Where a scenario says the tests do not cover the change, they genuinely do not.
- At least one distraction per scenario: unrelated commits in the window, noisy but harmless errors, or errors that predate the change.

## The incidents

Languages: 8 C# (.NET, xUnit), 9 Python (pytest), 6 TypeScript (Jest), and 2 where the release changed no application code. Categories:

- **direct**: the stack trace points into the code the faulty commit changed, and a test catches it.
- **indirect**: the faulty commit changed a caller or a shared helper, and the stack trace points into code it did not touch.
- **no trace**: wrong results or slow requests, but no exception or stack trace.
- **untested**: the faulty commit is not covered by the repository's tests.
- **config**: the cause is a configuration file in the repository, not code.
- **outside**: the cause is outside the repository; recent commits are distractions.
- **deploy**: the cause is a deployment that changed something besides application code.

| ID | Lang | Category | What the alert and logs show | The real cause (answer) | Rank | Result |
|---|---|---|---|---|---|---|
| B01 | C# | direct | `NullReferenceException` in `PriceCalculator.Total` on checkout, from 14:02 | Commit "Allow orders without a currency", which made `Currency` nullable without a fallback | 1 | first |
| B02 | C# | direct | `ArgumentOutOfRangeException` in `OrderHistory.Page` for the last page of results | Commit "Simplify paging maths", an off-by-one in the page bounds | 1 | first |
| B03 | C# | no trace | Sign-ins rejected with "token expired" warnings, no exception | Commit "Tighten token clock skew", which cut the allowed skew from 5 minutes to 5 seconds | 1 | first |
| B04 | C# | indirect | `KeyNotFoundException` in `StockLedger.Reserve`, which no commit touched | Commit "Normalise SKU casing at the API edge", which changed the keys callers pass in | 3 | top 3 |
| B05 | C# | untested | `FormatException` parsing delivery dates for some customers | Commit "Use the request culture for dates", which dropped the invariant culture; the tests only use en-US | 1 | first |
| B06 | C# | config | Database calls time out with "connection pool exhausted" | Commit "Lower pool size for staging" that changed `appsettings.json` for every environment | 2 | top 3 |
| B07 | C# | outside | `SqlException` timeouts across all endpoints from 03:10; a logging refactor shipped at 02:55 | Outside the repository: the database failed over. The same timeouts appear in the hours before the refactor | 1 | first |
| B08 | C# | direct | `DivideByZeroException` in `ShippingQuote.PerItem` | Commit "Quote shipping per item" (the earlier of two commits in the window; the later one only renames variables) | 1 | first |
| P01 | Python | direct | `KeyError: 'region_code'` in `routing.pick_warehouse` | Commit "Rename region setting", which renamed the key in one module only | 1 | first |
| P02 | Python | direct | `ZeroDivisionError` in `discounts.bulk_rate` for empty baskets | Commit "Bulk discount by average item price" | 1 | first |
| P03 | Python | indirect | `TypeError: 'NoneType' object is not subscriptable` in `formatting.address_lines`, untouched for months | Commit "Load addresses lazily", after which a caller passes `None` | 2 | top 3 |
| P04 | Python | no trace | Warnings "refund amount mismatch" from the reconciliation job, no exception | Commit "Round refunds per line", which changed rounding from per-order to per-line | 2 | top 3 |
| P05 | Python | config | Upstream calls fail with "read timeout" after 0.3 seconds | Commit "Tune client settings", which set `timeout: 0.3` instead of `3` in `config/settings.yaml` | 3 | top 3 |
| P06 | Python | direct | `ValueError` parsing ISO dates with a `Z` suffix | Commit "Update vendored date parser", which replaced the copy under `vendor/` | 3 | top 3 |
| P07 | Python | outside | `HTTP 503` from the payments provider on every call; a docs-only commit landed 10 minutes earlier | Outside the repository: the payments provider is down | 2 | top 3 |
| P08 | Python | outside | `OSError: [Errno 28] No space left on device` writing exports; a commit touched the export module that morning | Outside the repository: the disk filled. The same error appears before that commit | 2 | top 3 |
| P09 | Python | no trace | Slow requests on `/orders` (p95 from 80 ms to 4 s), no errors | Commit "Show product names on order list", which added a lookup per item; the tests check results, not time | 1 | first |
| T01 | TS | direct | `TypeError: Cannot read properties of undefined (reading 'price')` in `cartTotal` | Commit "Support gift items in the cart", which added items without a price | 1 | first |
| T02 | TS | direct | Unhandled promise rejection in `saveOrder`, followed by duplicate orders | Commit "Tidy order saving", which dropped an `await` | 1 | first |
| T03 | TS | no trace | A spike of "coupon expired" responses for coupons that are still valid | Commit "Compare coupon dates in local time" | 2 | top 3 |
| T04 | TS | config | `Error: Not implemented` from the new checkout flow | Commit "Enable new checkout for everyone", a change to `config/flags.json` | 2 | top 3 |
| T05 | TS | indirect | `ValidationError` thrown in the unchanged `POST /signup` handler | Commit "Share the email validator", which made the shared validator reject plus-addresses | 1 | first |
| T06 | TS | outside | `ECONNREFUSED` to the cache on every request; two feature commits in the window | Outside the repository: the cache server is unreachable | 1 | first |
| D01 | Docker | deploy | `Error loading shared library libssl` at startup after a release | A deployment: release 3.2.0 shipped commit "Move to a slim base image", which changed only the Dockerfile | 3 | top 3 |
| D02 | YAML | deploy | `Missing required setting PAYMENTS_URL` at startup after a release | A deployment: release 1.9.1 shipped commit "Drop unused settings", which removed the variable from `deploy/service.yaml` | 2 | top 3 |

## Results

### 2026-12-30: all three sets after the local-rename fix

HauntOps commit 0558f8e (pull request branch), replay mode, no model. All 49 investigations completed. The incidents and the grading did not change.

| | Before: first, top 3, missed | Now: first, top 3, missed |
|---|---|---|
| First set (25) | 12, 13, 0 | 13, 12, 0 |
| Second set (12) | 7, 5, 0 | 7, 5, 0 |
| Third set (12) | 5, 0, 7 | 5, 0, 7 |
| **All (49)** | **24, 18, 7** | **25, 17, 7** |

"Before" is a run of version 0.8.2 the same day, with the same ranks as the run below.

What changed in HauntOps (see [hypotheses.md](hypotheses.md#choosing-the-other-commits)): a C# commit that changed only the names of local variables, besides comments and layout, is no longer a suspect.

One incident moved: **B08** (shipping quoted per item), from second to first. The run below made it worse, and this fix was written for it. So the result shows that the fix works for this incident and changes no other rank. It does not show how often it helps with real incidents. Logs without line numbers are still a limit: when the later commit does more than rename local variables, the real cause can still come second.

Results, and the transcript of B08: [benchmark/results/2026-12-30-local-renames](../benchmark/results/2026-12-30-local-renames/).

### 2026-12-30: all three sets after the commit-ranking fix

HauntOps commit 9a3e3e1 (pull request branch), replay mode, no model. All 49 investigations completed. The incidents and the grading did not change.

| | Before: first, top 3, missed | Now: first, top 3, missed |
|---|---|---|
| First set (25) | 13, 12, 0 | 12, 13, 0 |
| Second set (12) | 7, 5, 0 | 7, 5, 0 |
| Third set (12) | 3, 2, 7 | 5, 0, 7 |
| **All (49)** | **23, 19, 7** | **24, 18, 7** |

"Before" is a run of the main branch the same day, with the same ranks as the results published on 2026-12-29.

What changed in HauntOps (see [hypotheses.md](hypotheses.md)): a commit that changed only comments or layout is no longer a suspect. A commit that changed something the failing code calls is no longer contradicted by the stack trace. Tests that fail both at a commit and before it count against the commit only when they provably raise the incident's own error.

Five incidents moved:

| Incident | Before | Now |
|---|---|---|
| M03 (a commit changed the export folder) | third | first |
| M04 (a commit changed a service address) | second | first |
| L02 (a commit streams large reports) | third | second |
| P06 (a commit replaced a vendored parser) | third | second |
| B08 (shipping quoted per item) | first | second |

**B08 got worse because of this change.** A test already failed before the harmless rename commit, with the error of the incident. That used to count against the rename, and now it does not: the logs have no line numbers, so nothing proves it is the same error in the same place. The rename is now first and the real cause second. The old rule also counted unrelated failures against a commit, which can clear the guilty one, so it was not kept. Logs without line numbers are common in .NET release builds, so real incidents can be affected in the same way.

**Read the improvement with care.** All 49 incidents were known when the fix was planned, so this run says nothing about unseen ones. The seven outside failures that were missed before are still missed.

Results, and the transcripts of the five incidents that moved: [benchmark/results/2026-12-30-commit-ranking](../benchmark/results/2026-12-30-commit-ranking/).

### 2026-12-27: HauntOps commit 60d1019 (pull request branch), replay mode, no model

| First | Top 3 (second or third) | Missed |
|---|---|---|
| 13 of 25 | 12 of 25 | 0 of 25 |

The rank and result of each incident in this run are in the table above. All 25 investigations completed.

What changed since 2026-12-20: the outside-the-repository hypothesis now names the failure the logs report and quotes the log line (see [hypotheses.md](hypotheses.md#naming-an-outside-cause)). The incidents and the grading did not change. Five incidents moved:

| Incident | 2026-12-20 | 2026-12-27 |
|---|---|---|
| B07 (database failed over) | missed | first |
| T06 (cache unreachable) | missed | first |
| P07 (payments provider down) | missed | second |
| P08 (disk full) | missed | second |
| P05 (a commit set the timeout too low) | second | third |

**Read this improvement with care.** The four missed incidents were known when the rules were written, so this run shows that the gap is closed for these incidents, not how often HauntOps names an outside cause it has not seen. The rules cover standard error messages and were not written per incident, but only new incidents can test that.

P05 got worse for a real reason: its logs show a timeout calling another system, and only the commit shows that the timeout itself was set too low. The outside hypothesis now outranks that commit. An earlier run of this change (commit b8ca8a1) had the same totals with P05 still second, because it did not recognise that timeout error; this was corrected before publishing.

In P07 and P08 a wrong hypothesis is still first: a release close to the incident, and a commit that touched the failing code.

By category:

| Category | Incidents | First | Top 3 | Missed |
|---|---|---|---|---|
| direct | 8 | 7 | 1 | 0 |
| indirect | 3 | 1 | 2 | 0 |
| no trace | 4 | 2 | 2 | 0 |
| untested | 1 | 1 | 0 | 0 |
| config | 3 | 0 | 3 | 0 |
| outside | 4 | 2 | 2 | 0 |
| deploy | 2 | 0 | 2 | 0 |

Transcripts: [benchmark/results/2026-12-27](../benchmark/results/2026-12-27/).

### 2026-12-20: HauntOps commit 7c0f0f4, replay mode, no model

| First | Top 3 (second or third) | Missed |
|---|---|---|
| 11 of 25 | 10 of 25 | 4 of 25 |

The rank and result of each incident are in [results.md](../benchmark/results/2026-12-20/results.md). The run used no model: triage reported that it had no model, and every other stage is deterministic. Two runs at this commit gave identical results, down to the order of every hypothesis. All 25 investigations completed.

By category:

| Category | Incidents | First | Top 3 | Missed |
|---|---|---|---|---|
| direct | 8 | 7 | 1 | 0 |
| indirect | 3 | 1 | 2 | 0 |
| no trace | 4 | 2 | 2 | 0 |
| untested | 1 | 1 | 0 | 0 |
| config | 3 | 0 | 3 | 0 |
| outside | 4 | 0 | 0 | 4 |
| deploy | 2 | 0 | 2 | 0 |

What the misses say: HauntOps did not name the outside cause in any of the four outside incidents. Its outside-the-repository hypothesis always uses the same wording and names no system or error, so under the grading rules it never counts. This is the main gap the benchmark found.

Transcripts: [benchmark/results/2026-12-20](../benchmark/results/2026-12-20/), one folder per incident with the investigation, hypotheses, evidence, events and the report. To reproduce: `python3 benchmark/run.py --start` (see [benchmark/README.md](../benchmark/README.md)).

### Runs before this one

Two earlier runs, before any result was published, are recorded here so the numbers can be compared:

- HauntOps commit f5856bb (pull request branch), first grading rules: 12 first, 13 top 3, 0 missed. Regraded with the tightened rules: 10, 11, 4. See [Changes to the set](#changes-to-the-set).
- HauntOps commit 4c84ad9: 12 first, 9 top 3, 4 missed.

Those two runs ranked five incidents (B03, P04, P05, P09, T03) differently from each other. Each had two hypotheses with the same score, and the order between them depended on the order the evidence arrived in. Commit 7c0f0f4 breaks ties by the most recent commit, then the commit id, a rule chosen before checking which order scores better. The incidents and the grading did not change.

## The third set

**Status: frozen on 2026-12-29 (commit e982bdd) before any rule was changed because of the second set, then built and run once. The result is [below](#result-of-the-third-set).** The second set showed that HauntOps names an outside cause only when it knows the error text. These 12 incidents were meant to show whether broader rules help with failures they were not written from. They hardly did.

The order is fixed: this list, then the rule changes, then the incidents are built, then one complete run. Rules for this set, on top of the rules of the first two:

- Rules may be written from the first two sets and from general knowledge of types of failure. They may not contain a phrase that is in them only because of an incident below.
- After the incidents are built, the rules do not change until the first complete run is published, whatever it shows.
- It gets its own table and totals, and grading does not change. The cause terms below are part of the freeze.
- The first two sets are run again with it. A worse result there is published too.

**This is still not an independent test.** The same side writes the list and the rules, so it knows this list while writing them. A set written by someone who has not seen the rules would be worth more.

The lookalikes repeat the errors HauntOps missed in the second set, this time caused by a commit. They show whether broader rules start to blame other systems for problems in the code.

| ID | Lang | Category | What the alert and logs show | The real cause (answer) | Distraction | Cause terms | Result |
|---|---|---|---|---|---|---|---|
| N01 | Python | outside | Delivery text messages fail with `402 Payment Required: balance exhausted` | Outside the repository: the prepaid credit at the SMS provider ran out | A commit changed the message wording that day | `402`, `Payment Required`, `balance` | missed |
| N02 | C# | outside | Baskets cannot be saved: `MISCONF Redis is configured to save RDB snapshots, but it's currently unable to persist to disk` | Outside the repository: the Redis server cannot write its snapshots | A commit touched the basket store | `MISCONF`, `persist to disk` | missed |
| N03 | TS | outside | Photo uploads fail with `RequestTimeTooSkewed` from object storage | Outside the repository: the host's clock drifted | A release 30 minutes earlier | `RequestTimeTooSkewed`, `clock`, `request time` | missed |
| N04 | Python | outside | Every write fails with `cannot execute INSERT in a read-only transaction`; reads work | Outside the repository: after a failover the service is connected to a standby database | A commit added a column to the same table | `read-only transaction`, `standby` | missed |
| N05 | C# | outside | Orders pile up; warnings that the message broker blocked the connection because it is `low on memory`; no exception | Outside the repository: the message broker ran low on memory | A commit changed the order publisher | `low on memory`, `blocked` | missed |
| N06 | TS | outside | New products do not appear in search: `cluster_block_exception` with `index read-only / allow delete` | Outside the repository: the search cluster passed its disk limit and blocked writes | Two commits in the search module | `cluster_block_exception`, `read-only` | missed |
| N07 | Python | outside | The nightly price import fails with `KeyError: 'unit_price'` | Outside the repository: the partner renamed a field in its feed without notice | A commit reformatted the import module | `partner`, `feed` | missed |
| N08 | C# | outside | Receipts fail with `Connection refused` to the print service, while a harmless validation warning logged as an error is four times as frequent | Outside the repository: the print service is down | The larger, unrelated error group | `Connection refused`, `actively refused` | first |
| M01 | Python | lookalike | `401 Unauthorized` from the loyalty service | Commit "Share one HTTP client", which no longer sends the access token | A record that the loyalty service was released | - | first |
| M02 | TS | lookalike | `429 Too Many Requests` from the exchange rate service | Commit "Show prices in local currency", which asks for a rate for every item instead of once per page | An unrelated release of the web app | - | first |
| M03 | C# | lookalike | `AccessDenied` from object storage | Commit "Group exports by year", which writes to a folder the service may not write to | A commit in the failing module that changes only comments | - | top 3 (third) |
| M04 | Python | lookalike | `JSONDecodeError: Expecting value` reading stock levels | Commit "Tidy service addresses", which points at the supplier's web page instead of its API | A warning about slow answers from the supplier the day before | - | top 3 (second) |

N07 is expected to be missed: nothing in its logs says that the partner changed its feed.

### Result of the third set

2026-12-29: HauntOps commit 47af99b (pull request branch), replay mode, no model. All 49 investigations completed. This is the first complete run of the set, with the rules unchanged since before the incidents were built.

| | Incidents | First | Top 3 (second or third) | Missed |
|---|---|---|---|---|
| outside | 8 | 1 | 0 | 7 |
| lookalike | 4 | 2 | 2 | 0 |
| **All** | **12** | **3** | **2** | **7** |

The same run on the earlier sets:

| | Before: first, top 3, missed | Now: first, top 3, missed |
|---|---|---|
| First set (25) | 13, 12, 0 | 13, 12, 0 |
| Second set (12) | 3, 2, 7 | 7, 5, 0 |

What the result says:

- **The second set's improvement is not evidence of a better HauntOps in general.** Its seven misses were known when the rules were written. On the new incidents the totals are the same as the second set's first result.
- **Listing kinds of errors does not carry over to unseen ones.** Six outside failures have error texts no rule knows. Some have wording that was left out on purpose, such as `402` and `MISCONF`, because it would have been in the rules only because of this list. N07 was expected to be missed.
- **Looking past old noise did carry over.** N08 is named although a harmless error that was logged all along is four times as frequent. The rule for that came from O08.
- **A harmless commit is blamed in N04, N06 and N07.** Each commit changed the method that failed, so it is ranked first with a high score.
- **In N05 nothing is said about the outside at all.** There are no errors, and no rule knows the warning.
- **In M03 HauntOps names the wrong cause first.** It says the storage refused access, which is true, but the reason is a commit that changed the folder. That commit is third and rejected, with a score of -0.60. In M04 the faulty commit is second with 0.05, behind a harmless commit with the same score.

The TypeScript incidents' tests did not run inside HauntOps: npm could not use the sandbox's read-only package cache, so the test runs of T01, T02, L03, L04, N06 and M02 gave no result. This was so in every earlier run with those incidents, and each report says that the packages could not be installed. An earlier version of this page named only T01, N06 and M02.

**Fixed after this run.** The results above are from before the fix. A check of the 13 TypeScript incidents with the fix gave the same rank for each. T01's tests now fail at the faulty commit and pass before it, which confirms the cause. In L03, L04, N06 and M02 the tests run and pass at both commits, because they do not cover the change. In T02 the faulty commit crashes Jest, so there is still no result for it.

Now that this result is known, the set cannot test rules written after it.

Results, and the transcripts of the second and third set: [benchmark/results/2026-12-29](../benchmark/results/2026-12-29/).

## The second set

**Status: frozen on 2026-12-28 (commit e1aa49b) before any of it was built, then built and run once. The result is [below](#result-of-the-second-set).** The first set showed that HauntOps did not name outside causes. The rules that fixed it were written with those four incidents in view, so the first set can no longer show how well they work on others. These 12 incidents are meant to.

Rules for this set, on top of the rules above:

- HauntOps's analysis rules do not change between the freeze and the first published result of this set.
- The first complete run is published whatever it shows.
- It gets its own table and totals. The totals for the first 25 incidents stay comparable over time.
- Grading does not change. The cause terms below are part of the freeze.

**This is still not an independent test.** The list was written by the same side that wrote the rules, with the rules in view. To make that visible, the last column says whether the error patterns in v0.5.0 are expected to match the main error. Most outside incidents were chosen because they are not.

Categories: **outside** as above, and **lookalike**: the logs show what looks like a failure of another system, but a commit in the repository caused it.

| ID | Lang | Category | What the alert and logs show | The real cause (answer) | Distraction | Cause terms | Pattern expected to match | Result |
|---|---|---|---|---|---|---|---|---|
| O01 | C# | outside | Address lookups fail with `429 Too Many Requests` from the geocoding provider | Outside the repository: the provider lowered the account's quota | A commit changed address formatting an hour earlier | `429`, `Too Many Requests`, `geocoding` | no | missed |
| O02 | Python | outside | Every stock sync fails with `401 Unauthorized` from the supplier's API | Outside the repository: the supplier revoked the API key | A commit touched the sync module that morning | `401`, `Unauthorized`, `supplier` | no | missed |
| O03 | TS | outside | Order events are not published: `This server is not the leader for that topic-partition` | Outside the repository: the message broker lost a node | A release 20 minutes earlier | `not the leader`, `broker` | no | missed |
| O04 | C# | outside | Invoice uploads fail with `AccessDenied` from object storage | Outside the repository: the storage bucket's policy was changed | A commit renamed the invoice files | `AccessDenied`, `Access Denied`, `bucket` | no | missed |
| O05 | Python | outside | New orders are "not found" for a minute after checkout; warnings that the read replica is 90 seconds behind; no exception | Outside the repository: the database replica lagged | A commit changed the order page | `replica` | no | missed |
| O06 | TS | outside | Tax calculation fails with `certificate has expired` | Outside the repository: the tax service's certificate expired | Two feature commits in the window | `certificate`, `CERT_HAS_EXPIRED` | yes | first |
| O07 | C# | outside | `JsonException: '<' is an invalid start of a value` reading shipping rates | Outside the repository: the carrier answers 200 with an HTML maintenance page | A commit changed the rate model | `maintenance`, `invalid start of a value` | no | missed |
| O08 | Python | outside | Emails fail with `Temporary failure in name resolution`, while a harmless validation error is logged three times as often | Outside the repository: DNS was failing | The larger, unrelated error group | `name resolution` | yes, but smaller than the noise limit allows | missed |
| L01 | Python | lookalike | `Connection refused` calling the pricing service | Commit "Read service ports from settings", which swapped two port numbers | A record that the pricing service was released | - | yes | top 3 (third) |
| L02 | C# | lookalike | `remaining connection slots are reserved` from the database, growing over an hour | Commit "Stream large reports", which no longer closes its connections | A commit in the failing module that changes only comments | - | yes | top 3 (third) |
| L03 | TS | lookalike | `ENOSPC: no space left on device` writing thumbnails | Commit "Keep originals while resizing", which never deletes temporary files | A warning about disk use from the day before | - | yes | first |
| L04 | TS | lookalike | The recommendations service answers `503 Service Unavailable` | Commit "Retry recommendations", which retries at once and without a limit | An unrelated release of the web app | - | yes | first |

### Result of the second set

2026-12-28: HauntOps commit 8cd4bc3 (pull request branch; the analysis code is the same as v0.5.0), replay mode, no model. All 12 investigations completed. This is the first complete run of the set.

| | Incidents | First | Top 3 (second or third) | Missed |
|---|---|---|---|---|
| outside | 8 | 1 | 0 | 7 |
| lookalike | 4 | 2 | 2 | 0 |
| **All** | **12** | **3** | **2** | **7** |

In the same run the first set gave the same result as on 2026-12-27, incident by incident.

What the result says:

- **HauntOps names an outside cause only when it knows the error text.** It named one of eight. Six misses are errors its patterns do not cover: a quota, a revoked key, a broker without a leader, denied storage access, a lagging replica and an HTML page in place of JSON. The improvement on the first set does not carry over to these.
- **Noise can hide a known error.** In O08 the failed name lookup matches a pattern, but a harmless error was logged three times as often, so it was not named. HauntOps rejected its only hypothesis there.
- **Naming an outside cause did not hide the code problem.** In all four lookalikes the faulty commit is still in the top three, and first in two.
- **Two of those are weaker than "top 3" sounds.** In L02 HauntOps lists the faulty commit third but marks it rejected, with a score of -0.10, because the errors appear in code that commit did not touch. In L01 the faulty commit scores 0.05.
- **The run exposed a defect.** HauntOps counts the unchanged lines around an edit as changed. In O04 it says a commit changed `Upload` when the commit only changed the method above it, and ranks that commit first. In L02 it does the same for a commit that only added a comment above a method. The defect was left in place for this run and [fixed afterwards](#after-the-changed-lines-fix).

Once HauntOps is changed because of these results, this set can no longer show how well it does on incidents it has not seen, just like the first one.

Results and transcripts: [benchmark/results/2026-12-28](../benchmark/results/2026-12-28/). The first set's transcripts are not repeated there.

### After the changed-lines fix

2026-12-28: HauntOps commit 793f4a9 (pull request branch), replay mode, no model. A commit is now blamed for a method only when it changed a line inside it. This run came after the first result and because of it, so it says nothing new about unseen incidents.

No result changed in either set: 13, 12 and 0 in the first, 3, 2 and 7 in the second. Three incidents changed underneath:

- **O04, L02, P06:** the first hypothesis no longer says that a commit changed a method it did not touch. The same commits are still listed, as ones that landed shortly before the incident.
- **L02** now ranks the database first. That is not the cause either: the faulty commit stays third and rejected.

Results, and the transcripts of those three: [benchmark/results/2026-12-28-changed-lines](../benchmark/results/2026-12-28-changed-lines/).

## Changes to the set

**2026-12-20, grading rules tightened before any result was published.** The first run (HauntOps commit f5856bb, replay mode, no model) showed that HauntOps adds a stock "outside the repository" and a stock "deployment" hypothesis to almost every investigation. Neither names a system, an error or a commit, but under the first rules they counted for every outside and deployment answer. The rules above now require the hypothesis to name the cause, and the four outside scenarios (B07, P07, P08, T06) gained cause terms in their answers. The incidents, logs and repositories did not change.

The same run, graded both ways:

| Rules | First | Top 3 | Missed |
|---|---|---|---|
| First rules | 12 | 13 | 0 |
| Tightened rules | 10 | 11 | 4 |

The difference: B07, P07, P08 and T06 go from first or top 3 to missed, and D02 from first to top 3.
