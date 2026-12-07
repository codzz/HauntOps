import { readFileSync } from "node:fs";
import { expect, test, type Page } from "@playwright/test";
import { totp } from "./totp";
/** The sidebar's links. Breadcrumbs repeat section names, so tests click the navigation explicitly. */
const nav = (page: Page) => page.getByRole("navigation", { name: "Primary" });


// First-run setup can only happen once per installation, so this spec runs only against a fresh install
// (CI, or scripts/e2e-fresh-install.ps1 locally). It never touches an installation you use.
test.skip(process.env.E2E_FRESH_INSTALL !== "1", "Needs a fresh installation: set E2E_FRESH_INSTALL=1 (see scripts/e2e-fresh-install.ps1).");
// The second journey signs in as the administrator the first one creates.
test.describe.configure({ mode: "serial" });

function setupToken(): string {
  const file = process.env.E2E_ENV_FILE ?? "../../.env";
  const line = readFileSync(file, "utf8").split(/\r?\n/).find((l) => l.startsWith("HAUNTOPS_SETUP_TOKEN="));
  const token = line?.slice("HAUNTOPS_SETUP_TOKEN=".length).trim();
  if (!token) throw new Error(`HAUNTOPS_SETUP_TOKEN not found in ${file}`);
  return token;
}

// Generated per run; nothing here is a real credential.
const run = Date.now().toString(36);
const admin = { name: "E2E Admin", email: `admin-${run}@example.test`, password: `admin-pw-${run}-long` };
const teammate = { name: "E2E Teammate", email: `mate-${run}@example.test`, password: `mate-pw-${run}-long`, next: `mate-new-${run}-long` };

async function signIn(page: Page, email: string, password: string, expectOverview = true) {
  await page.goto("/login");
  await page.getByLabel("Email").fill(email);
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in" }).click();
  if (expectOverview) await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
}

async function signOut(page: Page) {
  await page.getByRole("button", { name: "Account menu" }).click();
  await page.getByRole("menuitem", { name: "Sign out" }).click();
  await expect(page).toHaveURL(/\/login$/);
}

test("first-run setup, user management, password change and project sharing", async ({ page }) => {
  // One long journey (setup, users, sharing, password change, disabling); 30 s is too little on a busy runner.
  test.setTimeout(120_000);
  await page.goto("/login");
  await page.getByRole("link", { name: "Create the administrator account" }).click();
  await expect(page.getByRole("heading", { name: /Set up HauntOps/ })).toBeVisible();

  // A wrong token is refused.
  await page.getByLabel("Setup token").fill("wrong-token");
  await page.getByLabel("Your name").fill(admin.name);
  await page.getByLabel("Email").fill(admin.email);
  await page.getByLabel("Password (at least 12 characters)").fill(admin.password);
  await page.getByLabel("Confirm password").fill(admin.password);
  await page.getByRole("button", { name: "Create administrator" }).click();
  await expect(page.getByText("The setup token is not correct.")).toBeVisible();

  await page.getByLabel("Setup token").fill(setupToken());
  await page.getByRole("button", { name: "Create administrator" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();

  // Setup is now closed.
  await page.goto("/setup");
  await expect(page.getByText("Setup is complete.")).toBeVisible();

  // The admin corrects their display name.
  await page.goto("/settings");
  await page.getByLabel("Display name").fill(`${admin.name} Renamed`);
  await page.getByRole("button", { name: "Save name" }).click();
  await expect(page.getByText("Name saved.")).toBeVisible();
  await expect(page.getByRole("main").getByText(`${admin.name} Renamed`).first()).toBeVisible();

  // The admin creates a teammate.
  await expect(page.getByText("Administrator").first()).toBeVisible();
  await page.getByLabel("Name", { exact: true }).fill(teammate.name);
  await page.getByLabel("Email", { exact: true }).fill(teammate.email);
  await page.getByLabel(/Initial password/).fill(teammate.password);
  await page.getByRole("button", { name: "Create user" }).click();
  await expect(page.getByRole("table", { name: "Users" })).toContainText(teammate.email);

  // The admin can open the operations view of the job queue.
  await page.getByRole("link", { name: "Open operations" }).click();
  await expect(page.getByRole("heading", { name: "Operations" })).toBeVisible();
  await expect(page.getByRole("combobox", { name: "Job status" })).toContainText("DeadLettered");

  // The admin creates a project through the setup wizard, without a repository or logs, and shares it with the teammate.
  await page.goto("/projects/new");
  await page.getByLabel("Name").fill(`Shared ${run}`);
  await page.getByRole("button", { name: "Next", exact: true }).click();
  await page.getByRole("button", { name: "Create project" }).click();
  await expect(page.getByText("No repository connected, so there is nothing to discover yet.")).toBeVisible();
  await page.getByRole("button", { name: "Next", exact: true }).click();
  await page.getByRole("button", { name: "Skip for now" }).click();
  const summary = page.getByRole("list", { name: "Setup summary" });
  await expect(summary).toContainText("Repository: not connected");
  await expect(summary).toContainText("Log ingestion: not set up");
  await page.getByRole("link", { name: "Open the project" }).click();
  await expect(page.getByRole("heading", { name: `Shared ${run}` })).toBeVisible();
  await page.getByLabel("Add a member by email").fill(teammate.email);
  await page.getByRole("button", { name: "Add", exact: true }).click();
  await expect(page.getByRole("list", { name: "Project members" })).toContainText(teammate.email);
  await signOut(page);

  // The teammate signs in with the password the admin chose and is sent to Settings to choose their own first.
  await signIn(page, teammate.email, teammate.password, false);
  await expect(page).toHaveURL(/\/settings$/);
  await expect(page.getByText(/An administrator chose your current password/)).toBeVisible();
  await nav(page).getByRole("link", { name: "Projects", exact: true }).click();
  await expect(page).toHaveURL(/\/settings$/); // still Settings until the password is changed
  // Wait until the signed-in user has loaded (the password form renders from /auth/me), so the absence checks below
  // test the non-administrator view and not a page that has not rendered yet.
  await expect(page.getByLabel("Current password")).toBeVisible();
  await expect(page.getByRole("table", { name: "Users" })).toHaveCount(0); // not an administrator
  await expect(page.getByRole("main").getByText("Users", { exact: true })).toHaveCount(0);
  await expect(page.getByRole("link", { name: "Open operations" })).toHaveCount(0);
  await page.getByLabel("Current password").fill(teammate.password);
  await page.getByLabel("New password (at least 12 characters)").fill(teammate.next);
  await page.getByLabel("Confirm new password").fill(teammate.next);
  await page.getByRole("button", { name: "Change password" }).click();
  await expect(page.getByRole("status").filter({ hasText: "Password changed." })).toBeVisible();
  await expect(page.getByText(/An administrator chose your current password/)).toHaveCount(0);

  // Now the rest of HauntOps opens, with the shared project.
  await nav(page).getByRole("link", { name: "Projects", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Projects", exact: true })).toBeVisible();
  await expect(page.getByRole("main").getByText(`Shared ${run}`)).toBeVisible();
  await signOut(page);
  await signIn(page, teammate.email, teammate.next);
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  await signOut(page);

  // The admin disables the teammate, who can then no longer sign in, and sees the sign-in in the installation audit.
  await signIn(page, admin.email, admin.password);
  await page.goto("/settings");
  await page.getByRole("button", { name: `Actions for ${teammate.name}` }).click();
  await page.getByRole("menuitem", { name: "Disable account and sign out" }).click();
  await expect(page.getByRole("table", { name: "Users" }).getByRole("row").filter({ hasText: teammate.email })).toContainText("Disabled");
  await expect(page.getByRole("list", { name: "Installation audit trail" })).toContainText("auth.signed_in");
  await signOut(page);
  await page.getByLabel("Email").fill(teammate.email);
  await page.getByLabel("Password").fill(teammate.next);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page.getByText(/This account is disabled/)).toBeVisible();
});

test("an invited teammate joins by link, turns on two-step sign-in, and recovers with a reset link and a recovery code", async ({ page }) => {
  test.setTimeout(120_000);
  const invitee = { name: "E2E Invitee", email: `invitee-${run}@example.test`, password: `invitee-pw-${run}-long`, next: `invitee-new-${run}-long` };

  // The administrator invites the teammate; this installation sends no email, so the link is passed on.
  await signIn(page, admin.email, admin.password);
  await page.goto("/settings");
  await page.getByLabel("Email to invite").fill(invitee.email);
  await page.getByRole("button", { name: "Invite", exact: true }).click();
  const link = await page.getByLabel("Invitation link").inputValue();
  expect(link).toContain("/invite#token=");
  await expect(page.getByRole("list", { name: "Pending invitations" })).toContainText(invitee.email);
  await signOut(page);

  // The teammate opens the link and lands signed in.
  await page.goto(link);
  await expect(page.getByLabel("Email")).toHaveValue(invitee.email);
  await page.getByLabel("Your name").fill(invitee.name);
  await page.getByLabel("Password (at least 12 characters)").fill(invitee.password);
  await page.getByRole("button", { name: "Create account" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();

  // Two-step sign-in, with a code computed from the key the page shows.
  await page.goto("/settings");
  await page.getByRole("button", { name: "Set up two-step sign-in" }).click();
  await page.getByLabel("Your password, to start").fill(invitee.password);
  await page.getByRole("button", { name: "Continue" }).click();
  const key = (await page.getByLabel("Setup key").textContent())!.replace(/\s/g, "");
  await page.getByLabel("Code", { exact: true }).fill(totp(key));
  await page.getByRole("button", { name: "Turn on" }).click();
  const recoveryItems = page.getByRole("list", { name: "Recovery codes" }).getByRole("listitem");
  await expect(recoveryItems).toHaveCount(10);
  const recovery = await recoveryItems.allTextContents();
  await page.getByRole("button", { name: "I have saved them" }).click();
  await signOut(page);

  // The password alone is not enough; the next code finishes the sign-in.
  await page.getByLabel("Email").fill(invitee.email);
  await page.getByLabel("Password").fill(invitee.password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Two-step sign-in." })).toBeVisible();
  await page.getByLabel("Code").fill(totp(key, 1));
  await page.getByRole("button", { name: "Continue" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  await signOut(page);

  // The teammate forgot the password: the administrator makes a reset link.
  await signIn(page, admin.email, admin.password);
  await page.goto("/settings");
  await page.getByRole("button", { name: `Actions for ${invitee.name}` }).click();
  await page.getByRole("menuitem", { name: "Create a password reset link" }).click();
  const resetLink = await page.getByLabel("Reset link", { exact: true }).inputValue();
  await page.getByRole("button", { name: "Close" }).click();
  await signOut(page);

  await page.goto(resetLink);
  await page.getByLabel("New password (at least 12 characters)").fill(invitee.next);
  await page.getByLabel("Confirm new password").fill(invitee.next);
  await page.getByRole("button", { name: "Set password" }).click();
  await expect(page.getByRole("status")).toContainText("Your password is changed.");

  // The new password, then a recovery code instead of the app.
  await page.goto("/login");
  await page.getByLabel("Email").fill(invitee.email);
  await page.getByLabel("Password").fill(invitee.next);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await page.getByLabel("Code").fill(recovery[0]);
  await page.getByRole("button", { name: "Continue" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
});
