import { expect, test, type Page, type Route } from "@playwright/test";
import { choose } from "./controls";

// The demo user is not an administrator, so these tests answer the model endpoints themselves. The API behaviour
// (validation, encryption, fallback order, usage sums) is covered by ModelProfileTests and ModelUsageTests.
// Every key and service account below is a test value.
const SERVICE_ACCOUNT = JSON.stringify({ type: "service_account", project_id: "test-project", client_email: "worker@test-project.iam.example.test",
  private_key: "-----BEGIN PRIVATE KEY-----\nTEST\n-----END PRIVATE KEY-----\n" });

type Profile = Record<string, unknown> & { id: string; name: string };

async function signIn(page: Page) {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
}

async function asAdmin(page: Page) {
  const me = (await (await page.request.get("/api/v1/auth/me")).json()) as Record<string, unknown>;
  await page.route("**/api/v1/auth/me", (route) => route.fulfill({ json: { ...me, isAdmin: true, mustChangePassword: false } }));
  await page.route("**/api/v1/users**", (route) => route.fulfill({ json: [], headers: { "X-Total-Count": "0" } }));
  await page.route("**/api/v1/admin/projects**", (route) => route.fulfill({ json: [], headers: { "X-Total-Count": "0" } }));
}

async function fakeModels(page: Page) {
  const profiles: Profile[] = [];
  const puts: Record<string, unknown>[] = [];
  const posts: Record<string, unknown>[] = [];
  let fallbacks: string[] = [];
  const settings = () => ({
    source: "database", mode: "live", provider: "openai-compatible", model: "install-model", endpoint: null, apiVersion: null,
    keyConfigured: true, keyHint: "••••AAAA", status: "Connected", lastCheckResult: null, lastCheckedAt: null, updatedAt: "2026-12-07T10:00:00Z",
    credentialStorageAvailable: true, credentialStorageProblem: null,
    environment: { mode: "replay", provider: "openai-compatible", model: null, endpoint: null, keyConfigured: null },
    fallbackProfileIds: fallbacks, inputPricePerMillion: 2, outputPricePerMillion: 8,
  });
  await page.route(/\/api\/v1\/admin\/model(\/test)?$/, async (route: Route) => {
    if (route.request().method() === "PUT") {
      const body = JSON.parse(route.request().postData()!) as Record<string, unknown>;
      puts.push(body);
      fallbacks = body.fallbackProfileIds as string[];
    }
    return route.fulfill({ json: settings() });
  });
  await page.route(/\/api\/v1\/admin\/model\/profiles(\/[^/]+)?(\/test)?$/, async (route: Route) => {
    const r = route.request();
    if (r.method() === "POST" && !r.url().endsWith("/test")) {
      const body = JSON.parse(r.postData()!) as Record<string, unknown>;
      posts.push(body);
      const profile: Profile = { id: `p-${profiles.length + 1}`, name: String(body.name), provider: body.provider, model: body.model,
        endpoint: body.endpoint || null, apiVersion: null, keyConfigured: true, keyHint: "service account",
        inputPricePerMillion: body.inputPricePerMillion, outputPricePerMillion: body.outputPricePerMillion, status: "NotTested",
        lastCheckResult: null, lastCheckedAt: null, updatedAt: new Date().toISOString(), projectCount: 0, isFallback: false };
      profiles.push(profile);
      return route.fulfill({ status: 201, json: profile });
    }
    if (r.url().endsWith("/test")) {
      const p = profiles.find((x) => r.url().includes(`/${x.id}/`))!;
      Object.assign(p, { status: "Connected", lastCheckResult: `${String(p.model)} answered with valid JSON in 380 ms.` });
      return route.fulfill({ json: p });
    }
    return route.fulfill({ json: profiles.map((p) => ({ ...p, isFallback: fallbacks.includes(p.id) })) });
  });
  await page.route("**/api/v1/admin/model/usage**", (route) => route.fulfill({ json: {
    days: 30, since: "2026-11-07T00:00:00Z",
    totals: { calls: 5, inputTokens: 12000, outputTokens: 1500, cost: 0.036, callsWithoutCost: 2 },
    byModel: [
      { provider: "openai-compatible", model: "install-model", profileName: null, calls: 3, inputTokens: 9000, outputTokens: 1200, cost: 0.036, callsWithoutCost: 0 },
      { provider: "vertex", model: "gemini-2.5-flash", profileName: "Vertex backup", calls: 2, inputTokens: 3000, outputTokens: 300, cost: null, callsWithoutCost: 2 },
    ],
    byProject: [{ projectId: "x", projectName: "Checkout", calls: 5, inputTokens: 12000, outputTokens: 1500, cost: 0.036, callsWithoutCost: 2 }],
  } }));
  return { puts, posts };
}

test.afterEach(async ({ page }) => {
  await page.unrouteAll({ behavior: "ignoreErrors" });
});

test("an administrator adds a Vertex AI model, makes it the first fallback, and sees usage with unknown costs", async ({ page }) => {
  await signIn(page);
  await asAdmin(page);
  const { puts, posts } = await fakeModels(page);
  await page.goto("/settings");

  const profilesCard = page.locator("[data-slot=card]").filter({ has: page.getByText("Model profiles", { exact: true }) });
  await expect(profilesCard.getByText(/No model profiles yet/)).toBeVisible({ timeout: 20_000 });
  await profilesCard.getByRole("button", { name: "Add a model" }).click();
  await profilesCard.getByLabel("Name").fill("Vertex backup");
  await choose(page, profilesCard.getByLabel("Provider"), "Google Vertex AI");
  await profilesCard.getByLabel("Model", { exact: true }).fill("gemini-2.5-flash");
  await profilesCard.getByLabel("Region").fill("europe-west4");
  // A service account key is pasted as JSON into a text area, not a one-line password field.
  await profilesCard.getByLabel("Service account key (JSON)").fill(SERVICE_ACCOUNT);
  // A price that is not a number, or only one of the two prices, is refused here instead of being dropped silently.
  await profilesCard.getByLabel(/^Input price/).fill("1,5");
  await profilesCard.getByRole("button", { name: "Save and test" }).click();
  await expect(profilesCard.getByText("Enter a number, such as 2.5.")).toBeVisible();
  await profilesCard.getByLabel(/^Input price/).fill("1.5");
  await profilesCard.getByRole("button", { name: "Save and test" }).click();
  await expect(profilesCard.getByText("Enter both prices, or leave both empty.")).toBeVisible();
  expect(posts).toHaveLength(0);
  await profilesCard.getByLabel(/^Input price/).fill("");
  await profilesCard.getByRole("button", { name: "Save and test" }).click();
  await expect(profilesCard.getByText("Connected", { exact: true })).toBeVisible();
  await expect(profilesCard.getByText(/gemini-2.5-flash answered with valid JSON/)).toBeVisible();
  await expect(profilesCard.getByText(/no prices \(cost unknown\)/)).toBeVisible();
  expect(posts[0]).toMatchObject({ name: "Vertex backup", provider: "vertex", model: "gemini-2.5-flash", endpoint: "europe-west4",
    apiKey: SERVICE_ACCOUNT, inputPricePerMillion: null });

  const modelCard = page.locator("[data-slot=card]").filter({ hasText: "AI model provider" });
  // The stored key belongs to its provider: another provider asks for its own key.
  await expect(modelCard.getByLabel(/stored: ••••AAAA/)).toBeVisible();
  await choose(page, modelCard.getByLabel("Provider"), "Anthropic");
  await expect(modelCard.getByLabel("API key", { exact: true })).toBeVisible();
  await choose(page, modelCard.getByLabel("Provider"), "OpenAI");
  await expect(modelCard.getByLabel(/stored: ••••AAAA/)).toBeVisible();
  // The picker closes once every profile is a fallback, so the option is chosen without the helper's final check.
  await modelCard.getByLabel("Add a fallback model").click();
  await page.getByRole("option", { name: "Vertex backup", exact: true }).click();
  await expect(modelCard.getByLabel("Add a fallback model")).toHaveCount(0);
  await expect(modelCard.getByRole("list", { name: "Fallback models" }).getByText("Vertex backup")).toBeVisible();
  await modelCard.getByRole("button", { name: "Save and test" }).click();
  await expect.poll(() => puts.length).toBeGreaterThan(0);
  expect(puts.at(-1)).toMatchObject({ fallbackProfileIds: ["p-1"], inputPricePerMillion: 2, outputPricePerMillion: 8, clearPrices: false });
  await expect(profilesCard.getByText("Fallback", { exact: true })).toBeVisible();

  const usage = page.locator("[data-slot=card]").filter({ has: page.getByText("Model usage", { exact: true }) });
  await expect(usage.getByRole("status")).toContainText("5 calls");
  await expect(usage.getByRole("status")).toContainText("$0.04 + 2 calls with unknown cost");
  const vertexRow = usage.getByRole("table", { name: "Usage by model" }).getByRole("row").filter({ hasText: "Vertex backup" });
  await expect(vertexRow).toContainText("cost unknown");
  await expect(usage.getByRole("table", { name: "Usage by project" })).toContainText("Checkout");
});

test("a project owner picks one of the administrator's models for the project", async ({ page }) => {
  await signIn(page);
  const projects = (await (await page.request.get("/api/v1/projects")).json()) as { id: string }[];
  const id = projects[0]!.id;
  const real = (await (await page.request.get(`/api/v1/projects/${id}`)).json()) as Record<string, unknown>;
  let chosen: string | null = null;
  const sent: unknown[] = [];
  await page.route(`**/api/v1/projects/${id}`, (route) => route.fulfill({ json: {
    ...real, myRole: "Owner", modelProfileId: chosen, modelProfileName: chosen ? "EU model" : null } }));
  await page.route("**/api/v1/model/profiles", (route) => route.fulfill({ json: [{ id: "p-eu", name: "EU model" }] }));
  await page.route(`**/api/v1/projects/${id}/model`, (route) => {
    const body = JSON.parse(route.request().postData()!) as { profileId: string | null };
    sent.push(body);
    chosen = body.profileId;
    return route.fulfill({ json: { modelProfileId: chosen, modelProfileName: chosen ? "EU model" : null } });
  });
  await page.route(`**/api/v1/projects/${id}/model/usage**`, (route) => route.fulfill({ json: {
    days: 30, since: "2026-11-07T00:00:00Z", byModel: [], byProject: [],
    totals: { calls: 0, inputTokens: 0, outputTokens: 0, cost: null, callsWithoutCost: 0 } } }));
  await page.goto(`/projects/${id}`);

  const card = page.locator("[data-slot=card]").filter({ has: page.getByText("AI model", { exact: true }) });
  await expect(card.getByLabel("Model", { exact: true })).toContainText("Installation model", { timeout: 20_000 });
  await choose(page, card.getByLabel("Model", { exact: true }), "EU model");
  await expect.poll(() => sent).toEqual([{ profileId: "p-eu" }]);
  await expect(card.getByLabel("Model", { exact: true })).toContainText("EU model");
  await expect(page.getByText(/No live model calls in the last 30 days/)).toBeVisible();
});
