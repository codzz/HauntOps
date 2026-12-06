import { expect, test, type Page } from "@playwright/test";

const nav = (page: Page) => page.getByRole("navigation", { name: "Primary" });

async function demo(page: Page) {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
}

test("an unknown address shows a HauntOps page with a way back", async ({ page }) => {
  await demo(page);
  await page.goto("/no/such/page");
  await expect(page.getByRole("heading", { name: "Page not found" })).toBeVisible();
  await page.getByRole("link", { name: "Go to the overview" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
});

test("the theme can be set to dark, survives a reload, and returns to the system setting", async ({ page }) => {
  await page.emulateMedia({ colorScheme: "light" });
  await demo(page);
  const html = page.locator("html");
  await expect(html).not.toHaveClass(/\bdark\b/);
  await page.getByRole("button", { name: "Account menu" }).click();
  await page.getByRole("menuitemradio", { name: "Dark" }).click();
  await expect(html).toHaveClass(/\bdark\b/);
  await page.reload();
  await expect(html).toHaveClass(/\bdark\b/);
  await page.getByRole("button", { name: "Account menu" }).click();
  await page.getByRole("menuitemradio", { name: "System" }).click();
  await expect(html).not.toHaveClass(/\bdark\b/);
});

test("the Approvals link shows how many approvals are waiting", async ({ page }) => {
  await demo(page);
  const waiting = await page.request.get("/api/v1/approvals?status=Pending&take=1");
  const total = Number(waiting.headers()["x-total-count"]);
  const link = nav(page).getByRole("link", { name: "Approvals", exact: true });
  if (total > 0) await expect(link).toHaveAccessibleDescription(`${total} waiting`);
  else await expect(link).not.toHaveAttribute("aria-describedby");
});

test("after the session ends, signing in again returns to the same page", async ({ page, context }) => {
  await demo(page);
  await page.goto("/incidents?status=Open");
  await expect(page.getByRole("heading", { name: "Incidents" })).toBeVisible();
  await context.clearCookies();
  await page.reload();
  await expect(page).toHaveURL(/\/login\?next=%2Fincidents%3Fstatus%3DOpen/);
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page).toHaveURL(/\/incidents\?status=Open$/);
});

test("a return address on another site is ignored", async ({ page }) => {
  await page.goto("/login?next=//evil.example/steal");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  await expect(page).toHaveURL(/\/$/);
});

test("the new incident form keeps a draft across a reload", async ({ page }) => {
  await demo(page);
  await page.goto("/incidents/new");
  await page.getByLabel("Title").fill("Draft title (test data)");
  await page.getByLabel("What happened?").fill("Typed before the session ended (test data)");
  await page.reload();
  await expect(page.getByLabel("Title")).toHaveValue("Draft title (test data)");
  await expect(page.getByLabel("What happened?")).toHaveValue("Typed before the session ended (test data)");
  await page.getByLabel("Title").fill("");
  await page.getByLabel("What happened?").fill("");
});

test("a proposed action carries the reason the proposer wrote", async ({ page }) => {
  await demo(page);
  // A fresh incident: only one action of each kind may wait for approval per incident.
  const projects = (await (await page.request.get("/api/v1/projects")).json()) as { id: string; name: string }[];
  const project = projects.find((p) => p.name.startsWith("Inventory service"))!;
  const created = await page.request.post("/api/v1/incidents", {
    data: { projectId: project.id, title: `Reason test ${Date.now()} (test data)`, description: "Test data only.", severity: "Low" },
  });
  const { id } = (await created.json()) as { id: string };
  await page.goto(`/incidents/${id}#actions`);
  const reason = `Inventory team needs to know (test data ${Date.now()})`;
  await page.getByLabel(/^Why/).fill(reason);
  await page.getByRole("button", { name: "Propose a Slack message" }).click();
  await expect(page.getByRole("list", { name: "Proposed actions" }).getByText(reason)).toBeVisible();
});

test("earlier investigations of an incident can be opened", async ({ page }) => {
  // An investigation runs the repository's tests in the sandbox, which takes a while on a cold machine.
  test.setTimeout(300_000);
  await demo(page);
  await nav(page).getByRole("link", { name: "Incidents", exact: true }).click();
  await page.getByRole("main").getByRole("link", { name: /Stock reservations fail/ }).first().click();
  const start = page.getByRole("button", { name: /^(Investigate|Investigate again)$/ });
  // Two runs at least: start one, and another once it is done, if the demo has none yet.
  await start.click();
  await expect(page.getByRole("button", { name: "Investigate again" })).toBeVisible({ timeout: 120_000 });
  const picker = page.getByLabel("Investigation", { exact: true });
  if (!(await picker.isVisible())) {
    await page.getByRole("button", { name: "Investigate again" }).click();
    await expect(picker).toBeVisible();
  }
  await picker.click();
  await page.getByRole("option", { name: /^Run 1 / }).click();
  await expect(page.getByRole("button", { name: "Back to the latest" })).toBeVisible();
  await page.getByRole("button", { name: "Back to the latest" }).click();
  await expect(page.getByRole("button", { name: "Back to the latest" })).toHaveCount(0);
});
