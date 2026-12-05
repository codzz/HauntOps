import { expect, type Page } from "@playwright/test";

// Shared by lists.spec.ts and lists-visual.spec.ts, so each spec passes alone on a fresh database. Requires the demo
// profile. The tagged incident is created once and reused by later runs.

const SAMPLE = "Sample e-commerce (DEMO DATA)";
const APPROVALS_TAG = "Lists spec approvals fixture (test data)";

/** Makes sure at least two decided approvals exist, one rejected and one approved, on a tagged test incident. */
export async function approvalsFixture(page: Page) {
  const found = await page.request.get(`/api/v1/incidents?q=${encodeURIComponent(APPROVALS_TAG)}`);
  expect(found.ok()).toBeTruthy();
  let id = ((await found.json()) as { items: { id: string; title: string }[] }).items.find((i) => i.title === APPROVALS_TAG)?.id;
  if (!id) {
    const projects = (await (await page.request.get("/api/v1/projects")).json()) as { id: string; name: string }[];
    const created = await page.request.post("/api/v1/incidents", {
      data: {
        projectId: projects.find((p) => p.name === SAMPLE)!.id, title: APPROVALS_TAG, severity: "Low", serviceId: null, occurredAt: null,
        description: "Created by the e2e list specs to check the decided actions table. Test data, not a real incident.",
      },
    });
    expect(created.ok()).toBeTruthy();
    id = ((await created.json()) as { id: string }).id;
  }
  const existing = (await (await page.request.get(`/api/v1/incidents/${id}/approvals`)).json()) as { status: string }[];
  if (existing.filter((a) => a.status !== "Pending").length >= 2) return;
  // Without a configured integration the approved action is recorded as "not executed"; nothing leaves the host.
  for (const [actionType, decision] of [["slack.notify", "reject"], ["jira.create_issue", "approve"]] as const) {
    const proposed = await page.request.post(`/api/v1/incidents/${id}/approvals`, {
      data: { actionType, reason: "Lists spec fixture (test data)." },
    });
    expect(proposed.ok()).toBeTruthy();
    const approvalId = ((await proposed.json()) as { id: string }).id;
    const decided = await page.request.post(`/api/v1/approvals/${approvalId}/${decision}`, {
      data: { note: "Lists spec fixture (test data)." },
    });
    expect(decided.ok()).toBeTruthy();
  }
}
