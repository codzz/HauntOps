import { expect, test } from "@playwright/test";
import { choose } from "./controls";

// Test data only.
test("a member searches a project's logs and opens them from an incident", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  const created = await page.request.post("/api/v1/projects", { data: { name: `Logs ${Date.now()} (test data)` } });
  const { id } = (await created.json()) as { id: string };
  const at = (minutes: number) => new Date(Date.now() - minutes * 60_000).toISOString();
  const stored = await page.request.post(`/api/v1/projects/${id}/logs`, {
    data: {
      source: "e2e",
      records: [
        { timestamp: at(5), level: "error", service: "billing", message: "Payment failed password=not-a-real-value", requestId: "req-42" },
        { timestamp: at(6), level: "info", service: "shop", message: "<b>Payment</b> accepted" },
        ...Array.from({ length: 120 }, (_, i) => ({ timestamp: at(10 + i / 10), level: "debug", service: "shop", message: `tick ${i}` })),
      ],
    },
  });
  expect(stored.ok()).toBeTruthy();

  await page.goto(`/projects/${id}`);
  await page.getByRole("link", { name: "Logs", exact: true }).click();
  const table = page.getByRole("table", { name: "Log records" });
  const rows = table.locator("tbody tr");
  await expect(rows).toHaveCount(100);
  await page.getByRole("button", { name: "Load more" }).click();
  await expect(rows).toHaveCount(122);
  await expect(page.getByText("No older records in this range")).toBeVisible();

  const form = page.getByRole("search", { name: "Search logs" });
  await form.getByLabel("Text").fill("payment");
  await form.getByRole("button", { name: "Search" }).click();
  await expect(rows).toHaveCount(2);
  // Log text is shown as text, and secrets are redacted.
  await expect(table).toContainText("<b>Payment</b> accepted");
  await expect(table).toContainText("[REDACTED");
  await expect(table).not.toContainText("not-a-real-value");

  await choose(page, form.getByLabel("Level"), "Error and above");
  await form.getByRole("button", { name: "Search" }).click();
  await expect(rows).toHaveCount(1);
  await expect(page).toHaveURL(/q=payment&level=error/);
  await page.goBack();
  await expect(rows).toHaveCount(2);

  await form.getByLabel("Text").fill("not-a-real-value");
  await form.getByRole("button", { name: "Search" }).click();
  await expect(page.getByText("No log records match")).toBeVisible();

  const incident = await page.request.post("/api/v1/incidents", {
    data: { projectId: id, title: "Payments fail (test data)", description: "Test data", severity: "Low", occurredAt: at(5) },
  });
  await page.goto(`/incidents/${((await incident.json()) as { id: string }).id}`);
  await page.getByRole("link", { name: "Stored logs around the start" }).click();
  await expect(page.getByLabel("Time range")).toContainText("Custom range");
  await expect(table).toContainText("Payment failed");

  await page.request.delete(`/api/v1/projects/${id}`);
});
