import { expect, test, type Page } from "@playwright/test";

async function signIn(page: Page) {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
}

test("a finished investigation appears in the notification bell and can be marked read", async ({ page }) => {
  test.setTimeout(600_000);
  await signIn(page);
  // A fresh incident in a demo project, so no other test's investigation is involved.
  const projects = (await (await page.request.get("/api/v1/projects")).json()) as { id: string; myRole: string | null }[];
  const project = projects.find((p) => p.myRole)!;
  const title = `Notification check ${Date.now()} (test data)`;
  const incident = (await (await page.request.post("/api/v1/incidents", {
    data: { projectId: project.id, title, description: "Checkout requests fail with HTTP 500 since the latest deploy (test data).", severity: "Low" },
  })).json()) as { id: string };
  expect((await page.request.post(`/api/v1/incidents/${incident.id}/investigate`)).ok()).toBe(true);

  // The worker finishes it; the dispatcher writes the notification for the person who started it.
  await expect.poll(async () => {
    const list = (await (await page.request.get("/api/v1/notifications")).json()) as { items: { title: string }[] };
    return list.items.some((n) => n.title.includes(title));
  }, { timeout: 540_000, intervals: [5_000] }).toBe(true);

  await page.goto("/");
  const bell = page.getByRole("button", { name: /^Notifications, \d+ unread$/ });
  await expect(bell).toBeVisible({ timeout: 40_000 });
  await bell.click();
  const list = page.getByRole("list", { name: "Notifications" });
  const item = list.getByRole("listitem").filter({ hasText: title });
  await expect(item.getByRole("link", { name: new RegExp(`Investigation (finished|failed): ${title.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")}`) }))
    .toHaveAttribute("href", `/incidents/${incident.id}`);
  await item.getByRole("button", { name: /^Mark read/ }).click();
  await expect(item.getByRole("button", { name: /^Mark read/ })).toHaveCount(0);
});

test("the email preference is saved", async ({ page }) => {
  await signIn(page);
  await page.goto("/settings");
  const card = page.locator("[data-slot=card]").filter({ has: page.getByText("Notifications", { exact: true }) });
  const box = card.getByRole("checkbox", { name: "Also send them to me by email" });
  await expect(box).toBeVisible({ timeout: 20_000 });
  const config = (await (await page.request.get("/api/v1/account/notifications")).json()) as { emailAvailable: boolean };
  if (!config.emailAvailable) {
    // The test stack has no SMTP: the switch says so and cannot be turned on.
    await expect(box).toBeDisabled();
    await expect(card.getByText("Email is not set up on this installation.")).toBeVisible();
    return;
  }
  await box.click();
  await expect(box).toBeChecked();
  await page.reload();
  await expect(card.getByRole("checkbox", { name: "Also send them to me by email" })).toBeChecked();
});

test("an administrator retries live updates that could not be delivered", async ({ page }) => {
  await signIn(page);
  const me = (await (await page.request.get("/api/v1/auth/me")).json()) as Record<string, unknown>;
  await page.route("**/api/v1/auth/me", (route) => route.fulfill({ json: { ...me, isAdmin: true, mustChangePassword: false } }));
  for (const path of ["**/api/v1/users**", "**/api/v1/admin/projects**"])
    await page.route(path, (route) => route.fulfill({ json: [], headers: { "X-Total-Count": "0" } }));
  let undeliverable = 3;
  let retried = 0;
  await page.route("**/api/v1/admin/status", (route) => route.fulfill({ json: {
    version: "test", profile: "demo", encryptionKeyConfigured: true, workers: [], jobs: {}, liveUpdatesWaiting: 0,
    liveUpdatesUndeliverable: undeliverable, checkedAt: new Date().toISOString(),
    model: { source: "environment", mode: "replay", provider: null, model: null, status: null, lastCheckResult: null },
  } }));
  await page.route("**/api/v1/admin/live-updates/retry", (route) => { retried++; undeliverable = 0; return route.fulfill({ json: { retried: 3 } }); });
  await page.goto("/settings");
  const card = page.locator("[data-slot=card]").filter({ hasText: "System status" });
  await expect(card.getByText("3 could not be delivered")).toBeVisible({ timeout: 20_000 });
  await card.getByRole("button", { name: "Retry delivery" }).click();
  await expect(card.getByText("Delivering")).toBeVisible();
  expect(retried).toBe(1);
  await page.unrouteAll({ behavior: "ignoreErrors" });
});
