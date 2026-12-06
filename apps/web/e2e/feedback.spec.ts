import { expect, test } from "@playwright/test";
import { ensureFinishedInvestigation, incidentIdByTitle } from "./investigation";

test("a member marks the leading hypothesis as the cause and the overview counts it", async ({ page }) => {
  // May run an investigation, which runs the repository's tests in the sandbox.
  test.setTimeout(600_000);
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  const incidentId = await incidentIdByTitle(page, /Stock reservations fail/);
  await ensureFinishedInvestigation(page, incidentId);
  await page.goto(`/incidents/${incidentId}`);
  await expect(page.getByRole("button", { name: "Investigate again" })).toBeVisible();
  await page.getByRole("tab", { name: "Root cause analysis" }).click();

  const verdict = page.getByRole("group", { name: "Verdict on hypothesis 1" });
  const yes = verdict.getByRole("button", { name: "Yes, the cause" });
  await expect(yes).toBeVisible();
  // Start from no verdict, whatever an earlier run left.
  if ((await yes.getAttribute("aria-pressed")) === "true") {
    await yes.click();
    await expect(yes).toHaveAttribute("aria-pressed", "false");
  }
  await yes.click();
  await expect(yes).toHaveAttribute("aria-pressed", "true");

  await page.getByRole("navigation", { name: "Primary" }).getByRole("link", { name: "Overview", exact: true }).click();
  const accuracy = page.getByRole("region", { name: "Investigator accuracy" });
  await expect(accuracy.getByText("Cause ranked first")).toBeVisible();

  // Clear it again so the demo data stays as it was.
  await page.goBack();
  await page.getByRole("tab", { name: "Root cause analysis" }).click();
  await expect(page.getByRole("group", { name: "Verdict on hypothesis 1" })).toBeVisible();
  await page.getByRole("group", { name: "Verdict on hypothesis 1" }).getByRole("button", { name: "Yes, the cause" }).click();
  await expect(page.getByRole("group", { name: "Verdict on hypothesis 1" }).getByRole("button", { name: "Yes, the cause" }))
    .toHaveAttribute("aria-pressed", "false");
});
