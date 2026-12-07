import { expect, test, type Page } from "@playwright/test";

// Test data only: projects created here are named "(test data)" and deleted at the end of each test.

async function startWizard(page: Page, name: string) {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  await page.goto("/projects/new");
  await page.getByLabel("Name").fill(`${name} ${Date.now()} (test data)`);
  await page.getByRole("button", { name: "Next", exact: true }).click();
}

async function projectIdFromSummary(page: Page): Promise<string> {
  const href = await page.getByRole("main").getByRole("link", { name: "Integrations" }).getAttribute("href");
  return /projectId=([0-9a-f-]{36})/.exec(href ?? "")![1];
}

test("the wizard reads a GitLab project link and asks for a GitLab token, not a GitHub one", async ({ page }) => {
  await startWizard(page, "GitLab wizard");
  await page.getByLabel("Repository URL (optional)").fill("https://gitlab.com/group/sub/project/-/tree/main/src");
  await expect(page.getByText("GitLab access", { exact: true })).toBeVisible();
  await expect(page.getByText("read_repository")).toBeVisible();
  await page.getByRole("button", { name: "Create project" }).click();
  await expect(page.getByText(/Reading the repository without a token/)).toBeVisible();
  await page.getByRole("button", { name: "Next", exact: true }).click();
  await page.getByRole("button", { name: "Skip for now" }).click();
  const summary = page.getByRole("list", { name: "Setup summary" });
  await expect(summary).toContainText("Repository: https://gitlab.com/group/sub/project (GitLab, read without a token)");
  await page.request.delete(`/api/v1/projects/${await projectIdFromSummary(page)}`);
});

test("an address on another server asks which server it is and stores it as that host", async ({ page }) => {
  await startWizard(page, "Self-hosted wizard");
  await page.getByLabel("Repository URL (optional)").fill("https://8.8.8.8/group/project");
  const server = page.getByRole("radiogroup", { name: "Which server is this?" });
  await expect(server).toBeVisible();
  await server.getByRole("radio", { name: "Self-hosted GitLab" }).check();
  await expect(page.getByText("GitLab access", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Create project" }).click();
  await page.getByRole("button", { name: "Next", exact: true }).click();
  await page.getByRole("button", { name: "Skip for now" }).click();
  await expect(page.getByRole("list", { name: "Setup summary" })).toContainText("Repository: https://8.8.8.8/group/project (GitLab");
  await page.request.delete(`/api/v1/projects/${await projectIdFromSummary(page)}`);
});

test("the Integrations page offers GitLab and Azure DevOps for projects on those hosts and no longer lists them as planned", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  const created = await page.request.post("/api/v1/projects", {
    data: { name: `Azure hosts ${Date.now()} (test data)`, repositoryUrl: "https://dev.azure.com/acme/Shop/_git/web" },
  });
  const { id } = (await created.json()) as { id: string };
  await page.goto(`/integrations?projectId=${id}`);
  await expect(page.getByText("Azure DevOps (source control)")).toBeVisible();
  await expect(page.getByText("GitHub (source control)")).toHaveCount(0);
  await expect(page.getByText("Code (Read)").first()).toBeVisible();
  const planned = page.getByRole("region", { name: "Planned" });
  await expect(planned).toBeVisible();
  // GitLab CI and Azure Pipelines are still planned; the repository hosts are not.
  await expect(planned.getByText("GitLab", { exact: true })).toHaveCount(0);
  await expect(planned.getByText("Azure DevOps", { exact: true })).toHaveCount(0);
  await page.request.delete(`/api/v1/projects/${id}`);
});
