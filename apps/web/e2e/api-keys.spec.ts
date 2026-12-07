import { readFile } from "node:fs/promises";
import { expect, test } from "@playwright/test";

// Personal API keys and exports against the real API on the test stack.
test("a user creates a read-only API key, uses it from a script, and revokes it", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  await page.goto("/settings");

  const card = page.locator("[data-slot=card]").filter({ has: page.getByText("API keys", { exact: true }) });
  await card.getByRole("button", { name: "Create an API key" }).click();
  await card.getByLabel("Name").fill(`Export script ${Date.now()}`);
  await card.getByRole("button", { name: "Create key" }).click();
  const tokenField = card.getByRole("textbox", { name: "New API key" });
  await expect(tokenField).toHaveValue(/^hok_[A-Za-z0-9_-]{43}$/);
  const token = await tokenField.inputValue();
  await expect(card.getByText(/It is not shown again/)).toBeVisible();

  // A script sends the key; it reads as the demo user, and a read-only key cannot write.
  const headers = { Authorization: `Bearer ${token}` };
  const list = await page.request.get("/api/v1/incidents?take=5", { headers });
  expect(list.status()).toBe(200);
  expect(((await list.json()) as { total: number }).total).toBeGreaterThan(0);
  const write = await page.request.post("/api/v1/incidents", { headers, data: { title: "x" } });
  expect(write.status()).toBe(403);
  expect((await page.request.get("/api/v1/account/api-keys", { headers })).status()).toBe(403);

  // After a reload the key is listed by its first characters only.
  await page.reload();
  const row = card.getByRole("list", { name: "API keys" }).getByRole("listitem").filter({ hasText: token.slice(4, 12) }).first();
  await expect(row).toContainText("Read only");
  await expect(page.getByText(token)).toHaveCount(0);
  await row.getByRole("button", { name: /^Revoke/ }).click();
  await page.getByRole("alertdialog").getByRole("button", { name: "Revoke" }).click();
  await expect(row).toHaveCount(0);
  expect((await page.request.get("/api/v1/incidents?take=1", { headers })).status()).toBe(401);
});

test("the incidents list exports the filtered incidents as CSV", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  await page.goto("/incidents?severity=High");
  await expect(page.getByRole("link", { name: "Export incidents as CSV" })).toHaveAttribute("href", /severity=High/);
  const download = page.waitForEvent("download");
  await page.getByRole("link", { name: "Export incidents as CSV" }).click();
  const file = await download;
  expect(file.suggestedFilename()).toMatch(/^hauntops-incidents-\d{8}-\d{6}\.csv$/);
  const text = (await readFile((await file.path())!, "utf8")).replace(/^﻿/, "");
  const [header, ...rows] = text.trim().split("\r\n");
  expect(header).toBe("id,project,title,description,severity,status,service,source,assignee,origin,occurredAt,createdAt,resolvedAt");
  expect(rows.length).toBeGreaterThan(0);
  for (const r of rows.filter((x) => /^[0-9a-f-]{36},/.test(x))) expect(r).toContain(",High,");
});
