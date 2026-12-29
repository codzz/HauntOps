# Hypotheses: analyst and critic

The analyst and critic stage runs after the test runner. It calls no model. It reads the evidence stored for this investigation and builds competing hypotheses from it; it cannot add facts. Output: `contracts/analyst-critic-output.schema.json`. Rows: `hypotheses` and `hypothesis_evidence` (supporting or contradicting). API: `GET /api/v1/investigations/{id}/hypotheses`.

## Hypotheses considered

| Kind | Built when | Supporting | Contradicting |
|---|---|---|---|
| `code_change` | a commit changed a symbol named by stack frames | the commit, the frame-to-symbol mappings, the error groups behind them, a reproducing test run | error groups first seen before the commit; tests that already fail at the parent |
| `other_change` | other commits in the window (up to 3) | the commit only | frame mappings into other code |
| `deployment` | log records mention a deploy or release | those records and the largest error group | a test run that reproduces the failure from a code change alone |
| `outside_repository` | error groups exist | error groups no stack frame maps into the repository; the error group that reports a failure of another system | frame mappings into the repository |

### Naming an outside cause

When an error group's message reports a standard failure of another system, the `outside_repository` hypothesis says what failed and quotes the log line. The failures it recognises, by fixed patterns and without a model: a full disk, a host name that cannot be resolved, a failed secure connection, a refused or dropped connection, an unavailable database, refused access (such as a 401 or 403 answer), a limit that was reached (such as a 429 answer), a cluster server that cannot accept the request, a database copy that is behind, a web page in place of data, a 502, 503 or 504 answer from another system, and a timeout.

- The quoted error group is cited as support even when its stack frames pass through the repository, because that code made the call that failed. The frame mappings still count against the hypothesis.
- A failure with fewer than half as many records as the largest error group is treated as background noise and not named. Errors that were already logged more than 30 minutes before the incident start are left out of that comparison when the failure is newer, so they do not hide it.
- When there are no error records at all, a warning can name the cause: it must report one of these failures, appear at least three times and not have started more than 30 minutes before the incident. It counts for less than an error (reliability 0.7).
- Errors that code can cause on its own, such as an invalid SQL query, are not recognised. Without a recognised failure the hypothesis stays general and names nothing.
- A timeout, a refused access or a reached limit can also come from a change in this repository. The hypothesis competes with the others; it is not a conclusion.

## Investigative score

Score = sum of the reliability values of supporting evidence − sum for contradicting evidence. The rationale on each hypothesis shows the terms, for example `Supporting: 0.90 (Commit) + 0.85 (Analyzer) + 0.90 (Log) + 0.95 (Reproduction). Contradicting: 0. Score = 3.60.`

The score orders hypotheses by how much stored evidence backs them. It is not a probability or a confidence percentage, and the UI never presents it as one.

## Critic

- Supported by one item only, or only by a commit's timing: the critic says so.
- A code-change hypothesis without a reproducing test run lists that test as missing evidence.
- Status: **Rejected** when the score is 0 or less; **Supported** when a test run reproduces it, nothing contradicts it and the score is at least 2.0; **Challenged** when anything contradicts it or a single item supports it; otherwise **Proposed**.

## Targeted retrieval (bounded)

For the leading code-change hypothesis the analyst runs one extra log query: error records of the same service with the same message pattern in the 24 hours before the commit (this project only, at most 5,000 records).

- Matches found: new Log evidence (reliability 0.85) that contradicts the hypothesis.
- No matches while the service was logging: new Log evidence (reliability 0.6) that supports it.
- No records at all from that service in the window: nothing is concluded, and the gap is listed as missing evidence.
