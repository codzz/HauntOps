import { expect, test, type Browser, type Page } from "@playwright/test";

// Screenshots for the hand review against design "Visual design rules" and the Part B control rules. Requires the
// demo profile. Images go to test-results/ and are not committed as golden images.

const SAMPLE = "Sample e-commerce (DEMO DATA)";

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
async function captureView(browser: Browser, view: string, prepare: (page: Page, variant: Variant) => Promise<void>) {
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
      await signIn(page);
      await prepare(page, variant);
      if (variant.dark) await expect(page.locator("html")).toHaveClass(/\bdark\b/);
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
