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
  // A background request can notice first and open the sign-in page, which cancels this reload.
  await page.reload().catch((error: Error) => expect(error.message).toContain("ERR_ABORTED"));
  await expect(page).toHaveURL(/\/login\?next=%2Fincidents%3Fstatus%3DOpen/);
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page).toHaveURL(/\/incidents\?status=Open$/);
});

// Browsers drop tabs and newlines from URLs, so "/<tab>/evil.example" would otherwise become "//evil.example".
for (const next of ["//evil.example/steal", "%2F%09%2Fevil.example%2Fsteal", "%2F%0A%2Fevil.example%2Fsteal", "%2F%5Cevil.example",
  "%2F.%2F%2Fevil.example%2Fsteal", "%2F..%2F%2Fevil.example", "%2F%252e%2F%2Fevil.example", "%2Fa%2F..%2F%2Fevil.example"]) {
  test(`a return address on another site is ignored (${next})`, async ({ page }) => {
    await page.goto(`/login?next=${next}`);
    await page.getByRole("button", { name: "Explore the demo" }).click();
    await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
    await expect(page).toHaveURL(/^http:\/\/127\.0\.0\.1:\d+\/$/);
  });
}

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

test("with access to one project, the new incident form has it chosen already", async ({ page }) => {
  await demo(page);
  // Only the project list is narrowed to its first project; everything else is the demo as it is.
  let name = "";
  await page.route("**/api/v1/projects", async (route) => {
    if (route.request().method() !== "GET") return route.continue();
    const response = await route.fetch();
    const projects = (await response.json()) as { name: string }[];
    name = projects[0]!.name;
    await route.fulfill({ response, json: projects.slice(0, 1) });
  });
  await page.goto("/incidents/new");
  await expect.poll(() => name).not.toBe("");
  await expect(page.getByLabel("Project")).toHaveText(name);
});
