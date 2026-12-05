import { expect, test, type Page, type Request } from "@playwright/test";
import { choose } from "./controls";

// Incidents table: paging, sorting, URL state, debounce and the empty-page state. Requires the demo profile.
// The fixture is 30 incidents tagged "(test data)" in the sample demo project, created once and reused by later runs.

const SAMPLE = "Sample e-commerce (DEMO DATA)";
const TAG = "Lists spec fixture (test data)";
const COUNT = 30;
const severities = ["Critical", "High", "Medium", "Low"] as const;

async function signIn(page: Page) {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
}

/** Makes sure exactly the 30 tagged incidents exist (creating any that are missing) and returns the list URL. */
async function fixture(page: Page): Promise<string> {
  const found = await page.request.get(`/api/v1/incidents?q=${encodeURIComponent(TAG)}&take=100`);
  expect(found.ok()).toBeTruthy();
  const titles = new Set(((await found.json()) as { items: { title: string }[] }).items.map((i) => i.title));
  const projects = (await (await page.request.get("/api/v1/projects")).json()) as { id: string; name: string }[];
  const projectId = projects.find((p) => p.name === SAMPLE)!.id;
  for (let n = 1; n <= COUNT; n++) {
    const title = `${TAG} #${String(n).padStart(2, "0")}`;
    if (titles.has(title)) continue;
    const created = await page.request.post("/api/v1/incidents", {
      data: {
        projectId, title, severity: severities[n % severities.length], serviceId: null, occurredAt: null,
        description: "Created by e2e/lists.spec.ts to check paging and sorting. Test data, not a real incident.",
      },
    });
    expect(created.ok()).toBeTruthy();
  }
  return `/incidents?q=${encodeURIComponent(TAG)}&size=25`;
}

const table = (page: Page) => page.getByRole("table", { name: "Incidents" });
const bodyRows = (page: Page) => table(page).locator("tbody tr");
const range = (page: Page) => page.getByRole("main").getByRole("status").filter({ hasText: / of \d+$/ });

test.beforeEach(async ({ page }) => {
  await signIn(page);
});

test("pages with previous and next, and no numbered page links", async ({ page }) => {
  await page.goto(await fixture(page));
  await expect(range(page)).toHaveText(`1–25 of ${COUNT}`);
  await expect(bodyRows(page)).toHaveCount(25);
  await expect(page.getByRole("link", { name: "Previous page" })).toHaveAttribute("aria-disabled", "true");

  await page.getByRole("link", { name: "Next page" }).click();
  await expect(page).toHaveURL(/[?&]page=2(&|$)/);
  await expect(range(page)).toHaveText(`26–30 of ${COUNT}`);
  await expect(bodyRows(page)).toHaveCount(5);
  await expect(page.getByRole("link", { name: "Next page" })).toHaveAttribute("aria-disabled", "true");
  await expect(page.getByRole("main").getByRole("link", { name: /^\d+$/ })).toHaveCount(0);
  await expect(page.getByRole("main").getByText(/Page \d+ of \d+/)).toHaveCount(0);
});

test("keyboard sort on Severity toggles aria-sort and resets the page", async ({ page }) => {
  await page.goto(`${await fixture(page)}&page=2`);
  await expect(range(page)).toHaveText(`26–30 of ${COUNT}`);
  const header = table(page).getByRole("columnheader", { name: "Severity" });
  await expect(header).not.toHaveAttribute("aria-sort");
  await expect(table(page).getByRole("columnheader", { name: "Created" })).toHaveAttribute("aria-sort", "descending");

  await header.getByRole("button", { name: "Severity" }).focus();
  await page.keyboard.press("Enter");
  await expect(header).toHaveAttribute("aria-sort", "descending");
  await expect(page).toHaveURL(/[?&]sort=severity(&|$)/);
  await expect(page).not.toHaveURL(/[?&]page=/);
  await expect(range(page)).toHaveText(`1–25 of ${COUNT}`);
  await expect(bodyRows(page).first()).toContainText("Critical");
  await expect(table(page).getByRole("columnheader", { name: "Created" })).not.toHaveAttribute("aria-sort");

  await page.keyboard.press("Space");
  await expect(header).toHaveAttribute("aria-sort", "ascending");
  await expect(page).toHaveURL(/[?&]dir=asc(&|$)/);
  await expect(bodyRows(page).first()).toContainText("Low");
});

test("DEMO DATA shows on every demo row", async ({ page }) => {
  const response = await page.request.get("/api/v1/incidents?take=100");
  const items = ((await response.json()) as { items: { id: string; origin: string }[] }).items;
  await page.goto("/incidents?size=100");
  await expect(bodyRows(page)).toHaveCount(items.length);
  for (const item of items) {
    const row = bodyRows(page).filter({ has: page.locator(`a[href="/incidents/${item.id}"]`) });
    if (item.origin === "Demo") await expect(row).toContainText("DEMO DATA");
    else if (item.origin === "Live") await expect(row).not.toContainText(/DEMO DATA|RECORDED RUN/);
  }
});

test("reload and Back restore the URL and the rows", async ({ page }) => {
  await page.goto(await fixture(page));
  await page.getByRole("link", { name: "Next page" }).click();
  await expect(range(page)).toHaveText(`26–30 of ${COUNT}`);
  const url = page.url();
  const firstTitle = await bodyRows(page).first().getByRole("link").innerText();

  await page.reload();
  await expect(page).toHaveURL(url);
  await expect(range(page)).toHaveText(`26–30 of ${COUNT}`);
  await expect(bodyRows(page).first()).toContainText(firstTitle);
  await expect(page.getByLabel("Search incidents")).toHaveValue(TAG);

  await bodyRows(page).first().getByRole("link").click();
  await expect(page.getByRole("heading", { name: firstTitle })).toBeVisible();
  await page.goBack();
  await expect(page).toHaveURL(url);
  await expect(range(page)).toHaveText(`26–30 of ${COUNT}`);
  await expect(bodyRows(page).first()).toContainText(firstTitle);
});

test("typing in the search box sends at most two list requests", async ({ page }) => {
  await page.goto("/incidents");
  await expect(range(page)).toBeVisible();
  const requests: Request[] = [];
  page.on("request", (r) => {
    if (r.method() === "GET" && new URL(r.url()).pathname === "/api/v1/incidents") requests.push(r);
  });
  await page.getByLabel("Search incidents").pressSequentially("Lists spec", { delay: 40 });
  await expect(page).toHaveURL(/[?&]q=Lists\+spec(&|$)/);
  await page.waitForTimeout(800);
  expect(requests.length).toBeLessThanOrEqual(2);
  expect(requests.length).toBeGreaterThanOrEqual(1);
});

test("a page past the end says so and links to the first page", async ({ page }) => {
  const url = await fixture(page);
  await page.goto(`${url}&page=99`);
  await expect(page.getByText("This page is empty")).toBeVisible();
  await page.getByRole("link", { name: "Go to the first page" }).click();
  await expect(page).not.toHaveURL(/[?&]page=/);
  await expect(range(page)).toHaveText(`1–25 of ${COUNT}`);
});

test("Rows per page sets size and removes page", async ({ page }) => {
  await page.goto(`${await fixture(page)}&page=2`);
  await expect(range(page)).toHaveText(`26–30 of ${COUNT}`);
  await choose(page, page.getByRole("combobox", { name: "Rows per page" }), "100");
  await expect(page).toHaveURL(/[?&]size=100(&|$)/);
  await expect(page).not.toHaveURL(/[?&]page=/);
  await expect(range(page)).toHaveText(`1–${COUNT} of ${COUNT}`);
});
