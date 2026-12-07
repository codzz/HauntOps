import { expect, test, type Page } from "@playwright/test";

// Test data only: projects created here are named "(test data)" and deleted at the end of each test. Nothing here makes a
// connection test reach a real server: Jenkins is refused before any request, and no CI/CD integration is saved.

async function signInWithProject(page: Page, repositoryUrl?: string): Promise<string> {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  const created = await page.request.post("/api/v1/projects", { data: { name: `CI/CD ${Date.now()} (test data)`, repositoryUrl } });
  const { id } = (await created.json()) as { id: string };
  await page.goto(`/integrations?projectId=${id}`);
  return id;
}

test("a GitLab project offers GitLab CI and Jenkins, and nothing is listed as planned any more", async ({ page }) => {
  const id = await signInWithProject(page, "https://gitlab.com/acme/shop");
  const cicd = page.getByRole("region", { name: "CI/CD" });
  await expect(cicd.getByText("GitLab CI (CI/CD)", { exact: true })).toBeVisible();
  await expect(cicd.getByText("Jenkins (CI/CD)", { exact: true })).toBeVisible();
  await expect(cicd.getByText("GitHub Actions (CI/CD)", { exact: true })).toHaveCount(0);
  await expect(cicd.getByText(/uses the GitLab integration's token/)).toBeVisible();
  await expect(page.getByRole("region", { name: "Planned" })).toHaveCount(0);
  await page.request.delete(`/api/v1/projects/${id}`);
});

test("Jenkins needs at least one job, and a private address is refused", async ({ page }) => {
  const id = await signInWithProject(page);
  const jenkins = page.getByRole("group", { name: "Jenkins (CI/CD)" });
  await jenkins.getByLabel("Server address").fill("https://8.8.8.8:8443");
  await jenkins.getByRole("button", { name: "Save and test" }).click();
  await expect(jenkins.getByRole("alert")).toContainText("job");

  await jenkins.getByLabel("Jobs (one per line; folders as folder/job)").fill("team/api deploy");
  await jenkins.getByLabel("Server address").fill("https://192.168.1.10");
  await jenkins.getByRole("button", { name: "Save and test" }).click();
  await expect(jenkins.getByRole("alert")).toContainText("HAUNTOPS_ALLOW_PRIVATE_HOSTS");
  await page.request.delete(`/api/v1/projects/${id}`);
});
