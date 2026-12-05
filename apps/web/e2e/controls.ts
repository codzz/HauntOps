import { expect, type Locator, type Page } from "@playwright/test";

/** Opens a Select by its trigger and picks the option with this exact name. */
export async function choose(page: Page, trigger: Locator, option: string) {
  await trigger.click();
  await page.getByRole("option", { name: option, exact: true }).click();
  await expect(trigger).toContainText(option);
}

const MONTHS = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];
const ORDINAL: Record<string, string> = { "1": "st", "2": "nd", "3": "rd", "21": "st", "22": "nd", "23": "rd", "31": "st" };

/**
 * Sets the incident start time through the calendar popover and the HH:MM field. Uses react-day-picker 10's default
 * English labels: the month grid is named "January 2026", day buttons "Thursday, January 15th, 2026" (with "Today, "
 * before and ", selected" after when they apply), and the month buttons "Go to the Previous Month"/"Go to the Next Month".
 */
export async function setStartTime(page: Page, isoDate: string, time: string) {
  const [year, month, day] = isoDate.split("-").map(Number) as [number, number, number];
  const target = `${MONTHS[month - 1]} ${year}`;
  const targetIndex = year * 12 + month - 1;
  await page.getByLabel(/When did it start/).click();
  const popover = page.locator("[data-slot=popover-content][data-open]");
  const grid = popover.getByRole("grid");
  await expect(grid).toBeVisible();
  for (let step = 0; step < 240; step++) {
    const name = (await grid.getAttribute("aria-label")) ?? "";
    if (name === target) break;
    const [shownMonth, shownYear] = name.split(" ");
    const shownIndex = Number(shownYear) * 12 + MONTHS.indexOf(shownMonth ?? "");
    const direction = targetIndex < shownIndex ? "Previous" : "Next";
    await popover.getByRole("button", { name: `Go to the ${direction} Month` }).click();
    await expect(grid).not.toHaveAttribute("aria-label", name);
  }
  await expect(grid).toHaveAttribute("aria-label", target);
  const dayLabel = `${MONTHS[month - 1]} ${day}${ORDINAL[String(day)] ?? "th"}, ${year}`;
  await grid.getByRole("button", { name: dayLabel }).click();
  await expect(popover).toHaveCount(0);
  // Choosing a day closes the popover and moves focus to the time field.
  const timeField = page.getByLabel("Start time (24-hour, HH:MM)");
  await expect(timeField).toBeFocused();
  await timeField.fill(time);
}

/** Fails when the page renders a browser-default control: a native select, a date/time input or a details disclosure. */
export async function noBrowserDefaults(page: Page) {
  await expect(page.locator("select")).toHaveCount(0);
  await expect(page.locator("input[type=datetime-local], input[type=date], input[type=time]")).toHaveCount(0);
  await expect(page.locator("details, summary")).toHaveCount(0);
}

/**
 * Buttons that deliberately carry no icon (design "B4: Icon rule"): "Cancel" on the new incident form and the
 * load-more family in list footers.
 */
export const textOnlyButtons = ["Cancel", "Load more", "Load more incidents", "Load more evidence", "Load older events"];

/**
 * Lists every visible `[data-slot=button]` that breaks the icon rule: it must hold exactly one `svg` that is
 * `aria-hidden="true"` with `stroke-width="1.75"`, unless its name is in the text-only list; a button with no
 * visible text must have an `aria-label`. Tabs and select or menu triggers are not counted (design "B4"), and
 * neither are the day cells of an open calendar, which render through `Button` but are grid cells, not actions.
 * Each entry reads `"<accessible name>": <problem>`.
 */
export async function buttonIconViolations(page: Page): Promise<string[]> {
  return page.locator("[data-slot=button]").evaluateAll((elements, textOnly) => {
    const problems: string[] = [];
    for (const el of elements as HTMLElement[]) {
      if (!el.checkVisibility()) continue;
      if (el.getAttribute("role") === "tab") continue;
      if (el.closest("[data-slot=calendar] [role=grid]")) continue;
      const text = (el.innerText ?? "").replace(/\s+/g, " ").trim();
      const label = el.getAttribute("aria-label")?.trim() ?? "";
      const name = label || text;
      if (!text && !label) problems.push(`"${el.outerHTML.slice(0, 80)}": no visible text and no aria-label`);
      if (textOnly.includes(name)) continue;
      const icons = Array.from(el.querySelectorAll("svg"));
      if (icons.length === 0) { problems.push(`"${name}": no icon`); continue; }
      if (icons.length > 1) problems.push(`"${name}": ${icons.length} icons`);
      const icon = icons[0]!;
      if (icon.getAttribute("aria-hidden") !== "true") problems.push(`"${name}": icon not aria-hidden`);
      const stroke = icon.getAttribute("stroke-width");
      if (stroke !== "1.75") problems.push(`"${name}": stroke-width ${stroke ?? "(none)"}`);
    }
    return problems;
  }, textOnlyButtons);
}

/** The icon rule as an assertion; the failure message lists every offending button. */
export async function expectButtonIcons(page: Page) {
  expect(await buttonIconViolations(page)).toEqual([]);
}
