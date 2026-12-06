import { expect, test } from "@playwright/test";
import { choose } from "./controls";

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

  // Start an investigation and cancel it at once. Through the API, back to back: a demo investigation can finish within
  // seconds, and a click could arrive after that (the cancel is then refused, correctly).
  const started = await page.request.post(`/api/v1/incidents/${id}/investigate`);
  const { id: investigationId } = (await started.json()) as { id: string };
  expect((await page.request.post(`/api/v1/investigations/${investigationId}/cancel`)).ok()).toBeTruthy();
  // Same address with a hash would not reload the page, so reload it.
  await page.reload();
  await expect(page.getByText(/Latest investigation: Failed/)).toBeVisible();
  await expect(page.getByRole("list", { name: "Incident history" })).toContainText("Investigation cancelled");

  // Assign it to yourself and leave a comment.
  const me = (await (await page.request.get("/api/v1/auth/me")).json()) as { displayName: string };
  await choose(page, page.getByLabel("Assignee"), me.displayName);
  await expect(page.getByRole("list", { name: "Incident history" })).toContainText(`Assigned to ${me.displayName}`);
  await page.getByLabel("Add a comment").fill("Rolled back the release (test data)");
  await page.getByRole("button", { name: "Add comment" }).click();
  await expect(page.getByRole("list", { name: "Comments" })).toContainText("Rolled back the release (test data)");

  // Owners can delete it.
  await page.getByRole("button", { name: "Delete incident" }).click();
  await page.getByRole("alertdialog", { name: "Delete this incident?" }).getByRole("button", { name: "Delete incident" }).click();
  await expect(page).toHaveURL(/\/incidents\?projectId=/);
  expect((await page.request.get(`/api/v1/incidents/${id}`)).status()).toBe(404);
});
