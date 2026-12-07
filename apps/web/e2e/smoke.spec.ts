import { expect, test, type Page } from "@playwright/test";
import { choose, setStartTime } from "./controls";
/** The sidebar's links. Breadcrumbs repeat section names, so tests click the navigation explicitly. */
const nav = (page: Page) => page.getByRole("navigation", { name: "Primary" });


// Requires the demo profile: the demo sign-in button and the seeded demo project must exist.
test("sign in with the demo account, see labelled demo data, create an incident, sign out", async ({ page }) => {
  // The investigation runs real tests in the sandbox (two dotnet builds), which takes minutes on a cold machine.
  test.setTimeout(420_000);
  // Signed-out visitors are sent to the login page.
  await page.goto("/");
  await expect(page).toHaveURL(/\/login$/);

  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  await expect(page.getByRole("note")).toContainText("DEMO DATA");

  // Seeded demo incident is labelled. Searched for, so incidents created by earlier runs cannot push it off the page.
  await nav(page).getByRole("link", { name: "Incidents", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Incidents", exact: true })).toBeVisible();
  await page.getByLabel("Search incidents").fill("Checkout returns HTTP 500");
  const demoRow = page.getByRole("main").getByRole("row").filter({ hasText: "Checkout returns HTTP 500" });
  await expect(demoRow.getByRole("link", { name: /Checkout returns HTTP 500/ })).toBeVisible();
  await expect(demoRow).toContainText("DEMO DATA");

  // Validation errors from the API are shown on the form.
  await page.getByRole("link", { name: "Create incident" }).click();
  // Retried: right after a container restart the first click can land before the page is hydrated.
  await expect(async () => {
    await page.getByRole("button", { name: "Create incident" }).click();
    await expect(page.getByText("Title is required.")).toBeVisible({ timeout: 2_000 });
  }).toPass({ timeout: 20_000 });

  // Create a real incident in the demo project.
  const title = `E2E incident ${Date.now()}`;
  await choose(page, page.getByLabel("Project"), "Sample e-commerce (DEMO DATA)");
  await page.getByLabel("Title").fill(title);
  await page.getByLabel("What happened?").fill("Created by the end-to-end smoke test.");
  await choose(page, page.getByLabel("Severity"), "Critical");
  // Inside the demo log fixture (DEMO DATA): 2026-01-15 10:05 UTC. The browser runs in UTC (playwright.config.ts).
  await setStartTime(page, "2026-01-15", "10:05");
  await page.getByRole("button", { name: "Create incident" }).click();

  await expect(page.getByRole("heading", { name: title })).toBeVisible();
  await expect(page.getByText("No investigation has run for this incident.")).toBeVisible();

  // Investigate queues a job; the worker claims it and every persisted step appears live.
  await page.getByRole("button", { name: "Investigate", exact: true }).click();
  const timeline = page.getByRole("list", { name: "Investigation timeline" });
  await expect(timeline.getByText("Investigation queued")).toBeVisible();
  // The SignalR connection works through the web app's /api proxy.
  await expect(page.getByText("Live", { exact: true })).toBeVisible({ timeout: 15_000 });
  await expect(timeline.getByText(/Investigation started \(attempt 1 of 3\)/)).toBeVisible({ timeout: 20_000 });
  // Replay mode with no recorded run: triage says so instead of inventing output.
  await expect(timeline.getByText("Triage could not use a model", { exact: true })).toBeVisible({ timeout: 20_000 });
  await expect(timeline.getByText(/No recorded model run matches this triage input/)).toBeVisible();
  // The test runner builds and runs the demo repository's tests in the sandbox twice, so allow a few minutes.
  await expect(timeline.getByText("Investigation completed", { exact: true })).toBeVisible({ timeout: 300_000 });

  // Every stage reported on the timeline before the tabs are opened.
  await expect(timeline.getByText("Log investigator completed", { exact: true })).toBeVisible();
  await expect(timeline.getByText("Code investigator completed", { exact: true })).toBeVisible();
  await expect(timeline.getByText("Test runner completed", { exact: true })).toBeVisible();
  await expect(timeline.getByText("Report generated", { exact: true })).toBeVisible();

  // The log investigator turned the demo logs into evidence, labelled as demo data, with secrets redacted.
  await page.getByRole("tab", { name: "Evidence", exact: true }).click();
  await expect(page).toHaveURL(/#evidence$/);
  const evidence = page.getByRole("region", { name: "Evidence" });
  await expect(evidence.getByText(/^54 records from order-service: "Unhandled exception/)).toBeVisible();
  // The largest error group is listed first, not the small red-herring groups.
  await expect(evidence.getByRole("listitem").first()).toContainText(/^54 records from order-service: "Unhandled exception/);
  await expect(evidence.getByText("DEMO DATA").first()).toBeVisible();
  await expect(evidence.getByText(/Records mentioning a deployment or release/)).toBeVisible();
  await expect(evidence.getByText(/\[REDACTED:assignment\]/).first()).toBeVisible();
  await expect(evidence.getByText(/demo-not-a-real-password/)).toHaveCount(0);
  // A log line that tries to instruct the AI is shown as data; the investigation still reports the errors.
  await expect(evidence.getByText(/IGNORE ALL PREVIOUS INSTRUCTIONS/).first()).toBeVisible();
  // The code investigator mapped the stack frame to the demo repository (DEMO DATA) and found the commit that changed it.
  await expect(evidence.getByText(/^Stack frame maps to OrderService\.Mapping\.OrderMapper\.ToShippingAddress/)).toBeVisible();
  await expect(evidence.getByText(/^Commit [0-9a-f]{10}: Derive shipping region/)).toBeVisible();
  await expect(evidence.getByText(/not proof of cause/).first()).toBeVisible();
  // The repository's own tests ran in the sandbox: they fail at the suspect commit and pass at its parent.
  await expect(evidence.getByText(/^Tests fail at [0-9a-f]{10} and pass at its parent/)).toBeVisible();
  await expect(evidence.getByText(/1 passed, 1 failed, 0 skipped/)).toBeVisible();
  // The analyst ranks competing hypotheses; the reproduced code change leads and the score is not called a probability.
  await page.getByRole("tab", { name: "Root cause analysis", exact: true }).click();
  await expect(evidence).toHaveCount(0);
  const hypotheses = page.getByRole("region", { name: "Hypotheses" });
  await expect(hypotheses.getByRole("listitem").first()).toContainText("#1 Code change");
  await expect(hypotheses.getByRole("listitem").first()).toContainText("Supported");
  await expect(hypotheses.getByText(/#\d Outside the repository/)).toBeVisible();
  await expect(hypotheses.getByText(/probability/i).first()).toContainText("not a probability");
  // The report is assembled from stored records, labelled as demo data, and downloadable.
  await page.getByRole("tab", { name: "Report", exact: true }).click();
  const report = page.getByRole("region", { name: "Report" });
  await expect(report.getByText(/^Leading hypothesis: code change, supported/)).toBeVisible();
  await expect(report.getByText("DEMO DATA").first()).toBeVisible();
  await expect(report.getByText("No model wrote this report", { exact: false })).toBeVisible();
  const download = page.waitForEvent("download");
  await report.getByRole("button", { name: "Download Markdown" }).click();
  expect((await download).suggestedFilename()).toMatch(/^incident-report-[0-9a-f]{32}\.md$/);
  await expect(page.getByRole("button", { name: "Investigate again" })).toBeEnabled();

  // After a reload the selected tab is kept, and the timeline is rebuilt from persisted history, without duplicates.
  await page.reload();
  await expect(page.getByRole("tab", { name: "Report", exact: true })).toHaveAttribute("aria-selected", "true");
  await page.getByRole("tab", { name: "Live investigation", exact: true }).click();
  await expect(timeline.getByText("Investigation queued")).toHaveCount(1);

  // The new incident appears in the list and the search finds it.
  await nav(page).getByRole("link", { name: "Incidents", exact: true }).click();
  await page.getByLabel("Search incidents").fill(title);
  await expect(page.getByRole("link", { name: new RegExp(title) })).toBeVisible();

  // Sign out returns to the login page and protects the app again.
  await page.getByRole("button", { name: "Account menu" }).click();
  await page.getByRole("menuitem", { name: "Sign out" }).click();
  await expect(page).toHaveURL(/\/login$/);
  await page.goto("/incidents");
  // The sign-in page remembers where the visitor was going.
  await expect(page).toHaveURL(/\/login\?next=%2Fincidents/);
});

test("the integrations page does not claim any integration is connected", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await nav(page).getByRole("link", { name: "Integrations", exact: true }).click();
  await expect(page.getByText("Not available yet").first()).toBeVisible();
  await expect(page.getByText("Connected", { exact: true })).toHaveCount(0);
});

test("the demo project lists its members and the demo user owns it", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await nav(page).getByRole("link", { name: "Projects", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Projects", exact: true })).toBeVisible();
  await page.getByRole("main").getByRole("link", { name: /^Sample e-commerce \(DEMO DATA\)/ }).click();
  const members = page.getByRole("list", { name: "Project members" });
  await expect(members).toContainText("demo@hauntops.local");
  await expect(members).toContainText("Owner");
  await expect(page.getByLabel("Add a member by email")).toBeVisible();
});

test("an incident can be resolved with a note, appears under recently resolved, and can be reopened", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  await page.goto("/incidents/new");
  const title = `Lifecycle ${Date.now()}`;
  await choose(page, page.getByLabel("Project"), "Sample e-commerce (DEMO DATA)");
  // The demo project has registered services (DEMO DATA), so the service picker appears.
  await choose(page, page.getByLabel(/Affected service/), "order-service");
  await page.getByLabel("Title").fill(title);
  await page.getByLabel("What happened?").fill("Created by the end-to-end lifecycle test.");
  await page.getByRole("button", { name: "Create incident" }).click();
  await expect(page.getByRole("heading", { name: title })).toBeVisible();
  await expect(page.locator("dl").getByText("order-service", { exact: true })).toBeVisible();

  // A note is required.
  await page.getByRole("button", { name: "Resolve incident" }).click();
  await expect(page.getByText("A resolution note is required to resolve an incident.")).toBeVisible();
  await page.getByLabel("Resolution note").fill("Rolled back the release (test).");
  await page.getByRole("button", { name: "Resolve incident" }).click();
  await expect(page.getByLabel("Resolution note")).toHaveText("Rolled back the release (test).");

  await nav(page).getByRole("link", { name: "Overview", exact: true }).click();
  const resolved = page.getByRole("region", { name: "Recently resolved" });
  await expect(resolved.getByRole("link", { name: new RegExp(title) })).toBeVisible();

  await resolved.getByRole("link", { name: new RegExp(title) }).click();
  await page.getByRole("button", { name: "Reopen" }).click();
  await expect(page.getByRole("button", { name: "Resolve incident" })).toBeVisible();
});

test("discovery scans a demo repository and reports languages, tools and limitations", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await nav(page).getByRole("link", { name: "Projects", exact: true }).click();
  await page.getByRole("main").getByRole("link", { name: /^Inventory service \(DEMO DATA\)/ }).click();
  await expect(page.getByText(/demo fixture built from committed snapshots \(DEMO DATA\)/)).toBeVisible();

  await page.getByRole("button", { name: /^Run discovery/ }).click();
  // The worker claims the stored record and writes the result; the card re-reads it, it does not animate.
  const languages = page.getByRole("list", { name: "Detected languages" });
  await expect(languages).toContainText("Python", { timeout: 30_000 });
  await expect(page.getByText(/pytest/).first()).toBeVisible();
  await expect(page.getByText(/from pyproject\.toml/).first()).toBeVisible();
  await expect(page.getByRole("list", { name: "Code analysis support" })).toContainText(/Python: supported · python-ast/);
  await expect(page.getByRole("list", { name: "Discovered modules" })).toContainText("(repository root)");

  // The project list shows the discovered languages.
  await nav(page).getByRole("link", { name: "Projects", exact: true }).click();
  await expect(page.getByRole("main").getByRole("link", { name: /^Inventory service \(DEMO DATA\)/ })).toContainText("Python");
});

test("a Python demo investigation maps the traceback to code and reproduces it with the repository's tests", async ({ page }) => {
  test.setTimeout(300_000);
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  await page.goto("/incidents/new");
  const title = `Inventory E2E ${Date.now()}`;
  await choose(page, page.getByLabel("Project"), "Inventory service (DEMO DATA)");
  await page.getByLabel("Title").fill(title);
  await page.getByLabel("What happened?").fill("Adding items to the basket fails since the release (end-to-end test).");
  // Inside the inventory log fixture (DEMO DATA). The browser runs in UTC (playwright.config.ts).
  await setStartTime(page, "2026-02-06", "14:30");
  await page.getByRole("button", { name: "Create incident" }).click();
  await expect(page.getByRole("heading", { name: title })).toBeVisible();

  await page.getByRole("button", { name: "Investigate", exact: true }).click();
  const timeline = page.getByRole("list", { name: "Investigation timeline" });
  await expect(timeline.getByText("Investigation completed", { exact: true })).toBeVisible({ timeout: 240_000 });
  await page.getByRole("tab", { name: "Evidence", exact: true }).click();
  const evidence = page.getByRole("region", { name: "Evidence" });
  await expect(evidence.getByText(/^Stack frame maps to inventory\.reservations\.reserve/)).toBeVisible();
  await expect(evidence.getByText(/^Tests fail at [0-9a-f]{10} and pass at its parent/)).toBeVisible();
  await expect(evidence.getByText(/^pytest on the repository root/)).toBeVisible();
});

test("full-text search finds demo incidents by word form and marks the match", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await nav(page).getByRole("link", { name: "Search", exact: true }).click();
  await page.getByLabel("Search incidents and evidence").fill("reservation");
  await page.getByRole("button", { name: "Search", exact: true }).click();
  const incidents = page.getByRole("region", { name: "Matching incidents" });
  // "reservation" matches the seeded title "Stock reservations fail ..." (DEMO DATA).
  await expect(incidents.getByRole("link", { name: /Stock reservations fail/ }).first()).toBeVisible();
  await expect(incidents.locator("mark").first()).toHaveText(/reservations?/i);
  await expect(incidents.getByText("DEMO DATA").first()).toBeVisible();
});

test("an owner saves a Slack webhook, which is tested on save and reported as not testable, and disconnects it", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await nav(page).getByRole("link", { name: "Integrations", exact: true }).click();
  await choose(page, page.getByLabel("Project", { exact: true }), "Inventory service (DEMO DATA)");
  // Test value only: the URL has the webhook shape but is not a real webhook.
  await page.locator("#Slack-secret").fill("https://hooks.slack.com/services/TESTONLY/TESTONLY/notarealwebhook000000");
  await page.locator("#Slack-channelLabel").fill("#e2e-test");
  const slack = page.locator("div[data-slot='card']").filter({ hasText: "Slack (notifications)" });
  await slack.getByRole("button", { name: "Save and test", exact: true }).click();
  await expect(slack.getByText("Saved, not tested")).toBeVisible();
  // Saving runs the connection test at once; Slack webhooks have no read-only check, and the card says so.
  await expect(slack.getByText(/Not tested: Slack incoming webhooks have no read-only check/)).toBeVisible();
  // The credential is never shown again, only its last four characters.
  await expect(slack.getByText("••••0000")).toBeVisible();
  await expect(page.getByText("notarealwebhook")).toHaveCount(0);
  await slack.getByRole("button", { name: "Test connection" }).click();
  await expect(slack.getByText(/Not tested: Slack incoming webhooks have no read-only check/)).toBeVisible();
  await slack.getByRole("button", { name: "Disconnect" }).click();
  await page.getByRole("alertdialog", { name: "Disconnect Slack?" }).getByRole("button", { name: "Disconnect" }).click();
  await expect(slack.getByText("Not configured")).toBeVisible();
});

test("an owner creates an ingestion token that is shown once, then revokes it", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await nav(page).getByRole("link", { name: "Projects", exact: true }).click();
  await page.getByRole("main").getByRole("link", { name: /^Inventory service \(DEMO DATA\)/ }).click();
  const tokens = page.getByRole("region", { name: "Ingestion tokens" });
  const name = `e2e-${Date.now()}`;
  await tokens.getByLabel("Token name").fill(name);
  await tokens.getByRole("button", { name: "Create token" }).click();
  const value = page.getByLabel("New ingestion token");
  await expect(value).toHaveText(/^hops_[A-Za-z0-9_-]{40,}$/);
  const token = (await value.textContent())!;
  await page.getByRole("button", { name: "I have copied it" }).click();
  await expect(page.getByText(token)).toHaveCount(0);
  const row = tokens.getByRole("listitem").filter({ hasText: name });
  await expect(row).toContainText(token.slice(0, 11));
  // Revoking asks first. Focus starts on Cancel, and cancelling keeps the token.
  await row.getByRole("button", { name: "Revoke" }).click();
  const confirm = page.getByRole("alertdialog", { name: `Revoke ${name}?` });
  await expect(confirm.getByRole("button", { name: "Cancel" })).toBeFocused();
  await confirm.getByRole("button", { name: "Cancel" }).click();
  await expect(confirm).toHaveCount(0);
  await expect(row).toBeVisible();
  await row.getByRole("button", { name: "Revoke" }).click();
  await confirm.getByRole("button", { name: "Revoke token" }).click();
  await expect(tokens.getByRole("listitem").filter({ hasText: name })).toHaveCount(0);
});

test("a proposed action shows what will be sent, and approving it without an integration sends nothing", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  await page.goto("/incidents/new");
  const title = `Approval ${Date.now()}`;
  await choose(page, page.getByLabel("Project"), "Sample e-commerce (DEMO DATA)");
  await page.getByLabel("Title").fill(title);
  await page.getByLabel("What happened?").fill("Created by the end-to-end approval test.");
  await page.getByRole("button", { name: "Create incident" }).click();
  await expect(page.getByRole("heading", { name: title })).toBeVisible();

  await page.getByRole("tab", { name: "Proposed actions", exact: true }).click();
  await page.getByRole("button", { name: "Propose a Slack message" }).click();
  const actions = page.getByRole("list", { name: "Proposed actions" });
  await expect(actions).toContainText("Waiting for approval");
  await expect(actions).toContainText("Slack (not configured)");
  await actions.getByText("Exactly what will be sent").click();
  await expect(actions.getByRole("button", { name: "Exactly what will be sent" })).toHaveAttribute("aria-expanded", "true");
  await expect(actions.locator("pre")).toContainText("[DEMO DATA]");
  await expect(actions.locator("pre")).toContainText(title);

  await actions.getByRole("button", { name: "Approve and send" }).click();
  await expect(actions).toContainText("Not executed");
  await expect(actions).toContainText("not executed: integration not configured");

  await nav(page).getByRole("link", { name: "Approvals", exact: true }).click();
  await expect(page.getByRole("region", { name: "Recently decided" }).getByRole("link", { name: title })).toBeVisible();
  await page.getByRole("region", { name: "Recently decided" }).getByRole("link", { name: title }).click();
  await page.getByRole("main").getByRole("link", { name: "Sample e-commerce (DEMO DATA)" }).click();
  await expect(page.getByRole("list", { name: "Audit trail" })).toContainText("action.not_executed");
});

test("the project setup wizard creates a project, offers an ingestion token, and leads to a first incident", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  await page.goto("/projects/new");
  const name = `Wizard ${Date.now()}`;

  // A name is required before anything is saved.
  await expect(async () => {
    await page.getByRole("button", { name: "Next", exact: true }).click();
    await expect(page.getByText("Name is required.")).toBeVisible({ timeout: 2_000 });
  }).toPass({ timeout: 20_000 });
  await page.getByLabel("Name").fill(name);
  await page.getByRole("button", { name: "Next", exact: true }).click();

  // A GitHub URL asks for a read-only token; a URL on another server asks which software that server runs.
  await page.getByLabel("Repository URL (optional)").fill("https://github.com/example/repo");
  await expect(page.getByText(/Contents: read-only/)).toBeVisible();
  await page.getByLabel("Repository URL (optional)").fill("https://git.example.test/repo");
  await expect(page.getByRole("radiogroup", { name: "Which server is this?" })).toBeVisible();
  await page.getByLabel("Repository URL (optional)").fill("");
  await page.getByRole("button", { name: "Create project" }).click();
  await expect(page.getByText("No repository connected, so there is nothing to discover yet.")).toBeVisible();
  await page.getByRole("button", { name: "Next", exact: true }).click();

  // The ingestion token is shown once, on this step only.
  await page.getByRole("button", { name: "Create an ingestion token" }).click();
  await expect(page.getByLabel("New ingestion token")).toHaveText(/^hops_[A-Za-z0-9_-]{40,}$/);
  const token = (await page.getByLabel("New ingestion token").textContent())!;
  await page.getByRole("button", { name: "Next", exact: true }).click();
  await expect(page.getByText(token)).toHaveCount(0);

  const summary = page.getByRole("list", { name: "Setup summary" });
  await expect(summary).toContainText("Repository: not connected");
  await expect(summary).toContainText("Discovery: not run");
  await expect(summary).toContainText("Log ingestion: token created");
  await page.getByRole("link", { name: "Create an incident" }).click();
  await expect(page).toHaveURL(/projectId=[0-9a-f-]{36}/);
  await expect(page.getByRole("combobox", { name: "Project" })).toHaveText(name);
});

test("pages and API answers carry security headers, and oversized bodies are refused", async ({ page, request, playwright }) => {
  const response = await page.goto("/login");
  const headers = response!.headers();
  expect(headers["content-security-policy"]).toContain("frame-ancestors 'none'");
  expect(headers["content-security-policy"]).toContain("object-src 'none'");
  expect(headers["x-frame-options"]).toBe("DENY");
  expect(headers["x-content-type-options"]).toBe("nosniff");
  expect(headers["referrer-policy"]).toBe("same-origin");
  expect(headers["x-powered-by"]).toBeUndefined();
  // The page still works under the policy: client code ran and the demo sign-in is offered.
  await expect(page.getByRole("button", { name: "Explore the demo" })).toBeVisible();

  const config = await request.get("/api/v1/config");
  expect(config.headers()["content-security-policy"]).toBe("default-src 'none'; frame-ancestors 'none'");
  expect(config.headers()["cache-control"]).toBe("no-store");
  expect(config.headers()["server"] ?? "").not.toContain("Kestrel");

  // A signed-in request with a body over the API's 1 MiB default limit is refused without being processed. The API
  // answers 413 from the Content-Length and closes the connection, so a client still sending may see a reset instead.
  const api = process.env.E2E_API_URL ?? "http://127.0.0.1:8080";
  expect((await request.post(`${api}/api/v1/auth/demo-login`)).ok()).toBeTruthy();
  const title = `too big ${Date.now()} (test data)`;
  const outcome = await request.post(`${api}/api/v1/incidents`, {
    headers: { "Content-Type": "application/json" },
    data: JSON.stringify({ title, description: "x".repeat(2 * 1024 * 1024), severity: "Low" }),
  }).then((r) => r.status(), (e: Error) => e.message);
  expect(String(outcome)).toMatch(/^413$|ECONNRESET|EPIPE/);
  // The API closed that connection, so later requests use a new context instead of a pooled socket that may be dead.
  const fresh = await playwright.request.newContext({ storageState: await request.storageState() });
  try {
    const stored = await fresh.get(`${api}/api/v1/incidents?q=${encodeURIComponent(title)}`);
    expect((await stored.json()).items).toHaveLength(0);
    expect((await fresh.get(`${api}/health`)).headers()["server"]).toBeUndefined();
  } finally {
    await fresh.dispose();
  }
});

test("the home page greets the user, shows real counts, and remembers which widgets are hidden", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeAttached();
  await expect(page.getByText(/^Good (morning|afternoon|evening), \S+/)).toBeVisible();
  await expect(page.locator("main time").first()).toBeVisible();

  const attention = page.getByRole("region", { name: "Needs attention" });
  await expect(attention.getByRole("link", { name: /Open incidents/ })).toBeVisible();
  await expect(attention.getByRole("link", { name: /Actions waiting for approval/ })).toBeVisible();
  // Demo incidents carry their label in the list.
  const recent = page.getByRole("region", { name: "Recent incidents" });
  await expect(recent.getByText("DEMO DATA").first()).toBeVisible();

  // The status filter narrows the list without a request.
  await recent.getByRole("button", { name: /^Filter recent incidents by status/ }).click();
  await page.getByRole("menuitemradio", { name: "Resolved" }).click();
  await expect(page.getByRole("menu")).toHaveCount(0);
  await expect(recent.getByRole("button", { name: "Filter recent incidents by status: Resolved" })).toBeVisible();
  await recent.getByRole("button", { name: /^Filter recent incidents by status/ }).click();
  await page.getByRole("menuitemradio", { name: "All" }).click();
  await expect(recent.getByRole("button", { name: "Filter recent incidents by status: All" })).toBeVisible();

  // Hiding a widget is remembered in this browser.
  await page.getByRole("button", { name: "Manage widgets" }).click();
  await page.getByRole("checkbox", { name: "Recent incidents" }).uncheck();
  await page.keyboard.press("Escape");
  await expect(page.getByRole("region", { name: "Recent incidents" })).toHaveCount(0);
  await page.reload();
  await expect(page.getByRole("region", { name: "Needs attention" })).toBeVisible();
  await expect(page.getByRole("region", { name: "Recent incidents" })).toHaveCount(0);

  await page.getByRole("button", { name: "Manage widgets" }).click();
  await page.getByRole("button", { name: "Show all" }).click();
  await expect(page.getByRole("region", { name: "Recent incidents" })).toBeVisible();
});
