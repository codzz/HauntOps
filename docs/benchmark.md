# Benchmark: does HauntOps find the cause?

This page will hold the result of running HauntOps against 25 incidents with a known cause, misses included.

**Status: the incident set is frozen. No results are published yet.** The result columns below are empty on purpose. This file was committed with the scenario list before any fixture was built or any investigation was run, so the git history shows the set was not written after seeing the results. If a scenario changes after the first run, the change and the reason go in [Changes to the set](#changes-to-the-set), and both the old and new results stay in this file.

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
| B01 | C# | direct | `NullReferenceException` in `PriceCalculator.Total` on checkout, from 14:02 | Commit "Allow orders without a currency", which made `Currency` nullable without a fallback | | |
| B02 | C# | direct | `ArgumentOutOfRangeException` in `OrderHistory.Page` for the last page of results | Commit "Simplify paging maths", an off-by-one in the page bounds | | |
| B03 | C# | no trace | Sign-ins rejected with "token expired" warnings, no exception | Commit "Tighten token clock skew", which cut the allowed skew from 5 minutes to 5 seconds | | |
| B04 | C# | indirect | `KeyNotFoundException` in `StockLedger.Reserve`, which no commit touched | Commit "Normalise SKU casing at the API edge", which changed the keys callers pass in | | |
| B05 | C# | untested | `FormatException` parsing delivery dates for some customers | Commit "Use the request culture for dates", which dropped the invariant culture; the tests only use en-US | | |
| B06 | C# | config | Database calls time out with "connection pool exhausted" | Commit "Lower pool size for staging" that changed `appsettings.json` for every environment | | |
| B07 | C# | outside | `SqlException` timeouts across all endpoints from 03:10; a logging refactor shipped at 02:55 | Outside the repository: the database failed over. The same timeouts appear in the hours before the refactor | | |
| B08 | C# | direct | `DivideByZeroException` in `ShippingQuote.PerItem` | Commit "Quote shipping per item" (the earlier of two commits in the window; the later one only renames variables) | | |
| P01 | Python | direct | `KeyError: 'region_code'` in `routing.pick_warehouse` | Commit "Rename region setting", which renamed the key in one module only | | |
| P02 | Python | direct | `ZeroDivisionError` in `discounts.bulk_rate` for empty baskets | Commit "Bulk discount by average item price" | | |
| P03 | Python | indirect | `TypeError: 'NoneType' object is not subscriptable` in `formatting.address_lines`, untouched for months | Commit "Load addresses lazily", after which a caller passes `None` | | |
| P04 | Python | no trace | Warnings "refund amount mismatch" from the reconciliation job, no exception | Commit "Round refunds per line", which changed rounding from per-order to per-line | | |
| P05 | Python | config | Upstream calls fail with "read timeout" after 0.3 seconds | Commit "Tune client settings", which set `timeout: 0.3` instead of `3` in `config/settings.yaml` | | |
| P06 | Python | direct | `ValueError` parsing ISO dates with a `Z` suffix | Commit "Update vendored date parser", which replaced the copy under `vendor/` | | |
| P07 | Python | outside | `HTTP 503` from the payments provider on every call; a docs-only commit landed 10 minutes earlier | Outside the repository: the payments provider is down | | |
| P08 | Python | outside | `OSError: [Errno 28] No space left on device` writing exports; a commit touched the export module that morning | Outside the repository: the disk filled. The same error appears before that commit | | |
| P09 | Python | no trace | Slow requests on `/orders` (p95 from 80 ms to 4 s), no errors | Commit "Show product names on order list", which added a lookup per item; the tests check results, not time | | |
| T01 | TS | direct | `TypeError: Cannot read properties of undefined (reading 'price')` in `cartTotal` | Commit "Support gift items in the cart", which added items without a price | | |
| T02 | TS | direct | Unhandled promise rejection in `saveOrder`, followed by duplicate orders | Commit "Tidy order saving", which dropped an `await` | | |
| T03 | TS | no trace | A spike of "coupon expired" responses for coupons that are still valid | Commit "Compare coupon dates in local time" | | |
| T04 | TS | config | `Error: Not implemented` from the new checkout flow | Commit "Enable new checkout for everyone", a change to `config/flags.json` | | |
| T05 | TS | indirect | `ValidationError` thrown in the unchanged `POST /signup` handler | Commit "Share the email validator", which made the shared validator reject plus-addresses | | |
| T06 | TS | outside | `ECONNREFUSED` to the cache on every request; two feature commits in the window | Outside the repository: the cache server is unreachable | | |
| D01 | Docker | deploy | `Error loading shared library libssl` at startup after a release | A deployment: release 3.2.0 shipped commit "Move to a slim base image", which changed only the Dockerfile | | |
| D02 | YAML | deploy | `Missing required setting PAYMENTS_URL` at startup after a release | A deployment: release 1.9.1 shipped commit "Drop unused settings", which removed the variable from `deploy/service.yaml` | | |

## Results

No run yet. When there is one, this section will list for each run: the date, the HauntOps commit, the model mode and model, the counts (first, top 3, missed, out of 25) and a link to the transcripts.

## Changes to the set

**2026-12-20, grading rules tightened before any result was published.** The first run (HauntOps commit f5856bb, replay mode, no model) showed that HauntOps adds a stock "outside the repository" and a stock "deployment" hypothesis to almost every investigation. Neither names a system, an error or a commit, but under the first rules they counted for every outside and deployment answer. The rules above now require the hypothesis to name the cause, and the four outside scenarios (B07, P07, P08, T06) gained cause terms in their answers. The incidents, logs and repositories did not change.

The same run, graded both ways:

| Rules | First | Top 3 | Missed |
|---|---|---|---|
| First rules | 12 | 13 | 0 |
| Tightened rules | 10 | 11 | 4 |

The difference: B07, P07, P08 and T06 go from first or top 3 to missed, and D02 from first to top 3.
