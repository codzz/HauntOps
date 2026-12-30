import { expect, test, type Page, type Route } from "@playwright/test";
import { choose } from "./controls";

// The demo user is not an administrator, so this test shows the admin view and answers /api/v1/admin/model itself.
// The API behaviour (validation, encryption, connection tests) is covered by ModelSettingsTests in the API suite.
type Stored = Record<string, unknown> | null;

async function fakeModelApi(page: Page) {
  let stored: Stored = null;
  const requests: { method: string; body: unknown }[] = [];
  const environment = { mode: "replay", provider: "openai-compatible", model: null, endpoint: null, keyConfigured: null };
  const dto = () => stored
    ? { source: "database", credentialStorageAvailable: true, credentialStorageProblem: null, environment, ...stored }
    : { source: "environment", mode: "replay", provider: "openai-compatible", model: null, endpoint: null, apiVersion: null, keyConfigured: false,
        keyHint: null, status: null, lastCheckResult: null, lastCheckedAt: null, updatedAt: null, credentialStorageAvailable: true,
        credentialStorageProblem: null, environment };
  // The signed-in demo user, shown as an administrator. Answered from a copy (no forwarding), so it never waits.
  const me = (await (await page.request.get("/api/v1/auth/me")).json()) as Record<string, unknown>;
  await page.route("**/api/v1/auth/me", (route) => route.fulfill({ json: { ...me, isAdmin: true, mustChangePassword: false } }));
  await page.route("**/api/v1/users**", (route) => route.fulfill({ json: [], headers: { "X-Total-Count": "0" } }));
  // The profiles and usage cards on the same page: none yet (model-profiles.spec.ts covers them).
  await page.route("**/api/v1/admin/model/profiles**", (route) => route.fulfill({ json: [] }));
  await page.route("**/api/v1/admin/model/usage**", (route) => route.fulfill({ json: {
    days: 30, since: new Date().toISOString(), byModel: [], byProject: [],
    totals: { calls: 0, inputTokens: 0, outputTokens: 0, cost: null, callsWithoutCost: 0 } } }));
  await page.route(/\/api\/v1\/admin\/model(\/test)?$/, async (route: Route) => {
    const request = route.request();
    const body = request.postData() ? JSON.parse(request.postData()!) : null;
    requests.push({ method: request.method(), body });
    if (request.method() === "PUT") {
      const b = body as Record<string, string | null>;
      if (b.mode === "live" && !b.model) {
        return route.fulfill({ status: 400, json: { title: "One or more validation errors occurred.", status: 400, errors: { model: ["Enter a model name."] } } });
      }
      stored = { mode: b.mode, provider: b.provider, model: b.model, endpoint: b.endpoint || null, apiVersion: b.apiVersion || null,
        keyConfigured: !!b.apiKey, keyHint: b.apiKey ? `••••${String(b.apiKey).slice(-4)}` : null, status: "NotTested",
        lastCheckResult: null, lastCheckedAt: null, updatedAt: new Date().toISOString() };
    } else if (request.method() === "POST") {
      stored = { ...stored, status: "Connected", lastCheckResult: `${stored!.model} answered with valid JSON in 412 ms.`, lastCheckedAt: new Date().toISOString() };
    } else if (request.method() === "DELETE") {
      stored = null;
    }
    return route.fulfill({ json: dto() });
  });
  return requests;
}

test.afterEach(async ({ page }) => {
  await page.unrouteAll({ behavior: "ignoreErrors" });
});

test("an administrator picks Anthropic, saves a key that is tested at once, and can return to the .env settings", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  const requests = await fakeModelApi(page);
  await page.goto("/settings");

  const card = page.locator("[data-slot=card]").filter({ hasText: "AI model provider" });
  // The faked /auth/me answers after the real one, which can take a few seconds on a busy machine.
  await expect(card.getByText("From .env", { exact: true })).toBeVisible({ timeout: 20_000 });
  await card.getByRole("button", { name: "Live model" }).click();
  await choose(page, card.getByLabel("Provider"), "Anthropic");

  // A missing model name is shown next to its field.
  await card.getByLabel(/^API key/).fill("sk-ant-test-0000WXYZ");
  await card.getByRole("button", { name: "Save and test" }).click();
  await expect(card.getByText("Enter a model name.")).toBeVisible();

  await card.getByLabel("Model", { exact: true }).fill("anthropic-model-name");
  await card.getByLabel(/^API key/).fill("sk-ant-test-0000WXYZ");
  await card.getByRole("button", { name: "Save and test" }).click();
  await expect(card.getByText("Connected", { exact: true })).toBeVisible();
  await expect(card.getByText(/anthropic-model-name answered with valid JSON/)).toBeVisible();
  await expect(card.getByText("Set here", { exact: true })).toBeVisible();
  // The key is never shown again, only its last four characters.
  await expect(card.getByLabel(/stored: ••••WXYZ/)).toBeVisible();
  const put = requests.filter((r) => r.method === "PUT").at(-1)!.body as Record<string, unknown>;
  expect(put).toMatchObject({ mode: "live", provider: "anthropic", model: "anthropic-model-name", endpoint: "" });

  // Wait until the save-and-test round trip has settled before resetting.
  await expect(card.getByRole("button", { name: "Test again" })).toBeEnabled();
  await card.getByRole("button", { name: "Use environment settings" }).click();
  const dialog = page.getByRole("alertdialog", { name: "Use the environment settings?" });
  await expect(dialog).toBeVisible();
  const deleted = page.waitForRequest((r) => r.method() === "DELETE" && r.url().includes("/api/v1/admin/model"));
  await dialog.getByRole("button", { name: "Use environment settings" }).click();
  await deleted;
  await expect(card.getByText("From .env", { exact: true })).toBeVisible();
});

test("the Ollama preset needs no key and fills in the local endpoint", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  const requests = await fakeModelApi(page);
  await page.goto("/settings");
  const card = page.locator("[data-slot=card]").filter({ hasText: "AI model provider" });
  await expect(card.getByRole("button", { name: "Live model" })).toBeVisible({ timeout: 20_000 });
  await card.getByRole("button", { name: "Live model" }).click();
  await choose(page, card.getByLabel("Provider"), "Ollama (local)");
  await expect(card.getByLabel("Endpoint")).toHaveValue("http://host.docker.internal:11434/v1");
  await expect(card.getByLabel("API key (optional)")).toBeVisible();
  await card.getByLabel("Model", { exact: true }).fill("llama3.1:8b");
  await card.getByRole("button", { name: "Save and test" }).click();
  await expect(card.getByText("Connected", { exact: true })).toBeVisible();
  expect(requests.filter((r) => r.method === "PUT").at(-1)!.body).toMatchObject({
    provider: "openai-compatible", endpoint: "http://host.docker.internal:11434/v1", apiKey: null,
  });
});

test("a link to /settings#model opens Settings at the model card", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  await fakeModelApi(page);
  // The Integrations page links here as "Change the model in Settings"; the card renders after the user loads.
  await page.goto("/settings#model");
  const card = page.locator("[data-slot=card]").filter({ hasText: "AI model provider" });
  await expect(card).toBeVisible({ timeout: 15_000 });
  await expect(card).toBeInViewport();
});

test("a saved key is not offered to another service, but stays for the same server", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  await fakeModelApi(page);
  await page.goto("/settings");
  const card = page.locator("[data-slot=card]").filter({ hasText: "AI model provider" });
  await expect(card.getByText("From .env", { exact: true })).toBeVisible({ timeout: 20_000 });
  await card.getByRole("button", { name: "Live model" }).click();
  await choose(page, card.getByLabel("Provider"), "Other OpenAI-compatible");
  await card.getByLabel("Endpoint").fill("https://models.example.test/v1");
  await card.getByLabel("Model", { exact: true }).fill("test-model");
  await card.getByLabel(/^API key/).fill("test-key-0000WXYZ");
  await card.getByRole("button", { name: "Save and test" }).click();
  const kept = card.getByLabel(/stored: ••••WXYZ; leave empty to keep it/);
  await expect(kept).toBeVisible();

  await card.getByLabel("Endpoint").fill("https://models.example.test/v2");
  await expect(kept).toBeVisible();
  await card.getByLabel("Endpoint").fill("https://other.example.test/v1");
  await expect(kept).toHaveCount(0);
  // Both use the same protocol, but the key belongs to the first server.
  await choose(page, card.getByLabel("Provider"), "OpenAI");
  await expect(kept).toHaveCount(0);
});
