# Bugfix Requirements Document

## Introduction

HauntOps list views do not behave like a data tool. Records beyond the first page cannot be reached, lists are silently truncated, columns cannot be sorted, and filter state is lost on reload or back navigation. The incidents list has the highest impact: with more than 50 matching incidents the UI shows "N incidents, latest 50 shown" and the remaining incidents cannot be opened from the list. The approvals list, the project audit trail and the admin jobs list have the same reachability problem. Lower-priority gaps exist on the admin users list, the projects list, the project detail recent incidents panel and the search page.

The fix must keep project scoping and cross-project isolation, DEMO DATA labels, and the loading, empty and error states of every view. Existing Playwright e2e selectors (for example the "Search incidents" label, the filter select labels and the "Create incident" link) must keep working.

Priority order: incidents list (sections X.1 to X.9), then approvals and audit paging (X.10 to X.13), then admin jobs (X.14), then the lower-priority items (X.15 to X.19).

Added maintainer feedback: "Keep icons wherever it's matching, e.g. icon on button. Dropdown list should not be browser default, so no more browser default controls." Clauses 1.20 to 1.26, 2.20 to 2.26 and 3.12 to 3.17 cover it. This controls-and-icons work is committed separately from sorting and pagination, and it lands before the list-view table work, because the table pages need the new select for filters, "Rows per page", "Sort projects" and the admin jobs "All states" option.

## Bug Analysis

### Current Behavior (Defect)

**Incidents list**

1.1 WHEN more incidents match the current filters than fit on one page (more than 50 by default) THEN the system shows only the newest 50 with the text "latest 50 shown" and offers no control to reach the remaining incidents

1.2 WHEN the user wants to order incidents by title, severity, status, project or created time THEN the system offers no sort control, and `GET /api/v1/incidents` accepts no sort parameter and always orders by created time descending

1.3 WHEN the incidents list renders THEN the system displays a list of rows with a single decorative header ("Severity and status") instead of a table with one header per column, so screen readers get no column structure and no sort state

1.4 WHEN the user sets search text, status, severity, project or service filters and then reloads the page, navigates back to the list, or shares the link THEN the system discards the filters because they are held only in component state

1.5 WHEN the user types in the "Search incidents" input THEN the system sends a request to the API on every keystroke

1.6 WHEN the user wants more or fewer incidents per page THEN the system offers no page-size choice

1.7 WHEN `GET /api/v1/incidents` receives an unknown sort field, an unknown sort direction, a negative skip or a take outside the allowed range THEN the system has no defined validation behaviour for sort input (sort is not supported at all)

1.8 WHEN a filter or sort changes while the user is past the first page THEN the system has no page concept, so there is no defined reset to the first page

1.9 WHEN the incidents list is sorted by a column with equal values across rows THEN the system has no secondary ordering defined, so page boundaries would not be stable once paging and sorting exist

**Approvals and audit**

1.10 WHEN a user has access to more than 100 approvals THEN `GET /api/v1/approvals` silently returns only 100, returns no total, and the approvals view offers no paging, so older approvals cannot be reached and the user is not told the list is truncated

1.11 WHEN the user wants to order approvals (for example by requested time or status) THEN the system offers no sort control and the API accepts no sort parameter

1.12 WHEN an incident has more than 50 approvals THEN the per-incident approvals list silently returns only 50 with no indication of truncation and no way to reach the rest

1.13 WHEN a project audit trail has more than 100 events THEN the audit card shows only the newest 100 and never requests older pages, even though `GET /api/v1/projects/{id}/audit` supports keyset paging through `beforeId`

**Admin jobs**

1.14 WHEN the installation has more than 100 jobs THEN the admin jobs list silently returns only 100, returns no total, and offers no paging or sort

**Lower-priority lists**

1.15 WHEN an administrator views the users list THEN the system returns and renders all users with no paging and no sort control

1.16 WHEN the user views the projects list THEN the system renders a card grid with no sort and no search, so finding a project by name requires scanning every card

1.17 WHEN a project has more than 10 incidents THEN the project detail recent incidents panel shows 10 and offers no "view all" link to the incidents list filtered to that project

1.18 WHEN more search results exist than the returned page (default 20, maximum 50) THEN the search page offers no "load more" or paging control and does not state that more results exist

1.19 WHEN any of the affected lists is truncated to a page THEN the system does not consistently show the total count and the visible range (for example "1–50 of 312")

**Controls and icons**

1.20 WHEN the user opens any dropdown in the app (the incidents filters for project, service, status and severity; the new-incident project, affected service and severity fields; the incident properties severity and affected service fields; the member role field; the integrations project picker; the operations job status filter) THEN the system shows the browser's native select popup (`NativeSelect` in `components/native-select.tsx` wraps a native `<select>`), whose font, highlight colour, check mark and positioning differ by browser and operating system and do not match the app's dropdown menus

1.21 WHEN the user picks a severity or an incident status from a dropdown THEN the options are plain text, without the icons that `SeverityBadge` and `StatusBadge` show for the same values

1.22 WHEN the user sets "When did it start? (optional, your local time)" on the new incident form THEN the system shows the browser's `datetime-local` control, whose segments, date format and calendar popup are browser chrome and differ by browser and locale

1.23 WHEN the user expands "Exactly what will be sent" on a proposed action THEN the system uses a native `<details>`/`<summary>` disclosure with a text "›" character as its chevron

1.24 WHEN the user looks at buttons and button-styled links THEN only a few carry an icon ("Create incident", "Create project", "New incident", "Download Markdown", "Manage widgets"), most are text only, including destructive actions such as Remove, Revoke, Disconnect and Reject, and the existing icons use mixed stroke widths and spacing

1.25 WHEN the quick search box in the top bar contains text THEN the browser draws its own clear (×) button, because the field is a native `type="search"` input with no styling for that part

1.26 WHEN a change reintroduces a native select, a `datetime-local` input or a `<details>` element THEN nothing in the test suite detects it

### Expected Behavior (Correct)

**Incidents list**

2.1 WHEN more incidents match the current filters than fit on one page THEN the system SHALL show the total count and the visible range as range text (for example "51–100 of 312") and SHALL provide previous and next pagination controls that, together with the `page` URL parameter, reach every page so that every matching incident is reachable

2.2 WHEN the user activates a sortable column header (title, severity, status, project, created) THEN the system SHALL request that ordering from `GET /api/v1/incidents` through validated sort and direction parameters, SHALL render the results in that order, and SHALL toggle direction when the same header is activated again; the default SHALL remain created time descending

2.3 WHEN the incidents list renders THEN the system SHALL display a semantic table with one header cell per column, SHALL mark the sorted column header with `aria-sort` ("ascending" or "descending") and a visible sort indicator, and SHALL make sortable headers keyboard operable

2.4 WHEN the user changes search text, status, severity, project, service, sort, direction, page or page size THEN the system SHALL store that state in the URL query string, and WHEN the page is loaded, reloaded or reached by back navigation THEN the system SHALL restore the filters, sort and page from the URL

2.5 WHEN the user types in the "Search incidents" input THEN the system SHALL debounce the request (about 300 ms after the last keystroke) and SHALL NOT display results from an older request after a newer one has been issued

2.6 WHEN the user picks a page size from the offered choices (for example 25, 50, 100, all within the API maximum of 100) THEN the system SHALL request that page size, SHALL keep it in the URL, and SHALL return to the first page

2.7 WHEN `GET /api/v1/incidents` receives an unknown sort field, an unknown direction, a negative skip or a take outside 1–100 THEN the system SHALL reject the request with a 400 problem-details response naming the invalid parameter

2.8 WHEN a filter, sort or page size changes THEN the system SHALL reset to the first page; WHEN the requested page is beyond the last page (for example after records were removed or from a stale link) THEN the system SHALL show the empty-page state with a way to return to the first page instead of an error

2.9 WHEN incidents are sorted by any column THEN the system SHALL apply a deterministic secondary ordering (created time, then id) so that no incident appears on two pages or is skipped between pages for an unchanged data set

**Approvals and audit**

2.10 WHEN a user has access to more approvals than fit on one page THEN `GET /api/v1/approvals` SHALL accept validated skip and take parameters, SHALL return the total count of approvals the caller can access, and the approvals view SHALL show the total, the visible range and pagination controls

2.11 WHEN the user activates a sortable approvals column (at least requested time and status) THEN the system SHALL sort through validated API parameters with `aria-sort` and a visible indicator, and SHALL keep sort and page in the URL

2.12 WHEN an incident has more approvals than the per-incident page size THEN the system SHALL show that more exist and SHALL provide a control (paging or "load more") that reaches every approval for that incident

2.13 WHEN a project audit trail has more events than one page THEN the audit card SHALL offer a "Load older events" control that requests the next page with `beforeId`, SHALL append the older events in order without duplicates, and SHALL hide the control and state that the start of the trail is reached when no older events remain

**Admin jobs**

2.14 WHEN the installation has more jobs than fit on one page THEN the admin jobs endpoint SHALL accept validated skip, take and sort parameters, SHALL return a total, and the admin jobs view SHALL show the total, the visible range, pagination controls and sortable columns (at least created time and state); the endpoint SHALL continue to return only operational metadata

**Lower-priority lists**

2.15 WHEN an administrator views the users list THEN the system SHALL render it as a table with sortable columns (at least name or email and role) and SHALL page it once the count exceeds one page

2.16 WHEN the user views the projects list THEN the system SHALL provide a name filter and a sort choice (at least name and created time) that are kept in the URL

2.17 WHEN the project detail recent incidents panel is shown THEN the system SHALL include a "View all incidents" link that opens the incidents list filtered to that project, and SHALL show the project's total incident count

2.18 WHEN more search results exist than are shown THEN the search page SHALL state how many results exist and SHALL provide a "load more" or pagination control that reaches every result within the caller's accessible projects

2.19 WHEN any list view returns fewer records than exist THEN the system SHALL show the total and the visible range and SHALL NOT truncate silently

**Controls and icons**

2.20 WHEN the user opens any dropdown named in 1.20, or the new list-view dropdowns ("Rows per page", "Sort projects" and the admin jobs status filter with its "All states" option) THEN the system SHALL show the app's own select (the shadcn Select on Base UI), styled to the existing control rules: 32px high, 13px text, 6px radius, hairline border, a lucide chevron-down on the trigger, a check icon on the selected option, and a popup that matches the app's dropdown menu; no native `<select>` element SHALL remain in any app page

2.21 WHEN severity or incident status options are shown in a select, and when one of them is the selected value on the trigger THEN the system SHALL show the same icon and icon colour that `SeverityBadge` and `StatusBadge` use for that value

2.22 WHEN the user sets the incident start time THEN the system SHALL offer a date picker (the app's calendar in a popover) and a 24-hour time field in HH:MM format, both styled to the control rules, with a Clear action; the chosen date and time SHALL be interpreted in the user's local time exactly as before, and no `datetime-local` input SHALL remain

2.23 WHEN the user expands or collapses "Exactly what will be sent" THEN the system SHALL use the app's collapsible component with a lucide chevron-right that rotates when open, and SHALL expose the open state to assistive technology (`aria-expanded`)

2.24 WHEN a button or a button-styled link is shown THEN it SHALL carry a lucide icon that matches its action, placed and sized by one documented rule (leading icon, 16px in default-size buttons, stroke width 1.75, hidden from assistive technology), except for a short documented list of text-only buttons; destructive actions (Remove, Leave, Revoke, Disconnect, Disable webhook, Reject) SHALL carry a matching icon too; icon-only buttons SHALL have an `aria-label`; dropdown menu items SHALL have a leading icon where one matches

2.25 WHEN the quick search box contains text THEN the browser's own clear button SHALL NOT be drawn

2.26 WHEN the Playwright visual checks run THEN they SHALL assert that no native `<select>`, no `input[type=datetime-local]` and no `<details>` element is rendered on any app page they visit, so a regression to browser-default controls fails the suite

### Unchanged Behavior (Regression Prevention)

3.1 WHEN any list endpoint is called with or without the new paging and sort parameters THEN the system SHALL CONTINUE TO return only records from projects the caller can access, with total counts computed over that same scoped set, and each new or changed endpoint SHALL have a cross-project isolation test

3.2 WHEN the admin jobs or users endpoints are called by a non-administrator THEN the system SHALL CONTINUE TO deny access, and admin endpoints SHALL CONTINUE TO return no evidence, logs or credentials

3.3 WHEN a listed record is demo, recorded or simulated data THEN the system SHALL CONTINUE TO show its DEMO DATA label in table rows, on every page and in every sort order

3.4 WHEN a list is loading, empty or failed THEN the system SHALL CONTINUE TO show its loading, empty and error states, and filtered-empty results SHALL CONTINUE TO be distinguished from having no records at all

3.5 WHEN `GET /api/v1/incidents` is called with only the existing parameters (q, status, severity, project, service, skip, take) THEN the system SHALL CONTINUE TO apply the same filters, the same default take of 50, the same maximum of 100, the same default order of created time descending, and SHALL CONTINUE TO return the total

3.6 WHEN `GET /api/v1/projects/{id}/audit` is called with or without `beforeId` THEN the system SHALL CONTINUE TO return events newest first in pages of 100 with its current response shape

3.7 WHEN existing clients call the approvals, jobs or search endpoints without the new parameters THEN the system SHALL CONTINUE TO return a valid response with a sensible default page and the existing item fields

3.8 WHEN the Playwright e2e suite (smoke.spec.ts and setup.spec.ts) runs THEN the system SHALL CONTINUE TO expose the "Search incidents" label, the existing filter select labels and the "Create incident" link, and the suite SHALL CONTINUE TO pass

3.9 WHEN the user opens an incident from the list THEN the system SHALL CONTINUE TO navigate to that incident's workspace, and back navigation SHALL return to the list with the same filters, sort and page

3.10 WHEN the user acts on an approval (approve or reject) from the approvals view THEN the system SHALL CONTINUE TO record the approval with actor, timestamp, payload and result exactly as today

3.11 WHEN the search page receives a query in the URL THEN the system SHALL CONTINUE TO read it from the URL and return results scoped to the caller's accessible projects

**Controls and icons**

3.12 WHEN a replaced control or an icon-bearing button is located by its label or role THEN the system SHALL CONTINUE TO expose the same accessible name as before ("Filter by project", "Filter by service", "Filter by status", "Filter by severity", "Project", "Affected service (optional)", "Severity", "Affected service", "Role", "Job status", "When did it start? (optional, your local time)", and every existing button and link name), so `getByLabel` and `getByRole(..., { name })` selectors keep resolving to one element; e2e edits SHALL be limited to the interaction method (`selectOption`, `fill` and `toHaveValue` on native controls), as listed in the design

3.13 WHEN a form or filter built with the new controls is submitted or applied THEN the system SHALL CONTINUE TO send the same values in request bodies and query strings: the same severity, status, role and job status names, the same project and service ids, the same omission or `null` for "All", "Any", "Not sure" and "Not set", the same `occurredAt` instant for the same local date and time, the same service reset when the project changes, and the same `DeadLettered` default for job status

3.14 WHEN the API returns a field error for a replaced control THEN the system SHALL CONTINUE TO show the same message under the same field and SHALL CONTINUE TO mark the control with `aria-invalid`, including "Start time must not be in the future or more than 10 years ago."

3.15 WHEN the user operates the replaced controls with the keyboard THEN the system SHALL CONTINUE TO allow opening, choosing, confirming and dismissing without a pointer, with the existing visible focus ring

3.16 WHEN a proposed action's payload preview is shown THEN the system SHALL CONTINUE TO render it as plain text in a `<pre>` element (it may contain untrusted log text), and project options SHALL CONTINUE TO show the project name as stored, including "(DEMO DATA)" for demo projects

3.17 WHEN a button is busy or disabled THEN the system SHALL CONTINUE TO show the same busy text ("Creating…", "Saving…", "Retrying…" and so on) and the same disabled state, and no spinner SHALL replace the icon
