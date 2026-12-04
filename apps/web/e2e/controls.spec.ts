import { expect, test, type Locator, type Page } from "@playwright/test";
import { buttonIconViolations } from "./controls";

// Part B (controls and icons) checks. Requires the demo profile: the demo sign-in and the seeded demo projects.

const SAMPLE = "Sample e-commerce (DEMO DATA)";
const INVENTORY = "Inventory service (DEMO DATA)";
/** One incident this spec reuses across runs, so test incidents do not pile up in the demo data. */
const FIXTURE_TITLE = "Controls spec fixture (test data)";

// Interaction adapters. Every interaction with a replaced control goes through these, so the fixing tasks switch
// their bodies (B1: `choose`, B2: `setStartTime` from ./controls) without touching any expected value.
async function pick(page: Page, trigger: Locator, option: string) {
  void page;
  await trigger.selectOption({ label: option });
}

async function signIn(page: Page) {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
}

interface Named { id: string; name: string }

async function projectsByName(page: Page): Promise<Named[]> {
  const response = await page.request.get("/api/v1/projects");
  expect(response.ok()).toBeTruthy();
  return (await response.json()) as Named[];
}

async function idOf(page: Page, name: string): Promise<string> {
  const project = (await projectsByName(page)).find((p) => p.name === name);
  if (!project) throw new Error(`Demo project "${name}" not found`);
  return project.id;
}

/** Finds or creates the reusable fixture incident in the sample demo project, with exactly one proposed action. */
async function fixtureIncident(page: Page): Promise<string> {
  const found = await page.request.get(`/api/v1/incidents?q=${encodeURIComponent(FIXTURE_TITLE)}`);
  expect(found.ok()).toBeTruthy();
  const items = ((await found.json()) as { items: { id: string; title: string }[] }).items;
  let id = items.find((i) => i.title === FIXTURE_TITLE)?.id;
  if (!id) {
    const created = await page.request.post("/api/v1/incidents", {
      data: {
        projectId: await idOf(page, SAMPLE), title: FIXTURE_TITLE, severity: "Low", serviceId: null, occurredAt: null,
        description: "Reused by e2e/controls.spec.ts to check form controls. Test data, not a real incident.",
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

/**
 * The demo user is not an administrator, so /settings/operations would only show "Administrators only". This marks
 * the signed-in user as an administrator in this browser's copy of /auth/me only, so the page renders its "Job status"
 * control. The API still enforces the role and answers 403 for /admin/jobs, which the page shows as an error.
 */
async function showAdminControls(page: Page) {
  await page.route("**/api/v1/auth/me", async (route) => {
    const response = await route.fetch();
    const me = (await response.json()) as Record<string, unknown>;
    await route.fulfill({ response, json: { ...me, isAdmin: true } });
  });
}

const severities = ["Critical", "High", "Medium", "Low"] as const;
const incidentStatuses = ["Open", "Investigating", "Resolved"] as const;

test.describe("Part B bug condition exploration", () => {
  test("no native select on pages with dropdowns", async ({ page }) => {
    test.fail(true, "Bug condition exploration: enabled by task B1");
    await signIn(page);
    const counts: Record<string, number> = {};

    await page.goto("/incidents");
    await pick(page, page.getByLabel("Filter by project"), SAMPLE);
    await expect(page.getByLabel("Filter by service")).toBeVisible();
    counts["/incidents"] = await page.locator("select").count();

    await page.goto("/incidents/new");
    await pick(page, page.getByLabel("Project"), SAMPLE);
    await expect(page.getByLabel("Affected service (optional)")).toBeVisible();
    counts["/incidents/new"] = await page.locator("select").count();

    const id = await fixtureIncident(page);
    await page.goto(`/incidents/${id}#summary`);
    await expect(page.getByLabel("Affected service", { exact: true })).toBeVisible();
    counts["incident Properties panel"] = await page.locator("select").count();

    await showAdminControls(page);
    await page.goto("/settings/operations");
    await expect(page.getByLabel("Job status")).toBeVisible();
    counts["/settings/operations"] = await page.locator("select").count();

    expect(counts).toEqual({ "/incidents": 0, "/incidents/new": 0, "incident Properties panel": 0, "/settings/operations": 0 });
  });

  test("severity and status options show the badge icon", async ({ page }) => {
    test.fail(true, "Bug condition exploration: enabled by task B1");
    await signIn(page);
    // Opens the control, then counts the icons in each value option ("Any …" items carry no icon by design).
    const optionIcons = async (trigger: Locator, names: readonly string[], where: string) => {
      await expect(trigger).toBeVisible();
      await trigger.click();
      const option = (name: string) => page.getByRole("option", { name, exact: true });
      await expect(option(names[0]!)).toHaveCount(1);
      const icons: Record<string, number> = {};
      for (const name of names) icons[name] = await option(name).locator("svg").count();
      await page.keyboard.press("Escape");
      expect.soft(icons, `${where}: icons per option`).toEqual(Object.fromEntries(names.map((n) => [n, 1])));
    };

    await page.goto("/incidents");
    await optionIcons(page.getByLabel("Filter by severity"), severities, "Filter by severity");
    await optionIcons(page.getByLabel("Filter by status"), incidentStatuses, "Filter by status");

    await page.goto("/incidents/new");
    await optionIcons(page.getByLabel("Severity"), severities, "Severity (new incident)");

    const id = await fixtureIncident(page);
    await page.goto(`/incidents/${id}#summary`);
    await optionIcons(page.getByLabel("Severity"), severities, "Severity (Properties)");
  });

  test("the start time is not a datetime-local input", async ({ page }) => {
    test.fail(true, "Bug condition exploration: enabled by task B2");
    await signIn(page);
    await page.goto("/incidents/new");
    await expect(page.getByLabel(/When did it start/)).toBeVisible();
    expect(await page.locator("input[type=datetime-local]").count()).toBe(0);
  });

  test("the payload preview is not a details disclosure", async ({ page }) => {
    test.fail(true, "Bug condition exploration: enabled by task B3");
    await signIn(page);
    const id = await fixtureIncident(page);
    await page.goto(`/incidents/${id}#actions`);
    const actions = page.getByRole("list", { name: "Proposed actions" });
    await expect(actions.getByRole("listitem")).toHaveCount(1);
    expect(await page.locator("details").count()).toBe(0);
  });

  test("the quick search box draws no browser clear button", async ({ page }) => {
    test.fail(true, "Bug condition exploration: enabled by task B3");
    await signIn(page);
    const box = page.getByRole("searchbox", { name: "Quick search" });
    await box.fill("checkout");
    const appearance = await box.evaluate((el) => getComputedStyle(el, "::-webkit-search-cancel-button").getPropertyValue("-webkit-appearance"));
    expect(appearance).toBe("none");
  });

  test("buttons carry one icon by the icon rule", async ({ page }) => {
    test.fail(true, "Bug condition exploration: enabled by task B4");
    await signIn(page);
    const id = await fixtureIncident(page);
    const inventory = await idOf(page, INVENTORY);
    const pages: [string, string, () => Promise<void>][] = [
      ["/incidents", "/incidents", async () => { await expect(page.getByLabel("Filter by status")).toBeVisible(); }],
      ["incident Proposed actions tab", `/incidents/${id}#actions`, async () => {
        await expect(page.getByRole("list", { name: "Proposed actions" })).toBeVisible();
      }],
      ["/integrations", "/integrations", async () => { await expect(page.getByLabel("Project", { exact: true })).toBeVisible(); }],
      ["demo project detail", `/projects/${inventory}`, async () => { await expect(page.getByRole("list", { name: "Project members" })).toBeVisible(); }],
      // The demo account has no password and is not an administrator, so /settings would hold no button at all.
      // Rendering the administrator sections shows "Create user" (and "Try again" for the refused /users request).
      ["/settings", "/settings", async () => {
        await showAdminControls(page);
        await page.reload();
        await expect(page.getByRole("button", { name: "Create user" })).toBeVisible();
      }],
    ];
    for (const [label, url, ready] of pages) {
      await page.goto(url);
      await ready();
      expect.soft(await buttonIconViolations(page), label).toEqual([]);
    }
  });
});
