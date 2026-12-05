import { expect, test, type Locator, type Page, type Request } from "@playwright/test";
import { buttonIconViolations, choose, setStartTime } from "./controls";
import { formatLocalDate, parseTime } from "../src/lib/local-time";

// Part B (controls and icons) checks. Requires the demo profile: the demo sign-in and the seeded demo projects.

const SAMPLE = "Sample e-commerce (DEMO DATA)";
const INVENTORY = "Inventory service (DEMO DATA)";
/** One incident this spec reuses across runs, so test incidents do not pile up in the demo data. */
const FIXTURE_TITLE = "Controls spec fixture (test data)";

// Interaction adapters. Every interaction with a replaced control goes through these, so the fixing tasks switch
// their bodies (B1: `choose`, B2: `setStartTime` from ./controls) without touching any expected value.
async function pick(page: Page, trigger: Locator, option: string) {
  await choose(page, trigger, option);
}

/** Sets "When did it start?" to a local date ("YYYY-MM-DD") and a 24-hour time ("HH:MM"). */
async function enterStartTime(page: Page, isoDate: string, time: string) {
  await setStartTime(page, isoDate, time);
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

async function servicesOf(page: Page, projectId: string): Promise<Named[]> {
  const response = await page.request.get(`/api/v1/projects/${projectId}/services`);
  expect(response.ok()).toBeTruthy();
  return (await response.json()) as Named[];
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

// A route handler can still be running when a test ends (for example a late /auth/me); drop it without failing.
test.afterEach(async ({ page }) => {
  await page.unrouteAll({ behavior: "ignoreErrors" });
});

const severities = ["Critical", "High", "Medium", "Low"] as const;
const incidentStatuses = ["Open", "Investigating", "Resolved"] as const;

test.describe("Part B bug condition exploration", () => {
  test("no native select on pages with dropdowns", async ({ page }) => {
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
    await signIn(page);
    // Opens the control, then counts the icons in each value option ("Any …" items carry no icon by design).
    // The check mark on the selected option is not a badge icon, so only the option's text part is counted.
    const optionIcons = async (trigger: Locator, names: readonly string[], where: string) => {
      await expect(trigger).toBeVisible();
      await trigger.click();
      const option = (name: string) => page.getByRole("option", { name, exact: true });
      await expect(option(names[0]!)).toHaveCount(1);
      const icons: Record<string, number> = {};
      for (const name of names) icons[name] = await option(name).locator("[data-slot=select-item-text] svg").count();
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
    await signIn(page);
    await page.goto("/incidents/new");
    await expect(page.getByLabel(/When did it start/)).toBeVisible();
    expect(await page.locator("input[type=datetime-local]").count()).toBe(0);
  });

  test("the payload preview is not a details disclosure", async ({ page }) => {
    await signIn(page);
    const id = await fixtureIncident(page);
    await page.goto(`/incidents/${id}#actions`);
    const actions = page.getByRole("list", { name: "Proposed actions" });
    await expect(actions.getByRole("listitem")).toHaveCount(1);
    expect(await page.locator("details").count()).toBe(0);

    // The trigger reports its state and the chevron turns when the panel opens.
    const trigger = actions.getByRole("button", { name: "Exactly what will be sent" });
    const chevron = trigger.locator("svg");
    await expect(trigger).toHaveAttribute("aria-expanded", "false");
    // Tailwind's rotate-90 sets the CSS `rotate` property, so both it and `transform` are read.
    const turn = (el: Element) => `${getComputedStyle(el).rotate} ${getComputedStyle(el).transform}`;
    const closed = await chevron.evaluate(turn);
    await trigger.focus();
    await page.keyboard.press("Enter");
    await expect(trigger).toHaveAttribute("aria-expanded", "true");
    await expect(actions.locator("pre")).toBeVisible();
    await expect.poll(() => chevron.evaluate(turn)).not.toBe(closed);
    await page.keyboard.press("Enter");
    await expect(trigger).toHaveAttribute("aria-expanded", "false");
  });

  test("the quick search box draws no browser clear button", async ({ page }) => {
    await signIn(page);
    const box = page.getByRole("searchbox", { name: "Quick search" });
    await box.fill("checkout");
    // Chromium answers getComputedStyle for this non-standard pseudo-element with the input's own style, so the box
    // sets `appearance: none` on itself as well as on the cancel button that it hides.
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

// Property 6 fix checks for B1: every replaced dropdown is the app Select, not a native control.

/**
 * Checks one Select: a 32px `combobox` with the old name whose popup opens under the trigger, and whose selected option
 * has `aria-selected="true"` and a visible check mark. With `option`, it first chooses that option.
 */
async function checkSelect(page: Page, trigger: Locator, name: string, option?: string) {
  await expect(trigger, name).toHaveRole("combobox");
  await expect(trigger, name).toHaveAccessibleName(name);
  expect((await trigger.boundingBox())?.height, `${name}: trigger height`).toBe(32);
  if (option) await choose(page, trigger, option);
  await trigger.click();
  const popup = page.locator("[data-slot=select-content][data-open]");
  await expect(popup, `${name}: popup`).toBeVisible();
  // Under the trigger, never over it. Near the bottom of the viewport the popup flips above (data-side="top"), like
  // DropdownMenu; it still must not cover the trigger.
  await expect.poll(async () => {
    const t = await trigger.boundingBox();
    const p = await popup.boundingBox();
    if (!t || !p) return "not measured";
    const side = await popup.getAttribute("data-side");
    if (side === "bottom") return p.y >= t.y + t.height ? "ok" : `bottom popup starts at ${p.y}, trigger ends at ${t.y + t.height}`;
    if (side === "top") return p.y + p.height <= t.y ? "ok" : `top popup ends at ${p.y + p.height}, trigger starts at ${t.y}`;
    return `side ${side}`;
  }, { message: `${name}: popup opens beside the trigger, not over it` }).toBe("ok");
  const selected = popup.locator("[role=option][aria-selected=true]");
  await expect(selected, `${name}: one selected option`).toHaveCount(1);
  if (option) await expect(selected, `${name}: selected option`).toContainText(option);
  await expect(selected.locator("[data-slot=select-item-indicator] svg"), `${name}: check mark`).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(popup, `${name}: popup closes`).toBeHidden();
}

test.describe("Part B fix checks (B1 Select)", () => {
  test("a visible label resolves to the Select trigger", async ({ page }) => {
    await signIn(page);
    await page.goto("/incidents/new");
    await expect(page.getByLabel("Project")).toHaveRole("combobox");
  });

  test("every replaced select is a 32px combobox whose popup opens under it", async ({ page }) => {
    test.setTimeout(90_000);
    await signIn(page);
    const services = await servicesOf(page, await idOf(page, SAMPLE));

    await page.goto("/incidents");
    await checkSelect(page, page.getByLabel("Filter by project"), "Filter by project", SAMPLE);
    await checkSelect(page, page.getByLabel("Filter by service"), "Filter by service", services[0]!.name);
    await checkSelect(page, page.getByLabel("Filter by status"), "Filter by status", "Investigating");
    await checkSelect(page, page.getByLabel("Filter by severity"), "Filter by severity", "Medium");

    await page.goto("/incidents/new");
    await checkSelect(page, page.getByLabel("Project"), "Project", SAMPLE);
    await checkSelect(page, page.getByLabel("Affected service (optional)"), "Affected service (optional)", services[0]!.name);
    await checkSelect(page, page.getByLabel("Severity"), "Severity", "Low");

    // The Properties panel saves on change, so only the current selection is checked there.
    const id = await fixtureIncident(page);
    await page.goto(`/incidents/${id}#summary`);
    await expect(page.getByLabel("Affected service", { exact: true })).toBeEnabled();
    await checkSelect(page, page.getByLabel("Severity"), "Severity");
    await checkSelect(page, page.getByLabel("Affected service", { exact: true }), "Affected service");

    await page.goto(`/projects/${await idOf(page, INVENTORY)}`);
    await checkSelect(page, page.getByLabel("Role"), "Role", "Owner");

    await page.goto("/integrations");
    await checkSelect(page, page.getByLabel("Project", { exact: true }), "Project");

    await showAdminControls(page);
    await page.goto("/settings/operations");
    await checkSelect(page, page.getByLabel("Job status"), "Job status");
  });

  test("severity and status values show the badge icon on the trigger", async ({ page }) => {
    await signIn(page);
    const valueIcons = (trigger: Locator) => trigger.locator("[data-slot=select-value] svg");

    await page.goto("/incidents");
    const status = page.getByLabel("Filter by status");
    const severity = page.getByLabel("Filter by severity");
    await expect(valueIcons(status)).toHaveCount(0);
    await choose(page, status, "Resolved");
    await expect(valueIcons(status)).toHaveCount(1);
    await choose(page, severity, "Critical");
    await expect(valueIcons(severity)).toHaveCount(1);

    await page.goto("/incidents/new");
    const newSeverity = page.getByLabel("Severity");
    await expect(newSeverity).toHaveText("High");
    await expect(valueIcons(newSeverity)).toHaveCount(1);
    await choose(page, newSeverity, "Medium");
    await expect(valueIcons(newSeverity)).toHaveCount(1);
  });

  test("keyboard: Enter opens, arrows move, Enter chooses, Escape closes without a change", async ({ page }) => {
    await signIn(page);
    await page.goto("/incidents");
    const status = page.getByLabel("Filter by status");
    const popup = page.locator("[data-slot=select-content][data-open]");
    await expect(status).toHaveText("Any status");

    const request = page.waitForRequest(isIncidentList);
    await status.focus();
    await page.keyboard.press("Enter");
    await expect(popup).toBeVisible();
    await expect(page.getByRole("option", { name: "Any status", exact: true })).toHaveAttribute("data-highlighted", "");
    await page.keyboard.press("ArrowDown");
    await expect(page.getByRole("option", { name: "Open", exact: true })).toHaveAttribute("data-highlighted", "");
    await page.keyboard.press("Enter");
    await expect(popup).toBeHidden();
    await expect(status).toHaveText("Open");
    await expect(status).toBeFocused();
    expect(new URL((await request).url()).searchParams.toString()).toBe("status=Open");

    await page.keyboard.press("Enter");
    await expect(popup).toBeVisible();
    await page.keyboard.press("ArrowDown");
    await page.keyboard.press("Escape");
    await expect(popup).toBeHidden();
    await expect(status).toHaveText("Open");
    await expect(status).toBeFocused();
  });
});

// Property 6 fix checks for B2: the start time is a calendar popover plus an HH:MM text field.

const TIME_ERROR = "Enter the time as HH:MM, for example 14:30.";

/** Runs the app's own parser and date formatter in the page (its time zone), from their source. */
function inPage(body: string): string {
  return `(() => { const parseTime = ${parseTime.toString()}; const formatLocalDate = ${formatLocalDate.toString()}; ${body} })()`;
}

test.describe("Part B fix checks (B2 start time)", () => {
  test("setStartTime then Clear start time empties both parts", async ({ page }) => {
    await signIn(page);
    await page.goto("/incidents/new");
    await expect(page.getByLabel(/When did it start/)).toHaveCount(1);
    const trigger = page.getByLabel("When did it start? (optional, your local time)", { exact: true });
    const time = page.getByLabel("Start time (24-hour, HH:MM)");
    await expect(trigger).toHaveText("Pick a date");
    await expect(page.getByRole("button", { name: "Clear start time" })).toHaveCount(0);

    await setStartTime(page, "2026-01-15", "10:05");
    await expect(trigger).not.toHaveText("Pick a date");
    await expect(time).toHaveValue("10:05");
    await page.getByRole("button", { name: "Clear start time" }).click();
    await expect(trigger).toHaveText("Pick a date");
    await expect(time).toHaveValue("");
    await expect(page.getByRole("button", { name: "Clear start time" })).toHaveCount(0);
  });

  test("a date without a time shows the time error and sends nothing", async ({ page }) => {
    await signIn(page);
    await startNewIncident(page);
    await pick(page, page.getByLabel("Project"), SAMPLE);
    const creates: string[] = [];
    page.on("request", (r) => { if (isIncidentCreate(r)) creates.push(r.url()); });

    await setStartTime(page, "2026-01-15", "");
    await expect(page.getByLabel("Start time (24-hour, HH:MM)")).toBeFocused();
    await page.getByRole("button", { name: "Create incident" }).click();
    await expect(page.getByText(TIME_ERROR)).toBeVisible();
    await expect(page.getByLabel("Start time (24-hour, HH:MM)")).toHaveAttribute("aria-invalid", "true");
    await page.waitForTimeout(1000);
    expect(creates).toEqual([]);

    // A time with no date asks for the date instead.
    await page.getByRole("button", { name: "Clear start time" }).click();
    await page.getByLabel("Start time (24-hour, HH:MM)").fill("14:30");
    await expect(page.getByText("Pick a date for this time.")).toBeVisible();
    await expect(page.getByLabel(/When did it start/)).toHaveAttribute("aria-invalid", "true");
  });

  test("1430 normalises to 14:30 on blur", async ({ page }) => {
    await signIn(page);
    await page.goto("/incidents/new");
    const time = page.getByLabel("Start time (24-hour, HH:MM)");
    await time.fill("1430");
    await time.blur();
    await expect(time).toHaveValue("14:30");
  });

  test("the time parser accepts H:MM, HH:MM, HMM and HHMM within 0-23 and 0-59", async ({ page }) => {
    await page.goto("/login");
    const cases = ["0:00", "9:05", "09:05", "905", "2359", "24:00", "12:60", "ab"];
    const parsed = await page.evaluate(inPage(`return ${JSON.stringify(cases)}.map((c) => parseTime(c));`));
    expect(parsed).toEqual(["00:00", "09:05", "09:05", "09:05", "23:59", null, null, null]);
    const wrong = await page.evaluate(inPage(`
      const wrong = [];
      for (let h = 0; h < 24; h++) for (let m = 0; m < 60; m++) {
        const v = String(h).padStart(2, "0") + ":" + String(m).padStart(2, "0");
        if (parseTime(v) !== v) wrong.push(v);
      }
      return wrong;`));
    expect(wrong).toEqual([]);
  });

  test("a local-midnight date keeps its day on daylight-saving change days", async ({ browser }) => {
    // America/New_York moves to summer time at 02:00 on 2026-03-08; America/Santiago skips midnight itself on
    // 2025-09-07, so new Date(y, m, d) lands at 01:00 that day.
    const cases: [string, [number, number, number], string][] = [
      ["America/New_York", [2026, 2, 8], "2026-03-08"],
      ["America/Santiago", [2025, 8, 7], "2025-09-07"],
    ];
    for (const [timezoneId, [y, m, d], want] of cases) {
      const context = await browser.newContext({ timezoneId, baseURL: test.info().project.use.baseURL });
      try {
        const page = await context.newPage();
        await page.goto("/login");
        const got = await page.evaluate(inPage(`return formatLocalDate(new Date(${y}, ${m}, ${d}));`));
        expect(got, timezoneId).toBe(want);
      } finally {
        await context.close();
      }
    }
  });
});

// Property 8 (preservation): the values, names and validation the controls produce today. The expected values below
// were observed on the native controls before any replacement; only the `pick`/`enterStartTime` bodies may change.
// Ids differ per installation, so expected values name records and the ids are looked up through the API.

const isIncidentList = (r: Request) => r.method() === "GET" && new URL(r.url()).pathname === "/api/v1/incidents";
const isIncidentCreate = (r: Request) => r.method() === "POST" && new URL(r.url()).pathname === "/api/v1/incidents";

/** Records POST /api/v1/incidents and aborts it, so the form sends its real body but no incident is stored. */
async function abortIncidentCreates(page: Page) {
  await page.route("**/api/v1/incidents", (route) => (route.request().method() === "POST" ? route.abort() : route.continue()));
}

/** The query string of the incidents list request the action causes. */
async function listQueryAfter(page: Page, action: () => Promise<void>): Promise<string> {
  const request = page.waitForRequest(isIncidentList);
  await action();
  return new URL((await request).url()).searchParams.toString();
}

/** Clicks "Create incident" and returns the body it posted (the request is aborted by `abortIncidentCreates`). */
async function submitNewIncident(page: Page): Promise<Record<string, unknown>> {
  const request = page.waitForRequest(isIncidentCreate);
  await page.getByRole("button", { name: "Create incident" }).click();
  const body = (await request).postDataJSON() as Record<string, unknown>;
  await expect(page.getByRole("button", { name: "Create incident" })).toBeEnabled();
  return body;
}

const bodyFields = (body: Record<string, unknown>) =>
  ({ projectId: body.projectId, serviceId: body.serviceId, severity: body.severity, occurredAt: body.occurredAt });

const BODY_KEYS = ["description", "occurredAt", "projectId", "serviceId", "severity", "title"];

async function startNewIncident(page: Page) {
  await page.goto("/incidents/new");
  await page.getByLabel("Title").fill("Controls preservation check (test data, never stored)");
  await page.getByLabel("What happened?").fill("The request is aborted by e2e/controls.spec.ts.");
}

test.describe("Part B preservation", () => {
  test("incident filters send the same query strings for every option", async ({ page }) => {
    test.setTimeout(120_000);
    await signIn(page);
    const projects = await projectsByName(page);
    const sample = await idOf(page, SAMPLE);
    const inventory = await idOf(page, INVENTORY);
    const services = await servicesOf(page, sample);
    const observed: [string, string][] = [];
    const expected: [string, string][] = [];
    const step = async (label: string, want: string, action: () => Promise<void>) => {
      expected.push([label, want]);
      observed.push([label, await listQueryAfter(page, action)]);
    };

    await step("initial load", "", async () => { await page.goto("/incidents"); });
    const project = page.getByLabel("Filter by project");
    for (const p of projects) await step(`project ${p.name}`, `projectId=${p.id}`, () => pick(page, project, p.name));
    await step("All projects", "", () => pick(page, project, "All projects"));

    await step(`project ${SAMPLE}`, `projectId=${sample}`, () => pick(page, project, SAMPLE));
    const service = page.getByLabel("Filter by service");
    for (const s of services) {
      await step(`service ${s.name}`, `projectId=${sample}&serviceId=${s.id}`, () => pick(page, service, s.name));
    }
    await step("All services", `projectId=${sample}`, () => pick(page, service, "All services"));
    await step(`service ${services[0]!.name} again`, `projectId=${sample}&serviceId=${services[0]!.id}`, () => pick(page, service, services[0]!.name));
    // Changing the project clears the service.
    await step(`project ${INVENTORY} clears the service`, `projectId=${inventory}`, () => pick(page, project, INVENTORY));
    await step("All projects again", "", () => pick(page, project, "All projects"));

    const status = page.getByLabel("Filter by status");
    for (const s of incidentStatuses) await step(`status ${s}`, `status=${s}`, () => pick(page, status, s));
    await step("Any status", "", () => pick(page, status, "Any status"));

    const severity = page.getByLabel("Filter by severity");
    for (const s of severities) await step(`severity ${s}`, `severity=${s}`, () => pick(page, severity, s));
    await step("Any severity", "", () => pick(page, severity, "Any severity"));

    // Filters combine in a fixed parameter order.
    await step("status Open", "status=Open", () => pick(page, status, "Open"));
    await step("severity Critical with status Open", "status=Open&severity=Critical", () => pick(page, severity, "Critical"));
    await step(`project ${SAMPLE} with both`, `status=Open&severity=Critical&projectId=${sample}`, () => pick(page, project, SAMPLE));

    expect(observed).toEqual(expected);
  });

  test("the new incident form sends the same body for every project, service, severity and start time", async ({ page }) => {
    test.setTimeout(180_000);
    await signIn(page);
    const projects = await projectsByName(page);
    const sample = await idOf(page, SAMPLE);
    const inventory = await idOf(page, INVENTORY);
    const services = await servicesOf(page, sample);
    await abortIncidentCreates(page);
    await startNewIncident(page);
    const observed: [string, unknown][] = [];
    const expected: [string, unknown][] = [];
    const submit = async (label: string, want: Record<string, unknown>) => {
      const body = await submitNewIncident(page);
      expect(Object.keys(body).sort(), `${label}: body keys`).toEqual(BODY_KEYS);
      expected.push([label, want]);
      observed.push([label, bodyFields(body)]);
    };

    // Every project, with the default severity (High), no service and no start time.
    for (const p of projects) {
      await pick(page, page.getByLabel("Project"), p.name);
      await submit(`project ${p.name}`, { projectId: p.id, serviceId: null, severity: "High", occurredAt: null });
    }

    // Every service choice, including "Not sure", with every severity.
    await pick(page, page.getByLabel("Project"), SAMPLE);
    for (const s of [{ id: null, name: "Not sure" }, ...services]) {
      for (const severity of severities) {
        await pick(page, page.getByLabel("Affected service (optional)"), s.name);
        await pick(page, page.getByLabel("Severity"), severity);
        await submit(`${s.name}, ${severity}`, { projectId: sample, serviceId: s.id, severity, occurredAt: null });
      }
    }

    // Changing the project clears the chosen service.
    await pick(page, page.getByLabel("Affected service (optional)"), services[0]!.name);
    await pick(page, page.getByLabel("Project"), INVENTORY);
    await submit("project change clears the service", { projectId: inventory, serviceId: null, severity: "Low", occurredAt: null });

    // With a start time (the browser runs in UTC, playwright.config.ts), for every severity.
    await pick(page, page.getByLabel("Project"), SAMPLE);
    await enterStartTime(page, "2026-01-15", "10:05");
    for (const severity of severities) {
      await pick(page, page.getByLabel("Severity"), severity);
      await submit(`start time, ${severity}`, { projectId: sample, serviceId: null, severity, occurredAt: "2026-01-15T10:05:00.000Z" });
    }

    expect(observed).toEqual(expected);
  });

  test("the start time is the same instant in UTC, America/New_York and Asia/Kolkata", async ({ browser }) => {
    test.setTimeout(120_000);
    const expected = {
      UTC: "2026-01-15T10:05:00.000Z",
      "America/New_York": "2026-01-15T15:05:00.000Z",
      "Asia/Kolkata": "2026-01-15T04:35:00.000Z",
    };
    const offsets: Record<string, number> = { UTC: 0, "America/New_York": 300, "Asia/Kolkata": -330 };
    const observed: Record<string, unknown> = {};
    for (const timezoneId of Object.keys(expected)) {
      const context = await browser.newContext({ timezoneId, baseURL: test.info().project.use.baseURL });
      try {
        const page = await context.newPage();
        await signIn(page);
        // The context really runs in that zone (Chromium names Asia/Kolkata by its alias Asia/Calcutta, so check the offset).
        expect(await page.evaluate(() => new Date("2026-01-15T10:05").getTimezoneOffset())).toBe(offsets[timezoneId]);
        await abortIncidentCreates(page);
        await startNewIncident(page);
        await pick(page, page.getByLabel("Project"), SAMPLE);
        await enterStartTime(page, "2026-01-15", "10:05");
        observed[timezoneId] = (await submitNewIncident(page)).occurredAt;
      } finally {
        await context.close();
      }
    }
    expect(observed).toEqual(expected);
  });

  test("the Properties panel sends the same PATCH bodies for every severity and service", async ({ page }) => {
    test.setTimeout(90_000);
    await signIn(page);
    const id = await fixtureIncident(page);
    const services = await servicesOf(page, await idOf(page, SAMPLE));
    // Start from a known state: the fixture is test data reused across runs.
    expect((await page.request.patch(`/api/v1/incidents/${id}`, { data: { severity: "Low" } })).ok()).toBeTruthy();
    expect((await page.request.patch(`/api/v1/incidents/${id}`, { data: { clearService: true } })).ok()).toBeTruthy();
    await page.goto(`/incidents/${id}#summary`);
    const severity = page.getByLabel("Severity");
    const service = page.getByLabel("Affected service", { exact: true });
    await expect(service).toBeEnabled();

    const observed: unknown[] = [];
    const expected: unknown[] = [];
    const change = async (trigger: Locator, option: string, want: Record<string, unknown>) => {
      const request = page.waitForRequest((r) => r.method() === "PATCH" && new URL(r.url()).pathname === `/api/v1/incidents/${id}`);
      const response = page.waitForResponse((r) => r.request().method() === "PATCH" && new URL(r.url()).pathname === `/api/v1/incidents/${id}`);
      await pick(page, trigger, option);
      expected.push([option, want]);
      observed.push([option, (await request).postDataJSON()]);
      expect((await response).ok()).toBeTruthy();
      await expect(trigger).toBeEnabled();
      await expect(service).toBeEnabled();
    };

    for (const s of severities) await change(severity, s, { severity: s });
    for (const s of services) await change(service, s.name, { serviceId: s.id });
    await change(service, "Not set", { clearService: true });

    expect(observed).toEqual(expected);
  });

  test("Role, integrations Project and Job status send the same requests", async ({ page }) => {
    test.setTimeout(120_000);
    await signIn(page);
    const projects = await projectsByName(page);
    const inventory = await idOf(page, INVENTORY);

    // Members "Role": the add request carries the chosen role (aborted, so nobody is added).
    await page.route("**/api/v1/projects/*/members", (route) => (route.request().method() === "POST" ? route.abort() : route.continue()));
    await page.goto(`/projects/${inventory}`);
    await page.getByLabel("Add a member by email").fill("nobody@example.test");
    const add = async () => {
      const request = page.waitForRequest((r) => r.method() === "POST" && new URL(r.url()).pathname === `/api/v1/projects/${inventory}/members`);
      await page.getByRole("button", { name: "Add", exact: true }).click();
      const body = (await request).postDataJSON() as unknown;
      await expect(page.getByRole("button", { name: "Add", exact: true })).toBeEnabled();
      return body;
    };
    const roles: unknown[] = [await add()];
    await pick(page, page.getByLabel("Role"), "Owner");
    roles.push(await add());
    await pick(page, page.getByLabel("Role"), "Member");
    roles.push(await add());
    expect(roles).toEqual([
      { email: "nobody@example.test", role: "Member" },
      { email: "nobody@example.test", role: "Owner" },
      { email: "nobody@example.test", role: "Member" },
    ]);

    // Integrations "Project": the first project is shown first; each choice loads that project's integrations.
    const integrationsPath = (r: Request) => r.method() === "GET" && /^\/api\/v1\/projects\/[^/]+\/integrations$/.test(new URL(r.url()).pathname);
    const loaded: string[] = [];
    let request = page.waitForRequest(integrationsPath);
    await page.goto("/integrations");
    loaded.push(new URL((await request).url()).pathname);
    const order = [...projects.slice(1), projects[0]!];
    for (const p of order) {
      request = page.waitForRequest(integrationsPath);
      await pick(page, page.getByLabel("Project", { exact: true }), p.name);
      loaded.push(new URL((await request).url()).pathname);
    }
    expect(loaded).toEqual([projects[0]!, ...order].map((p) => `/api/v1/projects/${p.id}/integrations`));

    // Operations "Job status": DeadLettered by default, then each state.
    await showAdminControls(page);
    const isJobs = (r: Request) => r.method() === "GET" && new URL(r.url()).pathname === "/api/v1/admin/jobs";
    const jobQueries: string[] = [];
    request = page.waitForRequest(isJobs);
    await page.goto("/settings/operations");
    jobQueries.push(new URL((await request).url()).search);
    for (const s of ["Failed", "Running", "Queued", "Succeeded", "DeadLettered"]) {
      request = page.waitForRequest(isJobs);
      await pick(page, page.getByLabel("Job status"), s);
      jobQueries.push(new URL((await request).url()).search);
    }
    expect(jobQueries).toEqual(["?status=DeadLettered", "?status=Failed", "?status=Running", "?status=Queued", "?status=Succeeded", "?status=DeadLettered"]);
  });

  test("controls and buttons keep their accessible names", async ({ page }) => {
    test.setTimeout(90_000);
    const one = async (locator: Locator, what: string) => { await expect(locator, what).toHaveCount(1); };
    const button = (name: string) => page.getByRole("button", { name, exact: true });

    await page.goto("/login");
    await one(button("Explore the demo"), "Explore the demo");
    await one(button("Sign in"), "Sign in");
    await signIn(page);
    await button("Manage widgets").click();
    await one(button("Show all"), "Show all");
    await page.keyboard.press("Escape");

    await page.goto("/incidents");
    for (const name of ["Search incidents", "Filter by project", "Filter by status", "Filter by severity"]) {
      await one(page.getByLabel(name, { exact: true }), name);
    }
    await pick(page, page.getByLabel("Filter by project"), SAMPLE);
    await one(page.getByLabel("Filter by service", { exact: true }), "Filter by service");
    await one(page.getByRole("link", { name: "Create incident" }), "Create incident link");

    await page.goto("/incidents/new");
    await pick(page, page.getByLabel("Project"), SAMPLE);
    for (const name of ["Project", "Affected service (optional)", "Severity", "When did it start? (optional, your local time)"]) {
      await one(page.getByLabel(name, { exact: true }), name);
    }
    await one(page.getByLabel(/When did it start/), "one control matches /When did it start/");
    await one(button("Create incident"), "Create incident");

    const id = await fixtureIncident(page);
    await page.goto(`/incidents/${id}#summary`);
    await one(page.getByLabel("Severity", { exact: true }), "Severity (Properties)");
    await one(page.getByLabel("Affected service", { exact: true }), "Affected service");
    await one(button("Resolve incident"), "Resolve incident");
    await one(button("Investigate"), "Investigate");
    await page.getByRole("tab", { name: "Proposed actions", exact: true }).click();
    for (const name of ["Approve and send", "Reject", "Propose a Jira issue", "Propose a Slack message"]) await one(button(name), name);
    await one(page.getByRole("list", { name: "Proposed actions" }), "Proposed actions list");

    await page.goto(`/projects/${await idOf(page, INVENTORY)}`);
    await one(page.getByLabel("Role", { exact: true }), "Role");
    await one(button("Create token"), "Create token");
    await one(button("Add"), "Add");

    await page.goto("/integrations");
    await one(page.getByLabel("Project", { exact: true }), "Project (integrations)");
    await expect(button("Save").first()).toBeVisible();

    await page.goto("/projects/new");
    await one(button("Next"), "Next");
    await page.goto("/search");
    await one(button("Search"), "Search");

    await showAdminControls(page);
    await page.goto("/settings/operations");
    await one(page.getByLabel("Job status", { exact: true }), "Job status");
  });

  test("field errors, busy text and disabled states are unchanged", async ({ page }) => {
    // A start time later today is in the future for the API (it allows 5 minutes of clock skew). The date picker that
    // replaces the native input disables days after today, so the same input stays reachable after B2.
    const now = new Date();
    test.skip(now.getUTCHours() === 23 && now.getUTCMinutes() >= 45, "Too close to midnight UTC for a later time today.");
    await signIn(page);

    await startNewIncident(page);
    await pick(page, page.getByLabel("Project"), SAMPLE);
    await enterStartTime(page, now.toISOString().slice(0, 10), "23:59");
    await page.getByRole("button", { name: "Create incident" }).click();
    await expect(page.getByText("Start time must not be in the future or more than 10 years ago.")).toBeVisible();
    await expect(page.getByLabel(/When did it start/)).toHaveAttribute("aria-invalid", "true");
    await expect(page).toHaveURL(/\/incidents\/new$/);

    // Busy text while the request is in flight; the request is then aborted, so nothing is stored.
    let release!: () => void;
    const held = new Promise<void>((resolve) => { release = resolve; });
    await page.route("**/api/v1/incidents", async (route) => {
      if (route.request().method() !== "POST") return route.continue();
      await held;
      await route.abort();
    });
    await enterStartTime(page, "2026-01-15", "10:05");
    await page.getByRole("button", { name: "Create incident" }).click();
    await expect(page.getByRole("button", { name: "Creating…" })).toBeDisabled();
    release();
    await expect(page.getByRole("button", { name: "Create incident" })).toBeEnabled();

    // "Add" stays disabled until an email is typed.
    await page.goto(`/projects/${await idOf(page, INVENTORY)}`);
    await expect(page.getByRole("button", { name: "Add", exact: true })).toBeDisabled();
  });

  test("the payload preview is plain text in pre", async ({ page }) => {
    await signIn(page);
    const id = await fixtureIncident(page);
    await page.goto(`/incidents/${id}#actions`);
    const actions = page.getByRole("list", { name: "Proposed actions" });
    await actions.getByText("Exactly what will be sent").click();
    const pre = actions.locator("pre");
    await expect(pre).toBeVisible();
    await expect(pre).toContainText("[DEMO DATA]");
    await expect(pre).toContainText(FIXTURE_TITLE);
    expect(await pre.evaluate((el) => el.children.length)).toBe(0);
  });
});
