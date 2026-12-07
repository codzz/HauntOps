import { expect, test, type Page } from "@playwright/test";

// Test data only: the project created here is named "(test data)" and deleted at the end of each test. No real log or
// metric server is contacted: 8.8.8.8:3100 answers nothing, so connection tests fail, and private addresses are refused.

async function signInWithProject(page: Page): Promise<string> {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  const created = await page.request.post("/api/v1/projects", { data: { name: `Observability ${Date.now()} (test data)` } });
  const { id } = (await created.json()) as { id: string };
  await page.goto(`/integrations?projectId=${id}`);
  return id;
}

test("log and metric sources are offered per project and no longer listed as planned", async ({ page }) => {
  const id = await signInWithProject(page);
  const sources = page.getByRole("region", { name: "Logs and metrics" });
  await expect(sources).toBeVisible();
  for (const title of ["Prometheus (metrics)", "Grafana Loki (logs)", "Elastic (logs)", "Azure Monitor (logs)"]) {
    await expect(sources.getByText(title, { exact: true })).toBeVisible();
  }
  const planned = page.getByRole("region", { name: "Planned" });
  for (const name of ["Prometheus", "Grafana Loki", "Elastic", "Azure Monitor"]) {
    await expect(planned.getByText(name, { exact: true })).toHaveCount(0);
  }
  await expect(planned.getByText("Jenkins", { exact: true })).toBeVisible();
  await page.request.delete(`/api/v1/projects/${id}`);
});

test("Loki without authentication saves with no credential field, and a private address is refused", async ({ page }) => {
  const id = await signInWithProject(page);
  const loki = page.getByRole("group", { name: "Grafana Loki (logs)" });
  await expect(loki.getByLabel("Credential", { exact: false })).toHaveCount(0);

  await loki.getByLabel("Server address").fill("https://10.0.0.5:3100");
  await loki.getByRole("button", { name: "Save and test" }).click();
  await expect(loki.getByRole("alert")).toContainText("HAUNTOPS_ALLOW_PRIVATE_HOSTS");

  await loki.getByLabel("Server address").fill("https://8.8.8.8:3100");
  await loki.getByRole("button", { name: "Save and test" }).click();
  await expect(loki.getByText("Connection failed")).toBeVisible({ timeout: 30_000 });
  await expect(loki.getByText(/Could not reach Loki/)).toBeVisible();
  await page.request.delete(`/api/v1/projects/${id}`);
});

test("Prometheus queries can be added and removed, up to ten", async ({ page }) => {
  const id = await signInWithProject(page);
  const prometheus = page.getByRole("group", { name: "Prometheus (metrics)" });
  await expect(prometheus.getByLabel("Query 1 name")).toHaveValue("5xx rate");
  await prometheus.getByRole("button", { name: "Add query" }).click();
  await expect(prometheus.getByLabel("Query 2 name")).toBeVisible();
  await prometheus.getByLabel("Query 2 name").fill("Latency p95");
  await prometheus.getByLabel("Query 2 PromQL").fill('histogram_quantile(0.95, sum by (le) (rate(http_request_duration_seconds_bucket{service=~"{services}"}[5m])))');
  await prometheus.getByRole("button", { name: "Remove query 1" }).click();
  await expect(prometheus.getByLabel("Query 1 name")).toHaveValue("Latency p95");
  for (let i = 0; i < 9; i++) await prometheus.getByRole("button", { name: "Add query" }).click();
  await expect(prometheus.getByLabel("Query 10 name")).toBeVisible();
  await expect(prometheus.getByRole("button", { name: "Add query" })).toBeDisabled();

  // Choosing bearer authentication asks for a token.
  await prometheus.getByRole("combobox", { name: "Authentication" }).click();
  await page.getByRole("option", { name: "Bearer token" }).click();
  await expect(prometheus.getByLabel(/^Credential/)).toBeVisible();
  await page.request.delete(`/api/v1/projects/${id}`);
});
