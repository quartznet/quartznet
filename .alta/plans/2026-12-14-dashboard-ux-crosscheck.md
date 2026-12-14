---
title: Quartz.Dashboard UX crosscheck against Data Studio's page-anatomy findings
status: in-progress
created: 2026-12-14
summary: Measured in a browser, the dashboard already holds most of what Data Studio had to fix (fonts, contrast, prose, remembered state). Three things do not hold - History's listing starts 1,023 px down, Jobs and Triggers show 3 and 4 rows on a screen, and actions are drawn whatever the state - and this plan fixes those in six small pull requests.
---

# Quartz.Dashboard UX crosscheck

Data Studio's "looks machine made" feedback came down to page order and weight, not styling. The same measurements on Quartz.Dashboard show a dashboard that is **mostly clean**: 13 of 16 pages lead with their content, no text fails contrast in either theme, and there is almost no standing prose. Three findings do apply, and they are the plan: **History** puts tiles and a chart before its listing, **Jobs and Triggers** spend a screen on three or four rows, and **row actions** are drawn twice or drawn when they cannot apply. When the work is done, every page starts its main content on the first screen and a listing shows at least seven rows.

## What the dashboard is today

16 pages, one stylesheet (`quartz-dashboard.css`, 6,729 lines), every page drawn with `PageHeader` and every listing with `FilterCard`. They fall into three of Data Studio's five shapes; there is no workbench and no report.

| Shape | Pages |
|---|---|
| List | Jobs, Triggers, Calendars, Schedulers, History, Agenda, Action Log |
| Detail | Job, Trigger, Calendar, Execution |
| Monitor | Overview, Currently Executing, Cluster, Timeline, Live Logs |

**How it was measured.** `Quartz.Examples.AspNetCore` built into a scratch folder (`--artifacts-path`, nothing written to the repository) and run on `http://127.0.0.1:5187/quartz`; headless Chromium through Playwright at 1440×900 and 390×844, light and dark. Read from the DOM: where the main content starts, the page's height, whole table rows on the first screen, the computed font and the contrast of every text element, sideways scroll, console errors. Screenshots and scripts are in `C:\Users\marko\.alta\scratchpad\2026-12-14-quartz-dashboard-ux-d2938f\` (`shots\`, `scripts\`). The sample is one in-memory scheduler with 10 jobs and 16 triggers: a cluster, an attached store, an agent fleet and an operator with fewer rights were **not** measured.

| Page | Main content starts (px) | Whole rows on first screen | Page height (px) |
|---|---|---|---|
| Currently Executing | 136 | 7 of 7 | 630 |
| Cluster | 172 | 1 of 1 | 219 |
| Calendars | 192 | 8 of 8 | 719 |
| Schedulers | 199 | 1 of 1 | 283 |
| Job / Trigger / Calendar Detail | 228 | | 2,107 / 2,149 / 356 |
| Jobs | 244 (first table 337) | **3 of 10** | 2,362 |
| Execution | 252 | 14 of 14 | 1,540 |
| Timeline | 273 | | 2,181 |
| Triggers | 286 (first table 395) | **4 of 16** | 2,663 |
| Action Log, Live Logs | 287, 293 | | 425, 445 |
| Overview | **442** (Needs attention) | 7 of 7 | 1,904 |
| Agenda | **501** | 5 | 66,536 |
| History | **1,023** | **0 of 25** | 3,263 |

Both themes: 0 console errors, 0 text pairs under 4.5:1, no page that scrolls the document sideways at 390 px.

## The crosscheck

### Section 1: what the analysis found in Data Studio

| Finding | Verdict | Evidence |
|---|---|---|
| Results far below their input | **Applies to History**, partly to Agenda | History: 739 px between the filter card and the listing ([History.razor](src/Quartz.Dashboard/Components/Pages/History.razor#L222): four tiles, the chart, then the table). `shots\history-1440-light.png` shows no row at all. Agenda: 199 px of bar, window line and warning between its filters and its table. Jobs and Triggers: 16 px, fine |
| Standing prose before the content | **Already fine** | Words above the main content: Overview, Jobs, Triggers, Calendars, Executing, Job Detail, Trigger Detail, Execution 0; Timeline 6; Live Logs 8; Cluster 19, a notice; Action Log 23; History 41; Schedulers 42; Agenda 69, of which 26 are a warning that must stay. About 135 `<p>` in 37 components, most of them states and dialogs. Data Studio had 703 |
| Tiles with equal weight | **Applies partly** | Overview: seven tiles, 226 px, before "Needs attention"; two are links ([Dashboard.razor](src/Quartz.Dashboard/Components/Pages/Dashboard.razor#L113)) though all but one have a list to go to. History: its four tiles repeat the chart's own header line (`126 runs · 20.6 % succeeded · 100 failed`) |
| Long pages | **Applies to Jobs and Triggers** | 10 jobs take 2,362 px: each of the six groups is a card with a heading row, an action row and a table head of its own, and a row is 93 px. 16 triggers take 2,663 px at 87 px a row. Job Detail lists the job's triggers at 1,858 px, Trigger Detail its upcoming fires at 988 px |
| One action shown twice; several primaries; danger on buttons that open a dialog | **Applies** | A Jobs row is a link *and* has a "View details" column ([Jobs.razor](src/Quartz.Dashboard/Components/Pages/Jobs.razor#L120)). `Pause` and `Resume` are both drawn whatever the state, and `Reset error state` on a trigger that is not in error: `CanPause`, `CanResume` and `CanReset` ask the operator's rights only. Triggers offers the state filter twice, as buttons and as a select ([Triggers.razor](src/Quartz.Dashboard/Components/Pages/Triggers.razor#L31)). Row `Delete`, `Unschedule` and `Interrupt` are red and open a confirm dialog. Already softened, on purpose: row actions are tonal, the page's destructive action is outlined, and `Start` is primary only while the scheduler is stopped |
| Mobile: sideways scroll, mid-word breaks | **Mostly fine** (and phones are not a target today, see Decisions) | No page scrolls the document at 390 px. The Execution page's table is cut off (content 440 px wide in 324), and the Overview's by 13 px. Keys break after the group's dot first (`<wbr>`), by design; in the Jobs listing a GUID-named job still wraps over three lines at 1440 px (`shots\jobs-1440-light.png`), because six fixed columns take the width from the key |

### Section 2: the D55 rules

| Rule | Verdict | Evidence |
|---|---|---|
| One main content, marked, within 300 px | **13 of 16 pages hold it, unmarked** | No marker exists. Over budget: History 1,023, Agenda 501, Overview 442 |
| Workbench: result within 48 px of its input | **Not relevant** | No page takes an input and produces a result. The nearest, the schedule editor, has its "Next fires" preview directly under its fields |
| Every settled state has one main content | **Applies partly** | `EmptyState` and `ErrorAlert` exist and most pages use them. Nine stand-ins are a bare muted sentence: "Job not found." ([JobDetail.razor](src/Quartz.Dashboard/Components/Pages/JobDetail.razor#L37)), Trigger, Calendar and Execution not found, the router's "page was not found", History's two "unavailable" lines, Agenda's "unavailable", and the Overview's "registered but has not been created" |
| Five page shapes | **Already fine** | Three shapes, held by shared parts: `EveryPageDrawsItsTitleWithThePageHeader` counts the 16 pages |
| Explanations in an About, notes in an InfoHint | **Not needed as a system** | Too little prose to fold. Two candidates only: Schedulers' 42-word description and the Misfires section's 50-word paragraph |
| One primary per view, danger only on the confirm, an action on its thing | **Applies** | As in section 1 |
| No setting that hides elements | **Already fine** | The only settings are time zone and theme. Folds stand where they are: More filters, the chart's data table, the diagnosis' checks, the Timeline's groups |

### Section 6: what the last browser passes caught

| Finding | Verdict | Evidence |
|---|---|---|
| Buttons, inputs and `<code>` in a browser default font | **One gap** | Every button, input and select computes to `system-ui`. A bare `<code>` computes to the browser's `monospace`, in four places (`ExecutionDetail.razor` 197 and 220, `FireInstanceLogDialog.razor` 77, `HistoryScopeNote.razor` 19). There is no base rule: each class sets its own font, so the next bare element falls through |
| Dark theme contrast | **Already fine** | 0 failures on 16 pages; held by `ThemeTokensPassAA` and `BlueTextIsPrimaryText` |
| Mid-word breaks in narrow columns | **Applies to the Jobs key column** | As in section 1; the fix is the column's width, not the wrap rule |
| A flash of remembered state | **Already fine, and done better** | See the next section |
| Long identifiers clipped on a phone | **Applies at 390 px only** | Execution page, `shots\history-a039…-390-light.png` |
| Empty, error and refusal states with no main content | **Applies partly** | The nine bare sentences above |
| Screenshots taken mid-hover or mid-transition | **Not relevant** | The documentation has no dashboard screenshot |

## What Quartz.Dashboard does better

For Data Studio to take back, or at least check against.

- **Remembered state reaches the server.** Each preference is in `localStorage` and in a cookie of the same name, and the prerender reads the cookie: a request with `qz_theme=dark; qz_sidebar_collapsed=1` comes back with `data-theme="dark"` and `qz-sidebar-collapsed` already in the HTML. No head script and no observer; `qz-settling` holds the transitions for the one frame that switches. Data Studio kept its folds out of the cookie and then needed a render-blocking script to hide the flash.
- **The page arrives with its data.** The prerendered Jobs page already holds its six tables, so the first paint is the content, not a loading line.
- **The primary follows the state.** `Start` leads only while the scheduler is stopped; row actions are tonal because "thirty solid blue and thirty solid red buttons" was measured and rejected; the page's destructive action is outlined.
- **Colour is tested for colour-blind readers**, not only for contrast: `TheResultFillsStayApartForColourBlindReaders` simulates protan and deutan vision and measures the distance between the result fills.
- **`FilterCard`**: one filter card on every listing, with quick filters, and a "More filters" fold that opens by itself when one of its filters is applied and counts them, so what narrows a listing is never out of sight.
- **`ErrorAlert` offers Retry only when a retry can change the answer**: a "not found" has none.
- **`LastUpdated` with a stale reason** on every page that reads on a timer.
- **A diagnosis as one line that opens** ("Nothing found that stops this trigger firing. Show the 9 checks"): Data Studio's `FindingRow`, arrived at independently.

## What changes

Order and weight only, as in Data Studio's first three phases; the look stays as it is. No public API changes: the components are not in `PublicApiTest_Quartz.Dashboard.verified.txt`.

### History leads with its listing

```text
today                                         after
 80  Execution History                         80  Execution History
136  ┌ filters ─────────────────────┐         136  ┌ filters ─────────────────────┐
268  └──────────────────────────────┘         268  └──────────────────────────────┘
284  Any job · Any trigger · Node: all …      284  ▸ 126 runs · 20.6 % succeeded · 100 failed ·
321  Statistics read at 20:28:38 · …               longest 20.21 s · all retained
358  [Runs] [Success rate] [Failed] [Longest] 321  ┌ JOB  TRIGGER  NODE  FIRED  …
495  ┌ Runs over time: chart, 459 px ┐             │ 7 whole rows on the first screen
986  Showing 25 row(s) · Total 130 row(s)
1023 ┌ JOB  TRIGGER  NODE  FIRED  …
```

The figures line is the chart's own header, with the longest run added, and it is the summary of a fold that opens the chart where it stands. The four tiles go: three of their numbers are in that line already. The filter summary is drawn only when a filter is applied, and "Statistics read at" moves inside the fold.

### Jobs and Triggers: one table, one line of actions

```text
today, per group: a card, a heading row, an action row, a table head, 93 px rows

after
 JOB                            LAST RUN            LAST SUCCESS   FAILING      ACTIONS
 DEFAULT  ● Normal                                    [Pause group] [Resume group] [Trigger group]
 DEFAULT.Combined Configuration Trigger  ● Failed 20:28:10   —    failing ×6   [Trigger now] [⋯]
 DEFAULT.slowJob                         ● Succeeded 20:28:14  20:28:14        [Trigger now] [⋯]
 XML Job Group  ● Normal                              [Pause group] [Resume group] [Trigger group]
 XML Job Group.XML Job                   ● Failed 20:28:09   —    failing ×21  [Trigger now] [⋯]
```

- A group is a header row of one table, not a card of its own.
- The key is the link; the "View details" column goes (the row stays a link).
- `Pause` or `Resume`, whichever applies, where the page knows the state (Triggers, Trigger Detail). An action that cannot apply is not offered as a live button.
- Rare and destructive actions (`Delete`, `Unschedule`) go in a row's `⋯` menu, a new shared `MenuButton`: the one new part the plan needs (decided in the review). Red then stays on the confirm dialog.
- On Triggers the full State select moves behind "More filters"; the quick-filter buttons stay.

### Details lead with status

Job Detail: Health and Runs come first, then the job's triggers, then the chart, the data map and the override form. The seven configuration rows (four of them `False`) become one compact block after the triggers. Trigger Detail: "Upcoming fires" stands beside the properties table from 1280 px, instead of under its 15 rows.

### Small parts

Two zero-specificity base rules for fonts, the nine bare stand-in sentences drawn with `EmptyState` or `ErrorAlert`, the Overview's tiles as links under "Needs attention", and a marker on each page's main content so that tests and the browser check can name it.

```css
:where(.qz-dashboard) :where(button, input, select, textarea) { font-family: inherit; }
:where(.qz-dashboard) :where(code, kbd, samp, pre) { font-family: var(--qz-font-mono); }
```

## Steps

One pull request each, ranked by what a visitor gains. Each gets its `quartz-reviewer` and `quartz-ui-verifier` pass, as `maintainers/agent-tooling.md` requires for a dashboard change.

**Phase 0: the rule and its guard**

- [x] 1. Write the page-anatomy rule (one main content per settled state, its budget, the three shapes, the notices that stay visible, "phone widths are not a target") in a new `maintainers/dashboard-ui.md`, add its row to the routing table of `AGENTS.md`, and mark each page's main content `data-qz-main` in every settled state.
  - *Acceptance:* all 16 pages carry the marker; no page moves.
  - *Guards:* `EveryPageDrawsItsTitleWithThePageHeader` gains the marker check; the new `PageAnatomyTest` renders each of the 16 pages three ways (read, every read failing, every read pending) and asserts exactly one `[data-qz-main]`, one, and none. `quartz-ui-verifier`'s procedure gains "report the top of `[data-qz-main]` at 1440×900".
  - *Does not:* change any layout, or add a browser test suite.

**Phase 1: the page that fails**

- [x] 2. History: the listing directly under the filters, the figures as one line that opens the chart, the tiles removed. Measured after the change at 1440×900: the listing starts at 328 px (1,023 before) and shows 8 whole rows (0 before); one `[data-qz-main]`, no console error, in both themes and at 1280 and 1024.
  - *Acceptance:* the listing starts at 330 px or less (1,023 today) and shows at least 7 whole rows (0 today) at 1440×900 with no filter applied.
  - *Guards:* in `RunStatisticsChartTest`, beside the History chart's other cases: the marked element is the listing, no `.qz-stat-card` or `.qz-run-chart` is drawn until the chart is opened, each figure is drawn once (the opened chart leaves out its own summary), `#misfires` is still there (the Overview links to it), and the fold is written to and read from the `qz_history_chart` preference.
  - *Does not:* change the chart, the filters, the columns, the Misfires section or the refresh cadence.

**Phase 2: density and actions**

- [x] 3. `MenuButton` and state-aware actions on Trigger Detail and Job Detail: one of `Pause` and `Resume` where the state is known, `Reset error state` only for a trigger in error. As built: the detail pages need no menu (a normal trigger's row is `Pause`, `Edit details`, `Backfill…`, `Duplicate…`, `Unschedule`, five buttons, and the page's destructive action stays outlined), so `MenuButton` and `MenuItem` are built and tested here and first drawn by step 4. A job's page shows both `Pause` and `Resume` while some of its triggers are paused and some are not. The menu is a native popover placed by CSS anchor positioning, with no script.
  - *Acceptance:* Trigger Detail's action row holds at most five buttons for a normal trigger (seven today); a refused or inapplicable menu item is drawn disabled with its reason.
  - *Guards:* `MenuButtonTest` (the markup the browser closes the list and returns focus from, a refused item that stays in the tab order with its reason, the stylesheet's open and closed states), `TriggerDetailPageTest.TheActionsFollowTheTriggersState` and `JobDetailPageTest.PauseAndResumeFollowTheJobsTriggers` per state, `OperatorRolesPagesTest` unchanged in what each role may do.
  - *Does not:* change what any role may do, or any confirm dialog.
- [x] 4. Jobs: one table with group header rows, the key as the link, one line of actions. Measured after the change at 1440×900: 7 whole job rows on the first screen (3 before), the sample's 10 jobs in 1,077 px (2,362 before), the GUID-named key on one line. The row menu opens under its button and over it on the last row, closes on Escape with focus back on the button, and closes when an item is chosen, in both themes; no console error at 1440, 1280, 1024 or 768. No column is hidden at any width any more, so the group's heading can span them all: below 1280 px the two times take a third line, and below 1024 px the table scrolls inside its card.
  - *Acceptance:* at least 7 whole job rows on the first screen (3 today); the sample's 10 jobs fit in 1,200 px (2,362 today); a GUID-named key is one line at 1440 px.
  - *Guards:* `JobsPageTest.TheListingIsOneTableWhoseGroupsAreHeadingRows` and `ARowHasOneButtonAndAMenuAndItsKeyIsTheLink`: one `table` for the listing, a heading row per group that spans every column, no "View details" link, one primary-styled button and no red one in a row, `Pause`, `Resume` and `Delete` in its menu; a dialog an item opens is handed the menu's button; `RowKeyboardTest` still passes (Enter on a control is the control's).
  - *Does not:* change paging, the run-status columns or the group actions' behaviour.
- [x] 5. Triggers: the same table shape, two-line cells, the State select behind "More filters". Measured after the change at 1440×900: 7 whole trigger rows on the first screen (4 before), the sample's 16 triggers in 1,681 px (2,663 before); no console error at 1920, 1600, 1440, 1280, 1024 and 768 or in the dark theme. As built: a row's one button is `Pause` or `Resume` by the trigger's state, one element for both so focus returns to it, and its menu holds `Unschedule`; a column a narrow listing gives up is collapsed to no width instead of `display: none`, which is what lets a group's heading span every column; with a *Last run* column there is no *Previous fire* column at all; *Last run* is wide enough for one line and stays a column down to a 920 px listing (1080 before). Trigger Detail's `Pause` and `Resume` became one button for the same focus reason. No page needed a refused menu item yet: `MenuItem.Refused` is built and tested, and unused.
  - *Acceptance:* at least 7 whole trigger rows on the first screen (4 today); the sample's 16 triggers fit in 1,700 px (2,663 today).
  - *Guards:* `TriggersPageTest`: `TheListingIsOneTableWhoseGroupsAreHeadingRows`, `ARowHasTheButtonItsStateAllowsAndAMenuAndItsKeyIsTheLink`, `ThePausedRowsButtonIsTheOneThatPausedIt`, `AStateTheButtonsDoNotOfferOpensMoreFilters` (one state control outside "More filters", and the fold opens itself for a state the buttons do not offer); selection and the bulk bar unchanged. The column widths at each step are measured in a browser (`scripts\cols.mjs`), as before: bunit has no layout.
  - *Does not:* change selection, bulk actions or the Last run column's content.

**Phase 3: order on the remaining pages**

- [x] 6. Job Detail, Trigger Detail, Overview and Agenda, plus the small parts: the two base font rules, the nine stand-ins as `EmptyState` or `ErrorAlert`, and the Execution page's table inside a `qz-table-scroll` so a narrow window scrolls it instead of cutting it. Measured after the change at 1440×900: Job Detail's Health at 236 px (537 before) and its triggers at 737 px (1,858 before); Trigger Detail's Upcoming fires at 355 px, beside the properties (988 before); the Overview's "Needs attention" at 200 px (442 before) with six of seven tiles a link (Paused Groups has no listing); twelve stand-ins, not nine, drawn as `EmptyState`. **The Agenda misses its number: 416 px on a quiet page (447 before), not 380.** Its selection bar is deliberately always there and sticky, so that ticking the first box moves no row and its buttons do not vanish from under the focus, and four tests hold that; drawing it only once a fire is selected, as the plan said, would have undone an examined decision. What moved is the time zone, from a row under the title to a tag beside it. The remaining rows above the table are the fidelity notice, which stays by rule, the bar and the window line. Whether the bar should give up its permanence is the owner's call.
  - *Acceptance at 1440×900:* Job Detail's Health at 250 px or less (537 today) and its triggers at 760 px or less (1,858 today); Trigger Detail's Upcoming fires at 400 px or less (988 today); the Overview's "Needs attention" at 200 px or less (442 today) with every tile that has a list a link to it (2 of 7 today); the Agenda's table at 380 px or less on a quiet page (447 today), its selection bar drawn once a fire is selected, as on Triggers; no element in the browser's `monospace`.
  - *Guards:* document-order assertions in `JobDetailPageTest`, `TriggerDetailPageTest`, `DashboardPageTest` and `AgendaPageTest`; a `DashboardStylesheetTest` case for the two base rules; each stand-in asserted as the page's one `[data-qz-main]`.
  - *Does not:* reword any notice. The Agenda's fidelity sentence, its "first 1,000 fires" warning, the Cluster's "not clustered" note and the Overview's window and cluster sentences stay visible, whole.

**After step 5: one question back to the owner**

- [x] 7. Report the row heights and rows per screen that steps 4 and 5 reached, and ask whether the plain tables' 41 px rows should go denser. No change is made in this step. Reported with the question in the session's closing answer. Measured at 1440×900 after the review round: Jobs rows 45 to 58 px, 7 of the sample's 10 on the first screen; Triggers rows 64 to 104 px, 7 of 16 (8 at 1920, where the schedule is a column and rows are 51 to 94 px); History rows 60 px, 8 of 25; a group's heading row 45 px. The plain tables are unchanged: key-value tables and the Agenda 41 px, Calendars 53 px, Executing 67 to 85 px.

**The review round, after step 6**

`quartz-reviewer` (Opus) read the whole branch and answered CHANGES NEEDED; `quartz-ui-verifier` (Sonnet) drove the example host and confirmed every measured number. Acted on, in one review commit:

- Focus no longer falls to the page's body when an action takes its own button away: Job Detail's `Pause` and `Resume` hand it to the other, Trigger Detail's `Reset error state` to `Pause`, and to the heading where nothing takes the button's place. Guards: `JobDetailPageTest.FocusGoesOnToTheButtonThatTakesThePlaceOfTheOnePressed`, `TriggerDetailPageTest.AResetThatWorksMovesFocusToPauseBesideIt`.
- Step 6's missing guards: each stand-in asserted as the page's one main content (History, Timeline, Execution, Overview, Agenda; `PageAnatomyTest.AThingThatIsNotThereIsSaidByThePagesOneMainContent` for a job and an execution, the two reads that can answer nothing), and the Agenda's zone in the header before its filters.
- A group's heading row is a header cell with the group's name and state, and a cell beside it with the group's actions; on Triggers the box that selects the group stands in the selection column. `DashboardStylesheetTest.AGroupedListingCollapsesTheColumnsItGivesUp` holds "collapsed, never `display: none`".
- Jobs fits a 768 px window again: *Last success* and *Succeeds within* give way from 768 to 939 px. Triggers fits it too (its floor went from 748 to 648 px, the actions column being narrower now), and *Last run* stays a column down to an 880 px listing, 216 px wide below 1080, so a 1024 px window's rows are 72 to 141 px with most at 83, where every row was 125 to 140.
- Stray comment lines and two misplaced doc comments.

Left as proposed tasks, each older than this branch or larger than it: `h3tv` (an unknown address is an empty 404, and a missing job, trigger or calendar is a red alert with nothing to press), `z8vv` (`history#misfires` does not scroll to the section), `p6wc` (a key that is a link holds the copy button inside the link), `c5cq` (the Timeline's own row menu). Not changed, for the owner: a click on another row that closes a menu also opens that row (the browser's light dismiss); Triggers' menu holds one item, `Unschedule`.

## How it is verified

- [x] `dotnet test --project src/Quartz.Tests.AspNetCore/Quartz.Tests.AspNetCore.csproj` passes after each step, with the new assertions named above. 2,779 tests before step 1, 2,863 after the review round: 2,862 passed, 1 skipped as before, 0 failed.
- [x] After each step `quartz-ui-verifier` reports the step's acceptance numbers at 1440×900, and the page at 1280, 1024 and 768 in both themes, with no console error. As done: each step was measured in a browser by the session itself with the plan's Playwright scripts, and `quartz-ui-verifier` ran once, over the whole branch after step 6, and confirmed the numbers. The widths it found wanting (Triggers at 768 and 1024) were fixed in the review round and measured again.
- [x] After step 6, the measurement of this plan is run again on all 16 pages (`scripts\probe.mjs` and `audit.mjs` in the scratch folder): every main content within its budget, 0 contrast failures, 0 elements in a browser default font. One main content on each of the 16 pages; the Agenda is the one page over its number (416 px, see step 6).
- [x] No notice lost: the reviewer checks each step against the list under step 6. Checked once, over the whole branch: every notice of the list is still drawn, whole.

## Decisions

| Decision | Choice | Why |
|---|---|---|
| Structure or look | Structure in phases 1 to 3; no look phase | Same cause as in Data Studio where it applies; the look is already consistent |
| An `About` and `InfoHint` system | Not built | About 135 paragraphs, most of them states; nothing to fold |
| A `StandingProseTests` baseline | Not added | Nothing to hold down |
| The browser guard | bunit document-order assertions plus `quartz-ui-verifier` with pixel budgets; no Playwright suite in CI | The repository has no browser test today, and order is what regressed in Data Studio, which bunit sees |
| Remembered folds | The History chart's fold through the existing preference pair (`localStorage` and cookie), so the prerender paints it | It is what the dashboard already does, with no flash |
| Screenshot capture tests | Not added | The documentation has no dashboard screenshot |

Decided by the owner in the review (2026-12-14):

| Decision | Choice | Why |
|---|---|---|
| A page-anatomy rule, and where | Yes, in a new `maintainers/dashboard-ui.md` with a row in the routing table of `AGENTS.md` | Until now the dashboard's design rules lived in stylesheet comments and the `quartz-ui-verifier` brief |
| A row's rare and destructive actions | A `⋯` menu, the new `MenuButton` part | Rows lose their 2×2 button block; `Trigger now` and `Pause` or `Resume` stay on the row |
| Red on a row button that only opens a dialog | Gone with the menu: `Delete` and `Unschedule` are menu items, and red is the confirm's. `Interrupt` on Currently Executing stays as it is | It acts on a running job and has no menu to go to |
| Phone widths | Not a target | The `quartz-ui-verifier` brief stays; the Execution page's table gets its scroll wrapper only because it costs one element |
| The look and the brand | Kept: the system typeface, the blue accent, the mark. No brand sheet | The typeface is a written decision ("nothing to download"); a green accent would collide with "succeeded" |
| Row density | Decided after steps 4 and 5 (step 7 asks) | Those steps remove most of the height without touching the 10 px cell padding |
| History's chart by default | Closed, remembered once opened | Not answered in the review, so the recommendation holds; the Overview already shows "Runs, last 24 hours". One default in step 2 if the owner prefers it open |

## Risks

- **Test churn in steps 4 and 5.** The listings' column widths are pinned by a dozen stylesheet tests and long comments. Limit: the columns and their classes stay; the cards and the Details column go.
- **A menu hides an action an operator used daily.** Limit: `Trigger now`, and `Pause` or `Resume`, stay on the row; only `Delete` and `Unschedule` move.
- **Group header rows change what a screen reader hears.** Limit: the header row is a `th scope="rowgroup"` in its own `tbody`, as the Agenda's hour headings already are.
- **Unmeasured modes.** A cluster, an attached store, a fleet and a read-only operator draw notices and columns the sample does not. Limit: step 1's bunit tests cover those states, and the verifier's brief for each step names the mode to start.
- **The 3.x dashboard differs** (its pages keep `@layout DashboardLayout`). This plan is for `main`; nothing here is a fix that must be ported.

## Out of scope

- Copying Data Studio's brand, its `Workbench`, `FactLine`, `StatLinks`, `FindingRow` or `LineDisclosure`: no page here needs them.
- The Agenda's 1,000 rows in one page (66,536 px): a rendering cost, not an order problem, and it says so with its warning.
- A brand sheet, a new typeface or palette, and phone layouts: decided against in the review.
- Rewriting the stylesheet, a density preference, a command palette.
- The Timeline, Calendars, Currently Executing, Cluster, Schedulers, Live Logs and Action Log pages, beyond their marker: they already lead with their content.

<details><summary>Method and raw numbers</summary>

Build: `dotnet build src/Quartz.Examples.AspNetCore/Quartz.Examples.AspNetCore.csproj --artifacts-path <scratch>\artifacts`. Run: the built executable from the project folder with `ASPNETCORE_ENVIRONMENT=Development` and `ASPNETCORE_URLS=http://127.0.0.1:5187`, stopped by PID afterwards. Browser: Playwright 1.65.1 driving `chromium_headless_shell-1243`. The dashboard scrolls inside `.qz-content`, so tops are measured from the window's top with that box unscrolled, and "page height" is that box's `scrollHeight`.

The only console noise was a 404 for `_framework/dotnet-browser-tools/hot-reload-settings.json`, which the Development environment asks for and is not the dashboard's.

"Arial" was computed for checkboxes only, which draw no text. The contrast pass compared each text element's computed colour with its composited background; its only hits were the same checkboxes.

At 390×844: the first table starts at Overview 965, Jobs 547, Triggers 741, History 1,749, Agenda 970, Job Detail 401, Trigger Detail 589, Execution 384. Sideways scroll of the content box: Execution 440 in 324, Overview 337 in 324, none elsewhere.

Row heights at 1440: Jobs 93, Triggers 87, Currently Executing 85, History 70, Calendars 53, Execution 49, the key-value tables and the Agenda 41.

</details>
