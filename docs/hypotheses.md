# Hypotheses: analyst and critic

The analyst and critic stage runs after the test runner. It calls no model. It reads the evidence stored for this investigation and builds competing hypotheses from it; it cannot add facts. Output: `contracts/analyst-critic-output.schema.json`. Rows: `hypotheses` and `hypothesis_evidence` (supporting or contradicting). API: `GET /api/v1/investigations/{id}/hypotheses`.

## Hypotheses considered

| Kind | Built when | Supporting | Contradicting |
|---|---|---|---|
| `code_change` | a commit changed a symbol named by stack frames | the commit, the frame-to-symbol mappings, the error groups behind them, a reproducing test run, a CI/CD run that shipped the commit | error groups first seen before the commit; the incident's own error in the parent's failed tests |
| `other_change` | other commits in the window that can have an effect (up to 3) | the commit only | frame mappings into other code, unless the failing code calls what the commit changed |
| `deployment` | a CI/CD run succeeded in the 2 hours before the start, or else log records mention a deploy or release | that run or those records, and the largest error group | a test run that reproduces the failure from a code change alone; for a log mention, no successful run in the 24 hours before the start, when every CI/CD source could be read in full |
| `outside_repository` | error groups exist, or, without errors, a repeated warning reports a failure of another system | error groups no stack frame maps into the repository; the error group that reports a failure of another system | frame mappings into the repository |

### Choosing the other commits

- A commit that changes only comments, layout or, in C#, the names of local variables cannot have caused the incident. No hypothesis is formed for it, and the limitations name it. When there are no other commits, the limitations say that no hypothesis about a commit was formed.
  - A rename counts only when it is certain that nothing else changed. A commit stays a suspect when it renames a parameter, a field or a method, or when a renamed variable is passed to a method (other than common ones of `Math`), is followed by a dot, or is used in a lambda, a tuple or an interpolated string. The name can then have an effect on the running program.
- When the failing code calls something a commit changed, the stack frames do not contradict that commit, and the explanation names what it changed. This adds no points, because harmless changes to called code are common.
- Both checks work for C#, Python, TypeScript and JavaScript. The first one compares at most 3 commits per investigation.
- The three places go first to commits that changed something the failing code calls, then to the most recent, then to the lower commit id.
- Hypotheses with equal scores are ordered by kind (`code_change`, `deployment`, `other_change`, `outside_repository`), then by the most recent commit, then by the lower commit id. So two commits the failing code calls have the same score, and the later one comes first.

### Tests that fail at the commit and at its parent

They contradict a `code_change` only when a test that failed at the parent raised the incident's own error, because that error was then there before the commit. All of this must hold:

- The error is the one that ended a test the run reports as failed. Errors that tests only log do not count.
- Its stack trace has a frame in a function that the commit changed and the logs name: the same file and the same function.
- Every log record read for an error group behind the hypothesis (at most 20) shows the same error type, the same complete message and a frame in that function at the same line. Names, keys and numbers in the message must be equal, so `index 7 out of range` and `index 2 out of range` are different errors. An error without a message never matches.
- The error is not a failed call to another system, because the sandbox has no network.

In every other case the test run is not counted, and the critic says that tests that already failed show nothing about the change. This includes real matches that cannot be proven:

- Only the output of pytest, `dotnet test` and Jest is read, and only its last part.
- A test that ended in chained errors, or in a message of more than one line, is not compared. In the log, the message must be complete up to the end of its line, so text on the next line is not read, and an error that was the cause of another one can match.
- A log whose stack frames have no line numbers never matches, which is common for .NET services that are deployed without their debug symbols ([how to get them](#line-numbers-in-net-stack-traces)). The failing test then counts neither way, even when it shows the same error.
- An edit above the failing line moves it, so the line numbers no longer agree.

A match is strong evidence but not certain. The sandbox can lack a setting or a file that production also lacked, and then the same error has two causes.

Tests reported as failed only at the commit do not count either. The run gives no names of tests that passed, so such a test can be new, renamed or skipped at the parent, and one run cannot exclude a flaky test. The test runner's findings and the critic mention them.

### Line numbers in .NET stack traces

.NET reads line numbers from the debug symbols (`.pdb` files). A release build makes them by default, but they are often not deployed. Do one of these:

- Put the symbols inside the assemblies, with this in the project file or in `Directory.Build.props`:

  ```xml
  <PropertyGroup>
    <DebugType>embedded</DebugType>
  </PropertyGroup>
  ```

- Deploy the `.pdb` files next to the `.dll` files, and check that the project does not set `DebugType` to `none`.

The build stays an optimised release build, so a line number can now and then be slightly off. See [DebugType](https://learn.microsoft.com/dotnet/csharp/language-reference/compiler-options/code-generation#debugtype) in Microsoft's documentation.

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
