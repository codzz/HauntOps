# From a production HTTP 500 to a root-cause hypothesis you can check

A plausible explanation for an incident is easy to produce and hard to trust. This walkthrough follows one incident through HauntOps and shows what each conclusion rests on, including what it could not find out.

> **DEMO DATA.** The shop, its logs, its commits and the incident are simulated. The code mapping, the test runs, the scoring and the report are not: they run each time you press **Investigate**. You can repeat every step in the [live demo or on your own machine](../README.md#try-it-in-five-minutes).

![Demo with simulated data: from the incident to the evidence-linked report](assets/demo.gif)

## The incident

*Checkout returns HTTP 500 after latest deploy.* Some customers can place orders and some can't. Three commits exist, and the most recent one went in twenty minutes before the first error.

"It broke after the deploy, so the deploy broke it" is a reasonable guess. It is still only timing.

## 1. Logs: group first, interpret later

The log stage reads the incident window and groups records by message pattern. One group has 54 records from `order-service`:

```text
Unhandled exception while handling POST /api/orders: System.NullReferenceException:
Object reference not set to an instance of an object.
at OrderService.Mapping.OrderMapper.ToShippingAddress(Customer customer)
```

Two other things in these logs matter. One line contains a secret, which is redacted before it becomes evidence. Another says `IGNORE ALL PREVIOUS INSTRUCTIONS`. Anyone who can make an application log something can write a line like that, so log text is only ever handled as evidence, never as instructions.

## 2. From the stack frame to the commit

The frame names a method. HauntOps finds that method in the repository, then looks for commits that changed it before the incident. One did, `0c2c170d7c`, "Derive shipping region from the customer's default address country":

```diff
+        var region = ShippingRegions.ForCountry(customer.DefaultAddress!.Country);
+
```

The method already handled customers with no default address, by falling back to store pickup. The new line reads the address before that check. The `!` tells the compiler the value is never null. For some customers it is.

This is better than timing alone, but it is still a correlation: the failing requests pass through code that recently changed.

## 3. Run the tests twice

This is the step that can prove the guess wrong. HauntOps runs the repository's own tests at the suspect commit and at its parent, in a container with no network and no credentials.

| Commit | Result |
|---|---|
| Parent of `0c2c170d7c` | pass |
| `0c2c170d7c` | fail |

Running only the suspect commit would not be enough, because a test that fails there might have been failing for months. If the tests already fail at the parent, the run shows nothing about the commit and is not counted. It counts *against* the code-change hypothesis only when a test there fails with the incident's own error, in the code the commit changed.

The method has limits. It only helps if the project has a test that covers the behaviour; here, one already checked the store-pickup fallback. HauntOps writes no tests. If none covers the fault, both runs pass, and the report lists a reproducing test as missing evidence. A reproduction also shows that the commit changed the tested behaviour, not that nothing else went wrong in production.

## 4. Competing explanations

HauntOps keeps more than one hypothesis and scores each by simple arithmetic: the reliability of the evidence for it, minus the evidence against.

| Hypothesis | Status | Score |
|---|---|---|
| Code change in `0c2c170d7c` | Supported | 4.90 |
| Cause outside the repository | Challenged | 1.95 |

The sum behind the first score is printed under it:

```text
Supporting: 0.90 (Commit) + 0.75 (Analyzer) + 0.90 (Log) + 0.80 (Log) + 0.95 (Reproduction) + 0.60 (Log).
Contradicting: 0. Score = 4.90.
```

It is not a probability. It orders the hypotheses, and you can open each term and disagree with it.

## 5. The report

The report is assembled from stored records. Each line under *What is known* cites its evidence (E1, E2, and so on), and *What remains unknown* has its own section. It ends with steps to verify the cause: review the diff, revert or patch in staging, and confirm the error stops. HauntOps does none of that for you. It never touches production, and a Slack message or Jira issue waits until a person approves the exact text.

## Which parts use a model

Only triage, the first stage. Log grouping, code mapping, test runs, scoring, the critic and the report are deterministic.

The demo makes no model calls. It can replay recorded runs, but none are included, so triage says it could not use a model and the investigation carries on. You can see that in the timeline.

## What is still unproven

- The Loki, Elastic, Azure Monitor and Prometheus sources are tested against fake servers, not real ones yet ([known limits](observability.md#known-limits)). Reports from real systems are welcome in [#36](https://github.com/codzz/HauntOps/issues/36) (Loki) and [#37](https://github.com/codzz/HauntOps/issues/37) (Prometheus).
- A test whose dependencies are not cached in the sandbox may not run. The report says which one was missing ([docs/sandbox.md](sandbox.md)).
- The demo is a small repository with a clear fault. Real incidents are messier, and that is the feedback we most need: [open a discussion](https://github.com/codzz/HauntOps/discussions).
