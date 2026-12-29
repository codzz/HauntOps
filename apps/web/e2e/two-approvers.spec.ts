import { expect, test } from "@playwright/test";

// Test data only. The demo stack has one demo user, so the API tests cover the second person's approval.
test("two approvers cannot be turned on without a second owner, and the page says why", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  const created = await page.request.post("/api/v1/projects", { data: { name: `Two approvers ${Date.now()} (test data)` } });
  const { id } = (await created.json()) as { id: string };
  await page.goto(`/projects/${id}`);
  const box = page.getByRole("checkbox", { name: /Require two approvers/ });
  await expect(box).not.toBeChecked();
  await box.click();
  await expect(page.getByText("Two approvers need at least two active owners.")).toBeVisible();
  await expect(box).not.toBeChecked();
  await page.request.delete(`/api/v1/projects/${id}`);
});
