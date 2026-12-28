import { expect, test } from "@playwright/test";

// Test data only: projects created here are named "(test data)" and deleted by the last test.

test("the wizard stores a pasted branch link as the repository and reads it without a token", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  await page.goto("/projects/new");
  await page.getByLabel("Name").fill(`Wizard URL ${Date.now()} (test data)`);
  await page.getByRole("button", { name: "Next", exact: true }).click();

  // A link to a branch, pasted from the browser, is stored as the repository URL the worker can read.
  await page.getByLabel("Repository URL (optional)").fill("https://github.com/example/shop/tree/main/src");
  await page.getByRole("button", { name: "Create project" }).click();
  // No token: the repository is read anonymously, which works for public repositories.
  await expect(page.getByText(/Reading the repository without a token/)).toBeVisible();
  // example/shop does not exist, so discovery ends in Failed; the summary reports that outcome, not "started".
  await expect(page.getByRole("main").getByText("Failed", { exact: true })).toBeVisible({ timeout: 60_000 });
  await page.getByRole("button", { name: "Next", exact: true }).click();
  await page.getByRole("button", { name: "Skip for now" }).click();

  const summary = page.getByRole("list", { name: "Setup summary" });
  await expect(summary).toContainText("Repository: https://github.com/example/shop (read without a token)");
  await expect(summary).toContainText("Discovery: failed; the project page says why");
  await expect(page.getByRole("main").getByRole("link", { name: "Integrations" })).toHaveAttribute("href", /\/integrations\?projectId=[0-9a-f-]{36}/);
});

test("an owner edits a project and then deletes it", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  const name = `Settings ${Date.now()} (test data)`;
  const created = await page.request.post("/api/v1/projects", { data: { name, repositoryUrl: "https://github.com/example/typo" } });
  expect(created.ok()).toBeTruthy();
  const { id } = await created.json();

  await page.goto(`/projects/${id}`);
  const card = page.locator("[data-slot=card]").filter({ hasText: "Project settings" });
  await expect(card).toBeVisible();
  await expect(card.getByRole("button", { name: "Save changes" })).toBeDisabled();
  await card.getByLabel("Repository URL").fill("git@github.com:example/shop.git");
  await card.getByLabel("Default branch").fill("release");
  await card.getByRole("button", { name: "Save changes" }).click();
  await expect(card.getByText("Saved.")).toBeVisible();
  // The stored form is shown after saving, and the details rail follows.
  await expect(card.getByLabel("Repository URL")).toHaveValue("https://github.com/example/shop");
  await expect(page.getByRole("complementary", { name: "Project details" })).toContainText("release");

  // A URL that names no repository is refused next to the field.
  await card.getByLabel("Repository URL").fill("https://github.com/example");
  await card.getByRole("button", { name: "Save changes" }).click();
  await expect(card.getByText(/Use a GitHub repository URL such as/)).toBeVisible();

  // Auto-investigate is a switch that saves at once.
  const auto = card.getByRole("checkbox", { name: "Investigate new incidents automatically" });
  await expect(auto).not.toBeChecked();
  await auto.click();
  await expect(auto).toBeChecked();
  await page.reload();
  await expect(page.locator("[data-slot=card]").filter({ hasText: "Project settings" })
    .getByRole("checkbox", { name: "Investigate new incidents automatically" })).toBeChecked();

  // The limit on automatic investigations is saved with the form and refused outside 1 to 20.
  const limit = card.getByLabel("Automatic investigations at once");
  await expect(limit).toHaveValue("3");
  await limit.fill("0");
  await card.getByRole("button", { name: "Save changes" }).click();
  await expect(card.getByText("Choose a number from 1 to 20.")).toBeVisible();
  await limit.fill("1");
  await card.getByRole("button", { name: "Save changes" }).click();
  await expect(card.getByText("Saved.")).toBeVisible();

  await card.getByRole("button", { name: "Delete project" }).click();
  await page.getByRole("alertdialog", { name: `Delete ${name}?` }).getByRole("button", { name: "Delete project" }).click();
  await expect(page).toHaveURL(/\/projects$/);
  expect((await page.request.get(`/api/v1/projects/${id}`)).status()).toBe(404);
});

test("an owner renames a service", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  const created = await page.request.post("/api/v1/projects", { data: { name: `Services ${Date.now()} (test data)` } });
  const { id } = (await created.json()) as { id: string };
  await page.request.post(`/api/v1/projects/${id}/services`, { data: { name: "billing" } });

  await page.goto(`/projects/${id}`);
  const list = page.getByRole("list", { name: "Project services" });
  await list.getByRole("button", { name: "Rename" }).click();
  await page.getByLabel("New name for billing").fill("payments");
  await list.getByRole("button", { name: "Save" }).click();
  await expect(list.getByText("payments", { exact: true })).toBeVisible();
  await expect(list.getByText("billing", { exact: true })).toHaveCount(0);
  // The old name still matches logs and alerts, and the list says so.
  await expect(list).toContainText("Also matches logs and alerts sent as billing");
  await page.request.delete(`/api/v1/projects/${id}`);
});
