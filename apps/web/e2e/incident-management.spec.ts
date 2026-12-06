import { expect, test } from "@playwright/test";

// Test data only: the incident is created and deleted by this test.
test("an incident is edited, its investigation cancelled, its history shown, and then deleted", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  const projects = (await (await page.request.get("/api/v1/projects")).json()) as { id: string; name: string }[];
  const project = projects.find((p) => p.name.startsWith("Inventory service"))!;
  const created = await page.request.post("/api/v1/incidents", {
    data: { projectId: project.id, title: `Typo in tilte ${Date.now()} (test data)`, description: "Test data only.", severity: "Low" },
  });
  const { id } = (await created.json()) as { id: string };
  await page.goto(`/incidents/${id}#summary`);

  // Correct the title.
  await page.getByRole("button", { name: "Edit" }).click();
  await page.getByLabel("Title").fill("Corrected title (test data)");
  await page.getByRole("button", { name: "Save", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Corrected title (test data)" })).toBeVisible();
  const history = page.getByRole("list", { name: "Incident history" });
  await expect(history).toContainText("Incident edited (title)");

  // Start an investigation and cancel it straight away.
  await page.getByRole("button", { name: "Investigate", exact: true }).click();
  await page.getByRole("button", { name: "Cancel", exact: true }).click();
  await page.getByRole("alertdialog", { name: "Cancel this investigation?" }).getByRole("button", { name: "Cancel investigation" }).click();
  await expect(page.getByText(/Latest investigation: Failed/)).toBeVisible();
  await page.goto(`/incidents/${id}#summary`);
  await expect(page.getByRole("list", { name: "Incident history" })).toContainText("Investigation cancelled");

  // Owners can delete it.
  await page.getByRole("button", { name: "Delete incident" }).click();
  await page.getByRole("alertdialog", { name: "Delete this incident?" }).getByRole("button", { name: "Delete incident" }).click();
  await expect(page).toHaveURL(/\/incidents\?projectId=/);
  expect((await page.request.get(`/api/v1/incidents/${id}`)).status()).toBe(404);
});
