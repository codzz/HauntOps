import { expect, test, type Browser, type Page } from "@playwright/test";
import { approvalsFixture } from "./approvals-fixture";
import { buttonIconViolations, choose, noBrowserDefaults } from "./controls";

// Screenshots for the hand review against design "Visual design rules" and the Part B control rules. Requires the
// demo profile. Images go to test-results/ and are not committed as golden images. Every captured state is also
// checked for browser-default controls and for buttons that break the icon rule.

const SAMPLE = "Sample e-commerce (DEMO DATA)";
const INVENTORY = "Inventory service (DEMO DATA)";

interface Variant { name: string; width: number; height: number; dark: boolean }

/** Light at 1280px, dark at 1280px and light at 390px. */
const variants: Variant[] = [
  { name: "light-1280", width: 1280, height: 900, dark: false },
  { name: "dark-1280", width: 1280, height: 900, dark: true },
  { name: "light-390", width: 390, height: 844, dark: false },
];

async function signIn(page: Page) {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
}

/**
 * Runs `prepare` in a fresh signed-in context for each variant, then saves a full-page screenshot named
 * `<view>-<variant>.png` in the test's folder under test-results/. `prepare` leaves the page in the state to capture.
 * Later list-view tasks call this for each view they cover.
 */
async function captureView(
  browser: Browser,
  view: string,
  prepare: (page: Page, variant: Variant) => Promise<void>,
  { signedIn = true }: { signedIn?: boolean } = {},
) {
  for (const variant of variants) {
    const context = await browser.newContext({
      baseURL: test.info().project.use.baseURL,
      timezoneId: "UTC",
      viewport: { width: variant.width, height: variant.height },
    });
    try {
      // Init scripts run before <html> exists, so the class is added once the document is parsed.
      if (variant.dark) {
        await context.addInitScript(() => {
          document.addEventListener("DOMContentLoaded", () => document.documentElement.classList.add("dark"));
        });
      }
      const page = await context.newPage();
      if (signedIn) await signIn(page);
      await prepare(page, variant);
      if (variant.dark) await expect(page.locator("html")).toHaveClass(/\bdark\b/);
      // Regression check on every captured state: no browser-default control, and every button follows the icon rule.
      await noBrowserDefaults(page);
      expect(await buttonIconViolations(page), `${view} ${variant.name}: buttons breaking the icon rule`).toEqual([]);
      await page.screenshot({ path: test.info().outputPath(`${view}-${variant.name}.png`), fullPage: true });
    } finally {
      await context.close();
    }
  }
}

test("new incident form with the Project select open", async ({ browser }) => {
  test.setTimeout(90_000);
  await captureView(browser, "incidents-new-project-open", async (page) => {
    await page.goto("/incidents/new");
    await page.getByLabel("Project").click();
    await expect(page.getByRole("option", { name: SAMPLE, exact: true })).toBeVisible();
  });
});

test("incidents list with Filter by status open", async ({ browser }) => {
  test.setTimeout(90_000);
  await captureView(browser, "incidents-status-open", async (page) => {
    await page.goto("/incidents");
    await page.getByLabel("Filter by status").click();
    await expect(page.getByRole("option", { name: "Investigating", exact: true })).toBeVisible();
  });
});

test("new incident form with the start-time calendar open", async ({ browser }) => {
  test.setTimeout(90_000);
  await captureView(browser, "incidents-new-calendar-open", async (page) => {
    await page.goto("/incidents/new");
    await page.getByLabel(/When did it start/).click();
    await expect(page.locator("[data-slot=popover-content][data-open]").getByRole("grid")).toBeVisible();
  });
});

/** The incident controls.spec.ts reuses; created here the same way if that spec has not run yet. */
const FIXTURE_TITLE = "Controls spec fixture (test data)";

async function fixtureIncident(page: Page): Promise<string> {
  const found = await page.request.get(`/api/v1/incidents?q=${encodeURIComponent(FIXTURE_TITLE)}`);
  expect(found.ok()).toBeTruthy();
  const items = ((await found.json()) as { items: { id: string; title: string }[] }).items;
  let id = items.find((i) => i.title === FIXTURE_TITLE)?.id;
  if (!id) {
    const projects = (await (await page.request.get("/api/v1/projects")).json()) as { id: string; name: string }[];
    const created = await page.request.post("/api/v1/incidents", {
      data: {
        projectId: projects.find((p) => p.name === SAMPLE)!.id, title: FIXTURE_TITLE, severity: "Low", serviceId: null,
        occurredAt: null, description: "Reused by e2e/controls.spec.ts to check form controls. Test data, not a real incident.",
      },
    });
    expect(created.ok()).toBeTruthy();
    id = ((await created.json()) as { id: string }).id;
  }
  const approvals = await page.request.get(`/api/v1/incidents/${id}/approvals`);
  expect(approvals.ok()).toBeTruthy();
  if (((await approvals.json()) as unknown[]).length === 0) {
    const proposed = await page.request.post(`/api/v1/incidents/${id}/approvals`, {
      data: { actionType: "slack.notify", reason: "Controls spec fixture (test data)." },
    });
    expect(proposed.ok()).toBeTruthy();
  }
  return id;
}

test("proposed actions with the payload disclosure expanded", async ({ browser }) => {
  test.setTimeout(90_000);
  await captureView(browser, "incident-actions-disclosure-open", async (page) => {
    const id = await fixtureIncident(page);
    await page.goto(`/incidents/${id}#actions`);
    const actions = page.getByRole("list", { name: "Proposed actions" });
    const trigger = actions.getByRole("button", { name: "Exactly what will be sent" });
    await trigger.click();
    await expect(trigger).toHaveAttribute("aria-expanded", "true");
    await expect(actions.locator("pre")).toBeVisible();
  });
});

test("top bar with text in the quick search box", async ({ browser }) => {
  test.setTimeout(90_000);
  await captureView(browser, "topbar-quick-search-text", async (page, variant) => {
    const box = page.getByRole("searchbox", { name: "Quick search" });
    // The top bar hides the quick search below the md breakpoint, so the 390px capture shows the bar without it.
    if (variant.width < 768) {
      await expect(box).toBeHidden();
      return;
    }
    await box.fill("checkout");
    await expect(box).toHaveValue("checkout");
  });
});

// Non-list pages that hold replaced controls (B4 regression check).

async function projectId(page: Page, name: string): Promise<string> {
  const projects = (await (await page.request.get("/api/v1/projects")).json()) as { id: string; name: string }[];
  const id = projects.find((p) => p.name === name)?.id;
  if (!id) throw new Error(`Demo project "${name}" not found`);
  return id;
}

/**
 * The demo user is not an administrator. This marks it as one in this browser's copy of /auth/me only, so
 * /settings/operations renders its controls; the API still refuses /admin/jobs, which the page shows as an error.
 */
async function showAdminControls(page: Page) {
  await page.route("**/api/v1/auth/me", async (route) => {
    const response = await route.fetch();
    const me = (await response.json()) as Record<string, unknown>;
    await route.fulfill({ response, json: { ...me, isAdmin: true } });
  });
}

interface TableSpec {
  /** The table's accessible name. */
  name: string;
  /** Column headers hidden below the sm breakpoint. */
  hiddenOnMobile: string[];
  /** Column headers that stay at every width. */
  keptOnMobile: string[];
  /** The header whose sort icon is checked for the hover/focus reveal; must not be the active sort. */
  inactiveSortHeader: string;
}

/**
 * The measurable "Visual design rules" for a table panel (`[data-slot=table-panel]`). Later list-view tasks call it
 * from their `captureView` prepare step with their own table spec.
 */
async function tableChecks(page: Page, variant: Variant, spec: TableSpec) {
  const table = page.getByRole("table", { name: spec.name });
  await expect(table.locator("tbody tr").first()).toBeVisible();
  const panel = page.locator("[data-slot=table-panel]").filter({ has: table });
  await page.mouse.move(0, 0);

  // Header cells: sentence case as written, 32px high.
  const headers = table.locator("thead th");
  for (const th of await headers.all()) {
    if (!(await th.isVisible())) continue;
    await expect(th).toHaveCSS("text-transform", "none");
    const box = (await th.boundingBox())!;
    // 32px plus at most the 1px hairline under the header row.
    expect(Math.round(box.height), "header row height").toBeGreaterThanOrEqual(32);
    expect(Math.round(box.height), "header row height").toBeLessThanOrEqual(33);
  }
  // Body rows: 36-40px, and no background at rest.
  for (const tr of await table.locator("tbody tr").all()) {
    const box = (await tr.boundingBox())!;
    expect(box.height, "body row height").toBeGreaterThanOrEqual(36);
    expect(box.height, "body row height").toBeLessThanOrEqual(41);
    await expect(tr).toHaveCSS("background-color", "rgba(0, 0, 0, 0)");
  }
  // No shadow on the panel, the table, its rows or its cells.
  const shadows = await panel.evaluate((el) =>
    [el, ...Array.from(el.querySelectorAll("[data-slot=table-container], table, tr, th, td"))]
      .map((e) => getComputedStyle(e).boxShadow)
      .filter((s) => s !== "none"),
  );
  expect(shadows, "box-shadow inside the table panel").toEqual([]);

  // The inactive sort icon is hidden until its header button is hovered or focused.
  const sortButton = table.getByRole("columnheader", { name: spec.inactiveSortHeader }).getByRole("button");
  const sortIcon = sortButton.locator("svg");
  await expect(sortIcon).toHaveCSS("opacity", "0");
  await sortButton.hover();
  await expect(sortIcon).toHaveCSS("opacity", "1");
  await page.mouse.move(0, 0);
  await expect(sortIcon).toHaveCSS("opacity", "0");
  await sortButton.focus();
  await page.keyboard.press("Shift+Tab");
  await page.keyboard.press("Tab");
  await expect(sortIcon).toHaveCSS("opacity", "1");
  await sortButton.blur();

  if (variant.width < 640) {
    expect(await page.evaluate(() => document.documentElement.scrollWidth), "horizontal scroll at 390px").toBeLessThanOrEqual(390);
    for (const name of spec.hiddenOnMobile) await expect(table.getByRole("columnheader", { name })).toBeHidden();
    for (const name of spec.keptOnMobile) await expect(table.getByRole("columnheader", { name })).toBeVisible();
  } else {
    for (const name of [...spec.hiddenOnMobile, ...spec.keptOnMobile]) {
      await expect(table.getByRole("columnheader", { name })).toBeVisible();
    }
  }
  // Every DEMO DATA label in the table stays visible at every width.
  for (const label of await table.getByText("DEMO DATA", { exact: true }).all()) await expect(label).toBeVisible();
}

const incidentsTable: TableSpec = {
  name: "Incidents",
  hiddenOnMobile: ["Project", "Created"],
  keptOnMobile: ["Title", "Severity", "Status"],
  inactiveSortHeader: "Severity",
};

test("incidents list", async ({ browser }) => {
  test.setTimeout(120_000);
  await captureView(browser, "incidents", async (page, variant) => {
    // Oldest first: earlier test runs add newer live incidents to the demo projects, which can fill the first page.
    await page.goto("/incidents?sort=createdAt&dir=asc");
    await expect(page.getByLabel("Filter by status")).toBeVisible();
    // The origin label, not the project name "... (DEMO DATA)", which sits in a column hidden at 390px.
    await expect(page.getByRole("main").getByText("DEMO DATA", { exact: true }).first()).toBeVisible();
    await tableChecks(page, variant, incidentsTable);
  });
});

const decidedTable: TableSpec = {
  name: "Decided actions",
  hiddenOnMobile: ["Incident", "Requested", "Decided", "Result"],
  keptOnMobile: ["Action", "Status", "Origin"],
  inactiveSortHeader: "Status",
};

test("approvals page: waiting cards and the decided actions table", async ({ browser }) => {
  test.setTimeout(120_000);
  await captureView(browser, "approvals", async (page, variant) => {
    // Its own decided approvals, so the table has rows on a fresh database whatever order the specs run in.
    await approvalsFixture(page);
    await page.goto("/approvals");
    await expect(page.getByRole("region", { name: "Waiting for approval" }).getByRole("heading")).toBeVisible();
    await tableChecks(page, variant, decidedTable);
    // Below sm the action text is the link to the incident.
    const firstAction = page.getByRole("table", { name: "Decided actions" }).locator("tbody tr").first().locator("td").first();
    if (variant.width < 640) await expect(firstAction.getByRole("link")).toBeVisible();
    else await expect(firstAction.getByRole("link")).toBeHidden();
  });
});

test("incident Proposed actions tab", async ({ browser }) => {
  test.setTimeout(90_000);
  await captureView(browser, "incident-actions", async (page) => {
    const id = await fixtureIncident(page);
    await page.goto(`/incidents/${id}#actions`);
    await expect(page.getByRole("list", { name: "Proposed actions" })).toBeVisible();
    // The fixture has fewer than one page (50) of actions, so no load-more strip shows.
    await expect(page.getByRole("button", { name: "Load more" })).toHaveCount(0);
  });
});

test("incidents list loading shows skeleton rows in the table panel", async ({ browser }) => {
  test.setTimeout(120_000);
  await captureView(browser, "incidents-loading", async (page) => {
    // Hold the list response so the loading state stays on screen for the capture.
    await page.route("**/api/v1/incidents*", async (route) => {
      if (route.request().method() === "GET") await new Promise((resolve) => setTimeout(resolve, 3_000));
      await route.continue().catch(() => undefined);
    });
    await page.goto("/incidents");
    const panel = page.locator("[data-slot=table-panel]");
    await expect(panel.locator("[role=status][aria-label=Loading]")).toBeVisible();
    await expect(panel.getByRole("table", { name: "Incidents" }).locator("thead th").first()).toBeVisible();
    await expect(page.locator(".animate-spin")).toHaveCount(0);
  });
});

test("new incident form with a project chosen", async ({ browser }) => {
  test.setTimeout(90_000);
  await captureView(browser, "incidents-new-project-chosen", async (page) => {
    await page.goto("/incidents/new");
    await choose(page, page.getByLabel("Project"), SAMPLE);
    await expect(page.getByLabel(/Affected service/)).toBeVisible();
    // Open the date popover once, then close it, so the check also covers what it rendered.
    await page.getByLabel(/When did it start/).click();
    const popover = page.locator("[data-slot=popover-content][data-open]");
    await expect(popover.getByRole("grid")).toBeVisible();
    await page.keyboard.press("Escape");
    await expect(popover).toHaveCount(0);
  });
});

test("incident Properties panel", async ({ browser }) => {
  test.setTimeout(90_000);
  await captureView(browser, "incident-properties", async (page) => {
    const id = await fixtureIncident(page);
    await page.goto(`/incidents/${id}#summary`);
    await expect(page.getByLabel("Severity")).toBeVisible();
    await expect(page.getByLabel("Affected service")).toBeVisible();
  });
});

test("integrations", async ({ browser }) => {
  test.setTimeout(90_000);
  await captureView(browser, "integrations", async (page) => {
    await page.goto("/integrations");
    await expect(page.getByLabel("Project", { exact: true })).toBeVisible();
  });
});

test("demo project detail with the members card", async ({ browser }) => {
  test.setTimeout(90_000);
  await captureView(browser, "project-detail", async (page) => {
    await page.goto(`/projects/${await projectId(page, INVENTORY)}`);
    await expect(page.getByRole("list", { name: "Project members" })).toBeVisible();
  });
});

test("demo project Recent incidents with View all incidents", async ({ browser }) => {
  test.setTimeout(90_000);
  await captureView(browser, "project-recent-incidents", async (page, variant) => {
    await page.goto(`/projects/${await projectId(page, SAMPLE)}`);
    const section = page.locator("section").filter({ has: page.getByRole("heading", { name: "Recent incidents" }) });
    await expect(section.getByText(/^\d+ of \d+ incidents?$/)).toBeVisible();
    const link = section.getByRole("link", { name: "View all incidents" });
    await expect(link).toHaveAttribute("data-slot", "button");
    await expect(link).toHaveAttribute("href", /^\/incidents\?projectId=[0-9a-f-]{36}$/);
    // Every DEMO DATA label on the rows stays visible at every width.
    for (const label of await section.getByText("DEMO DATA", { exact: true }).all()) await expect(label).toBeVisible();
    if (variant.width < 640) {
      expect(await page.evaluate(() => document.documentElement.scrollWidth), "horizontal scroll at 390px").toBeLessThanOrEqual(390);
    }
  });
});

test("demo project audit card", async ({ browser }) => {
  test.setTimeout(90_000);
  await captureView(browser, "project-audit", async (page, variant) => {
    await page.goto(`/projects/${await projectId(page, SAMPLE)}`);
    const trail = page.getByRole("list", { name: "Audit trail" });
    await trail.scrollIntoViewIfNeeded();
    await expect(trail).toBeVisible();
    const card = page.locator("[data-slot=card]").filter({ has: trail }).last();
    // The footer strip: count on the left, then the start marker or the text-only "Load older events" button.
    await expect(card.getByRole("status")).toHaveText(/^\d+ events? loaded$/);
    await expect(card.getByText("Start of the audit trail.").or(card.getByRole("button", { name: "Load older events" }))).toBeVisible();
    if (variant.width < 640) {
      expect(await page.evaluate(() => document.documentElement.scrollWidth), "horizontal scroll at 390px").toBeLessThanOrEqual(390);
    }
  });
});

const jobsTable: TableSpec = {
  name: "Jobs",
  hiddenOnMobile: ["Project", "Attempts", "Created", "Updated"],
  keptOnMobile: ["Incident", "State"],
  inactiveSortHeader: "State",
};

/**
 * Test fixture for the jobs table, served in place of /admin/jobs: the demo user is not an administrator, so the
 * real API answers 403. Titles say "(test data)"; the response has the real `{ counts, total, items }` shape.
 */
function jobsFixture(): unknown {
  const at = (minutes: number) => new Date(Date.UTC(2026, 0, 15, 10, 0) - minutes * 60_000).toISOString();
  const states = ["DeadLettered", "Failed", "Succeeded", "Running"] as const;
  const items = states.map((status, n) => ({
    jobId: `00000000-0000-4000-8000-00000000000${n + 1}`,
    investigationId: `00000000-0000-4000-8000-00000000010${n + 1}`,
    incidentId: `00000000-0000-4000-8000-00000000020${n + 1}`,
    incidentTitle: `Operations visual fixture ${n + 1} (test data)`,
    projectId: "00000000-0000-4000-8000-000000000300",
    projectName: "Visual fixture project (test data)",
    status,
    investigationStatus: status === "Succeeded" ? "Completed" : status === "Running" ? "Running" : "Failed",
    attempts: status === "DeadLettered" ? 3 : 1,
    maxAttempts: 3,
    lastError: status === "DeadLettered" || status === "Failed"
      ? "Model endpoint timed out after 60 seconds while building the triage summary for this incident (test data)"
      : null,
    createdAt: at(120 + n),
    updatedAt: at(n),
  }));
  return { counts: { Queued: 0, Running: 1, Succeeded: 1, Failed: 1, DeadLettered: 1 }, total: items.length, items };
}

test("operations page", async ({ browser }) => {
  test.setTimeout(120_000);
  await captureView(browser, "settings-operations", async (page, variant) => {
    await showAdminControls(page);
    await page.route((url) => url.pathname === "/api/v1/admin/jobs", (route) => route.fulfill({ json: jobsFixture() }));
    await page.goto("/settings/operations");
    await expect(page.getByRole("combobox", { name: "Job status" })).toContainText("DeadLettered");
    await choose(page, page.getByRole("combobox", { name: "Job status" }), "All states");
    await expect(page).toHaveURL(/status=All/);
    await tableChecks(page, variant, jobsTable);
    // The last error is one muted, truncated line in the Incident cell, not a boxed block.
    const error = page.getByRole("table", { name: "Jobs" }).locator("tbody tr").first().locator("td").first().locator("p");
    await expect(error).toHaveCSS("white-space", "nowrap");
    await expect(error).toHaveCSS("text-overflow", "ellipsis");
    await expect(page.getByRole("table", { name: "Jobs" }).locator("pre")).toHaveCount(0);
  });
});

const usersTable: TableSpec = {
  name: "Users",
  hiddenOnMobile: ["Email", "Created"],
  keptOnMobile: ["Name", "Role", "Origin"],
  inactiveSortHeader: "Role",
};

/**
 * Test fixture for the users table, served in place of /users: the demo user is not an administrator, so the real
 * API answers 403. Names say "(test data)"; one row is Demo origin so its DEMO DATA label is checked too.
 */
function usersFixture(): unknown[] {
  return [
    { id: "00000000-0000-4000-8000-000000000401", email: "admin@example.test", displayName: "Visual fixture admin (test data)", isAdmin: true, origin: "Live", createdAt: "2026-01-10T09:00:00.000Z" },
    { id: "00000000-0000-4000-8000-000000000402", email: "demo@example.test", displayName: "Visual fixture demo user (test data)", isAdmin: false, origin: "Demo", createdAt: "2026-01-11T09:00:00.000Z" },
    { id: "00000000-0000-4000-8000-000000000403", email: "responder-with-a-long-address@example.test", displayName: "Visual fixture responder (test data)", isAdmin: false, origin: "Live", createdAt: "2026-01-12T09:00:00.000Z" },
  ];
}

test("settings users table", async ({ browser }) => {
  test.setTimeout(120_000);
  await captureView(browser, "settings-users", async (page, variant) => {
    await showAdminControls(page);
    const users = usersFixture();
    await page.route((url) => url.pathname === "/api/v1/users", (route) =>
      route.request().method() === "GET"
        ? route.fulfill({ json: users, headers: { "X-Total-Count": String(users.length) } })
        : route.continue());
    await page.goto("/settings");
    const table = page.getByRole("table", { name: "Users" });
    await expect(table).toBeVisible();
    await expect(page.getByRole("main").getByRole("status").filter({ hasText: /^1–3 of 3$/ })).toBeVisible();
    await tableChecks(page, variant, usersTable);
    // Role is plain text; below sm the email is a second line in the Name cell.
    await expect(table.locator("tbody tr").first().locator("[data-slot=badge]").filter({ hasText: "Administrator" })).toHaveCount(0);
    const nameCellEmail = table.locator("tbody tr").first().locator("td").first().getByText("admin@example.test");
    if (variant.width < 640) await expect(nameCellEmail).toBeVisible();
    else await expect(nameCellEmail).toBeHidden();
  });
});

test("projects list with the filter and sort toolbar", async ({ browser }) => {
  test.setTimeout(90_000);
  await captureView(browser, "projects", async (page, variant) => {
    await page.goto("/projects?sort=name&dir=asc");
    const filter = page.getByLabel("Filter projects by name");
    const sort = page.getByRole("combobox", { name: "Sort projects" });
    await expect(sort).toHaveText("Name A–Z");
    // One 32px toolbar row at desktop width; at 390px the row wraps and every line stays 32px.
    for (const control of [filter, sort]) expect(Math.round((await control.boundingBox())!.height), "toolbar control height").toBe(32);
    if (variant.width >= 640) {
      expect(Math.round((await filter.boundingBox())!.y), "filter and sort share one row").toBe(Math.round((await sort.boundingBox())!.y));
    }
    const card = page.getByRole("main").getByRole("link").filter({ hasText: INVENTORY });
    await expect(card).toBeVisible();
    await expect(card.getByText("DEMO DATA", { exact: true })).toBeVisible();
    if (variant.width < 640) {
      expect(await page.evaluate(() => document.documentElement.scrollWidth), "horizontal scroll at 390px").toBeLessThanOrEqual(390);
    }
  });
});

test("search results with totals and the footer strip", async ({ browser }) => {
  test.setTimeout(90_000);
  await captureView(browser, "search-checkout", async (page, variant) => {
    await page.goto("/search?q=checkout");
    const incidents = page.getByRole("region", { name: "Matching incidents" });
    await expect(incidents.getByRole("heading", { name: /^Incidents \(\d+ of \d+\)$/ })).toBeVisible();
    await expect(incidents.getByRole("status")).toHaveText(/^\d+ of \d+$/);
    await expect(page.getByLabel("Search incidents and evidence")).toHaveValue("checkout");
    for (const label of await page.getByRole("main").getByText("DEMO DATA", { exact: true }).all()) await expect(label).toBeVisible();
    await expect(page.locator(".animate-spin")).toHaveCount(0);
    if (variant.width < 640) {
      expect(await page.evaluate(() => document.documentElement.scrollWidth), "horizontal scroll at 390px").toBeLessThanOrEqual(390);
    }
  });
});

// Log detection (spec auto-incidents-from-logs, task 5.5). captureView already runs noBrowserDefaults and the
// button-icon check on every capture, so these two pages are not added to e2e/controls.spec.ts as well.

/**
 * The test project e2e/detection.spec.ts uses, found or created by the same name. The helper is repeated here
 * because Playwright does not allow one test file to import another.
 */
const DETECTION_PROJECT = "Detection spec project (test data)";

async function detectionProject(page: Page): Promise<string> {
  const projects = (await (await page.request.get("/api/v1/projects")).json()) as { id: string; name: string }[];
  const existing = projects.find((p) => p.name === DETECTION_PROJECT)?.id;
  if (existing) return existing;
  const created = await page.request.post("/api/v1/projects", {
    data: { name: DETECTION_PROJECT, description: "Created by e2e/detection.spec.ts to check log detection. Test data, not a real project." },
  });
  expect(created.ok()).toBeTruthy();
  return ((await created.json()) as { id: string }).id;
}

test("project page with the Detect incidents from logs card for an owner", async ({ browser }) => {
  test.setTimeout(90_000);
  await captureView(browser, "project-detection-card", async (page, variant) => {
    // The settings are left as they are: detection.spec.ts may be changing them in another worker.
    await page.goto(`/projects/${await detectionProject(page)}`);
    const card = page.locator("[data-slot=card]").filter({ hasText: "Detect incidents from logs" });
    await card.scrollIntoViewIfNeeded();
    await expect(card.getByLabel("Minimum level")).toBeVisible();
    await expect(card.getByRole("button", { name: "Save settings" })).toBeVisible();
    if (variant.width < 640) {
      expect(await page.evaluate(() => document.documentElement.scrollWidth), "horizontal scroll at 390px").toBeLessThanOrEqual(390);
    }
  });
});

/**
 * Seeded by mocking rather than waiting on the worker: the real controls fixture incident is shown with source
 * `auto:logs` in this browser's copy of GET /incidents/{id}, and both detection endpoints are served from this test
 * data. The API's stored incident is not changed. The burst and its records say "(test data)", carry the Demo origin
 * so they show DEMO DATA, and the message holds a fake value already in the API's redacted form.
 */
function detectionFixture(incidentId: string) {
  const at = (seconds: number) => new Date(Date.UTC(2026, 0, 15, 10, 0) + seconds * 1_000).toISOString();
  const service = "visual-fixture-service (test data)";
  const record = {
    id: "00000000-0000-4000-8000-000000000501",
    incidentId,
    service,
    messagePattern: "Payment gateway rejected the charge, password=[REDACTED:secret]",
    windowStart: at(0),
    windowEnd: at(300),
    windowMinutes: 5,
    threshold: 3,
    recordCount: 3,
    highestLevel: "error",
    firstLoggedAt: at(20),
    lastLoggedAt: at(80),
    outcome: "Opened",
    fromLookBack: true,
    origin: "Demo",
    createdAt: at(360),
  };
  const logs = [20, 50, 80].map((s, n) => ({
    id: `00000000-0000-4000-8000-00000000060${n + 1}`,
    loggedAt: at(s),
    level: "error",
    service,
    message: "Payment gateway rejected the charge, password=[REDACTED:secret] (test data)",
    origin: "Demo",
  }));
  return { records: [record], logs };
}

test("auto-detected incident Summary tab with Detection evidence open", async ({ browser }) => {
  test.setTimeout(90_000);
  await captureView(browser, "incident-detection-evidence", async (page, variant) => {
    const id = await fixtureIncident(page);
    const { records, logs } = detectionFixture(id);
    await page.route((url) => url.pathname === `/api/v1/incidents/${id}`, async (route) => {
      if (route.request().method() !== "GET") return route.continue();
      const response = await route.fetch();
      const incident = (await response.json()) as Record<string, unknown>;
      await route.fulfill({ response, json: { ...incident, source: "auto:logs" } });
    });
    await page.route((url) => url.pathname === `/api/v1/incidents/${id}/detections`, (route) =>
      route.fulfill({ json: records, headers: { "X-Total-Count": String(records.length) } }));
    await page.route((url) => url.pathname === `/api/v1/incidents/${id}/detections/logs`, (route) =>
      route.fulfill({ json: logs, headers: { "X-Total-Count": String(logs.length) } }));

    await page.goto(`/incidents/${id}#summary`);
    await expect(page.getByText("Detected from logs").first()).toBeVisible();
    await expect(page.getByText("Detection evidence", { exact: true })).toBeVisible();
    // The newest burst starts open, so its matching log records show without a click.
    const bursts = page.getByRole("list", { name: "Detection records" });
    await expect(bursts.getByRole("button", { name: "Hide matching log records" })).toHaveAttribute("aria-expanded", "true");
    const table = page.getByRole("table", { name: "Matching log records" });
    await expect(table.locator("tbody tr")).toHaveCount(logs.length);
    await expect(page.getByText(`${logs.length} of ${logs.length} matching records`)).toBeVisible();
    for (const label of await bursts.getByText("DEMO DATA", { exact: true }).all()) await expect(label).toBeVisible();
    await table.scrollIntoViewIfNeeded();
    if (variant.width < 640) {
      expect(await page.evaluate(() => document.documentElement.scrollWidth), "horizontal scroll at 390px").toBeLessThanOrEqual(390);
    }
  });
});

test("sign-in page", async ({ browser }) => {
  test.setTimeout(90_000);
  await captureView(browser, "login", async (page) => {
    await page.goto("/login");
    await expect(page.getByRole("button", { name: "Explore the demo" })).toBeVisible();
    await expect(page.getByRole("button", { name: "Sign in" })).toBeVisible();
  }, { signedIn: false });
});
