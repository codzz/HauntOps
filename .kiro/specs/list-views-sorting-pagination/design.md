# List Views Sorting and Pagination Bugfix Design

## Overview

HauntOps list endpoints return a fixed first page (`Take(50)`, `Take(100)`) with no sort parameter, and the web list views render that first page with no paging controls, no column headers and no URL state. Records past the first page cannot be reached from the UI, and on the approvals, per-incident approvals, admin jobs and search views the user is not told the list is cut off.

The fix has three parts, all reused across the affected views:

1. **API**: one small helper, `ListQuery`, validates `skip`, `take`, `sort` and `dir` against a per-endpoint allow-list, returns a 400 problem-details response that names the bad parameter, and applies the ordering with a deterministic tiebreak. Every endpoint that returns a page also returns the total. Endpoints that already return an object get a `total` field. Endpoints that return a bare JSON array keep the array body and add an `X-Total-Count` response header, so default responses stay backward compatible.
2. **Web**: one URL-state hook (`useListParams`), one debounced-value hook, one `SortableHeader` and one `ListPagination` component, built on the shadcn `table` and `pagination` primitives restyled to the "Visual design rules" under Fix Implementation. Each page declares its own allowed sort keys and defaults. Nothing else is generalised.
3. **Tests**: a new API test file with cross-project isolation, validation and seeded property-style paging tests, plus a new Playwright spec for paging, sorting and URL restore. Two existing e2e selectors move from `list` to `table` roles because requirement 2.3 and 2.15 replace those lists with tables.
4. **Part B, controls and icons (requirements 1.20 to 1.26, 2.20 to 2.26, 3.12 to 3.17)**: replace every browser-default control in `apps/web/src` with a shadcn component restyled to the control rules, and give every button a matching lucide icon under one rule. The native-select wrapper `NativeSelect` (13 uses) becomes the shadcn `Select` on Base UI, and `components/native-select.tsx` is deleted. The `datetime-local` start time becomes a `Popover` with the shadcn `Calendar` plus an HH:MM text field. The `<details>` payload preview becomes a shadcn `Collapsible`. The quick search box stops drawing the browser's clear button. Part B has its own subsections in every section below, marked "Part B", and its own tasks and commits. It lands before the list-view table work (Part A), because the table pages use the new `Select` for their filters, "Rows per page", "Sort projects" and the admin jobs "All states" option.

The in-progress home page charts and `/dashboard` `trends` work (uncommitted in `IncidentEndpoints.cs`, `AuthAndIsolationTests.cs`, `types.ts`, `page.tsx`, `home-widgets.tsx`, `home-charts.tsx`, `ui/chart.tsx`) is not used or changed by this design. See "Working-tree constraints" under Fix Implementation.

## Glossary

- **Bug_Condition (C)**: A list request or list view where more records exist than are returned, where the user asks for an ordering, page or page size, or where list state must survive a reload, and the current system cannot satisfy it (truncates silently, ignores the order, or loses the state).
- **Property (P)**: For those inputs, every matching record is reachable through pages, the page reflects the requested validated order with a deterministic tiebreak, the total and visible range are shown, and the state lives in the URL.
- **Preservation**: Behaviour for requests without the new parameters and for everything outside list paging: filters, default page sizes and orders, response shapes, project scoping, admin-only access, DEMO DATA labels, loading, empty and error states, approval recording, and the existing e2e selectors that requirement 3.8 names.
- **F / F'**: The original and fixed endpoint or view.
- **Accessible set**: Records in projects returned by `db.AccessibleProjects(userId)`. For admin endpoints, the installation-wide operational set.
- **Sort allow-list**: The fixed set of `sort` names an endpoint accepts. Each name maps to one ordering expression and a default direction.
- **Tiebreak**: The secondary ordering appended after every primary sort key so the order is total: created time (descending), then `Id` (ascending).
- **`ListQuery`**: New static helper in `services/api/HauntOps.Api/Lists/ListQuery.cs` that parses and validates paging and sort input and applies the ordering.
- **`X-Total-Count`**: Response header carrying the total size of the filtered, scoped set for endpoints whose body stays a JSON array.
- **`useListParams`**: New hook in `apps/web/src/lib/use-list-params.ts` that reads and writes list state in the URL query string.
- **Severity rank**: `Low = 0, Medium = 1, High = 2, Critical = 3`. Severity is stored as text (`HasConversion<string>()` in `HauntOpsDbContext`), so ordering by the column would be alphabetical (Critical, High, Low, Medium). The rank is a `CASE` expression.
- **Status rank**: Incident `Open = 0, Investigating = 1, Resolved = 2`. Approval and job statuses rank in their enum declaration order (`Enums.cs`). Also stored as text, so also ranked by `CASE`.
- **Visual design rules**: the hard acceptance rules for every list view in this fix, listed under Fix Implementation. A list view that breaks any of them is not done, even when its behaviour tests pass.
- **Table panel**: one white inset panel (`bg-card`, 1px `border`, 6px radius) that holds the header row, the body rows and the pagination footer strip of one list.
- **Range text**: the visible-range label in the footer strip, in the form "51–100 of 312" (en-dash, no "Showing" prefix).
- **Part A / Part B**: Part A is sorting, pagination, totals and URL state (requirements 1.1 to 1.19). Part B is controls and icons (requirements 1.20 to 1.26). Part B is implemented and committed first.
- **Browser-default control**: a form control whose popup, segments or decorations are drawn by the browser rather than by app CSS. In this codebase that is a native `<select>`, `<input type="datetime-local">`, `<details>`/`<summary>` and the WebKit clear button of `<input type="search">`.
- **Control rules**: the existing sizing for form controls, taken from `NativeSelect`, `Input` and `Button` size `default`: 32px high (`h-8`), 13px text, 6px radius (`rounded-md`), 1px `border-input` hairline, `shadow-xs` on triggers, the `focus-visible:ring-3 ring-ring/50` focus ring and the `aria-invalid:border-destructive` invalid style.
- **`Select`**: the shadcn Select for the base-nova style, in `components/ui/select.tsx`, built on `@base-ui/react/select`. Its trigger is a `<button role="combobox">`.
- **Null item**: a Base UI Select item whose value is `null`. Its label shows on the trigger when nothing is chosen, and the user can pick it to clear the choice. Used for "All projects", "Any status", "Not sure", "Not set" and similar.
- **Icon rule**: the single placement and sizing rule for icons in buttons, defined in Part B under Fix Implementation.
- **Text-only button**: a button that deliberately has no icon. The full list is under the icon rule.

## Bug Details

### Bug Condition

The bug appears whenever a list holds more records than the fixed page the API returns, or whenever the user needs an order, page, page size or restorable state that the list cannot provide. The causes found in the source are:

- `GET /api/v1/incidents` (`IncidentEndpoints.cs`) accepts `skip`/`take` but no `sort`, always applies `OrderByDescending(i => i.CreatedAt)` with no tiebreak, and silently clamps invalid `skip`/`take`.
- `GET /api/v1/approvals` and `GET /api/v1/incidents/{id}/approvals` (`ApprovalEndpoints.cs`) apply `Take(100)` and `Take(50)` with no skip, sort or total.
- `GET /api/v1/admin/jobs` (`OperationsEndpoints.cs`) applies `Take(100)` with no skip, sort or total.
- `GET /api/v1/users` (`AccountEndpoints.cs`) returns every user, ordered by email, with no paging or sort.
- `GET /api/v1/search` (`SearchEndpoints.cs`) applies `LIMIT {limit}` with no offset and no totals.
- `GET /api/v1/projects/{id}/audit` (`Audit.cs`) already supports `beforeId`, but `audit-card.tsx` never sends it.
- The web pages keep filters in `useState` (`incidents/page.tsx`, `settings/operations/page.tsx`), render `<ul>` lists with a decorative header, and send one request per keystroke because the search text feeds the request path directly.

**Formal Specification:**
```
FUNCTION isBugCondition(X)
  INPUT: X = { endpoint or view E, caller U, filters F, sort S?, dir D?, skip K?, take T?,
               page N?, pageSize Z?, interaction I }
  OUTPUT: boolean

  matching := records of E visible to U that satisfy F
  returned := page size E returns today for X

  RETURN ( |matching| > returned )                                  -- truncation, 1.1, 1.10, 1.12-1.15, 1.18, 1.19
      OR ( S is present OR the user activates a column header )     -- no sort support, 1.2, 1.11, 1.14, 1.15
      OR ( E is an incidents request AND (S, D, K or T is invalid) ) -- undefined validation, 1.7
      OR ( I IN {reload, back navigation, shared link} AND (F, S, N or Z is non-default) )  -- 1.4, 3.9
      OR ( I = typing in "Search incidents" )                       -- request per keystroke, 1.5
      OR ( I = choosing a page size )                               -- 1.6
      OR ( F, S or Z changes while N > 1 )                          -- 1.8
      OR ( S orders by a column with equal values across rows )     -- unstable boundaries, 1.9
      OR ( E is the incidents list view )                           -- no table semantics, 1.3
      OR ( E is the projects list AND the user filters or sorts by name )  -- 1.16
      OR ( E is the project detail panel AND total incidents > 10 ) -- 1.17
      OR isControlBugCondition(X)                                   -- Part B, 1.20-1.26, defined below
END FUNCTION
```

```
FUNCTION expectedBehavior(X, result)
  matching := records of E visible to U that satisfy F, ordered by
              (primary key of S in direction D, created time DESC, Id ASC)
  RETURN result.total = |matching|                                  -- total over the scoped, filtered set
     AND result.items = matching[K .. K + T - 1]                    -- exact slice of the total order
     AND every item of matching is in exactly one page for page sizes Z
     AND invalid S, D, K or T  =>  400 problem details naming that parameter
     AND the view shows the range text "a–b of total", sortable headers with aria-sort,
         and previous/next pagination controls in the table panel's footer strip
     AND the view's filters, sort, page and page size are read from and written to the URL
     AND F, S or Z changes remove the page parameter (back to page 1)
     AND a page beyond the last shows the empty-page state with a link to page 1
END FUNCTION
```

### Examples

- **Incidents truncation**: a caller with 312 matching incidents opens `/incidents`. Today the header reads "312 incidents, latest 50 shown" and incident 51 cannot be opened. Expected: the footer strip reads "1–50 of 312", and the "Next page" button leads to `/incidents?page=2`, where it reads "51–100 of 312".
- **Severity sort**: `GET /api/v1/incidents?sort=severity&dir=desc`. Today `sort` is ignored and items come newest first. Expected: Critical, then High, Medium, Low. Within each severity, newest first, then by id. A naive `OrderBy(i => i.Severity)` would return Critical, High, Low, Medium because the column holds text.
- **Invalid sort**: `GET /api/v1/incidents?sort=passwordHash`. Today the parameter is ignored and the response is 200. Expected: 400 `application/problem+json` with `errors.sort = ["Sort must be one of: title, severity, status, project, createdAt."]`. `take=500` and `skip=-1` are clamped today. Expected: 400 naming `take` and `skip`.
- **Approvals truncation**: a caller with 140 approvals calls `GET /api/v1/approvals`. Today 100 come back with no indication that more exist. Expected: the same 100-item array plus `X-Total-Count: 140`, and `?skip=100&take=100` returns the other 40.
- **Audit trail**: a project has 230 audit events. Today the card shows 100 and stops. Expected: "Load older events" requests `?beforeId=<smallest id shown>`, appends 100, then 30, then hides the control and shows "Start of the audit trail."
- **URL restore**: the user filters `status=Open`, sorts by title and goes to page 3, opens an incident, then presses Back. Today the filters reset. Expected: `/incidents?status=Open&sort=title&dir=asc&page=3` is restored with the same rows.
- **Stale link (edge case)**: `/incidents?page=40` when only 3 pages exist. Expected: no error. The view shows "This page is empty" and a "Go to the first page" link.
- **Ties (edge case)**: 30 incidents share `Severity = High`, the page size is 25, and the list is sorted by severity. Expected: pages 1 and 2 together hold all 30 with no duplicate and no gap, ordered by created time descending, then id.

### Part B: Controls and icons bug condition

The bug appears wherever a page renders a browser-default control or a button without a matching icon. The confirmed inventory in `apps/web/src` (outside `components/ui`) is:

| Control | Where | Accessible name today |
|---|---|---|
| `NativeSelect` | `app/(app)/incidents/page.tsx` (4) | `aria-label` "Filter by project", "Filter by service", "Filter by status", "Filter by severity" |
| `NativeSelect` | `app/(app)/incidents/new/page.tsx` (3) | `<Label htmlFor>` "Project" (`#project`), "Affected service (optional)" (`#service`), "Severity" (`#severity`) |
| `NativeSelect` | `components/incident-controls.tsx` (2), rendered on `incidents/[id]` | `<Label htmlFor>` "Severity" (`#edit-severity`), "Affected service" (`#edit-service`) |
| `NativeSelect` | `components/members-card.tsx` (1) | `<Label htmlFor>` "Role" (`#member-role`) |
| `NativeSelect` | `app/(app)/integrations/page.tsx` (1) | `<Label htmlFor>` "Project" (`#integration-project`) |
| `NativeSelect` | `app/(app)/settings/operations/page.tsx` (1) | `aria-label` "Job status"; option text includes the count, for example "DeadLettered (3)" |
| `<Input type="datetime-local">` | `app/(app)/incidents/new/page.tsx` | `<Label htmlFor>` "When did it start? (optional, your local time)" (`#occurredAt`) |
| `<details>`/`<summary>` with a text "›" | `components/approvals.tsx` (`ApprovalItem`) | summary text "Exactly what will be sent" |
| `<input type="search">` (WebKit clear button) | `components/app-shell.tsx` quick search | `sr-only` label "Quick search" |

`app/(app)/incidents/[id]/page.tsx` itself has no raw `<input>`, `<select>` or `Button`. Its three selects in the parent's count are the two in `IncidentControls`, which that page renders, so the total is 13 `NativeSelect` uses. Part A plans three more selects ("Rows per page" in `ListPagination`, "Sort projects", and the "All states" option of "Job status"). Part B provides the component they use.

Other inputs were checked and are not browser-default controls under this definition: text, email and password fields use the shadcn `Input`; checkboxes use the shadcn `Checkbox`; tabs and the sidebar group toggles are styled `<button>`s. The Edge password-reveal button (`::-ms-reveal`) on password fields is browser chrome, but it is a usability aid for passwords and is left as it is; this is recorded as a deliberate exception, not an oversight.

**Formal Specification:**
```
FUNCTION isControlBugCondition(X)
  INPUT: X = { page P, rendered element el }
  OUTPUT: boolean

  RETURN ( el is <select> )                                          -- 1.20
      OR ( el is a select option for a Severity or IncidentStatus value
           AND el shows no badge icon )                              -- 1.21
      OR ( el is <input type="datetime-local"> )                     -- 1.22
      OR ( el is <details> OR el is <summary> )                      -- 1.23
      OR ( el is a Button or a buttonVariants link
           AND el is not in TextOnlyButtons
           AND el has no aria-hidden lucide icon placed by the icon rule ) -- 1.24
      OR ( el is <input type="search"> AND its WebKit cancel button is drawn ) -- 1.25
      OR ( P is visited by lists-visual.spec.ts AND the spec does not assert
           the absence of <select>, datetime-local and <details> )   -- 1.26
END FUNCTION
```

```
FUNCTION expectedControlBehavior(X, result)
  RETURN result has no <select>, no input[type=datetime-local], no <details>
     AND every dropdown is a Select whose trigger is role "combobox", 32px high,
         with the same accessible name as the control it replaced
     AND choosing an option sends the same value the native option sent
     AND severity and status options and trigger values show the badge icon
     AND the start time is a date popover plus an HH:MM field that produce the same
         local "YYYY-MM-DDTHH:MM" string the datetime-local input produced
     AND every non-text-only button has one aria-hidden lucide icon placed by the icon rule,
         and its accessible name is unchanged
END FUNCTION
```

### Part B: Examples

- **Status filter**: on `/incidents` the user opens "Filter by status". Today the OS draws a native list. Expected: an app popup under the trigger with "Any status", then "Open", "Investigating" and "Resolved", each with its `StatusBadge` icon, and a check icon on the selected option. Choosing "Open" still requests `/incidents?status=Open`.
- **Project on the new incident form**: today `getByLabel("Project").selectOption({ label: "Sample e-commerce (DEMO DATA)" })` works on a native select. Expected: `getByLabel("Project")` resolves to the combobox trigger; clicking it and choosing the option with that name sets the same project id in the request body, and the trigger reads "Sample e-commerce (DEMO DATA)", the stored name of the demo project.
- **Start time**: today the user types into browser segments. Expected: "When did it start? (optional, your local time)" opens a calendar; the user picks 15 January 2026 and types `10:05`. In a browser running in UTC (as `playwright.config.ts` sets) the request body carries `occurredAt = "2026-01-15T10:05:00.000Z"`, the same value `new Date("2026-01-15T10:05").toISOString()` gives today.
- **Disclosure**: "Exactly what will be sent" is a button with `aria-expanded="false"` and a chevron pointing right. Activating it shows the same `<pre>` preview and rotates the chevron to point down.
- **Destructive button**: "Disconnect" on an integration card shows the `Unplug` icon before the text; its accessible name is still "Disconnect".
- **Edge case, partial start time**: the user picks a date but leaves the time empty. Expected: "Create incident" does not submit, and the field shows "Enter the time as HH:MM, for example 14:30." The datetime-local control prevented a partial value the same way.

## Expected Behavior

### Preservation Requirements

**Unchanged Behaviors:**
- Every list query keeps `db.AccessibleProjects(userId)` scoping, and totals are counted over that same scoped, filtered query (3.1).
- `/api/v1/admin/*` and `/api/v1/users` keep `RequireAdmin()`. `AdminJobDto` and `AdminUserDto` keep their fields, so no evidence, logs or credentials are added (3.2).
- DEMO DATA labels (`OriginBadge`) appear in every table row and card, on every page and in every sort order (3.3).
- Every view keeps its loading (`LoadingBlock`), empty (`EmptyBlock`) and error (`ErrorBlock` with retry) states. "No incidents match these filters" stays distinct from "No incidents yet" (3.4).
- `GET /api/v1/incidents` with only `q, status, severity, projectId, serviceId, skip, take` keeps the same filters, default take 50, maximum 100, `{ total, items }` shape and created-time-descending order. The new `Id` tiebreak only fixes the order among incidents with identical `CreatedAt`, which was undefined before (3.5).
- `GET /api/v1/projects/{id}/audit` is not changed at all: newest first, pages of 100, `beforeId`, the same array body and the owner-only check (3.6).
- `GET /api/v1/approvals`, `GET /api/v1/incidents/{id}/approvals`, `GET /api/v1/admin/jobs`, `GET /api/v1/users` and `GET /api/v1/search` without new parameters return the same body shape, the same default page (100, 50, 100, all users, 20) and the same item fields. The changes are only additive: a header, a `total` field, or two total fields (3.7). The uncommitted home page reads `/approvals?status=Pending` as `Approval[]` and keeps working.
- The `Search incidents` label, the `Filter by project/service/status/severity` select labels, the `Create incident` link, the `Job status` select with default `DeadLettered`, the `Proposed actions` list, the `Audit trail` list, the `Recently decided` region and the `Search incidents and evidence` input keep their names and roles (3.8).
- Opening an incident from the list still navigates to `/incidents/{id}`. Back returns to the list URL with its state (3.9).
- `POST /approvals/{id}/approve` and `/reject` are not touched (3.10).
- `/search?q=` is still read from the URL and results stay scoped (3.11).

**Part B, unchanged behaviours (controls and icons):**
- Every replaced control keeps its accessible name: the four "Filter by …" labels, "Project" (new incident and integrations), "Affected service (optional)", "Severity" (new incident and properties), "Affected service", "Role", "Job status" and "When did it start? (optional, your local time)". Every button and link keeps its name, because icons are `aria-hidden` (3.12).
- Requests carry the same values: severity, status, role and job status names; project and service ids; an omitted query parameter or `null` body field for "All projects", "All services", "Any status", "Any severity", "Not sure" and "Not set"; `{ clearService: true }` when "Not set" is chosen in the properties panel; the same `occurredAt` instant; the service reset when the project changes; `DeadLettered` as the default job status (3.13).
- API field errors still render under the same field and set `aria-invalid` on the control (3.14).
- Every control is keyboard operable with a visible focus ring (3.15).
- The payload preview is still plain text in `<pre>`, and project options still show the stored name, including "(DEMO DATA)" (3.16). No `OriginBadge` is added inside options, because the name already carries the label.
- Busy texts and disabled states are unchanged, and no spinner replaces an icon (3.17).
- One intentional difference: the new incident "Project" select shows "Select a project…" as a placeholder, not as a pickable option. Today the user can pick that option again to clear the field, which only produces the "projectId" validation error. Nothing else depends on it.

**Scope:**
All requests and interactions that do not meet the bug condition must be unaffected. This includes:
- Create, update, resolve and reopen of incidents, approvals and users.
- `/api/v1/dashboard`, including the uncommitted `trends` field.
- Incident workspace, evidence, hypotheses, reports, SignalR events and the home page widgets.
- `GET /api/v1/projects` and `GET /api/v1/projects/{id}`. The projects list filter and sort run in the browser over the existing full response, so the API does not change.

## Hypothesized Root Cause

1. **No sort or validation in the API**: the list handlers hard-code `OrderByDescending(...)` and silently clamp `skip`/`take` with `Math.Max`/`Math.Clamp`. There is no allow-list and no problem-details path for query input.
   - Ordering by enum columns would be wrong, because severity and status are stored as text.
   - There is no tiebreak, so equal sort values give an order PostgreSQL does not define between pages.
2. **Fixed `Take(n)` without total or offset**: approvals (100), per-incident approvals (50), admin jobs (100) and search (`LIMIT`) truncate with no total and no `skip`. Users are not paged at all.
3. **Client never pages**: the incidents page requests one page and prints "latest N shown". `audit-card.tsx` ignores the `beforeId` cursor the API supports. Search has no offset to request.
4. **State held in component state**: `useState` in the incidents and operations pages is lost on reload or back navigation, and nothing writes the URL.
5. **No debounce**: `q` feeds the `useMemo` path directly, so each keystroke changes the `useApi` key and starts a fetch. `useApi` already ignores out-of-order responses (its `cancelled` flag and key match), so the defect is the request volume, not stale overwrites.
6. **No table primitives**: `components/ui` has no `table` or `pagination`, so lists were built from `<ul>` rows with a decorative header.

**Part B root causes:**

7. **No app select, date picker or collapsible**: `components/ui` has no `select`, `calendar` or `collapsible`. `NativeSelect` was added as a styled native `<select>` to keep the browser's keyboard and screen-reader behaviour, so only the closed trigger is styled and the popup stays browser chrome. The start time and the payload preview fell back to `datetime-local` and `<details>` for the same reason.
8. **No icon rule**: icons were added per button when a page was built. `incidents/page.tsx` passes `data-icon="inline-start"` with the default stroke of 2, `home-widgets.tsx` passes `strokeWidth={2}` with a `gap-1.5` class, `app-shell.tsx` passes `strokeWidth={1.75}` with `gap-2`, and most buttons have none.
9. **Badge icons are private**: the severity and status icon maps in `components/badges.tsx` are not exported, so a select cannot reuse them without copying.
10. **No regression check**: no test looks for native controls, so nothing catches a reintroduced one (1.26).

## Correctness Properties

Property 1: Bug Condition - Every matching record is reachable in a validated, total order

_For any_ caller, accessible data set, filter set, allowed sort key, direction and page size (where isBugCondition holds because the set exceeds one page or a sort is requested), walking pages `skip = 0, Z, 2Z, ...` of the fixed endpoint SHALL return every matching record exactly once, in the order (primary key in the requested direction, using severity and status rank for enum keys, then created time descending, then id ascending), with `total` (body field or `X-Total-Count`) equal to the size of the matching set on every page. The view SHALL show the range text "a–b of total" and previous/next controls in the table panel's footer strip, and the audit card and search page SHALL reach every record through "Load older events" or "Load more" without duplicates.

**Validates: Requirements 2.1, 2.2, 2.9, 2.10, 2.12, 2.13, 2.14, 2.15, 2.17, 2.18, 2.19**

Property 2: Preservation - Default requests and non-list behaviour are unchanged

_For any_ request to a changed endpoint that uses none of the new parameters (`sort`, `dir`, `decided`, `kind`, the new `skip`/`take` on approvals, jobs, users and search, and the `All` job status), the fixed endpoint SHALL return the same body shape, item fields, default page size and default order as the original endpoint, apart from the tiebreak among identical sort values and the added total header or fields. The audit endpoint and approve/reject SHALL behave exactly as before.

**Validates: Requirements 3.5, 3.6, 3.7, 3.10, 3.11**

Property 3: Preservation - Scoping and labels hold under every page and order

_For any_ two users with disjoint projects and any combination of filters, sort, direction, skip and take, the list endpoints SHALL return no record and count no record from a project the caller cannot access. Admin endpoints SHALL return 403 to non-administrators for every parameter combination. Every returned record SHALL keep its `origin`, so DEMO DATA labels render in every row.

**Validates: Requirements 3.1, 3.2, 3.3**

Property 4: Bug Condition - Invalid list input is rejected at the API boundary

_For any_ `sort` value outside the endpoint's allow-list, any `dir` other than `asc` or `desc` (case-insensitive), any negative `skip`, any `take` outside 1–100, any job `status` outside the `JobStatus` names plus `All`, and any search `kind` outside `incidents` or `evidence`, the fixed endpoint SHALL respond 400 with `application/problem+json` whose `errors` object has the offending parameter name as a key, and SHALL NOT run the list query.

**Validates: Requirements 2.7**

Property 5: Bug Condition - List state round-trips through the URL

_For any_ list state (filters, sort, direction, page, page size) set through the controls, the URL query string SHALL encode exactly the non-default values. Loading that URL, reloading it or returning to it with Back SHALL restore the same state and request the same API page. Changing a filter, sort or page size SHALL remove `page`. Unknown or malformed URL values SHALL fall back to the defaults rather than reach the API.

**Validates: Requirements 2.3, 2.4, 2.5, 2.6, 2.8, 2.11, 2.16, 3.4, 3.8, 3.9**

Property 6: Bug Condition - No browser-default controls remain (Part B)

_For any_ app page and any state of it reached by the e2e suites (signed-in pages, forms with and without errors, opened popovers and expanded disclosures), the rendered DOM SHALL contain no `<select>`, no `input[type=datetime-local]` and no `<details>` element. Every dropdown SHALL be a `Select` whose trigger has role `combobox`, is 32px high and has the accessible name of the control it replaced, and whose popup shows a check icon on the selected option. Severity and status options and trigger values SHALL show the `SeverityBadge` and `StatusBadge` icon for the value.

**Validates: Requirements 2.20, 2.21, 2.22, 2.23, 2.25, 2.26**

Property 7: Bug Condition - Buttons carry icons by one rule (Part B)

_For any_ `Button` or `buttonVariants` link rendered in `apps/web/src` that is not in the text-only list, the element SHALL contain exactly one lucide icon that is `aria-hidden`, has `data-icon="inline-start"` (or `inline-end` for forward steps), a stroke width of 1.75 and the size the button's size variant sets, and the element's accessible name SHALL equal its visible text. Icon-only buttons SHALL have an `aria-label`.

**Validates: Requirements 2.24**

Property 8: Preservation - Values, names and validation are unchanged by the new controls (Part B)

_For any_ choice the user can make in a replaced control (any option of any select, any local date and HH:MM time, including no time at all), the fixed form or filter SHALL send the same request (path, query string and body) as the original control did for the equivalent choice, SHALL keep the control's accessible name, SHALL show API field errors under the same field with `aria-invalid` set, and SHALL keep busy text and disabled states.

**Validates: Requirements 3.12, 3.13, 3.14, 3.15, 3.16, 3.17**

## Fix Implementation

### Visual design rules

These rules are a hard acceptance condition for every list view this fix touches: incidents, waiting and decided approvals, proposed actions, audit trail, admin jobs, users, projects, the project detail "Recent incidents" section and search. The goal is that no list looks generated. Each view must look like it belongs to the existing Plane-style app, not like a component library demo.

The tokens already exist in `apps/web/src/app/globals.css`: frame `--frame` (#f2f2f3), white inset panel `--card`/`--background`, hairline `--border` (#e1e2e3), primary `--primary` (#006399), 6px radius, Inter, 13px body. Components use these tokens through Tailwind classes (`bg-card`, `border-border`, `text-muted-foreground`, `text-primary`) and never hard-code hex values, so the `.dark` theme in the same file applies without extra work. (`DESIGN.md` is not in the repository; `globals.css` is the source of these values.)

**Tables**
- One table panel per list: `bg-card`, 1px `border`, `rounded-md` (6px). No shadow on the panel, the rows or the header.
- Body rows are 36–40px high (`h-9` for single-line rows, `h-10` where a cell carries a second muted line). Cell padding is `px-3`, text 13px.
- Rows are separated by hairline dividers only (`border-b border-border`, none under the last row). No zebra stripes, no card or box per row, no row shadows, no left colour bars. A row that links somewhere may show a subtle `hover:bg-muted/50` tint, and that is the only row background.
- The header row is 32px (`h-8`), 12px (`text-xs`), `font-medium`, `text-muted-foreground`, sentence case ("Created", "Rows per page"). No `uppercase`, no letter-spacing utilities (`tracking-*`), no header background fill beyond the panel's own.
- Numbers and dates are right-aligned with `tabular-nums` (header cell and body cells alike): `Created`, `Updated`, `Requested`, `Decided`, `Attempts`. Text, badges and actions are left-aligned; a row action (Retry) sits in a right-aligned last column.
- Long titles truncate on one line (`truncate`, full title in the link's accessible name) rather than growing the row.

**Sort indicator**
- One small lucide icon (`ArrowUp` or `ArrowDown`, `size-3.5`, `aria-hidden`) beside the label of the active sorted header only.
- Inactive sortable headers show a muted `ChevronsUpDown` only on hover or keyboard focus of the header button (`opacity-0 group-hover:opacity-100 group-focus-visible:opacity-100`), the same reveal pattern `home-widgets.tsx` already uses for its arrow. The icon slot keeps its width so labels do not shift.
- The header button looks like header text: no background, no border, no coloured pill or chip for sort state. The active header label switches to `text-foreground`; that is the only change.

**Pagination footer strip**
- Pagination lives inside the same table panel, in a footer strip under the last row: `h-10`, `border-t`, `px-3`, `text-xs text-muted-foreground`.
- Left: the range text, for example "51–100 of 312", in the `role="status"` element.
- Right, in this order: the `Rows per page` select (the Part B 32px `Select`, compact width), then the previous and next icon buttons (`Button variant="ghost" size="icon-sm"`, lucide `ChevronLeft`/`ChevronRight`, `aria-label="Previous page"`/`"Next page"`).
- No numbered page-button rows, no ellipses, no centred pagination, no "Page X of Y" banner. This replaces the earlier "page links (first, last, current ±1, ellipses)" decision; previous/next with the URL `page` parameter still reaches every page, and a direct page is still reachable by URL. Requirement 2.1 in `bugfix.md` still names "page links" and the "Showing 51–100 of 312" wording, and task 4.3 in `tasks.md` repeats "Showing"; both need the same amendment so the three documents agree.
- Load-more lists (waiting approvals, proposed actions, audit trail, search sections) use the same strip: count text on the left ("25 of 140"), a ghost `Load more` button on the right. When everything is loaded the strip shows only the count, or "Start of the audit trail." for the audit card.

**Badges and colour**
- Status and severity keep the existing `StatusBadge`, `SeverityBadge` and `OriginBadge` from `components/badges.tsx` unchanged: small icon plus label.
- No new colour coding for rows or columns, no decorative dots, no gradients, no glow, no emoji, and no em-dashes in any UI copy (range text uses an en-dash between numbers).

**States**
- Empty, error and loading states reuse `components/states.tsx`: `EmptyBlock`, `ErrorBlock` and `LoadingBlock`. No spinners anywhere in a list.
- Loading inside a table uses skeleton rows that match the row height. `LoadingBlock` gets one additive optional prop, `rowClassName`, defaulting to today's `h-12 w-full rounded-md`, so existing callers render exactly as before. Tables pass `h-9 rounded-sm` (or `h-10`) and render the block inside the table panel under the real header row.
- While a later page loads (`keepPrevious`), the current rows stay with `aria-busy="true"` and reduced opacity; no overlay, no progress bar.

**Filter toolbar**
- One row of 32px controls (`h-8` inputs, selects and buttons) above the table panel, `gap-2`. On screens narrower than the controls the row wraps, and every line stays 32px high.
- Active filters are visible as the selected values in their selects and the text in the search input. No separate chip row.
- "Clear filters" (ghost button, muted text) renders only when at least one filter or search text is set, as `incidents/page.tsx` already does.

**Copy**
- Plain and functional: "No incidents match these filters", "This page is empty", "Go to the first page", "Load more", "Rows per page". No marketing phrasing, no exclamation marks, no "Oops", no "Showing" prefix in range text.

**Mobile (390px)**
- Tables collapse secondary columns below the `sm` breakpoint (640px) with `hidden sm:table-cell` on both the header and body cells, instead of scrolling horizontally. Columns kept on mobile per table:
  - Incidents: Title (with `OriginBadge`), Severity, Status. Project and Created hide.
  - Decided actions: Action, Status, Origin. Incident, Requested, Decided and Result hide; the incident link stays reachable from the Action cell's link on mobile.
  - Jobs: Incident, State, Retry. Project, Attempts, Created and Updated hide.
  - Users: Name (email as a muted second line on mobile), Role, Origin. Email column and Created hide.
- `OriginBadge` is never in a hidden column, so DEMO DATA stays visible on every row at every width (3.3).
- `overflow-x-auto` on the panel stays as a fallback for unusually long content, not as the primary mobile layout.
- Sorting by a column hidden on mobile stays in effect from the URL. No extra mobile sort control is added.
- The footer strip keeps range text and previous/next on one line at 390px; the `Rows per page` select hides below `sm`.

**Primitives**
- Use the shadcn `table` and `pagination` primitives, restyled in `components/ui/table.tsx` and `components/ui/pagination.tsx` right after `npx shadcn add`, so every list inherits the rules above. The shadcn defaults (`h-10` header with `text-foreground`, `p-2` cells, numbered `PaginationLink` rows, text "Previous"/"Next" buttons) do not ship unchanged. `PaginationLink` and `PaginationEllipsis` may stay in the file but are not used.

**Acceptance check per list view**
- A light and a dark screenshot at desktop width, and a 390px mobile screenshot, reviewed against these rules during implementation (see Integration Tests). A view that fails a rule is fixed before its task is marked complete.

### Part B: Controls and icons (own tasks and commits, before the list-view tables)

Part B is self-contained. It changes no API code, no list behaviour and no Part A file that Part A has not created yet. It is split into four commits, in this order, so each can be reviewed and reverted alone:

1. **B1 Select**: add `ui/select.tsx`, replace all 13 `NativeSelect` uses, delete `components/native-select.tsx`, update the e2e select interactions.
2. **B2 Start time**: add `ui/calendar.tsx`, build `components/date-time-field.tsx`, replace the `datetime-local` input, update the two e2e `fill` calls, record the `react-day-picker` version.
3. **B3 Disclosure and quick search**: add `ui/collapsible.tsx`, replace `<details>` in `ApprovalItem`, hide the WebKit clear button on the quick search input.
4. **B4 Icons and regression check**: apply the icon rule to every button in the inventory below, and add the "no browser-default controls" assertions to `lists-visual.spec.ts`.

Part A then uses `Select` for "Rows per page", "Sort projects" and the "All states" job status option. The Part A text below already refers to `Select`.

**Working-tree dependency**: B2 changes `apps/web/package.json`, `package-lock.json` and `docs/versions.md`, and B4 changes `components/home-widgets.tsx` and `app/(app)/page.tsx`. All five files hold uncommitted dashboard-charts work today (`git status`). Part B therefore starts only after task 1 (the dashboard-work decision). If that work is still uncommitted when B4 runs, the `home-widgets.tsx` and `(app)/page.tsx` icon edits are left out of the B4 commit and listed as pending, rather than mixed into the dashboard hunks.

#### Shared rules for the new controls

- **Install with the CLI** in `apps/web`: `npx shadcn@latest add select`, `npx shadcn@latest add calendar`, `npx shadcn@latest add collapsible`. Decline every prompt to overwrite `button.tsx`, `popover.tsx`, `input.tsx` or `card.tsx`; afterwards `git diff -- apps/web/src/components/ui/button.tsx apps/web/src/components/ui/popover.tsx apps/web/src/components/ui/input.tsx` must be empty. Restyle each new file in the same commit, before any page uses it.
- **Control rules** (see Glossary) apply to every trigger: `h-8`, `text-[13px]`, `rounded-md`, `border border-input bg-background shadow-xs`, `focus-visible:border-ring focus-visible:ring-3 focus-visible:ring-ring/50`, `disabled:opacity-50`, and the `aria-invalid:` classes copied from `ui/input.tsx`. Tokens only, no hex values, so `.dark` applies.
- **Popups match `DropdownMenuContent`**: `rounded-lg bg-popover p-1 text-popover-foreground shadow-md ring-1 ring-foreground/10`, the same open and close animation classes, `sideOffset={4}`, `align="start"`. Items use the `DropdownMenuItem` classes (`gap-1.5 rounded-md px-1.5 py-1 text-sm`, `focus:bg-accent`, icons `size-4`).
- **Icons in controls**: lucide only, `aria-hidden`, `strokeWidth={1.75}`, `size-4`, `text-muted-foreground` for chevrons.
- **Motion**: rotations and popup animations add `motion-reduce:transition-none` / `motion-reduce:animate-none`.

#### B1: `Select`

**File**: `apps/web/src/components/ui/select.tsx` (new, from the CLI, then restyled)

1. `SelectTrigger`: the control rules, `w-full justify-between gap-1.5 pl-2.5 pr-2`, `data-placeholder:text-muted-foreground`. The chevron is `Select.Icon` with lucide `ChevronDown`. No `size="sm"` variant ships; every select is 32px (the Part A footer strip is 40px and holds a 32px control).
2. `SelectValue`: `truncate`, so long project names do not grow the trigger.
3. `SelectContent`: the popup classes above, `min-w-(--anchor-width) max-h-(--available-height)`, and `alignItemWithTrigger={false}` as the default. Base UI's default overlaps the trigger; turning it off makes the popup open under the trigger like `DropdownMenu`. Keep the shadcn scroll up/down arrows with `ChevronUp`/`ChevronDown`.
4. `SelectItem`: the `DropdownMenuItem` classes plus `pr-8`; `Select.ItemIndicator` renders lucide `Check` (`size-4`) at `absolute right-2`. Item children may start with an icon.
5. `SelectGroup`, `SelectLabel` and `SelectSeparator` stay as generated, restyled to the `DropdownMenuLabel` and `DropdownMenuSeparator` classes; no current caller uses them.

**File**: `apps/web/src/components/badges.tsx` (additive only)

6. Export the existing `severityIcon` and `statusIcon` maps, and add two inline renderers that reuse them: `SeverityLabel({ severity })` and `StatusLabel({ status })`, each an `aria-hidden` icon (`size-3.5`, the same colour class, `strokeWidth={2}` as in the badges) followed by the text. `SeverityBadge` and `StatusBadge` render exactly as today.

**Integration pattern** (every call site):

```tsx
const statusItems = [
  { value: null, label: "Any status" },
  ...(["Open", "Investigating", "Resolved"] as const).map((s) => ({ value: s, label: s })),
];

<Select items={statusItems} value={status || null} onValueChange={(v) => setStatus(v ?? "")}>
  <SelectTrigger aria-label="Filter by status" className="w-auto min-w-32">
    <SelectValue>{(v: IncidentStatus | null) => (v ? <StatusLabel status={v} /> : "Any status")}</SelectValue>
  </SelectTrigger>
  <SelectContent>
    {statusItems.map((i) => (
      <SelectItem key={i.value ?? "any"} value={i.value}>
        {i.value ? <StatusLabel status={i.value} /> : i.label}
      </SelectItem>
    ))}
  </SelectContent>
</Select>
```

- **Controlled state stays as it is.** Pages keep their `string` state with `""` meaning "all", "any", "not sure" or "not set". The adapter is `value={x || null}` and `onValueChange={(v) => setX(v ?? "")}`, so the request-building code (`if (status) params.set(...)`, `serviceId || null`) does not change. Part A's `useListParams` uses the same adapter.
- **`items` on the root** is always passed, so the trigger shows the label, not the raw value. This matters for project and service selects, whose values are ids.
- **Names**: an `aria-label` moves from `NativeSelect` to `SelectTrigger`. A visible `<Label htmlFor="x">` stays, and `id="x"` goes on `SelectTrigger` (a `<button>`, which is labelable), not on the root, whose `id` Base UI applies to the select itself. The first B1 test asserts `await expect(page.getByLabel("Project")).toHaveRole("combobox")`. If Base UI's own labelling overrides the `<label for>` association, switch those call sites to `aria-labelledby` pointing at the `Label`'s id; the names stay the same either way.
- **`aria-invalid`** goes on `SelectTrigger` (for example `aria-invalid={!!field("projectId")}`), which the trigger classes style like `Input`.
- **`disabled`** goes on the root (`disabled={busy}` in the properties panel).
- **No `name` prop**: every form here posts JSON built from state, so Base UI's hidden input is not used for submission.

**Call sites** (one row per replaced `NativeSelect`; width classes move to `SelectTrigger`):

| File | Accessible name | Items (null item first) | Icons in items | Change handler |
|---|---|---|---|---|
| `incidents/page.tsx` | "Filter by project" | "All projects", then project names | none | sets project, clears service |
| `incidents/page.tsx` | "Filter by service" | "All services", then service names | none | sets service |
| `incidents/page.tsx` | "Filter by status" | "Any status", Open, Investigating, Resolved | `StatusLabel` | sets status |
| `incidents/page.tsx` | "Filter by severity" | "Any severity", Critical, High, Medium, Low | `SeverityLabel` | sets severity |
| `incidents/new/page.tsx` | "Project" (`#project`) | no null item; `SelectValue placeholder="Select a project…"` | none | sets project, clears service |
| `incidents/new/page.tsx` | "Affected service (optional)" (`#service`) | "Not sure", then service names | none | sets service |
| `incidents/new/page.tsx` | "Severity" (`#severity`) | Critical, High, Medium, Low (default High) | `SeverityLabel` | sets severity |
| `incident-controls.tsx` | "Severity" (`#edit-severity`) | Critical, High, Medium, Low | `SeverityLabel` | `patch({ severity })` |
| `incident-controls.tsx` | "Affected service" (`#edit-service`) | "Not set", then service names | none | `patch(v ? { serviceId: v } : { clearService: true })` |
| `members-card.tsx` | "Role" (`#member-role`) | Member, Owner | none | sets role |
| `integrations/page.tsx` | "Project" (`#integration-project`) | project names | none | sets selected project |
| `settings/operations/page.tsx` | "Job status" | `DeadLettered`, `Failed`, `Running`, `Queued`, `Succeeded`, labels with counts as today, for example "DeadLettered (3)"; Part A adds "All states" | none | sets status |

The job status trigger shows the same label as the option, including the count, so `toContainText("DeadLettered")` holds. Incident status icons apply only to incident statuses; job states keep plain text because `badges.tsx` defines no job-state icons and Part A's visual rules forbid new colour coding.

7. Delete `apps/web/src/components/native-select.tsx` in the same commit. `grep -r "native-select" apps/web/src` must return nothing.

#### B2: Start time (`Popover` + `Calendar` + HH:MM field)

**Decision: one text field for the time, not two Selects.** A minute Select holds 60 options, and Base UI's own guidance says Select is not filterable and suits short lists. Two Selects also take four interactions for one time. Responders usually copy a time from an alert or a log line, and a text field takes it in one paste. A text field built from the shadcn `Input` has no browser chrome, unlike `type="time"`. The cost is client-side parsing, which is small and listed below.

**File**: `apps/web/src/components/ui/calendar.tsx` (new, from the CLI; adds `react-day-picker`, which brings `date-fns` as its own dependency)

1. Restyle: `--cell-size` of 32px (`[--cell-size:--spacing(8)]`), day text 13px, weekday header `text-xs font-normal text-muted-foreground`, caption `text-[13px] font-medium`. Previous and next month buttons use `buttonVariants({ variant: "ghost", size: "icon-sm" })` with lucide `ChevronLeft`/`ChevronRight` (`strokeWidth={1.75}`). The selected day is the only filled cell (`bg-primary text-primary-foreground rounded-md`). Today is `text-primary font-medium` without a fill. Outside days are `text-muted-foreground`, disabled days `opacity-50`.
2. Never use `captionLayout="dropdown"`: react-day-picker renders that caption with native `<select>` elements, which would bring back the browser-default dropdown.
3. Record the installed `react-day-picker` version (and the `date-fns` version it resolves) in `docs/versions.md` under "Web packages". This supersedes the Part A working-tree note that `docs/versions.md` and `package.json` dependencies do not change; that note still holds for Part A.

**File**: `apps/web/src/components/date-time-field.tsx` (new)

4. `DateTimeField({ id, value, onChange, invalid })`. `value` is the same `"YYYY-MM-DDTHH:MM"` local string (or `""`) the `datetime-local` input produced, so `incidents/new/page.tsx` keeps `new Date(occurredAt).toISOString()` unchanged. `onChange({ value, error })` reports either a complete value or a client-side error.
5. Layout, one 32px row: 
   - The date trigger: `PopoverTrigger render={<Button variant="outline" id={id} aria-invalid={invalid} />}` with a leading `CalendarDays` icon, `min-w-40 justify-start font-normal`. Text is the date formatted with `Intl.DateTimeFormat(undefined, { dateStyle: "medium" })`, or "Pick a date" in `text-muted-foreground`. `id` makes the existing `<Label htmlFor="occurredAt">` name the trigger "When did it start? (optional, your local time)".
   - The popover: the existing `ui/popover.tsx` `PopoverContent` with `className="w-auto p-2"` and `align="start"`, holding `<Calendar mode="single" selected={date} onSelect={...} defaultMonth={date ?? today} disabled={{ after: today, before: tenYearsAgo }} />`. Choosing a day closes the popover and moves focus to the time field.
   - The time field: shadcn `Input`, `w-24 pl-8`, a leading `Clock` icon positioned like the search icon in `incidents/page.tsx`, `aria-label="Start time (24-hour, HH:MM)"`, `placeholder="HH:MM"`, `inputMode="text"` (a numeric keypad lacks the colon), `autoComplete="off"`, `aria-invalid` when its own error is set. The label differs from the date trigger's, so `getByLabel(/When did it start/)` matches exactly one element.
   - Clear: `Button variant="ghost" size="icon-sm"` with `X`, `aria-label="Clear start time"` and the same `title`, rendered only when a date or time is set. It resets both parts and emits `{ value: "", error: null }`.
6. Local-time semantics:
   - The calendar returns a `Date` at local midnight. Format it with local getters (`getFullYear`, `getMonth() + 1`, `getDate`, zero-padded), never `toISOString()`, which would shift the day in time zones east or west of UTC.
   - The combined string has no offset, so `new Date("YYYY-MM-DDTHH:MM")` parses it as local time, as the browser did for `datetime-local`. Update the comment above the submit body to say so.
   - When `value` arrives from the parent (initial `""`), the field splits it into date and time parts.
7. Time parsing, on change and blur: accept `H:MM`, `HH:MM`, `HMM` and `HHMM` with hours 0–23 and minutes 0–59; normalise to `HH:MM` on blur.
8. Client errors (new, additive; the existing API message is unchanged):
   - Date set, time empty or unparseable: "Enter the time as HH:MM, for example 14:30."
   - Time set, no date: "Pick a date for this time."
   - Both empty: no error, `value = ""`, which sends `occurredAt: null` as today.
9. `incidents/new/page.tsx` keeps `occurredAt` state, adds `occurredAtError` state from `onChange`, shows `occurredAtError ?? field("occurredAt")` in the existing `<p className="text-sm text-destructive">` slot, and returns early from `submit` while `occurredAtError` is set. The API message "Start time must not be in the future or more than 10 years ago." still renders there, and `invalid={!!(occurredAtError || field("occurredAt"))}` marks the trigger.

#### B3: Disclosure and quick search

**File**: `apps/web/src/components/ui/collapsible.tsx` (new, from the CLI on `@base-ui/react/collapsible`; no restyle needed beyond removing any default spacing)

**File**: `apps/web/src/components/approvals.tsx` (`ApprovalItem`)

1. Replace `<details className="group rounded-md border">` with `<Collapsible className="rounded-md border">`.
2. Replace `<summary>` with `<CollapsibleTrigger className="group flex w-full items-center gap-1.5 rounded-md px-3 py-2 text-left font-medium text-muted-foreground outline-none select-none hover:text-foreground focus-visible:ring-3 focus-visible:ring-ring/50">`. The text "›" span becomes `<ChevronRight aria-hidden strokeWidth={1.75} className="size-4 transition-transform group-data-panel-open:rotate-90 motion-reduce:transition-none" />` followed by "Exactly what will be sent". Base UI sets `aria-expanded` and `data-panel-open` on the trigger.
3. `<CollapsiblePanel>` holds the unchanged `<pre>` and its untrusted-content comment. The panel unmounts while closed (Base UI default), as the `<details>` content was hidden; the e2e test clicks the trigger before reading `pre`.

**File**: `apps/web/src/components/app-shell.tsx`

4. On the quick search `<input type="search">`, add `[&::-webkit-search-cancel-button]:appearance-none [&::-webkit-search-decoration]:appearance-none`. It stays `type="search"`, so its `searchbox` role and "Quick search" name do not change. No custom clear button is added, because pressing Escape already clears a search field and the box is a one-shot form.

#### B4: Icon rule and button inventory

**The rule**
- One lucide icon per button, before the text: `<Icon aria-hidden data-icon="inline-start" strokeWidth={1.75} />`. `data-icon` lets the existing `buttonVariants` padding (`has-data-[icon=inline-start]:pl-2`) and `gap` apply, so no `gap-*` class is added at call sites. Remove the ad-hoc `gap-1.5`/`gap-2` and `strokeWidth={2}` from existing icon buttons.
- Size comes from the button's size variant: 16px (`size-4`) for `default` and `lg`, which are most buttons. `sm` buttons get 14px and `xs` buttons 12px from the variant. Forcing 16px into a 28px or 24px button crowds the label; this is a deliberate refinement of "size 16" and can be reversed by adding `className="size-4"` to those icons.
- Forward steps are the one exception to "leading": "Next" and "Skip for now" in the project wizard put `ArrowRight` after the text with `data-icon="inline-end"`.
- The icon stays the same while the button is busy or disabled. Busy text ("Creating…") changes as today; no spinner is added (3.17).
- Where one element switches labels (`busy ? … : …`), the icon follows the meaning of the idle label: the wizard's "Create project"/"Next" button shows `Plus` for "Create project" and `ArrowRight` (end) for "Next".
- Icon-only buttons: `size="icon-sm"` or `icon`, `aria-label` and a matching `title`. Today that is the Part B "Clear start time" button and Part A's "Previous page"/"Next page".
- Destructive actions get a matching icon like any other action (`Trash`, `UserMinus`, `LogOut`, `Ban`, `PowerOff`, `Unplug`, `X`). Their variant does not change.
- Accessible names do not change, because icons are `aria-hidden`. Every `getByRole("button" | "link", { name })` selector keeps matching.
- Links styled with `buttonVariants` get `data-slot="button"`, the attribute `Button` already renders, so the e2e icon check finds both kinds with one selector. The attribute has no styling effect.
- Names used are checked against the installed `lucide-react` 1.87.0 type definitions. `Trash2` no longer exists there; use `Trash`.

**Text-only buttons** (deliberately no icon):
- "Cancel" on the new incident form (`incidents/new/page.tsx`): a dismissal next to the primary action. An icon would compete with "Create incident".
- The Part A load-more family in footer strips ("Load more", "Load more incidents", "Load more evidence", "Load older events"): low-emphasis footer actions whose count text already explains them.
- Not counted as buttons for this rule: tab buttons (`tabs.tsx`), sidebar group toggles (already a chevron), the avatar "Account menu" trigger, Part A sortable header buttons (they carry sort icons) and `SelectTrigger`/`DropdownMenuTrigger` triggers that carry a trailing chevron.

**Inventory** (every `Button` and `buttonVariants` link in `apps/web/src` outside `components/ui`; "has" means an icon exists and only its props are normalised):

| File | Button (accessible name) | Icon |
|---|---|---|
| `app-shell.tsx` | New incident (link) | `SquarePen` (has; switch `gap-2` to `data-icon`) |
| `app-shell.tsx` | menu items Settings, Sign out | `Settings`, `LogOut` (have) |
| `(app)/page.tsx` | Show all widgets | `Eye` |
| `home-widgets.tsx` | Create incident (link) | `Plus` (has; `strokeWidth` 2 to 1.75) |
| `home-widgets.tsx` | Manage widgets | `SlidersHorizontal` (has) |
| `home-widgets.tsx` | Show all | `Eye` |
| `home-widgets.tsx` | status filter menu items All, Open, Investigating, Resolved | `ListFilter`, then the `statusIcon` icons |
| `incidents/page.tsx` | Create incident (link) | `Plus` (has; add `strokeWidth`) |
| `incidents/page.tsx` | Clear filters | `FunnelX` |
| `incidents/new/page.tsx` | Cancel (link) | text-only |
| `incidents/new/page.tsx` | Create incident | `Plus` |
| `incident-workspace.tsx` | Investigate / Investigate again / Investigation in progress | `Play` |
| `incident-controls.tsx` | Reopen | `RotateCcw` |
| `incident-controls.tsx` | Resolve incident | `CircleCheck` (the Resolved status icon) |
| `report-view.tsx` | Download Markdown (link) | `Download` (has; add `strokeWidth`) |
| `approvals.tsx` | Approve and send | `Send` |
| `approvals.tsx` | Reject | `X` |
| `approvals.tsx` | Propose a Jira issue | `Ticket` |
| `approvals.tsx` | Propose a Slack message | `MessageSquare` |
| `projects/page.tsx` | Create project (link) | `Plus` (has; add `strokeWidth`) |
| `projects/[id]/page.tsx` | Create incident (link) | `Plus` (has; add `strokeWidth`) |
| `projects/new/page.tsx` | Next (steps 0, 2) | `ArrowRight`, end |
| `projects/new/page.tsx` | Back | `ArrowLeft` |
| `projects/new/page.tsx` | Create project / Next | `Plus` / `ArrowRight` end |
| `projects/new/page.tsx` | Create an ingestion token | `KeyRound` |
| `projects/new/page.tsx` | Next / Skip for now | `ArrowRight`, end |
| `projects/new/page.tsx` | Create an incident (link) | `Plus` |
| `projects/new/page.tsx` | Open the project (link) | `FolderKanban` (the sidebar icon) |
| `projects/new/page.tsx` | Integrations (link) | `Blocks` (the sidebar icon) |
| `discovery-card.tsx` | Run discovery / Run discovery again / Discovery in progress | `ScanSearch` |
| `discovery-card.tsx` | Add as service | `Plus` |
| `services-card.tsx` | Remove | `Trash` |
| `services-card.tsx` | Add service | `Plus` |
| `members-card.tsx` | Remove / Leave | `UserMinus` / `LogOut` |
| `members-card.tsx` | Add | `UserPlus` |
| `ingestion-card.tsx` | I have copied it | `Check` |
| `ingestion-card.tsx` | Revoke | `Ban` |
| `ingestion-card.tsx` | Create token | `KeyRound` |
| `ingestion-card.tsx` | Enable webhook / Rotate secret | `Webhook` / `RefreshCw` |
| `ingestion-card.tsx` | Disable webhook | `PowerOff` |
| `integration-card.tsx` | Save / Save changes | `Save` |
| `integration-card.tsx` | Test connection | `PlugZap` |
| `integration-card.tsx` | Disconnect | `Unplug` |
| `search/page.tsx` | Search | `Search` |
| `settings/page.tsx` | Change password | `KeyRound` |
| `settings/page.tsx` | Create user | `UserPlus` |
| `settings/page.tsx` | Open operations (link) | `Activity` |
| `settings/operations/page.tsx` | Retry | `RotateCcw` |
| `states.tsx` | Try again (`ErrorBlock`) | `RotateCcw` |
| `states.tsx` | `EmptyBlock` action link | new optional `actionIcon?: LucideIcon` prop; callers pass `Plus` for "Create incident" and "Create a project", Part A's `EmptyPage` passes `ArrowLeft` for "Go to the first page"; without the prop the link renders as today |
| `login/page.tsx` | Explore the demo | `Compass` |
| `login/page.tsx` | Sign in | `LogIn` |
| `setup/page.tsx` | Go to sign in (link) | `LogIn` |
| `setup/page.tsx` | Create administrator | `UserPlus` |
| `date-time-field.tsx` (new) | date trigger; Clear start time (icon-only) | `CalendarDays`; `X` |

Buttons Part A adds follow the same rule: Retry in the jobs table (`RotateCcw`), the icon-only pagination buttons, and the text-only load-more family.

### Changes Required

Assuming the root cause analysis is correct:

#### API: shared helper

**File**: `services/api/HauntOps.Api/Lists/ListQuery.cs` (new)

**Types**: `SortOption<T>`, `ListRequest<T>`, `ListQuery`

1. **Sort allow-list type**: `public sealed record SortOption<T>(string Name, bool DefaultDescending, Func<IQueryable<T>, bool, IOrderedQueryable<T>> Order)`. `Order` receives the descending flag and must append the tiebreak itself, so each endpoint states its full order in one place.
2. **Parse and validate**: `ListQuery.TryParse<T>(int? skip, int? take, string? sort, string? dir, int defaultTake, int? maxTake, IReadOnlyList<SortOption<T>> options, SortOption<T> fallback, out ListRequest<T> request, out IResult? problem)`.
   - `skip < 0` gives `errors["skip"] = ["Skip must be 0 or greater."]`.
   - `take` outside `1..maxTake` gives `errors["take"] = ["Take must be between 1 and {max}."]`.
   - `sort` is matched case-insensitively against `options[].Name`. An unknown value gives `errors["sort"] = ["Sort must be one of: ..."]`.
   - `dir` must be `asc` or `desc` (case-insensitive). When it is absent, the option's `DefaultDescending` applies.
   - All errors are collected and returned as one `Results.ValidationProblem(errors)`.
   - `take` absent gives `defaultTake`. A `defaultTake` of `null` (users only) means no limit.
3. **Direction helper**: `OrderByDirection<T, TKey>(this IQueryable<T> q, Expression<Func<T, TKey>> key, bool descending)` and a matching `ThenByDirection`, so the per-endpoint options stay one line each.
4. **Total header**: `public const string TotalCountHeader = "X-Total-Count";` and `SetTotal(HttpResponse response, int total)`, which writes the value with the invariant culture. Minimal API handlers take `HttpResponse response` as a parameter.

`HauntOps.Api` has no shared `Common` folder today. `Lists/` follows the existing feature-folder layout (`Approvals/`, `Admin/`, `Search/`). Nothing goes into `Application` or `Domain`, because no other layer uses it.

#### API: incidents

**File**: `services/api/HauntOps.Api/Incidents/IncidentListSort.cs` (new). It holds the allow-list so that `IncidentEndpoints.cs`, which has uncommitted dashboard work, changes in one handler only.

**Function**: `IncidentListSort.Options(HauntOpsDbContext db)` returns:

| `sort` | Default dir | Primary expression |
|---|---|---|
| `createdAt` (fallback) | desc | `i.CreatedAt`, then `Id` asc |
| `title` | asc | `i.Title.ToLower()` |
| `severity` | desc | `i.Severity == Critical ? 3 : i.Severity == High ? 2 : i.Severity == Medium ? 1 : 0` |
| `status` | asc | `i.Status == Open ? 0 : i.Status == Investigating ? 1 : 2` |
| `project` | asc | `db.Projects.Where(p => p.Id == i.ProjectId).Select(p => p.Name.ToLower()).First()` |

Every key except `createdAt` is followed by `ThenByDescending(i => i.CreatedAt).ThenBy(i => i.Id)`.

**File**: `services/api/HauntOps.Api/Incidents/IncidentEndpoints.cs`

**Function**: the `group.MapGet("/", ...)` handler only.

1. Add the `string? sort, string? dir` parameters.
2. Call `ListQuery.TryParse(skip, take, sort, dir, defaultTake: 50, maxTake: MaxPageSize, ...)` before any query runs, and return `problem` if it is set.
3. Replace `.OrderByDescending(i => i.CreatedAt).Skip(Math.Max(...)).Take(Math.Clamp(...))` with `request.Sort.Order(query, request.Descending).Skip(request.Skip).Take(request.Take)`, then `WithNames` as today.
4. `CountAsync` stays on the filtered, scoped query, and the `IncidentListDto(Total, Items)` shape stays.
5. Do not touch `MapPost`, `MapPatch`, `/{id}`, `/api/v1/dashboard`, `ToDto` or the trend constants.

#### API: approvals

**File**: `services/api/HauntOps.Api/Approvals/ApprovalEndpoints.cs`

1. **`GET /api/v1/approvals`**: add `bool? decided, int? skip, int? take, string? sort, string? dir, HttpResponse response`.
   - `decided == true` adds `a.Status != ApprovalStatus.Pending`, and `decided == false` adds `a.Status == ApprovalStatus.Pending`. Combined with `status`, the conditions are ANDed.
   - Allow-list:
     - `requestedAt` (fallback, desc)
     - `decidedAt` (desc). Nulls last: order by `a.DecidedAt == null` first, then `a.DecidedAt`.
     - `status` (asc, enum-order rank `Pending 0 … NotExecuted 5`)
   - Tiebreak: `RequestedAt` desc, then `Id` asc.
   - Default take 100, maximum 100.
   - Count the scoped, filtered query, call `ListQuery.SetTotal`, and return the same `List<ApprovalDto>` body.
2. **`GET /api/v1/incidents/{id}/approvals`**: add `int? skip, int? take, HttpResponse response`. Default take 50, maximum 100. The order is `RequestedAt` desc, then `Id`, and no `sort` parameter is added because no requirement asks for one. The 404 for an inaccessible incident runs before validation, so another project's incident ids are not probed. Set `X-Total-Count` and keep the array body.
3. Approve, reject, propose, `DtosAsync` and `Summary` are not changed.

**File**: `services/api/HauntOps.Api/Approvals/Audit.cs`: no change. The web uses the existing `beforeId` paging.

#### API: admin jobs

**File**: `services/api/HauntOps.Api/Admin/OperationsEndpoints.cs`

**Function**: `group.MapGet("/", ...)`

1. Change `JobStatus? status` to `string? status`.
   - Absent gives `DeadLettered`, as today.
   - `All` means no status filter.
   - Otherwise the value must equal a name in `Enum.GetNames<JobStatus>()` (case-insensitive). Do not use `Enum.TryParse`, because it accepts numeric strings.
   - Anything else gives 400 with `errors["status"]`.
2. Add `int? skip, int? take, string? sort, string? dir`. Allow-list:
   - `updatedAt` (fallback, desc)
   - `createdAt` (desc)
   - `status` (asc, enum-order rank)
   - `attempts` (desc)

   Tiebreak: `UpdatedAt` desc, then `Id` asc. Default take 100, maximum 100.
3. Order and page the filtered jobs before the existing `Join`/`Select`, the same as today.
4. Add `total` (the count of the filtered jobs) to the anonymous response: `new { counts, total, items }`. `counts` and `AdminJobDto` stay as they are. The retry endpoint is not changed.

#### API: users

**File**: `services/api/HauntOps.Api/Auth/AccountEndpoints.cs`

**Function**: `users.MapGet("/", ...)`

1. Add `int? skip, int? take, string? sort, string? dir, HttpResponse response`.
2. Allow-list:
   - `email` (fallback, asc, `u.Email`, which is already normalised to lower case)
   - `name` (asc, `u.DisplayName.ToLower()`)
   - `role` (desc, `u.IsAdmin`, so administrators come first)
   - `createdAt` (desc)

   Tiebreak: `Email` asc, then `Id`.
3. When `take` is absent, return all users, as today, so the default response is unchanged. When it is present, the maximum is 100.
4. Set `X-Total-Count` and keep the `AdminUserDto[]` body.

#### API: search

**File**: `services/api/HauntOps.Api/Search/SearchEndpoints.cs`

1. Add `int? skip, string? kind`.
   - `skip` must be in `0..10000`. The cap bounds the `OFFSET` work on a ranked full-text query.
   - `kind` must be absent, `incidents` or `evidence`.
   - Invalid values give 400 with `errors["skip"]` or `errors["kind"]`.
   - The existing `q` validation and `take` clamping stay as they are (3.7).
2. Append the tiebreak `i.id` and `e.id` to the two `ORDER BY` clauses, and add `OFFSET {skip}`. Both stay interpolated parameters.
3. Add two `COUNT(*)` queries with the same `WHERE` (`project_id = ANY({projectIds}) AND search_vector @@ q`). Both counts run on every request.
   - When `kind = incidents`, skip the evidence row query, return `Evidence = []` and keep `EvidenceTotal`. `kind = evidence` works the same way the other way round.
   - Scalar `SqlQuery<int>` needs the column alias `AS "Value"`. The snake_case convention may rename it, so the alias needs a test.
4. Extend the record as `SearchResponse(string Query, IReadOnlyList<IncidentHit> Incidents, IReadOnlyList<EvidenceHit> Evidence, int IncidentTotal, int EvidenceTotal)`. Fields are only added. The empty-projects early return passes `0, 0`.

#### Web: shared pieces

1. **shadcn primitives**: run `npx shadcn@latest add table pagination` in `apps/web`.
   - The command adds `components/ui/table.tsx` and `components/ui/pagination.tsx`.
   - Decline any prompt to overwrite `button.tsx` or `card.tsx`. Afterwards, `git diff -- apps/web/src/components/ui/button.tsx apps/web/src/components/ui/card.tsx` must be empty.
   - `pagination.tsx` imports `buttonVariants` and `Button` from the customised `button.tsx`, which already exports both and has the `icon` and `icon-sm` sizes.
   - Restyle both files in the same commit, before any page uses them, per "Visual design rules":
     - `TableHead`: `h-8 px-3 text-xs font-medium text-muted-foreground`, no background, no `uppercase` or `tracking-*`.
     - `TableRow`: `border-b border-border last:border-b-0`, hover tint only when the row links somewhere, no `data-[state=selected]` fill.
     - `TableCell`: `h-9 px-3 text-[13px]`.
     - `Table` wrapper: no shadow; the panel border and radius come from the list's container.
     - `PaginationPrevious`/`PaginationNext`: icon-only ghost `icon-sm` buttons with `aria-label="Previous page"`/`"Next page"` and no visible text.
   - `apps/web/src/components/states.tsx`: add the optional `rowClassName` prop to `LoadingBlock`, defaulting to the current `h-12 w-full rounded-md`, so existing callers are unchanged. No other change to that file.
2. **`apps/web/src/lib/api.ts`**:
   - Move the fetch and error handling into an internal `request(path, init): Promise<Response>`.
   - `api<T>` keeps its exact behaviour on top of `request`.
   - Add `apiPage<T>(path): Promise<{ total: number; items: T[] }>`. It reads `X-Total-Count` and falls back to `items.length` if the header is missing.
3. **`apps/web/src/lib/use-api.ts`**: add an optional third argument `options?: { fetcher?: (path: string) => Promise<T>; keepPrevious?: boolean }`.
   - `fetcher` defaults to `api`.
   - With `keepPrevious`, the last settled data for any path stays visible while the next request is in flight, and `loading` is true. Without it, behaviour is exactly as today, so other screens are unaffected.
   - Errors are never carried over, and responses for an older key are still dropped.
   - List views render the kept rows with `aria-busy="true"` and reduced opacity. Pagination buttons therefore stay mounted and keep keyboard focus.
4. **`apps/web/src/lib/use-debounced-value.ts`** (new): `useDebouncedValue<T>(value: T, delayMs = 300): T`.
5. **`apps/web/src/lib/use-list-params.ts`** (new): `useListParams<K extends string>(config: { sortKeys: readonly K[]; defaultSort: K; defaultDir: Record<K, "asc" | "desc">; pageSizes?: readonly number[]; defaultPageSize?: number })`.
   - Reads `useSearchParams()` and returns `{ get(name), sort, dir, page, pageSize, skip, update(patch, { resetPage = true }), sortBy(key), hrefFor(patch) }`.
   - Parsing:
     - An unknown `sort` falls back to the default.
     - A `dir` other than `asc`/`desc` falls back to the key's default.
     - A `page` that is not an integer of 1 or more becomes 1.
     - A `size` not in `pageSizes` (default `[25, 50, 100]`) becomes `defaultPageSize` (default 50).
   - `update` removes empty and default values, removes `page` unless the patch sets it, and calls `router.replace(pathname + "?" + qs, { scroll: false })`. `replace` keeps Back pointing at the page the user came from.
   - `sortBy(key)` toggles the direction when `key` is already the sort key, and otherwise applies the key's default direction.
   - Pages that use the hook render inside `<Suspense>`, as `search/page.tsx` and `incidents/new/page.tsx` already do.
6. **`apps/web/src/components/list-controls.tsx`** (new):
   - **`SortableHeader({ label, sortKey, params, align = "left", className })`**:
     - Renders `TableHead` with `aria-sort="ascending" | "descending"` when it is the active key, and no `aria-sort` otherwise.
     - The header contains a `<button type="button">` styled as header text (no background, border or pill), with the visible label and one lucide icon, `aria-hidden`, `size-3.5`:
       - active key: `ArrowUp` or `ArrowDown`, always visible, and the label in `text-foreground`;
       - inactive key: `ChevronsUpDown` in `text-muted-foreground`, revealed only on hover or `focus-visible` of the button; its slot keeps its width.
     - `align="right"` right-aligns the button and puts the icon before the label, for numeric and date columns. `className` carries the mobile `hidden sm:table-cell`.
     - The button is keyboard operable with Enter and Space and has the existing focus ring classes.
   - **`ListPagination({ total, params, itemCount })`**: the footer strip of the table panel, rendered inside the panel after the table (`h-10 border-t px-3 text-xs text-muted-foreground`, `flex items-center justify-between`).
     - Left: the range text "a–b of total" in a `role="status"`/`aria-live="polite"` element, with `tabular-nums`. For example, "51–100 of 312".
     - Right: a 32px Part B `Select` with `aria-label="Rows per page"` (no null item; `value={String(pageSize)}`, `onValueChange` calls `update({ size })`) (25, 50, 100; hidden below `sm`), then the restyled shadcn `Pagination` with only `PaginationPrevious` and `PaginationNext` as icon buttons. They are Next `Link`s with `hrefFor({ page })`, `replace` and `scroll={false}`. At the first or last page the matching button renders disabled (`aria-disabled`, no href).
     - No numbered page links, ellipses, centred layout or "Page X of Y" text. This supersedes the earlier page-links plan (see "Visual design rules").
     - With one page, both buttons render disabled and the range text still shows (2.19).
   - **`LoadMoreFooter({ countText, hasMore, onLoadMore, loading, doneText? })`**: the same footer strip for load-more lists. Left: `countText` in a `role="status"` element, which callers build as "x of total" (or "N events loaded" for the audit card, whose API returns no total). Right: a ghost `Load more` button while `hasMore`, disabled with `aria-busy` while loading. When everything is loaded it shows `doneText` if given ("Start of the audit trail."). Used by waiting approvals, proposed actions, the audit card and both search sections, so their count and button look the same everywhere.
   - **`EmptyPage({ firstPageHref })`**: `EmptyBlock` titled "This page is empty", with "There are fewer results than this link expects." and an action "Go to the first page" (2.8).

These four components and two hooks are the whole shared surface. No generic data-table, column config or fetch layer is added.

#### Web: incidents list

**File**: `apps/web/src/app/(app)/incidents/page.tsx`

1. Wrap the page body in `<Suspense>` and read every filter from `useListParams`. The keys are `q`, `status`, `severity`, `projectId`, `serviceId`, `sort`, `dir`, `page` and `size`. The sort keys are `title`, `severity`, `status`, `project` and `createdAt`, with default `createdAt desc`.
2. The search input keeps `aria-label="Search incidents"` and its local text state. The initial text comes from `q`. `useDebouncedValue(text, 300)` writes `q` to the URL when it differs. The request path is built from the URL only, so one request goes out per settled value.
3. The filter selects keep their labels. Changing the project clears `serviceId`. Every filter change resets the page. "Clear filters" also clears the local text and keeps the sort and page size.
4. The API path adds `sort` and `dir` only when they are not the default, and `skip`/`take` from the page state. `useApi(path, "", { keepPrevious: true })`.
5. The `<ul>` with `IncidentRow` and its decorative "Severity and status" header strip becomes a shadcn `Table` with `aria-label="Incidents"` inside one table panel (`overflow-x-auto` as fallback only), with `ListPagination` as the panel's footer strip. Rows are `h-10` because the project cell has a second muted line. The columns are:
   - `Title` (sortable, left): the `Link` to `/incidents/{id}`, truncated on one line, then `OriginBadge` outside the link. Kept on mobile.
   - `Project` (sortable, left): the project name, with the service name muted below. `hidden sm:table-cell`.
   - `Severity` (sortable, left): `SeverityBadge`. Kept on mobile.
   - `Status` (sortable, left): `StatusBadge`. Kept on mobile.
   - `Created` (sortable, right-aligned, `tabular-nums`): `<time>`. `hidden sm:table-cell`.
   - The filter toolbar above the panel keeps its current controls, all 32px, with "Clear filters" only when a filter or search text is set (already the case).
6. States:
   - `LoadingBlock` with `rowClassName="h-10 rounded-sm"` inside the panel under the header row when there is no data yet.
   - `ErrorBlock` with retry.
   - With `total === 0`, the existing two empty states (filtered and none).
   - With `total > 0` and no items, `EmptyPage`.
   - Otherwise the table and `ListPagination`.

   The header `extra` count keeps `data.total`. `IncidentRow` stays for the project detail page.

#### Web: approvals

**File**: `apps/web/src/app/(app)/approvals/page.tsx`

1. **"Waiting for approval"**: `apiPage` on `/approvals?status=Pending&take=25`, keeping `ApprovalItem` cards and decision controls (3.10).
   - The title uses the header total: "Waiting for approval (N)".
   - `LoadMoreFooter` under the cards shows "x of N" and a "Load more" button that fetches `skip=x` and appends, deduplicated by id.
   - A decision resets the section to the first page.
2. **"Recently decided"**: keep the `Section` with `aria-label="Recently decided"`. It becomes a `Table` with `aria-label="Decided actions"` on `/approvals?decided=true` with URL state (`sort`, `dir`, `page`, `size`). The sort keys are `requestedAt` (default desc), `decidedAt` and `status`. The columns are:
   - Action (left): kept on mobile. Below `sm` the action text links to the incident, because the Incident column hides.
   - Incident (left): a `Link` with the incident title, which keeps the smoke-test link. `hidden sm:table-cell`.
   - `Status` (sortable, left): the existing small status badge, using the same `statusText` map, exported from `components/approvals.tsx`. Kept on mobile.
   - Origin (left): `OriginBadge`. Kept on mobile.
   - `Requested` (sortable, right-aligned, `tabular-nums`). `hidden sm:table-cell`.
   - `Decided` (sortable, right-aligned, `tabular-nums`). `hidden sm:table-cell`.
   - Result (left): `executionResult`, truncated on one line, plus an external link when present. `hidden sm:table-cell`.

   `ListPagination` is the panel's footer strip. The payload preview stays on the incident's Proposed actions tab.

**File**: `apps/web/src/components/approvals.tsx` (`IncidentApprovals`)

3. Use `apiPage` with take 50 and keep `<ul aria-label="Proposed actions">`. When `items.length < total`, `LoadMoreFooter` shows "x of total" and a "Load more" button that appends with `skip`, deduplicated by id. Proposing or deciding resets to the first page.

#### Web: audit trail

**File**: `apps/web/src/components/audit-card.tsx`

1. The first page comes from `useApi` as today. Older pages are kept in local state.
2. "Load older events" calls `api(`/projects/${id}/audit?beforeId=${smallestId}`)`, merges the results by `id` in a `Map` (newest first), and shows its own inline error with retry.
3. A page with fewer than 100 entries, or an empty page, sets `reachedStart`. The button is then hidden and the card shows "Start of the audit trail." Both the button and that text sit in `LoadMoreFooter` (`doneText`); the audit API returns no total, so the left side shows "N events loaded". The page size of 100 is a constant documented in the component, matching `Audit.cs`.
4. `<ol aria-label="Audit trail">` stays.

#### Web: admin jobs and users

**File**: `apps/web/src/app/(app)/settings/operations/page.tsx`

1. Move the state to `useListParams`, with `status` (default `DeadLettered`) plus `sort`, `dir`, `page` and `size`. The sort keys are `updatedAt` (default desc), `createdAt`, `status` and `attempts`.
2. The `Job status` select (the Part B `Select`) keeps its label and default, and adds an "All states" item (value `All`, a normal item, not a null item, so the default stays `DeadLettered`).
3. The `<ul aria-label="Jobs">` becomes a `Table` with `aria-label="Jobs"` in one table panel. Rows are `h-10`. The columns are:
   - Incident (left): a link with the `lastError` below it as one muted, monospace, truncated line (`text-xs`, full text in `title`), not a boxed `<pre>` block. Kept on mobile.
   - Project (left). `hidden sm:table-cell`.
   - `State` (sortable, left): the job state rendered the same way the operations page renders it today; no new colour coding. Kept on mobile.
   - `Attempts` (sortable, right-aligned, `tabular-nums`). `hidden sm:table-cell`.
   - `Created` (sortable, right-aligned, `tabular-nums`). `hidden sm:table-cell`.
   - `Updated` (sortable, right-aligned, `tabular-nums`). `hidden sm:table-cell`.
   - Retry action (right-aligned last column, ghost `sm` button). Kept on mobile.

   `ListPagination` is the panel's footer strip and uses `jobs.data.total`. The `Job status` select stays in a 32px toolbar row above the panel.

**File**: `apps/web/src/app/(app)/settings/page.tsx` (`UsersCard`)

4. Use `apiPage` on `/users?take&skip&sort&dir`, with URL state on `/settings`, which has no other list. The sort keys are `email` (default asc), `name`, `role` and `createdAt`.
5. The `Table` has `aria-label="Users"` in one table panel. The columns are:
   - `Name` (sortable, left). Kept on mobile; below `sm` the email shows as a muted second line in this cell (`sm:hidden`), so the row grows to `h-10` only on mobile.
   - `Email` (sortable, left). `hidden sm:table-cell`.
   - `Role` (sortable, left): plain text "Administrator" or "User", no badge colour. Kept on mobile.
   - Origin (left): `OriginBadge`. Kept on mobile.
   - `Created` (sortable, right-aligned, `tabular-nums`). `hidden sm:table-cell`.

   `ListPagination` is the panel's footer strip. Creating a user reloads the current page.

#### Web: projects and project detail

**File**: `apps/web/src/app/(app)/projects/page.tsx`

1. Add an `Input` labelled `Filter projects by name`, debounced into `q`, and a Part B `Select` with `aria-label="Sort projects"`. The sort options are Name A–Z (`name asc`), Name Z–A, Newest (`createdAt desc`, the default) and Oldest.
2. Both values are in the URL through `useListParams`. Filtering (case-insensitive substring on `name`) and sorting run in the browser over the existing `/projects` response, which is already complete and unpaged.
3. A filter with no matches shows `EmptyBlock` "No projects match this name" with a clear action. The card grid, links and `OriginBadge` stay; the projects list is not a table, so only the toolbar, copy and state rules apply to it. The filter input and sort select share one 32px toolbar row.

**File**: `apps/web/src/app/(app)/projects/[id]/page.tsx`

4. Give the "Recent incidents" `Section` a `description` of "10 of 42 incidents" from `incidents.data.total`, and an `action` link "View all incidents" to `/incidents?projectId={id}`. Both show whenever the project has incidents.

#### Web: search

**File**: `apps/web/src/app/(app)/search/page.tsx`

1. The `SearchResponse` interface gains `incidentTotal` and `evidenceTotal`.
2. The section titles become "Incidents (20 of 57)". Each section ends in a `LoadMoreFooter` with a "Load more incidents" or "Load more evidence" button while `shown < total`. The button calls `/search?q=…&kind=incidents&skip=shown` and appends, deduplicated by id.
3. `Results` stays keyed by `q`, so a new query resets everything. `q` is still read from the URL.

#### Types

`Approval`, `AdminUser` and `IncidentList` already exist in `apps/web/src/lib/types.ts`, and `types.ts` has uncommitted dashboard changes. New types (`Page<T>`, `SortDir`, `ListParams`) therefore go in `lib/use-list-params.ts` and `lib/api.ts`. `types.ts` is not edited.

#### Working-tree constraints

- `IncidentEndpoints.cs` changes only inside the `GET /` handler. The new sort code lives in `IncidentListSort.cs`.
- New API tests go in a new `services/api/HauntOps.Tests/ListViewTests.cs`, not in `AuthAndIsolationTests.cs`.
- No change to `page.tsx` (home), `home-widgets.tsx`, `home-charts.tsx`, `ui/chart.tsx`, `use-reduced-motion.ts`, `types.ts`, `package.json` dependencies or `docs/versions.md`. The shadcn `table` and `pagination` components add no npm packages, because Base UI and lucide are already dependencies. This note covers Part A only. Part B (after task 1) adds `react-day-picker` to `package.json`, records it in `docs/versions.md`, and applies the icon rule in `home-widgets.tsx` and the home `page.tsx`; see "Working-tree dependency" under Part B.
- Before committing, the maintainer should commit or set aside the in-progress dashboard work so that each commit holds one task. The two can be staged separately by file, except for `IncidentEndpoints.cs`, where the hunks are in different handlers.

#### E2E selector updates required by 2.3 and 2.15

- `apps/web/e2e/smoke.spec.ts`: `page.getByRole("main").getByRole("listitem").getByRole("link", { name: /Checkout returns HTTP 500/ })` becomes a row locator `page.getByRole("main").getByRole("row").filter({ hasText: "Checkout returns HTTP 500" })`. It asserts the row's link is visible and the row contains "DEMO DATA". The `Search incidents` label, `Create incident` link and every other step stay.
- `apps/web/e2e/setup.spec.ts`: both `page.getByRole("list", { name: "Users" })` assertions become `page.getByRole("table", { name: "Users" })`. The `Job status` select still shows `DeadLettered`, asserted as described under Part B below.

These are the only Part A e2e edits. They follow from replacing the lists with tables. Requirement 3.8 names the label, filter selects and link, and those are unchanged.

#### Part B: e2e interaction updates required by 2.20 and 2.22

Native `selectOption`, `fill` on `datetime-local` and `toHaveValue` on a select no longer apply. Names stay the same (3.12); only the interaction changes. Two helpers go in a new `apps/web/e2e/controls.ts`, imported by `smoke.spec.ts`, `setup.spec.ts`, `lists.spec.ts` and `lists-visual.spec.ts`:

```ts
/** Opens a Select by its trigger and picks the option with this exact name. */
export async function choose(page: Page, trigger: Locator, option: string) {
  await trigger.click();
  await page.getByRole("option", { name: option, exact: true }).click();
  await expect(trigger).toContainText(option);
}

/** Sets the incident start time through the calendar popover and the HH:MM field. */
export async function setStartTime(page: Page, isoDate: string, time: string) {
  // Opens the popover, steps "Go to the Previous Month"/"Go to the Next Month" (at most 240 steps)
  // until the month grid's name equals the target month ("January 2026"), clicks the day button
  // whose name contains "January 15th, 2026", then fills "Start time (24-hour, HH:MM)".
}
```

The month-grid and day-button names are react-day-picker's default English labels. B2 confirms them against the installed version before writing the helper. The browser runs in UTC (`playwright.config.ts`), so the stored instant equals today's.

| File:line (today) | Today | Replacement |
|---|---|---|
| `smoke.spec.ts:36` | `getByLabel("Project").selectOption({ label: "Sample e-commerce (DEMO DATA)" })` | `choose(page, page.getByLabel("Project"), "Sample e-commerce (DEMO DATA)")` |
| `smoke.spec.ts:39` | `getByLabel("Severity").selectOption("Critical")` | `choose(page, page.getByLabel("Severity"), "Critical")` (the icon is `aria-hidden`, so the option name is "Critical") |
| `smoke.spec.ts:41` | `getByLabel(/When did it start/).fill("2026-01-15T10:05")` | `setStartTime(page, "2026-01-15", "10:05")` |
| `smoke.spec.ts:150` | `getByLabel("Project").selectOption({ label: "Sample e-commerce (DEMO DATA)" })` | `choose(...)` as line 36 |
| `smoke.spec.ts:152` | `getByLabel(/Affected service/).selectOption({ label: "order-service" })` | `choose(page, page.getByLabel(/Affected service/), "order-service")` |
| `smoke.spec.ts:203` | `getByLabel("Project").selectOption({ label: "Inventory service (DEMO DATA)" })` | `choose(page, page.getByLabel("Project"), "Inventory service (DEMO DATA)")` |
| `smoke.spec.ts:207` | `getByLabel(/When did it start/).fill("2026-02-06T14:30")` | `setStartTime(page, "2026-02-06", "14:30")` |
| `smoke.spec.ts:238` | `getByLabel("Project", { exact: true }).selectOption({ label: "Inventory service (DEMO DATA)" })` | `choose(page, page.getByLabel("Project", { exact: true }), "Inventory service (DEMO DATA)")` |
| `smoke.spec.ts:280` | `getByLabel("Project").selectOption({ label: "Sample e-commerce (DEMO DATA)" })` | `choose(...)` as line 36 |
| `smoke.spec.ts:343` | `expect(getByLabel("Project")).toHaveValue(/^[0-9a-f-]{36}$/)` | `expect(page).toHaveURL(/projectId=[0-9a-f-]{36}/)`; the preselection comes from that query value |
| `smoke.spec.ts:344` | `expect(getByLabel("Project").locator("option:checked")).toHaveText(name)` | `expect(page.getByRole("combobox", { name: "Project" })).toHaveText(name)` |
| `setup.spec.ts:72` | `expect(getByLabel("Job status")).toHaveValue("DeadLettered")` | `expect(page.getByRole("combobox", { name: "Job status" })).toContainText("DeadLettered")` |

Unchanged lines that touch Part B controls: `smoke.spec.ts:272` (`actions.getByText("Exactly what will be sent").click()`) clicks the collapsible trigger's text and still opens it; `actions.locator("pre")` still finds the preview. Add one assertion after the click: `expect(actions.getByRole("button", { name: "Exactly what will be sent" })).toHaveAttribute("aria-expanded", "true")`. Every `getByRole("button", { name })` in both specs ("Create incident", "Resolve incident", "Reopen", "Investigate", "Approve and send", "Save", "Test connection", "Disconnect", "Create token", "Revoke", "I have copied it", "Next", "Create project", "Create an ingestion token", "Skip for now", "Add", "Create user", "Change password", "Create administrator", "Sign in", "Explore the demo", "Search", "Manage widgets", "Show all", "Download Markdown") keeps matching, because icons are `aria-hidden`.

Part A's planned interactions use the same helper: `lists.spec.ts` chooses `Rows per page` 100 with `choose(page, page.getByRole("combobox", { name: "Rows per page" }), "100")`, and the projects test uses `choose` on "Sort projects".

## Testing Strategy

### Validation Approach

Tests run in two phases. First, run new tests against the unfixed code to show the bug and confirm the root causes (no `sort`, no total, clamping instead of 400, no tiebreak). Then run the same tests against the fix, together with preservation tests that record today's default responses. The API tests use the existing `PostgresFixture` (Testcontainers PostgreSQL) and `CreateSignedInClientAsync`. Data that needs exact timestamps or ties is inserted through `fixture.CreateDbContext()`. The web tests use Playwright against the demo profile, as `smoke.spec.ts` does.

### Exploratory Bug Condition Checking

**Goal**: Show counterexamples before the fix, and confirm or refute the root cause analysis. If the analysis is refuted, re-hypothesise.

**Test Plan**: Add `ListViewTests.cs` with the cases below and run them on the unfixed API. Each case should fail for the reason given.

**Test Cases**:
1. **Severity sort ignored**: insert Low, Critical, Medium and High incidents and call `?sort=severity&dir=desc`. The order comes back newest first, not Critical, High, Medium, Low (will fail on unfixed code).
2. **Approvals truncated**: insert 105 approvals and call `GET /approvals`. The response has 100 items, no `X-Total-Count`, and `?skip=100` still returns the first 100 (will fail on unfixed code).
3. **Bad input accepted**: `?sort=bogus`, `?dir=up`, `?skip=-1` and `?take=500` on `/incidents` return 200 (will fail on unfixed code).
4. **Jobs and search have no total or offset**: 120 dead-lettered jobs give 100 items with no `total`. Search with 25 matching incidents gives 20 hits with no `incidentTotal` (will fail on unfixed code).
5. **Ties across pages (edge case)**: 30 incidents inserted with the same `CreatedAt` and `take=25`. Pages 1 and 2 may overlap or skip a record (may fail on unfixed code, because PostgreSQL does not guarantee an order for ties).

**Expected Counterexamples**:
- The `sort` parameter has no effect, totals are missing, invalid input returns 200, and equal timestamps paginate unstably.
- Possible causes: hard-coded `OrderByDescending`, fixed `Take(n)`, `Math.Clamp` instead of validation, no tiebreak.

### Fix Checking

**Goal**: Verify that for all inputs where the bug condition holds, the fixed endpoint or view produces the expected behaviour.

**Pseudocode:**
```
FOR ALL (dataset, filters, sortKey IN allowList, dir IN {asc, desc}, pageSize IN {1, 7, 25, 100})
    WHERE isBugCondition(X) DO
  seen := []
  FOR skip := 0 STEP pageSize WHILE skip < total DO
    page := F'(filters, sortKey, dir, skip, pageSize)
    ASSERT page.total = |expectedSet(dataset, caller, filters)|
    seen := seen ++ page.items
  END FOR
  ASSERT ids(seen) has no duplicates
  ASSERT ids(seen) = ids(expectedSet)
  ASSERT seen is ordered by (rank(sortKey) in dir, CreatedAt DESC, Id ASC)
END FOR

FOR ALL invalid in {sort ∉ allowList, dir ∉ {asc,desc}, skip < 0, take ∉ 1..100} DO
  r := F'(invalid)
  ASSERT r.status = 400 AND r.contentType = "application/problem+json" AND r.errors has key(invalid)
END FOR
```

### Preservation Checking

**Goal**: Verify that for all inputs where the bug condition does not hold, the fixed endpoint produces the same result as the original.

**Pseudocode:**
```
FOR ALL request WHERE NOT isBugCondition(request) DO
  -- e.g. no new parameters, data set no larger than the default page, distinct CreatedAt
  ASSERT bodyShape(F(request)) = bodyShape(F'(request))
  ASSERT ids(F(request)) = ids(F'(request))       -- same items, same order
  ASSERT itemFields(F(request)) = itemFields(F'(request))
END FOR
```

**Testing Approach**: Property-based testing is recommended for preservation checking because:
- It generates many test cases automatically across the input domain.
- It catches edge cases that manual unit tests might miss.
- It gives strong evidence that behaviour is unchanged for all non-buggy inputs.

The test project has no property-testing library. The design uses seeded random generation in xUnit (`[Theory]` with `MemberData` over fixed seeds, `new Random(seed)`) to avoid a new dependency. A failing case prints its seed so it can be reproduced. Adding FsCheck later is possible but not required.

**Test Plan**: Record each unfixed endpoint's default response shape (field names and order of ids for a dataset with distinct timestamps) as expected values in the test. Then assert that the fixed endpoints match.

**Test Cases**:
1. **Incidents default**: `/incidents`, `/incidents?take=10` and `/incidents?projectId=&severity=&q=` return `{ total, items }`, take 50 or 10, created descending. `take=100` still works. The existing `Incident_filters_and_search_work_and_escape_wildcards` test still passes.
2. **Approvals, jobs, users and search defaults**: the bodies are still an array of up to 100, `{ counts, items }` (plus `total`) with `DeadLettered` and up to 100 items, all users ordered by email, and `{ query, incidents, evidence }` (plus totals) with 20 hits.
3. **Audit unchanged**: `beforeId` paging returns the same ids before and after the fix, and non-owners still get 403.
4. **Approve and reject unchanged**: the existing `ApprovalTests` pass, and audit and event entries still have the same actor, timestamp, payload and result.
5. **Admin-only**: a non-admin gets 403 from `/admin/jobs` and `/users` with every new parameter combination. The existing `OperationsTests` and `AccountTests` still pass.

### Unit Tests

- `ListQuery.TryParse`:
  - Each invalid parameter alone and together returns one problem with every error key.
  - `sort` is case-insensitive.
  - `dir` falls back to the option's default.
  - With `take` absent, `defaultTake` applies, and `null` means unlimited for users.
  - Job `status` rejects `"3"` and unknown names, and accepts `All` and every enum name.
  - Search `kind` and `skip` bounds.
- Severity and status rank expressions translate to SQL and order Critical, High, Medium, Low (desc) and Open, Investigating, Resolved (asc). These run against PostgreSQL in the fixture, because the translation is the risk.
- Cross-project isolation, one test per changed endpoint that returns project data: `/incidents` with `sort`/`dir`/`skip`/`take`, `/approvals` with `decided`/`sort`/`skip`, `/incidents/{id}/approvals` with `skip`/`take` (404 for another user's incident), `/search` with `kind`/`skip` (totals count only the caller's records), and `/projects/{id}/audit?beforeId=` (404 for a non-member).
- Empty pages: `skip` past the end returns `items = []` with the correct total, not an error.

### Property-Based Tests

- **Paging partition and order** (Property 1, seeded): generate 20 to 60 incidents per seed in the caller's two projects, with deliberate ties (shared `CreatedAt`, repeated severities and statuses, repeated titles of lowercase letters and digits only, so PostgreSQL collation and ordinal comparison agree). Generate a foreign user's incidents too. For every incident sort key, both directions and page sizes {1, 7, 25}, walk all pages and assert partition, order and a constant total. Repeat for approvals (`requestedAt`, `decidedAt`, `status`), admin jobs (`updatedAt`, `createdAt`, `status`, `attempts`, with `status=All`) and users (`email`, `name`, `role`, `createdAt`).
- **Scoping under random parameters** (Property 3): for random filter, sort, direction, skip and take, no returned id and no counted record belongs to the foreign user's project, and `origin` survives on every item.
- **Validation** (Property 4): random strings outside each allow-list (generated, excluding valid names) and random integers outside the ranges always give 400 with the matching error key.
- **Preservation of defaults** (Property 2): for random datasets with distinct timestamps no larger than the default page, the default request returns the same ids in the same order as a reference query that mirrors the original code (`OrderByDescending(CreatedAt).Take(50)`).

### Integration Tests

- New `apps/web/e2e/lists.spec.ts` (demo profile):
  - **Setup**: sign in with the demo login and create 30 incidents through `request.post("/api/v1/incidents")` with a unique run tag in the title ("(test data)"). Open `/incidents?q=<tag>&size=25`.
  - **Paging**: assert the range text "1–25 of 30", click the `Next page` button, and assert the URL contains `page=2` and the range text reads "26–30 of 30". Assert the footer has no numbered page links (`getByRole("link", { name: /^\d+$/ })` count is 0).
  - **Sorting**: activate the `Severity` header with the keyboard (focus, Enter). Assert `aria-sort="descending"`, then `ascending` after a second Enter, and `sort=severity` in the URL with `page` removed. Every row still shows DEMO DATA.
  - **URL restore**: reload, and the state and rows are the same. Open the first incident, go Back, and the URL and rows are the same.
  - **Debounce**: count `/api/v1/incidents` requests while typing 10 characters with `pressSequentially`. At most 2 requests go out after the last keystroke settles.
  - **Stale link**: `/incidents?q=<tag>&page=99` shows "This page is empty" with a working "Go to the first page" link.
  - **Page size**: choosing `Rows per page` 100 sets `size=100` and removes `page`.
- **Visual checks (every list view)**: `apps/web/e2e/lists-visual.spec.ts` (demo profile) opens each list view (`/incidents`, `/approvals`, an incident's Proposed actions tab, a project's audit card, `/settings/operations`, `/settings`, `/projects`, a project detail page, `/search?q=checkout`) and saves screenshots to `test-results/` in three variants: light at 1280px, dark at 1280px (add the `dark` class to `<html>` with `page.addInitScript`), and light at 390px. The screenshots are reviewed by hand against "Visual design rules" during implementation and are not committed as golden images, because the demo data contains timestamps. The same spec asserts the rules that can be checked mechanically:
  - at 390px, `document.documentElement.scrollWidth <= 390` on each table view (no horizontal scroll), and the hidden columns (Project and Created for incidents) are not visible while Title, Severity and Status are;
  - header cells have `text-transform: none` and computed height 32px; body rows are 36–40px;
  - no element in the table panel has a `box-shadow` other than `none`, and body rows have no background colour at rest;
  - the inactive sort icon is hidden until the header button is hovered or focused;
  - each `OriginBadge` DEMO DATA label is visible at 390px;
  - while a page loads with throttled network, the table shows skeleton rows, not a spinner (`[role=status][aria-label=Loading]` inside the panel);
  - the Part B "no browser-default controls" check on every page it visits (see "Part B: Controls and icons testing").
- **Approvals**: the existing smoke test still finds the decided approval in the "Recently decided" region. A new test checks the `Status` header sort and that the range text appears.
- **Admin**: `setup.spec.ts` (fresh install) still reaches Operations with `Job status` = `DeadLettered` and finds the teammate in the `Users` table.
- **Projects**: typing in `Filter projects by name` narrows the demo projects. The `q` and `sort` values survive a reload. The project detail page shows "View all incidents", which opens `/incidents?projectId=<id>` with the project filter selected.
- **Search**: with the demo data, the incidents section title shows "(n of total)". The load-more path is covered by the API tests, because the demo set is below one page.
- **Audit card**: the demo data has fewer than 100 audit events, so the e2e test checks the "Start of the audit trail." state only. The "Load older events" append and dedupe path is covered by the API `beforeId` paging test and needs one manual check on a project with more than 100 events. No web unit test runner exists, and adding one is out of scope.
- Run the full existing suites: `dotnet test services/api/HauntOps.Tests`, `npm run lint` and `npm run build` in `apps/web` (the build checks the `Suspense` requirement for `useSearchParams`), and `npx playwright test` in `apps/web` against the demo Compose stack.

### Part B: Controls and icons testing

Part B has no API change, so its tests are Playwright tests plus a static check. They run in the B1 to B4 commits, before Part A's table work.

**Exploratory bug condition checking (on unfixed code)**:
1. **Native controls present**: a `noBrowserDefaults(page)` assertion (below) on `/incidents`, `/incidents/new`, an incident's Properties panel and `/settings/operations` fails, reporting `select` counts of 4, 3, 2 and 1 and one `input[type=datetime-local]` (will fail on unfixed code).
2. **Disclosure**: on an incident's Proposed actions tab with one proposed action, `details` count is 1 (will fail on unfixed code).
3. **Icons missing**: the icon check below lists, for example, "Reject", "Disconnect", "Revoke" and "Remove" as buttons with no `svg` (will fail on unfixed code).

**Regression check, `noBrowserDefaults(page)`** in `e2e/controls.ts`, called by `lists-visual.spec.ts` on every page it opens. Add to its page list the non-list pages that hold replaced controls: `/incidents/new` (with the Project chosen, so the service select renders, and with the date popover open once), an incident workspace (Properties panel, and the Proposed actions tab with the disclosure expanded), `/integrations`, project detail (members card), `/login`.

```ts
export async function noBrowserDefaults(page: Page) {
  await expect(page.locator("select")).toHaveCount(0);
  await expect(page.locator("input[type=datetime-local], input[type=date], input[type=time]")).toHaveCount(0);
  await expect(page.locator("details, summary")).toHaveCount(0);
}
```

Base UI's hidden form input is an `<input>`, not a `<select>`, so it does not trip the check.

**Icon check** in the same spec, per visited page: every `[data-slot=button]` and every `a` whose class list comes from `buttonVariants` (identified with a `data-slot="button"` attribute that B4 adds to those links) either contains one `svg[aria-hidden=true]` or has its accessible name in the text-only list; every such element with no visible text has an `aria-label`. Stroke width is read from the `svg` `stroke-width` attribute and must be `1.75`.

**Static check**: `grep -rn "native-select\|datetime-local\|<details\|<select" apps/web/src` returns nothing, and `npm run lint` and `npm run build` pass (the build type-checks the `Select` value types).

**Fix checking (Property 6, 7)**:
- `choose` works for every replaced select: the trigger has role `combobox` and the old name, the popup opens under the trigger (popup top ≥ trigger bottom), the selected option has `aria-selected="true"` and a visible check icon, and the trigger is 32px high.
- Severity and status: each option in "Filter by severity", "Filter by status", "Severity" (new incident) and "Severity" (properties) contains one `svg`, and the trigger contains the same icon after a choice.
- Keyboard: focus "Filter by status", press Enter, ArrowDown to "Open", Enter; the popup closes, the trigger reads "Open", focus returns to the trigger. Escape closes without a change.
- Start time: `setStartTime` then Clear empties both parts; a date with no time shows "Enter the time as HH:MM, for example 14:30." and no request is sent (`page.waitForRequest` times out); `1430` normalises to `14:30` on blur.
- Disclosure: the trigger toggles `aria-expanded`, and the chevron's computed transform changes when open.
- Quick search: the computed `-webkit-appearance` of `::-webkit-search-cancel-button` is `none` (read through `getComputedStyle(el, "::-webkit-search-cancel-button")`).

**Preservation checking (Property 8)**: record the requests the unfixed controls send, then assert the fixed controls send the same.
- For each filter on `/incidents`, every option including the "All"/"Any" item: capture the `/api/v1/incidents` request URL with `page.waitForRequest` on unfixed code and on fixed code; the query strings must be equal. This covers the project change clearing `serviceId`.
- New incident: for every severity, with and without a service, with no start time and with a start time: capture the `POST /api/v1/incidents` body; `projectId`, `serviceId`, `severity` and `occurredAt` must equal the unfixed body for the same choices. Run the start-time case with `timezoneId` set to `UTC`, `America/New_York` and `Asia/Kolkata` through `browser.newContext({ timezoneId })` so the local-time handling is checked off UTC.
- Properties panel: choosing each severity and "Not set" sends the same `PATCH` bodies (`{ severity }`, `{ clearService: true }`).
- Members role, integrations project and job status: the same request or the same rendered state as before.
- Validation: an incident with a start time in the future still shows "Start time must not be in the future or more than 10 years ago." under the field, and the date trigger has `aria-invalid="true"`.

**Unit tests**: the HH:MM parser and the local date formatter in `date-time-field.tsx` are pure functions; export them and test them through the Playwright spec by evaluating them in the page (`page.evaluate`), because the web app has no unit test runner and adding one is out of scope. Cases: `"0:00"`, `"9:05"`, `"09:05"`, `"905"`, `"2359"`, `"24:00"` (invalid), `"12:60"` (invalid), `"ab"` (invalid), and a date at local midnight on a daylight-saving change day.

**Property-based tests**: Playwright has no generator library and none is added. The preservation checks above enumerate every option of every replaced select (the domains are small and finite, so enumeration is exhaustive), and the time parser cases run over all 1,440 valid `HH:MM` values plus a fixed list of invalid strings in one `page.evaluate` loop.

**Integration tests**: the full existing `smoke.spec.ts` and `setup.spec.ts` with the Part B interaction updates; `lists-visual.spec.ts` light, dark and 390px screenshots of `/incidents/new` with the select popup open, the calendar popover open and the disclosure expanded, reviewed by hand against the control rules (popup surface matches the account menu's `DropdownMenu`, no browser chrome visible).
