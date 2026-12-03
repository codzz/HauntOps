import { expect, test } from "@playwright/test";

// Requires the demo profile: the demo sign-in button and the seeded demo project must exist.
test("sign in with the demo account, see labelled demo data, create an incident, sign out", async ({ page }) => {
  // Signed-out visitors are sent to the login page.
  await page.goto("/");
  await expect(page).toHaveURL(/\/login$/);

  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  await expect(page.getByRole("note")).toContainText("DEMO DATA");

  // Seeded demo incident is labelled.
  await page.getByRole("link", { name: "Incidents", exact: true }).click();
  const demoRow = page.getByRole("link", { name: /Checkout returns HTTP 500/ });
  await expect(demoRow).toBeVisible();
  await expect(demoRow).toContainText("DEMO DATA");

  // Validation errors from the API are shown on the form.
  await page.getByRole("link", { name: "Create incident" }).click();
  await page.getByRole("button", { name: "Create incident" }).click();
  await expect(page.getByText("Title is required.")).toBeVisible();

  // Create a real incident in the demo project.
  const title = `E2E incident ${Date.now()}`;
  await page.getByLabel("Project").selectOption({ index: 1 });
  await page.getByLabel("Title").fill(title);
  await page.getByLabel("What happened?").fill("Created by the end-to-end smoke test.");
  await page.getByLabel("Severity").selectOption("Critical");
  await page.getByRole("button", { name: "Create incident" }).click();

  await expect(page.getByRole("heading", { name: title })).toBeVisible();
  await expect(page.getByText("No investigation has run for this incident.")).toBeVisible();

  // Investigate queues a job and the persisted event appears in the timeline.
  await page.getByRole("button", { name: "Investigate", exact: true }).click();
  const timeline = page.getByRole("list", { name: "Investigation timeline" });
  await expect(timeline.getByText("Investigation queued")).toBeVisible();
  await expect(page.getByText("Waiting for an investigation worker")).toBeVisible();
  await expect(page.getByRole("button", { name: "Investigation in progress" })).toBeDisabled();
  // The SignalR connection works through the web app's /api proxy.
  await expect(page.getByText("Live", { exact: true })).toBeVisible({ timeout: 15_000 });

  // After a reload the timeline is rebuilt from persisted history, without duplicates.
  await page.reload();
  await expect(timeline.getByText("Investigation queued")).toHaveCount(1);

  // The new incident appears in the list and the search finds it.
  await page.getByRole("link", { name: "Incidents", exact: true }).click();
  await page.getByLabel("Search incidents").fill(title);
  await expect(page.getByRole("link", { name: new RegExp(title) })).toBeVisible();

  // Sign out returns to the login page and protects the app again.
  await page.getByRole("button", { name: "Sign out" }).click();
  await expect(page).toHaveURL(/\/login$/);
  await page.goto("/incidents");
  await expect(page).toHaveURL(/\/login$/);
});

test("the integrations page does not claim any integration is connected", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await page.getByRole("link", { name: "Integrations", exact: true }).click();
  await expect(page.getByText("Not available yet").first()).toBeVisible();
  await expect(page.getByText("Connected", { exact: true })).toHaveCount(0);
});
