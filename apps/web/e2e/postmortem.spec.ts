import { expect, test } from "@playwright/test";
import { ensureFinishedInvestigation, incidentIdByTitle } from "./investigation";

test("the postmortem page gathers the incident, its root cause analysis and timeline for printing", async ({ page }) => {
  test.setTimeout(600_000);
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  const incidentId = await incidentIdByTitle(page, /Stock reservations fail/);
  await ensureFinishedInvestigation(page, incidentId);
  await page.goto(`/incidents/${incidentId}`);
  await expect(page.getByRole("button", { name: "Investigate again" })).toBeVisible();

  await page.getByRole("tab", { name: "Report" }).click();
  await page.getByRole("link", { name: "Postmortem (print or PDF)" }).click();
  await expect(page).toHaveURL(/\/print\/incidents\/[0-9a-f-]{36}$/);
  await expect(page.getByRole("heading", { level: 1 })).toContainText("Stock reservations fail");
  for (const section of ["What happened", "Root cause", "Timeline", "Actions taken"]) {
    await expect(page.getByRole("heading", { name: section })).toBeVisible();
  }
  await expect(page.getByRole("button", { name: "Print or save as PDF" })).toBeVisible();
  await expect(page.getByText("No model wrote this document.")).toBeVisible();
});
