import { readFileSync } from "node:fs";
import { expect, test, type Page } from "@playwright/test";
/** The sidebar's links. Breadcrumbs repeat section names, so tests click the navigation explicitly. */
const nav = (page: Page) => page.getByRole("navigation", { name: "Primary" });


// First-run setup can only happen once per installation, so this spec runs only against a fresh install
// (CI, or scripts/e2e-fresh-install.ps1 locally). It never touches an installation you use.
test.skip(process.env.E2E_FRESH_INSTALL !== "1", "Needs a fresh installation: set E2E_FRESH_INSTALL=1 (see scripts/e2e-fresh-install.ps1).");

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

async function signIn(page: Page, email: string, password: string) {
  await page.goto("/login");
  await page.getByLabel("Email").fill(email);
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
}

async function signOut(page: Page) {
  await page.getByRole("button", { name: "Account menu" }).click();
  await page.getByRole("menuitem", { name: "Sign out" }).click();
  await expect(page).toHaveURL(/\/login$/);
}

test("first-run setup, user management, password change and project sharing", async ({ page }) => {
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

  // The admin creates a teammate.
  await page.goto("/settings");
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

  // The teammate sees the shared project and changes their password.
  await signIn(page, teammate.email, teammate.password);
  await nav(page).getByRole("link", { name: "Projects", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Projects", exact: true })).toBeVisible();
  await expect(page.getByRole("main").getByText(`Shared ${run}`)).toBeVisible();
  await page.goto("/settings");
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
  await expect(page.getByRole("status")).toContainText("Password changed.");
  await signOut(page);
  await signIn(page, teammate.email, teammate.next);
});
