import { expect, test, type Page } from "@playwright/test";
import { choose } from "./controls";

// Log detection (spec auto-incidents-from-logs, task 5.5). Requires the demo profile: the demo sign-in and the seeded
// demo projects. The owner tests use one reusable test project, found or created by name, so runs do not pile up
// projects. Every test first puts the detection settings into a known state through the API.

const PROJECT = "Detection spec project (test data)";
const INVENTORY = "Inventory service (DEMO DATA)";

type Level = "warn" | "error" | "fatal";
interface Settings { enabled: boolean; minimumLevel: Level; threshold: number; windowMinutes: number; lookBackHours: number; cooldownMinutes: number }

const defaults: Settings = { enabled: false, minimumLevel: "error", threshold: 20, windowMinutes: 5, lookBackHours: 2, cooldownMinutes: 30 };

// The tests share the project and its settings, so they run one after another in one worker.
test.describe.configure({ mode: "default" });

// A route handler can still be running when a test ends; drop it without failing.
test.afterEach(async ({ page }) => {
  await page.unrouteAll({ behavior: "ignoreErrors" });
});

async function signIn(page: Page) {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
}

async function projectId(page: Page, name: string): Promise<string | undefined> {
  const response = await page.request.get("/api/v1/projects");
  expect(response.ok()).toBeTruthy();
  return ((await response.json()) as { id: string; name: string }[]).find((p) => p.name === name)?.id;
}

/** Finds or creates the test project; the demo user creates it, so it is the owner. */
async function testProject(page: Page): Promise<string> {
  const existing = await projectId(page, PROJECT);
  if (existing) return existing;
  const created = await page.request.post("/api/v1/projects", {
    data: { name: PROJECT, description: "Created by e2e/detection.spec.ts to check log detection. Test data, not a real project." },
  });
  expect(created.ok()).toBeTruthy();
  return ((await created.json()) as { id: string }).id;
}

async function putSettings(page: Page, id: string, settings: Settings) {
  const response = await page.request.put(`/api/v1/projects/${id}/detection/settings`, { data: settings });
  expect(response.ok()).toBeTruthy();
}

function detectionCard(page: Page) {
  return page.locator("[data-slot=card]").filter({ hasText: "Detect incidents from logs" });
}

/** Lowercase letters only, so the log detector's pattern normalisation cannot fold two runs together. */
function runTag() {
  return Array.from({ length: 10 }, () => String.fromCharCode(97 + Math.floor(Math.random() * 26))).join("");
}

test("an owner changes the minimum level and it is kept; an out-of-range number blocks saving", async ({ page }) => {
  await signIn(page);
  const id = await testProject(page);
  await putSettings(page, id, defaults);

  await page.goto(`/projects/${id}`);
  const card = detectionCard(page);
  await expect(card).toBeVisible();
  const level = card.getByLabel("Minimum level");
  await expect(level).toContainText("Error");
  await choose(page, level, "Fatal");
  await card.getByRole("button", { name: "Save settings" }).click();
  await expect(card.getByRole("button", { name: "Save settings" })).toBeDisabled();

  await page.reload();
  await expect(detectionCard(page).getByLabel("Minimum level")).toContainText("Fatal");

  const threshold = detectionCard(page).getByLabel("Records per burst");
  await threshold.fill("1");
  await expect(threshold).toHaveAttribute("aria-invalid", "true");
  await expect(detectionCard(page).getByText(/^Enter a whole number from 2 to 10,?000 records\.$/)).toBeVisible();
  await expect(detectionCard(page).getByRole("button", { name: "Save settings" })).toBeDisabled();
});

test("turning detection on asks first and names the look-back hours", async ({ page }) => {
  await signIn(page);
  const id = await testProject(page);
  await putSettings(page, id, { ...defaults, lookBackHours: 2 });

  await page.goto(`/projects/${id}`);
  const card = detectionCard(page);
  await expect(card.getByText("Off", { exact: true })).toBeVisible();
  await card.getByRole("button", { name: "Turn on detection" }).click();
  const confirm = page.getByRole("alertdialog", { name: "Turn on log detection?" });
  await expect(confirm).toBeVisible();
  await expect(confirm).toContainText("stored in the last 2 hours");
  await expect(confirm).toContainText("No investigation starts automatically.");
  await confirm.getByRole("button", { name: "Turn on detection" }).click();

  await expect(card.getByText("On", { exact: true })).toBeVisible();
  await expect(card.getByRole("button", { name: "Turn off detection" })).toBeVisible();
  // A fresh project has not been scanned yet; on a reused one an earlier run may already show its status.
  await expect(card.getByText("Detection has not run yet").or(card.getByText("Last run", { exact: true }))).toBeVisible();

  await putSettings(page, id, defaults);
});

test("a member sees the detection settings read-only, with the demo label on a demo project", async ({ page }) => {
  await signIn(page);
  const id = await projectId(page, INVENTORY);
  if (!id) throw new Error(`Demo project "${INVENTORY}" not found`);
  // The demo user owns every seeded project and no Member fixture exists, so this browser's copy of
  // GET /api/v1/projects/{id} reports the role as Member. The API still treats the user as the owner.
  await page.route(`**/api/v1/projects/${id}`, async (route) => {
    if (route.request().method() !== "GET") return route.continue();
    const response = await route.fetch();
    const project = (await response.json()) as Record<string, unknown>;
    await route.fulfill({ response, json: { ...project, myRole: "Member" } });
  });

  await page.goto(`/projects/${id}`);
  const card = detectionCard(page);
  await expect(card.getByText("Only project owners can change these settings.")).toBeVisible();
  await expect(card.getByText("Minimum level", { exact: true })).toBeVisible();
  await expect(card.getByText("DEMO DATA", { exact: true })).toBeVisible();
  await expect(card.getByRole("button")).toHaveCount(0);
  await expect(card.getByRole("textbox")).toHaveCount(0);
  await expect(card.getByRole("combobox")).toHaveCount(0);
});

test("a burst of ingested log records opens an incident with its detection evidence, secrets redacted", async ({ page }) => {
  test.slow();
  test.setTimeout(240_000);
  await signIn(page);
  const id = await testProject(page);
  // On first, with no look-back, so only the records sent below are scanned. The detector cycle is
  // HAUNTOPS_DETECTION_CYCLE_SECONDS (60 by default).
  await putSettings(page, id, { enabled: true, minimumLevel: "error", threshold: 3, windowMinutes: 5, lookBackHours: 0, cooldownMinutes: 0 });

  const created = await page.request.post(`/api/v1/projects/${id}/tokens`, { data: { name: `detection-e2e-${Date.now()}` } });
  expect(created.ok()).toBeTruthy();
  const { token, value } = (await created.json()) as { token: { id: string }; value: string };

  // Fake records (test data). The message carries a fake secret that must never be shown.
  const service = `detection-spec-${runTag()}`;
  const secret = "hopsFakeSecretValue";
  // The detector counts in fixed UTC windows (multiples of windowMinutes from the epoch), so all five records go in
  // one window: the current one if 25 s of it have passed, otherwise the previous one. Never in the future.
  const windowMs = 5 * 60_000;
  const now = Date.now();
  const currentStart = now - (now % windowMs);
  const start = now - currentStart >= 25_000 ? currentStart : currentStart - windowMs;
  const records = Array.from({ length: 5 }, (_, i) => ({
    timestamp: new Date(start + 1_000 + i * 5_000).toISOString(),
    level: "error",
    service,
    message: `Payment gateway rejected the charge, password=${secret}`,
  }));
  // Source names allow only letters, digits and . _ : / - (LogIngestion.SourcePattern); the records are test data.
  const ingested = await page.request.post(`/api/v1/projects/${id}/logs`, {
    headers: { Authorization: `Bearer ${value}` },
    data: { source: "detection-spec.jsonl", records },
  });
  expect(ingested.status(), await ingested.text()).toBe(200);
  expect(await ingested.json()).toEqual({ accepted: 5, duplicates: 0 });
  expect((await page.request.delete(`/api/v1/projects/${id}/tokens/${token.id}`)).ok()).toBeTruthy();

  // The incident title is "<service>: <pattern>"; "Detected from logs" sits in the same row, outside the title link.
  const row = page.getByRole("table", { name: "Incidents" }).getByRole("row").filter({ hasText: service });
  await expect(async () => {
    await page.goto("/incidents");
    await expect(row.first()).toContainText("Detected from logs", { timeout: 5_000 });
  }).toPass({ timeout: 150_000, intervals: [10_000] });

  await row.first().getByRole("link").first().click();
  await expect(page).toHaveURL(/\/incidents\/[0-9a-f-]{36}/);
  await expect(page.getByText("Detected from logs").first()).toBeVisible();
  await expect(page.getByText("Detection evidence", { exact: true })).toBeVisible();
  const bursts = page.getByRole("list", { name: "Detection records" });
  await expect(bursts.getByRole("listitem").first()).toContainText("5 records in 5 min");

  // The newest burst starts open; closing it offers "Show matching log records", which opens the table again.
  await bursts.getByRole("button", { name: "Hide matching log records" }).first().click();
  await bursts.getByRole("button", { name: "Show matching log records" }).first().click();
  const logs = page.getByRole("table", { name: "Matching log records" });
  await expect(logs).toBeVisible();
  await expect(logs.getByRole("row").filter({ hasText: service })).toHaveCount(5);
  await expect(page.getByText("5 of 5 matching records")).toBeVisible();
  await expect(logs).toContainText("[REDACTED:");
  await expect(page.getByText(secret)).toHaveCount(0);

  await putSettings(page, id, defaults);
});
