import { expect, test, type Page } from "@playwright/test";

// The demo account has no password and is not an administrator, so these tests answer the account endpoints
// themselves where the demo stack cannot. The API behaviour is covered by the account tests in the API suite, and the
// real journey (invite, two-step sign-in, reset link) runs in setup.spec.ts on a fresh installation.

test.afterEach(async ({ page }) => {
  await page.unrouteAll({ behavior: "ignoreErrors" });
});

async function demoSession(page: Page) {
  const r = await page.request.post("/api/v1/auth/demo-login");
  expect(r.ok()).toBeTruthy();
}

async function asPasswordUser(page: Page, extra: Record<string, unknown> = {}) {
  await demoSession(page);
  const me = (await (await page.request.get("/api/v1/auth/me")).json()) as Record<string, unknown>;
  await page.route("**/api/v1/auth/me", (route) => route.request().method() === "GET"
    ? route.fulfill({ json: { ...me, origin: "Live", hasPassword: true, mfaEnabled: false, mustChangePassword: false, ...extra } })
    : route.continue());
}

test("the sign-in page links to password recovery, which says to ask an administrator when email is off", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("link", { name: "Forgot password?" }).click();
  await expect(page).toHaveURL(/\/forgot-password$/);
  await expect(page.getByText(/This installation does not send email/)).toBeVisible();
  await page.getByRole("link", { name: "Back to sign in" }).click();
  await expect(page).toHaveURL(/\/login$/);
});

test("with email on, asking for a reset link answers the same for any address", async ({ page }) => {
  await page.route("**/api/v1/config", async (route) => {
    const real = await (await route.fetch()).json();
    await route.fulfill({ json: { ...real, emailEnabled: true } });
  });
  await page.goto("/forgot-password");
  await page.getByLabel("Email").fill("someone@example.test");
  await page.getByRole("button", { name: "Email me a link" }).click();
  await expect(page.getByRole("status")).toContainText("If someone@example.test has an account");
});

test("single sign-on is offered when configured and explains a refusal", async ({ page }) => {
  await page.route("**/api/v1/config", async (route) => {
    const real = await (await route.fetch()).json();
    await route.fulfill({ json: { ...real, oidc: { enabled: true, displayName: "Example IdP" } } });
  });
  await page.goto("/login?sso=no_account");
  await expect(page.getByRole("button", { name: "Sign in with Example IdP" })).toBeVisible();
  // Next.js adds its own route announcer with the alert role, so look inside the page.
  await expect(page.getByRole("main").getByRole("alert")).toContainText("There is no HauntOps account for you yet");
});

test("an account with two-step sign-in asks for a code after the password", async ({ page }) => {
  await demoSession(page); // the session the finished sign-in lands in
  let attempts = 0;
  await page.route("**/api/v1/auth/login", (route) => route.fulfill({ json: { mfaRequired: true } }));
  await page.route("**/api/v1/auth/login/mfa", async (route) => {
    attempts += 1;
    const { code } = route.request().postDataJSON() as { code: string };
    if (code !== "123456") return route.fulfill({ status: 401, json: { title: "Unauthorized", detail: "The code is not correct." } });
    return route.fulfill({ json: { id: "x", email: "a@example.test", displayName: "A", origin: "Live", isAdmin: false, mustChangePassword: false, mfaEnabled: true, hasPassword: true } });
  });
  await page.goto("/login");
  await page.getByLabel("Email").fill("a@example.test");
  await page.getByLabel("Password").fill("a-long-test-password");
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Two-step sign-in." })).toBeVisible();
  await page.getByLabel("Code").fill("000000");
  await page.getByRole("button", { name: "Continue" }).click();
  await expect(page.getByRole("main").getByRole("alert")).toContainText("The code is not correct.");
  await page.getByLabel("Code").fill("123456");
  await page.getByRole("button", { name: "Continue" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  expect(attempts).toBe(2);
});

test("an invitation link shows the invited address and creates the account", async ({ page }) => {
  await demoSession(page);
  let accepted: unknown = null;
  await page.route("**/api/v1/invitations/preview", (route) => route.fulfill({ json: { email: "new.person@example.test", expiresAt: new Date().toISOString() } }));
  await page.route("**/api/v1/invitations/accept", (route) => {
    accepted = route.request().postDataJSON();
    return route.fulfill({ json: {} });
  });
  await page.goto("/invite#token=test-invitation-token");
  await expect(page.getByLabel("Email")).toHaveValue("new.person@example.test");
  await expect(page).toHaveURL(/\/invite$/); // the token leaves the address bar
  await page.getByLabel("Your name").fill("New Person");
  await page.getByLabel("Password (at least 12 characters)").fill("new-person-password");
  await page.getByRole("button", { name: "Create account" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  expect(accepted).toEqual({ token: "test-invitation-token", displayName: "New Person", password: "new-person-password" });
});

test("a reset link sets a new password; a link without a token says so", async ({ page }) => {
  await page.goto("/reset-password");
  await expect(page.getByText("This link is incomplete.")).toBeVisible();

  let sent: unknown = null;
  await page.route("**/api/v1/auth/reset-password", (route) => {
    sent = route.request().postDataJSON();
    return route.fulfill({ status: 204 });
  });
  // A new page load, as when the link is opened from an email (only changing the fragment would not reload it).
  await page.goto("about:blank");
  await page.goto("/reset-password#token=test-reset-token");
  await page.getByLabel("New password (at least 12 characters)").fill("chosen-password-1");
  await page.getByLabel("Confirm new password").fill("chosen-password-2");
  await page.getByRole("button", { name: "Set password" }).click();
  await expect(page.getByText("The passwords do not match.")).toBeVisible();
  await page.getByLabel("Confirm new password").fill("chosen-password-1");
  await page.getByRole("button", { name: "Set password" }).click();
  await expect(page.getByRole("status")).toContainText("Your password is changed.");
  expect(sent).toEqual({ token: "test-reset-token", password: "chosen-password-1" });
});

test("two-step sign-in is set up from Settings with a QR code and recovery codes", async ({ page }) => {
  await asPasswordUser(page);
  await page.route("**/api/v1/auth/mfa/setup", (route) => route.fulfill({
    json: { secret: "JBSWY3DPEHPK3PXP", otpauthUri: "otpauth://totp/HauntOps:a%40example.test?secret=JBSWY3DPEHPK3PXP&issuer=HauntOps" },
  }));
  await page.route("**/api/v1/auth/mfa/enable", (route) => route.fulfill({
    json: { recoveryCodes: Array.from({ length: 10 }, (_, i) => `abcde-fgh${i}k`) },
  }));
  await page.goto("/settings");
  await page.getByRole("button", { name: "Set up two-step sign-in" }).click();
  await page.getByLabel("Your password, to start").fill("a-long-test-password");
  await page.getByRole("button", { name: "Continue" }).click();
  await expect(page.getByRole("img", { name: "QR code for your authenticator app" })).toBeVisible();
  await expect(page.getByLabel("Setup key")).toHaveText("JBSW Y3DP EHPK 3PXP");
  await page.getByLabel("Code", { exact: true }).fill("123456");
  await page.getByRole("button", { name: "Turn on" }).click();
  await expect(page.getByRole("list", { name: "Recovery codes" }).getByRole("listitem")).toHaveCount(10);
});

test("an administrator invites someone, copies the link, and takes over a project without an owner", async ({ page }) => {
  await asPasswordUser(page, { isAdmin: true });
  const meId = ((await (await page.request.get("/api/v1/auth/me")).json()) as { id: string }).id;
  let ownerRequest: unknown = null;
  await page.route((url) => url.pathname === "/api/v1/users", (route) => route.fulfill({ json: [], headers: { "X-Total-Count": "0" } }));
  await page.route("**/api/v1/users/invitations", (route) => route.request().method() === "POST"
    ? route.fulfill({ status: 201, json: { id: "i1", email: "mate@example.test", isAdmin: false, projectId: null, projectName: null, role: null,
        expiresAt: new Date(Date.now() + 7 * 864e5).toISOString(), createdAt: new Date().toISOString(),
        link: "http://127.0.0.1/invite#token=abc", emailed: false } })
    : route.fulfill({ json: [] }));
  await page.route("**/api/v1/admin/projects**", (route) => {
    if (route.request().method() === "POST") {
      ownerRequest = { url: new URL(route.request().url()).pathname, body: route.request().postDataJSON() };
      return route.fulfill({ status: 204 });
    }
    return route.fulfill({
      json: [{ id: "p1", name: "Orphaned project", origin: "Live", owners: [], memberCount: 0, incidentCount: 4, createdAt: new Date().toISOString() }],
      headers: { "X-Total-Count": "1" },
    });
  });
  await page.goto("/settings");
  await page.getByLabel("Email to invite").fill("mate@example.test");
  await page.getByRole("button", { name: "Invite", exact: true }).click();
  await expect(page.getByLabel("Invitation link")).toHaveValue("http://127.0.0.1/invite#token=abc");

  const row = page.getByRole("row").filter({ hasText: "Orphaned project" });
  await expect(row).toContainText("No owner");
  await row.getByRole("button", { name: "Make me an owner of Orphaned project" }).click();
  await expect.poll(() => ownerRequest).toEqual({ url: "/api/v1/admin/projects/p1/owners", body: { userId: meId } });
});
