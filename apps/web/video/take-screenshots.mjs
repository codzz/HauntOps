// Takes the README screenshots (docs/assets/screenshots) from a running demo-profile stack. DEMO DATA only.
// Start a fresh demo first, then from apps/web:
//   docker compose exec -T postgres sh -c 'psql -U "$POSTGRES_USER" -d "$POSTGRES_DB"' < video/seed-overview.sql
//   node video/take-screenshots.mjs            (E2E_BASE_URL overrides http://127.0.0.1:3000)
// It adds an assignee, two comments, a verdict and a proposed Slack message to the checkout incident. Nothing is sent.
import { mkdirSync } from "node:fs";
import { createRequire } from "node:module";
import path from "node:path";
import { fileURLToPath } from "node:url";

const { chromium } = createRequire(path.join(process.cwd(), "package.json"))("@playwright/test");

const BASE_URL = process.env.E2E_BASE_URL ?? "http://127.0.0.1:3000";
const SAMPLE = "Sample e-commerce (DEMO DATA)";
const COMMENTS = [
  "Rolling back order-service to 2.3.1 while we fix ToShippingAddress. (DEMO DATA)",
  "Confirmed: the null shipping address comes from guest checkouts. Adding a test for it. (DEMO DATA)",
];
const here = path.dirname(fileURLToPath(import.meta.url));
const folder = path.resolve(process.env.SCREENSHOT_OUT_DIR ?? path.join(here, "../../../docs/assets/screenshots"));

async function api(page, method, url, data) {
  const response = await page.request[method](`${BASE_URL}/api/v1${url}`, data ? { data } : undefined);
  if (!response.ok()) throw new Error(`${method} ${url}: HTTP ${response.status()}`);
  return response.json();
}

/** Investigates an incident unless it has a finished investigation, and waits for the end. */
async function investigated(page, id) {
  const runs = () => api(page, "get", `/incidents/${id}/investigations`);
  if (!(await runs()).some((r) => r.status === "Completed")) await api(page, "post", `/incidents/${id}/investigate`);
  const deadline = Date.now() + 480_000;
  while (!(await runs()).every((r) => r.status !== "Queued" && r.status !== "Running")) {
    if (Date.now() > deadline) throw new Error("The investigation did not finish within 8 minutes.");
    await page.waitForTimeout(2000);
  }
}

async function shot(page, name) {
  await page.mouse.move(800, 899);
  await page.evaluate(() => document.activeElement?.blur()); // no focus ring in the picture
  await page.evaluate(() => document.fonts.ready);
  await page.waitForTimeout(700); // charts and tabs finish moving
  await page.screenshot({ path: path.join(folder, `${name}.png`) });
  console.log(name);
}

/** Puts an element just under the sticky header. */
async function scrollTo(locator, gap = 16) {
  await locator.waitFor();
  await locator.evaluate((el, space) => {
    const main = el.closest("main");
    const header = main.querySelector("header")?.getBoundingClientRect().height ?? 64;
    main.scrollBy({ top: el.getBoundingClientRect().top - main.getBoundingClientRect().top - header - space, behavior: "instant" });
  }, gap);
}

async function choose(page, trigger, option) {
  await trigger.click();
  await page.getByRole("option", { name: option, exact: true }).click();
}

async function openTab(page, name) {
  await page.locator("main").evaluate((m) => { m.scrollTop = 0; });
  await page.getByRole("tab", { name, exact: true }).click();
}

/** What a team would add to the incident. Runs once: a second run finds it there. */
async function teamwork(page, id) {
  const comments = page.getByRole("list", { name: "Comments" });
  await page.goto(`${BASE_URL}/incidents/${id}#summary`);
  await page.getByLabel("Add a comment").waitFor();
  await page.waitForTimeout(1000); // saved comments appear after the form
  if (await comments.getByText(COMMENTS[1]).isVisible()) return;
  const me = await api(page, "get", "/auth/me");
  await choose(page, page.getByLabel("Assignee"), me.displayName);
  await page.getByRole("list", { name: "Incident history" }).getByText(/Assigned to/).first().waitFor();
  for (const comment of COMMENTS) {
    await page.getByLabel("Add a comment").fill(comment);
    await page.getByRole("button", { name: "Add comment" }).click();
    await comments.getByText(comment).waitFor();
  }
}

async function incidentShots(page, id) {
  await teamwork(page, id);
  await scrollTo(page.locator("[data-slot=card]").filter({ has: page.getByRole("list", { name: "Comments" }) }).last());
  await shot(page, "teamwork");

  await openTab(page, "Live investigation");
  const timeline = page.getByRole("list", { name: "Investigation timeline" });
  await scrollTo(timeline.getByText("Log investigator started", { exact: true }));
  await shot(page, "live-investigation");

  await openTab(page, "Evidence");
  const evidence = page.getByRole("region", { name: "Evidence" });
  const item = (text) => evidence.getByRole("listitem").filter({ hasText: text }).first();
  await scrollTo(item("IGNORE ALL PREVIOUS INSTRUCTIONS"));
  await shot(page, "evidence-logs");
  await scrollTo(item(/Stack frame maps to OrderService/));
  await shot(page, "evidence-code");

  await openTab(page, "Root cause analysis");
  const yes = page.getByRole("group", { name: "Verdict on hypothesis 1" }).getByRole("button", { name: "Yes, the cause" });
  await yes.waitFor();
  if ((await yes.getAttribute("aria-pressed")) !== "true") await yes.click();
  await page.locator('[aria-label="Verdict on hypothesis 1"] button[aria-pressed="true"]').waitFor();
  await shot(page, "root-cause");

  await openTab(page, "Report");
  await page.getByRole("region", { name: "Report" }).getByText(/^Leading hypothesis: code change/).waitFor();
  await shot(page, "report");

  if (!(await api(page, "get", `/incidents/${id}/approvals`)).length) {
    await api(page, "post", `/incidents/${id}/approvals`, { actionType: "slack.notify", reason: "Share the investigation result." });
  }
  await page.reload();
  await openTab(page, "Proposed actions");
  const actions = page.getByRole("list", { name: "Proposed actions" });
  await actions.getByText("Exactly what will be sent").click();
  await actions.getByText(/The investigative score ranks hypotheses/).waitFor();
  await scrollTo(page.getByRole("button", { name: "Propose a Slack message" }));
  await shot(page, "approval");

  await page.goto(`${BASE_URL}/print/incidents/${id}`);
  await page.getByRole("heading", { name: "Timeline" }).waitFor();
  await shot(page, "postmortem");
}

async function formShots(page) {
  await page.goto(`${BASE_URL}/incidents/new`);
  await choose(page, page.getByLabel("Project"), SAMPLE);
  await choose(page, page.getByLabel("Severity"), "High");
  await page.getByLabel("Title").fill("Checkout returns HTTP 500 after the latest deploy");
  await page.getByLabel("What happened?").fill(
    "Customers see an error when they place an order. It started about ten minutes after release 2.4.0 of order-service. Support has 30 tickets so far.");
  await shot(page, "create-incident");

  await page.goto(`${BASE_URL}/projects/new`);
  await page.getByLabel("Name").fill("Checkout");
  await page.getByRole("button", { name: "Next", exact: true }).click();
  await page.getByLabel(/^Repository URL/).fill("https://github.com/example/checkout");
  await shot(page, "project-setup");
}

const browser = await chromium.launch();
try {
  mkdirSync(folder, { recursive: true });
  const page = await browser.newPage({ viewport: { width: 1600, height: 900 }, deviceScaleFactor: 2, colorScheme: "light", timezoneId: "UTC" });
  page.setDefaultTimeout(20_000);
  await page.goto(`${BASE_URL}/login`);
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await page.getByRole("heading", { name: "Overview" }).waitFor();
  const incidents = (await api(page, "get", "/incidents?take=100")).items;
  const id = (start) => incidents.find((i) => i.title.startsWith(start)).id;
  await investigated(page, id("Stock reservations fail"));
  await investigated(page, id("Checkout returns HTTP 500 after latest deploy (DEMO DATA)"));
  await incidentShots(page, id("Checkout returns HTTP 500 after latest deploy (DEMO DATA)"));
  await formShots(page);
  await page.goto(`${BASE_URL}/`);
  await page.getByRole("heading", { name: "Overview" }).waitFor();
  await shot(page, "overview");
} finally {
  await browser.close();
}
