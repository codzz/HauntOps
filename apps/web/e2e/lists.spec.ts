import { expect, test, type Page, type Request } from "@playwright/test";
import { choose } from "./controls";

// Incidents table: paging, sorting, URL state, debounce and the empty-page state. Requires the demo profile.
// The fixture is 30 incidents tagged "(test data)" in the sample demo project, created once and reused by later runs.

const SAMPLE = "Sample e-commerce (DEMO DATA)";
const INVENTORY = "Inventory service (DEMO DATA)";
const TAG = "Lists spec fixture (test data)";
const COUNT = 30;
const severities = ["Critical", "High", "Medium", "Low"] as const;

async function signIn(page: Page) {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
}

/** Makes sure exactly the 30 tagged incidents exist (creating any that are missing) and returns the list URL. */
async function fixture(page: Page): Promise<string> {
  const found = await page.request.get(`/api/v1/incidents?q=${encodeURIComponent(TAG)}&take=100`);
  expect(found.ok()).toBeTruthy();
  const titles = new Set(((await found.json()) as { items: { title: string }[] }).items.map((i) => i.title));
  const projects = (await (await page.request.get("/api/v1/projects")).json()) as { id: string; name: string }[];
  const projectId = projects.find((p) => p.name === SAMPLE)!.id;
  for (let n = 1; n <= COUNT; n++) {
    const title = `${TAG} #${String(n).padStart(2, "0")}`;
    if (titles.has(title)) continue;
    const created = await page.request.post("/api/v1/incidents", {
      data: {
        projectId, title, severity: severities[n % severities.length], serviceId: null, occurredAt: null,
        description: "Created by e2e/lists.spec.ts to check paging and sorting. Test data, not a real incident.",
      },
    });
    expect(created.ok()).toBeTruthy();
  }
  return `/incidents?q=${encodeURIComponent(TAG)}&size=25`;
}

const table = (page: Page) => page.getByRole("table", { name: "Incidents" });
const bodyRows = (page: Page) => table(page).locator("tbody tr");
const range = (page: Page) => page.getByRole("main").getByRole("status").filter({ hasText: / of \d+$/ });

test.beforeEach(async ({ page }) => {
  await signIn(page);
});

test("pages with previous and next, and no numbered page links", async ({ page }) => {
  await page.goto(await fixture(page));
  await expect(range(page)).toHaveText(`1–25 of ${COUNT}`);
  await expect(bodyRows(page)).toHaveCount(25);
  await expect(page.getByRole("link", { name: "Previous page" })).toHaveAttribute("aria-disabled", "true");

  await page.getByRole("link", { name: "Next page" }).click();
  await expect(page).toHaveURL(/[?&]page=2(&|$)/);
  await expect(range(page)).toHaveText(`26–30 of ${COUNT}`);
  await expect(bodyRows(page)).toHaveCount(5);
  await expect(page.getByRole("link", { name: "Next page" })).toHaveAttribute("aria-disabled", "true");
  await expect(page.getByRole("main").getByRole("link", { name: /^\d+$/ })).toHaveCount(0);
  await expect(page.getByRole("main").getByText(/Page \d+ of \d+/)).toHaveCount(0);
});

test("keyboard sort on Severity toggles aria-sort and resets the page", async ({ page }) => {
  await page.goto(`${await fixture(page)}&page=2`);
  await expect(range(page)).toHaveText(`26–30 of ${COUNT}`);
  const header = table(page).getByRole("columnheader", { name: "Severity" });
  await expect(header).not.toHaveAttribute("aria-sort");
  await expect(table(page).getByRole("columnheader", { name: "Created" })).toHaveAttribute("aria-sort", "descending");

  await header.getByRole("button", { name: "Severity" }).focus();
  await page.keyboard.press("Enter");
  await expect(header).toHaveAttribute("aria-sort", "descending");
  await expect(page).toHaveURL(/[?&]sort=severity(&|$)/);
  await expect(page).not.toHaveURL(/[?&]page=/);
  await expect(range(page)).toHaveText(`1–25 of ${COUNT}`);
  await expect(bodyRows(page).first()).toContainText("Critical");
  await expect(table(page).getByRole("columnheader", { name: "Created" })).not.toHaveAttribute("aria-sort");

  await page.keyboard.press("Space");
  await expect(header).toHaveAttribute("aria-sort", "ascending");
  await expect(page).toHaveURL(/[?&]dir=asc(&|$)/);
  await expect(bodyRows(page).first()).toContainText("Low");
});

test("DEMO DATA shows on every demo row", async ({ page }) => {
  const response = await page.request.get("/api/v1/incidents?take=100");
  const items = ((await response.json()) as { items: { id: string; origin: string }[] }).items;
  await page.goto("/incidents?size=100");
  await expect(bodyRows(page)).toHaveCount(items.length);
  for (const item of items) {
    const row = bodyRows(page).filter({ has: page.locator(`a[href="/incidents/${item.id}"]`) });
    // The origin label itself; a live incident in a demo project still shows the project name "... (DEMO DATA)".
    const label = row.getByText(/^(DEMO DATA|RECORDED RUN)$/);
    if (item.origin === "Demo") await expect(row.getByText("DEMO DATA", { exact: true })).toBeVisible();
    else if (item.origin === "Live") await expect(label).toHaveCount(0);
  }
});

test("reload and Back restore the URL and the rows", async ({ page }) => {
  await page.goto(await fixture(page));
  await page.getByRole("link", { name: "Next page" }).click();
  await expect(range(page)).toHaveText(`26–30 of ${COUNT}`);
  const url = page.url();
  const firstTitle = await bodyRows(page).first().getByRole("link").innerText();

  await page.reload();
  await expect(page).toHaveURL(url);
  await expect(range(page)).toHaveText(`26–30 of ${COUNT}`);
  await expect(bodyRows(page).first()).toContainText(firstTitle);
  await expect(page.getByLabel("Search incidents")).toHaveValue(TAG);

  await bodyRows(page).first().getByRole("link").click();
  await expect(page.getByRole("heading", { name: firstTitle })).toBeVisible();
  await page.goBack();
  await expect(page).toHaveURL(url);
  await expect(range(page)).toHaveText(`26–30 of ${COUNT}`);
  await expect(bodyRows(page).first()).toContainText(firstTitle);
});

test("typing in the search box sends at most two list requests", async ({ page }) => {
  await page.goto("/incidents");
  await expect(range(page)).toBeVisible();
  const requests: Request[] = [];
  page.on("request", (r) => {
    if (r.method() === "GET" && new URL(r.url()).pathname === "/api/v1/incidents") requests.push(r);
  });
  await page.getByLabel("Search incidents").pressSequentially("Lists spec", { delay: 40 });
  await expect(page).toHaveURL(/[?&]q=Lists\+spec(&|$)/);
  await page.waitForTimeout(800);
  expect(requests.length).toBeLessThanOrEqual(2);
  expect(requests.length).toBeGreaterThanOrEqual(1);
});

test("a page past the end says so and links to the first page", async ({ page }) => {
  const url = await fixture(page);
  await page.goto(`${url}&page=99`);
  await expect(page.getByText("This page is empty")).toBeVisible();
  await page.getByRole("link", { name: "Go to the first page" }).click();
  await expect(page).not.toHaveURL(/[?&]page=/);
  await expect(range(page)).toHaveText(`1–25 of ${COUNT}`);
});

test("Rows per page sets size and removes page", async ({ page }) => {
  await page.goto(`${await fixture(page)}&page=2`);
  await expect(range(page)).toHaveText(`26–30 of ${COUNT}`);
  await choose(page, page.getByRole("combobox", { name: "Rows per page" }), "100");
  await expect(page).toHaveURL(/[?&]size=100(&|$)/);
  await expect(page).not.toHaveURL(/[?&]page=/);
  await expect(range(page)).toHaveText(`1–${COUNT} of ${COUNT}`);
});

// ---------------------------------------------------------------- approvals (task 4.4)

const APPROVALS_TAG = "Lists spec approvals fixture (test data)";
/** The same labels as `statusText` in components/approvals.tsx. */
const approvalStatusLabel: Record<string, string> = {
  Pending: "Waiting for approval", Approved: "Approved, running", Rejected: "Rejected", Executed: "Done",
  ExecutionFailed: "Failed", NotExecuted: "Not executed",
};

/** Makes sure at least two decided approvals exist, one rejected and one approved, on a tagged test incident. */
async function approvalsFixture(page: Page) {
  const found = await page.request.get(`/api/v1/incidents?q=${encodeURIComponent(APPROVALS_TAG)}`);
  let id = ((await found.json()) as { items: { id: string; title: string }[] }).items.find((i) => i.title === APPROVALS_TAG)?.id;
  if (!id) {
    const projects = (await (await page.request.get("/api/v1/projects")).json()) as { id: string; name: string }[];
    const created = await page.request.post("/api/v1/incidents", {
      data: {
        projectId: projects.find((p) => p.name === SAMPLE)!.id, title: APPROVALS_TAG, severity: "Low", serviceId: null, occurredAt: null,
        description: "Created by e2e/lists.spec.ts to check the decided actions table. Test data, not a real incident.",
      },
    });
    expect(created.ok()).toBeTruthy();
    id = ((await created.json()) as { id: string }).id;
  }
  const existing = (await (await page.request.get(`/api/v1/incidents/${id}/approvals`)).json()) as { status: string }[];
  if (existing.filter((a) => a.status !== "Pending").length >= 2) return;
  for (const [actionType, decision] of [["slack.notify", "reject"], ["jira.create_issue", "approve"]] as const) {
    const proposed = await page.request.post(`/api/v1/incidents/${id}/approvals`, {
      data: { actionType, reason: "Lists spec fixture (test data)." },
    });
    expect(proposed.ok()).toBeTruthy();
    const approvalId = ((await proposed.json()) as { id: string }).id;
    const decided = await page.request.post(`/api/v1/approvals/${approvalId}/${decision}`, {
      data: { note: "Lists spec fixture (test data)." },
    });
    expect(decided.ok()).toBeTruthy();
  }
}

async function decidedTotal(page: Page): Promise<number> {
  const response = await page.request.get("/api/v1/approvals?decided=true&take=1");
  expect(response.ok()).toBeTruthy();
  return Number(response.headers()["x-total-count"]);
}

async function firstDecidedStatus(page: Page, dir: "asc" | "desc"): Promise<string> {
  const response = await page.request.get(`/api/v1/approvals?decided=true&sort=status&dir=${dir}&take=1`);
  return approvalStatusLabel[((await response.json()) as { status: string }[])[0]!.status]!;
}

test("decided actions sort by Status and show their range", async ({ page }) => {
  await approvalsFixture(page);
  const total = await decidedTotal(page);
  await page.goto("/approvals");
  const region = page.getByRole("region", { name: "Recently decided" });
  const decided = region.getByRole("table", { name: "Decided actions" });
  await expect(region.getByRole("status").filter({ hasText: / of \d+$/ })).toHaveText(`1–${Math.min(25, total)} of ${total}`);
  await expect(decided.getByRole("columnheader", { name: "Requested" })).toHaveAttribute("aria-sort", "descending");

  const header = decided.getByRole("columnheader", { name: "Status" });
  await expect(header).not.toHaveAttribute("aria-sort");
  await header.getByRole("button", { name: "Status" }).click();
  await expect(header).toHaveAttribute("aria-sort", "ascending");
  await expect(page).toHaveURL(/[?&]sort=status(&|$)/);
  await expect(decided.locator("tbody tr").first()).toContainText(await firstDecidedStatus(page, "asc"));

  await header.getByRole("button", { name: "Status" }).click();
  await expect(header).toHaveAttribute("aria-sort", "descending");
  await expect(page).toHaveURL(/[?&]dir=desc(&|$)/);
  await expect(decided.locator("tbody tr").first()).toContainText(await firstDecidedStatus(page, "desc"));
  await expect(page.getByRole("main").getByRole("link", { name: /^\d+$/ })).toHaveCount(0);
});

test("waiting approvals show their count in the footer strip", async ({ page }) => {
  const response = await page.request.get("/api/v1/approvals?status=Pending&take=25");
  const total = Number(response.headers()["x-total-count"]);
  await page.goto("/approvals");
  const region = page.getByRole("region", { name: "Waiting for approval" });
  await expect(region.getByRole("heading", { name: `Waiting for approval (${total})` })).toBeVisible();
  if (total === 0) {
    await expect(region.getByText("Nothing waiting")).toBeVisible();
    return;
  }
  await expect(region.getByRole("status")).toHaveText(`${Math.min(25, total)} of ${total}`);
  await expect(region.getByRole("button", { name: "Load more" })).toHaveCount(total > 25 ? 1 : 0);
});

// ---------------------------------------------------------------- audit trail (task 4.5)
// The demo project holds fewer than 100 audit events, so this covers the first page and the start marker only.
// Appending older pages ("Load older events" on a project with more than 100 events) needs one manual check;
// the API side of that walk is covered by ListViewTests (230 events give pages of 100, 100 and 30).

test("demo project audit card shows the start of the audit trail", async ({ page }) => {
  const projects = (await (await page.request.get("/api/v1/projects")).json()) as { id: string; name: string }[];
  const id = projects.find((p) => p.name === SAMPLE)!.id;
  const audit = (await (await page.request.get(`/api/v1/projects/${id}/audit`)).json()) as unknown[];
  await page.goto(`/projects/${id}`);
  const trail = page.getByRole("list", { name: "Audit trail" });
  if (audit.length === 0) {
    await expect(page.getByText("Nothing recorded yet.")).toBeVisible();
    return;
  }
  await expect(trail).toBeVisible();
  await expect(trail.getByRole("listitem")).toHaveCount(audit.length);
  const card = page.locator("[data-slot=card]").filter({ has: trail }).last();
  await expect(card.getByRole("status")).toHaveText(`${audit.length} ${audit.length === 1 ? "event" : "events"} loaded`);
  if (audit.length < 100) {
    await expect(card.getByText("Start of the audit trail.")).toBeVisible();
    await expect(card.getByRole("button", { name: "Load older events" })).toHaveCount(0);
  } else {
    await expect(card.getByRole("button", { name: "Load older events" })).toBeVisible();
  }
});

// ---------------------------------------------------------------- admin jobs (task 4.6)

test("Job status defaults to DeadLettered and All states requests status=All", async ({ page }) => {
  // The demo user is not an administrator. Mark it as one in this browser's copy of /auth/me only, so the page renders
  // its controls; the API still answers 403 for /admin/jobs, so only the requests are checked here.
  await page.route("**/api/v1/auth/me", async (route) => {
    const response = await route.fetch();
    const me = (await response.json()) as Record<string, unknown>;
    await route.fulfill({ response, json: { ...me, isAdmin: true } });
  });
  const isJobs = (r: Request) => r.method() === "GET" && new URL(r.url()).pathname === "/api/v1/admin/jobs";

  let request = page.waitForRequest(isJobs);
  await page.goto("/settings/operations");
  expect(new URL((await request).url()).search).toBe("?status=DeadLettered");
  const status = page.getByRole("combobox", { name: "Job status" });
  await expect(status).toContainText("DeadLettered");

  request = page.waitForRequest(isJobs);
  await choose(page, status, "All states");
  expect(new URL((await request).url()).searchParams.get("status")).toBe("All");
  await expect(page).toHaveURL(/[?&]status=All(&|$)/);
  await expect(status).toHaveText("All states");

  // Back to the default: the parameter leaves the URL and the request is the default one again.
  request = page.waitForRequest(isJobs);
  await choose(page, status, "DeadLettered");
  expect(new URL((await request).url()).search).toBe("?status=DeadLettered");
  await expect(page).not.toHaveURL(/status=/);
});

// ---------------------------------------------------------------- projects (task 4.8)
// Filter and sort run in the browser over /projects; the names come from the API so the test follows the demo data.

const projectCards = (page: Page) => page.getByRole("main").locator("ul > li").filter({ has: page.locator("a[href^='/projects/']") });

test("projects filter by name and sort, and both survive a reload", async ({ page }) => {
  const projects = (await (await page.request.get("/api/v1/projects")).json()) as { name: string }[];
  expect(projects.length).toBeGreaterThanOrEqual(2);
  await page.goto("/projects");
  await expect(projectCards(page)).toHaveCount(projects.length);

  // Filtering narrows the cards to the matching names.
  await page.getByLabel("Filter projects by name").fill("inventory");
  await expect(page).toHaveURL(/[?&]q=inventory(&|$)/);
  const matching = projects.filter((p) => p.name.toLowerCase().includes("inventory"));
  await expect(projectCards(page)).toHaveCount(matching.length);
  await expect(projectCards(page).filter({ hasText: INVENTORY })).toHaveCount(1);
  await expect(projectCards(page).filter({ hasText: INVENTORY })).toContainText("DEMO DATA");

  // Name A–Z reorders the cards.
  await page.getByLabel("Filter projects by name").fill("");
  await expect(page).not.toHaveURL(/[?&]q=/);
  await choose(page, page.getByRole("combobox", { name: "Sort projects" }), "Name A–Z");
  await expect(page).toHaveURL(/[?&]sort=name(&|$)/);
  const sorted = [...projects].map((p) => p.name).sort((a, b) => a.localeCompare(b, undefined, { sensitivity: "base", numeric: true }));
  await expect(projectCards(page).first()).toContainText(sorted[0]!);
  await expect(projectCards(page).last()).toContainText(sorted[sorted.length - 1]!);

  // q and sort survive a reload.
  await page.getByLabel("Filter projects by name").fill("DEMO DATA");
  await expect(page).toHaveURL(/[?&]q=DEMO\+DATA(&|$)/);
  await page.reload();
  await expect(page.getByLabel("Filter projects by name")).toHaveValue("DEMO DATA");
  await expect(page.getByRole("combobox", { name: "Sort projects" })).toHaveText("Name A–Z");
  await expect(projectCards(page).first()).toContainText(sorted.filter((n) => n.includes("DEMO DATA"))[0]!);
});

test("a projects filter with no match says so and clears", async ({ page }) => {
  await page.goto("/projects?q=no-project-has-this-name");
  await expect(page.getByText("No projects match this name")).toBeVisible();
  await page.getByRole("link", { name: "Clear filter" }).click();
  await expect(page).not.toHaveURL(/[?&]q=/);
  await expect(page.getByLabel("Filter projects by name")).toHaveValue("");
  await expect(projectCards(page).first()).toBeVisible();
});

// ---------------------------------------------------------------- project detail (task 4.9)

test("project detail View all incidents opens the filtered incidents list", async ({ page }) => {
  const projects = (await (await page.request.get("/api/v1/projects")).json()) as { id: string; name: string }[];
  const id = projects.find((p) => p.name === SAMPLE)!.id;
  const list = (await (await page.request.get(`/api/v1/incidents?projectId=${id}&take=10`)).json()) as { total: number; items: unknown[] };
  expect(list.total).toBeGreaterThan(0);
  await page.goto(`/projects/${id}`);
  const section = page.locator("section").filter({ has: page.getByRole("heading", { name: "Recent incidents" }) });
  await expect(section.getByText(`${list.items.length} of ${list.total} ${list.total === 1 ? "incident" : "incidents"}`, { exact: true })).toBeVisible();

  await section.getByRole("link", { name: "View all incidents" }).click();
  await expect(page).toHaveURL(new RegExp(`/incidents\\?projectId=${id}$`));
  await expect(page.getByRole("combobox", { name: "Filter by project" })).toHaveText(SAMPLE);
  await expect(range(page)).toHaveText(new RegExp(` of ${list.total}$`));
});

// ---------------------------------------------------------------- search (task 4.10)
// The demo data holds fewer than one page (20) of hits, so this checks the totals in the titles and the footer strip;
// the load-more walk is covered by the API tests (25 hits page as 20 and 5).

test("search section titles show shown and total hits", async ({ page }) => {
  const response = await page.request.get("/api/v1/search?q=checkout");
  expect(response.ok()).toBeTruthy();
  const body = (await response.json()) as { incidents: unknown[]; evidence: unknown[]; incidentTotal: number; evidenceTotal: number };
  expect(body.incidentTotal).toBeGreaterThan(0);
  await page.goto("/search?q=checkout");
  await expect(page.getByLabel("Search incidents and evidence")).toHaveValue("checkout");
  const incidents = page.getByRole("region", { name: "Matching incidents" });
  await expect(incidents.getByRole("heading", { name: `Incidents (${body.incidents.length} of ${body.incidentTotal})` })).toBeVisible();
  await expect(incidents.getByRole("status")).toHaveText(`${body.incidents.length} of ${body.incidentTotal}`);
  await expect(incidents.getByRole("button", { name: "Load more incidents" })).toHaveCount(body.incidents.length < body.incidentTotal ? 1 : 0);
  const evidence = page.getByRole("region", { name: "Matching evidence" });
  await expect(evidence.getByRole("heading", { name: `Evidence (${body.evidence.length} of ${body.evidenceTotal})` })).toBeVisible();
});
