import { expect, test } from "@playwright/test";
import { choose } from "./controls";

test("the text of a proposed action can be changed before it is approved, and the original is kept", async ({ page }) => {
  await page.goto("/login");
  await page.getByRole("button", { name: "Explore the demo" }).click();
  await expect(page.getByRole("heading", { name: "Overview" })).toBeVisible();
  await page.goto("/incidents/new");
  const title = `Edit action ${Date.now()}`;
  await choose(page, page.getByLabel("Project"), "Sample e-commerce (DEMO DATA)");
  await page.getByLabel("Title").fill(title);
  await page.getByLabel("What happened?").fill("Created by the end-to-end editing test.");
  await page.getByRole("button", { name: "Create incident" }).click();
  await expect(page.getByRole("heading", { name: title })).toBeVisible();
  await page.getByRole("tab", { name: "Proposed actions", exact: true }).click();
  await page.getByRole("button", { name: "Propose a Jira issue" }).click();
  const actions = page.getByRole("list", { name: "Proposed actions" });

  await actions.getByRole("button", { name: "Edit text" }).click();
  // Nothing can be approved while there is an unsaved draft.
  await expect(actions.getByRole("button", { name: "Approve and send" })).toHaveCount(0);
  await actions.getByLabel("Issue title").fill("No label");
  await actions.getByRole("button", { name: "Save text" }).click();
  await expect(actions.getByText("it must keep starting with [DEMO DATA]")).toBeVisible();
  await actions.getByLabel("Issue title").fill("[DEMO DATA] Shorter title");
  await actions.getByLabel("Issue description").fill("[DEMO DATA] Shorter text");
  await actions.getByRole("button", { name: "Save text" }).click();

  // The new text is open at once, so nobody approves it unseen.
  await expect(actions.locator("pre").first()).toHaveText("[DEMO DATA] Shorter title\n\n[DEMO DATA] Shorter text");
  await actions.getByRole("button", { name: "Original text" }).click();
  await expect(actions.locator("pre").last()).toContainText(title);

  // Someone else saves after this page was opened: approving is refused and the new text appears.
  const list = (await (await page.request.get("/api/v1/approvals?decided=false")).json()) as { id: string; incidentTitle: string; version: number }[];
  const { id, version } = list.find((a) => a.incidentTitle === title)!;
  const other = await page.request.patch(`/api/v1/approvals/${id}`, { data: { version, summary: "[DEMO DATA] Changed elsewhere", description: "[DEMO DATA] x" } });
  expect(other.ok()).toBe(true);
  await actions.getByRole("button", { name: "Approve and send" }).click();
  await expect(actions.getByText("The text changed after you opened it.")).toBeVisible();
  await expect(actions.locator("pre").first()).toContainText("Changed elsewhere");
  await actions.getByRole("button", { name: "Approve and send" }).click();
  await expect(actions).toContainText("not executed: integration not configured");
  await expect(actions.getByRole("button", { name: "Edit text" })).toHaveCount(0);
});
