import { expect, test } from "@playwright/test";
import { choose } from "./controls";

test("the incident list filters by source, assignee and creation date, and clears them", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  await page.goto("/incidents");
  const rows = page.getByRole("main").getByRole("table", { name: "Incidents" }).getByRole("row");

  await choose(page, page.getByLabel("Filter by source"), "Demo data");
  await expect(page).toHaveURL(/source=demo/);
  await expect(rows.filter({ hasText: "Checkout returns HTTP 500" })).toHaveCount(1, { timeout: 15_000 });

  await choose(page, page.getByLabel("Filter by assignee"), "Assigned to me");
  await expect(page).toHaveURL(/assignee=me/);
  await choose(page, page.getByLabel("Filter by creation date"), "Last 7 days");
  await expect(page).toHaveURL(/created=7d/);

  await page.getByRole("button", { name: "Clear filters" }).click();
  await expect(page).not.toHaveURL(/source=|assignee=|created=/);
});
