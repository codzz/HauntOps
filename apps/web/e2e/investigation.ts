import { expect, type Page } from "@playwright/test";

/**
 * Makes sure an incident has a finished investigation, through the API. Starting one is idempotent (a running
 * investigation is returned instead of a new one), and any finished run counts, including one another test started,
 * so tests that share a demo incident do not queue extra investigations behind each other. Waits until no run of the
 * incident is still in progress, so the page shows a finished one.
 */
export async function ensureFinishedInvestigation(page: Page, incidentId: string, timeoutMs = 480_000): Promise<void> {
  const finished = async () => {
    const runs = (await (await page.request.get(`/api/v1/incidents/${incidentId}/investigations`)).json()) as { status: string }[];
    // A finished run, and none still going: the incident page shows the newest run, which must be the finished one.
    return runs.some((r) => r.status === "Completed") && !runs.some((r) => r.status === "Queued" || r.status === "Running");
  };
  if (await finished()) return;
  await page.request.post(`/api/v1/incidents/${incidentId}/investigate`);
  await expect.poll(finished, { timeout: timeoutMs, intervals: [3_000] }).toBe(true);
}

/** The id of the first incident whose title matches, from the API. */
export async function incidentIdByTitle(page: Page, title: RegExp): Promise<string> {
  const list = (await (await page.request.get("/api/v1/incidents?take=100")).json()) as { items: { id: string; title: string }[] };
  const found = list.items.find((i) => title.test(i.title));
  if (!found) throw new Error(`No incident matches ${title}`);
  return found.id;
}
