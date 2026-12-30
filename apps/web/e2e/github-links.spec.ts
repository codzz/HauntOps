import { expect, test, type Locator, type Page } from "@playwright/test";

const REPOSITORY = "https://github.com/codzz/HauntOps";
const ISSUES = "https://github.com/codzz/HauntOps/issues";

async function demo(page: Page) {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
}

const feedback = (page: Page) => page.getByRole("main").getByRole("region", { name: "Feedback" });
const shellLink = (page: Page) => page.getByRole("complementary", { name: "Sidebar" }).getByRole("link", { name: "HauntOps on GitHub", exact: true });

/** A plain link to exactly this address: a new tab, no access to this page, and no address of this installation sent. */
async function opensOutside(link: Locator, href: string) {
  await expect(link).toBeVisible();
  await expect(link).toHaveAttribute("href", href);
  await expect(link).toHaveAttribute("target", "_blank");
  await expect(link).toHaveAttribute("rel", "noopener noreferrer");
}

async function fitsWidth(page: Page, width: number) {
  expect(await page.evaluate(() => document.documentElement.scrollWidth), `horizontal scroll at ${width}px`).toBeLessThanOrEqual(width);
}

test("the overview ends with links to report a bug and to star the project", async ({ page }) => {
  await demo(page);
  const block = feedback(page);
  await expect(block).toContainText("Found a bug?");
  await expect(block).toContainText("Issues are public");
  await opensOutside(block.getByRole("link", { name: "Report a bug", exact: true }), ISSUES);
  await opensOutside(block.getByRole("link", { name: "Star on GitHub", exact: true }), REPOSITORY);

  // It comes after everything else on the page, incidents included.
  await expect(page.getByRole("region", { name: "Incidents", exact: true })).toBeVisible();
  const isLast = await block.evaluate((el) =>
    [...document.querySelectorAll("main section")].every((s) => s === el || (s.compareDocumentPosition(el) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0));
  expect(isLast).toBe(true);
});

test("the overview still offers the bug link when it cannot load", async ({ page }) => {
  await page.route("**/api/v1/dashboard", (route) => route.fulfill({ status: 500, json: { title: "Test failure" } }));
  await demo(page);
  await opensOutside(feedback(page).getByRole("link", { name: "Report a bug", exact: true }), ISSUES);
});

test("the sidebar links to the repository on every page", async ({ page }) => {
  await demo(page);
  await opensOutside(shellLink(page), REPOSITORY);
  await page.goto("/incidents");
  await opensOutside(shellLink(page), REPOSITORY);
  // The bug and star links belong to the overview only.
  await expect(page.getByRole("link", { name: "Star on GitHub" })).toHaveCount(0);
});

test("nothing is requested from GitHub", async ({ page }) => {
  const outside: string[] = [];
  page.on("request", (r) => {
    if (/(^|\.)github(usercontent|assets)?\.(com|io)$/.test(new URL(r.url()).hostname)) outside.push(r.url());
  });
  await demo(page);
  await expect(feedback(page)).toBeVisible();
  await page.waitForLoadState("networkidle");
  expect(outside).toEqual([]);
});

test("the links fit a 375px screen, also with a long project name", async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 812 });
  // Only the names are changed; the pages are the demo as it is.
  const longName = "Payments reconciliation and settlement service for the European region (test data)";
  const rename = (p: { name: string }) => ({ ...p, name: longName });
  await page.route(/\/api\/v1\/projects(\/[0-9a-f-]{36})?$/, async (route) => {
    if (route.request().method() !== "GET") return route.continue();
    const response = await route.fetch();
    const body = (await response.json()) as { name: string } | { name: string }[];
    await route.fulfill({ response, json: Array.isArray(body) ? body.map(rename) : rename(body) });
  });
  await demo(page);
  await opensOutside(shellLink(page), REPOSITORY);
  await expect(shellLink(page)).toBeInViewport({ ratio: 1 });
  const block = feedback(page);
  await block.scrollIntoViewIfNeeded();
  await expect(block.getByRole("link", { name: "Report a bug" })).toBeInViewport({ ratio: 1 });
  await expect(block.getByRole("link", { name: "Star on GitHub" })).toBeInViewport({ ratio: 1 });
  await fitsWidth(page, 375);

  const projects = (await (await page.request.get("/api/v1/projects")).json()) as { id: string }[];
  await page.goto(`/projects/${projects[0]!.id}`);
  await expect(page.getByRole("main").getByText(longName).first()).toBeVisible();
  await expect(shellLink(page)).toBeInViewport({ ratio: 1 });
  await fitsWidth(page, 375);
});

test("the links can be reached with the keyboard and show focus", async ({ page }) => {
  await demo(page);
  await page.getByRole("button", { name: /^Notifications/ }).focus();
  await page.keyboard.press("Tab");
  await expect(shellLink(page)).toBeFocused();
  expect(await shellLink(page).evaluate((el) => getComputedStyle(el).boxShadow)).not.toBe("none");
  await feedback(page).getByRole("link", { name: "Report a bug" }).focus();
  await page.keyboard.press("Tab");
  await expect(feedback(page).getByRole("link", { name: "Star on GitHub" })).toBeFocused();
});
