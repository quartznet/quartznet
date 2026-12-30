# Dashboard UI

What `Quartz.Dashboard` is built on, how a page of it is laid out, and what holds that. The stylesheet's own
comments say why each rule of `quartz-dashboard.css` is the way it is; for a page, this document is about its
order and weight.

`AGENTS.md` states each rule here in brief and routes to this document, which holds the full text
and wins where the two differ.

## What it is built on

The dashboard is embedded in other people's applications, so what it brings must not clash with the host's own.

- **No component library and no CSS framework.** The components are hand-built on the `qz-` classes of
  `quartz-dashboard.css`. A library's global styles would meet the host's, and a host that uses another version of
  the same library would have to move to ours: an application resolves one version of a package.
- **Interactive Server rendering only**, no WebAssembly and no Auto. An operator's tool has few users at a time and
  needs its server for every read and every live event, so a client that runs in the browser gains nothing and
  would be a second project to build and package.

## Who may open a page

**Every page derives from `DashboardPage` and starts its markup with the gate**, before the page title:

```razor
@inherits DashboardPage
@if (IsGate)
{
    @Gate
    return;
}
```

An endpoint's policy is asked on a request. A circuit outlives its requests, and its visitor can change, so
`PageAuthorization` asks again whenever the `AuthenticationStateProvider` reports one. In an application's own Blazor
app (`MapQuartzDashboard(blazor)`) the application's router creates the page as a gate: `DashboardPage` runs none of the
page's code in it, and draws the page itself as a second instance while the answer is yes. A page that is no longer the
visitor's ends by being disposed.

- **The policy is the endpoint's, not the option's.** `RequireAuthorization()` and the `FallbackPolicy` protect the
  dashboard as `AuthorizationPolicy` does.
- **A page lets go of what it holds in `Leave()`.** `Dispose()` is the base class's.
- **A page that nothing maps opens only where a policy says so.** Without one it is refused: that the application's
  router knows it does not say who may have it.
- **The dashboard's own `Routes` asks about anyone but the visitor its document was sent to.** That request was
  authorized, by a policy that may have read the `HttpContext`, and the answer holds until the visitor changes.
- **The services ask as well.** `InProcessQuartzApiClient`, `DashboardActionLog.ReadLatest` and `DashboardScript.CopyText`
  do not count on the page being gone. A new service that reads, changes or hands something over does the same, through
  `PageAuthorization.StillAdmits`.
- **What takes an open page's place gets the focus**, on its heading: a refusal, and the page of the next visitor, whose
  `PageHeader` takes it in an application's router. One that a visitor went to does not: nothing was taken from them.
- **What the circuit keeps is one visitor's.** The listing, the selection and the toasts go when another is admitted
  (`PageGate`). A read that writes them afterwards checks that its component is still there.
- **What the browser sends is for the visitor its page is drawn for**, to its end (`DashboardConnection`). An action that
  ends after they have left is entered under their name, and tells the next visitor nothing.
- **Who the visitor is is asked through `PageAuthorization.LookUpVisitor`**, never of the `AuthenticationStateProvider`
  itself. A provider may report whomever it finds each time it is asked, and an open page would answer each report with
  another question.
- **What a page does on its own waits while the browser is gone.** `AutoRefresh` skips its ticks, and a page with a
  stream asks `StillAdmitted` before it shows an event.

The application's layout has neither the scheduler picker nor the toast host of `DashboardLayout`, nor its
`.qz-dashboard` element, so **the gate does their work, not the pages**:

- **It draws `.qz-dashboard.qz-embedded` around all it draws**: the stylesheet's tokens are set there and nowhere else.
  Where the visitor chose no theme, a block of `light-dark()` pairs follows the application's `color-scheme`. A colour
  that changes in the light or the dark theme changes in its pair too. `.qz-embedded` takes back the height of the
  window. Inside a `.qz-dashboard` that the application draws itself it sets only the one column that keeps a wide
  listing in its card, so any other rule for the element itself takes `:where(:not(.qz-dashboard *))`.
- **It carries the display preferences from the prerender into the circuit**, which may have no request to read the
  cookies from. A circuit that starts on a page of the application has no such prerender: without a WebSocket its
  dashboard pages take the application's theme, whatever the visitor chose, and the server's time zone.
- **It selects the default scheduler** of those the visitor may see, when nothing is selected. An answer for a visitor who
  has changed, or for a gate that is disposed, is dropped. Until a page is drawn for this visitor, it raises no
  `OnSchedulerChanged`: what listens then is the page of the visitor before.
- **A page that shows one scheduler waits for it**: a heading and a spinner (`SchedulersLoading`) stand there while the
  listing is read, then the page, `NoScheduler` where there is none, or an `ErrorAlert` with *Retry* where the listing
  failed. The heading of what follows takes the focus only if the waiting one had it.
- **A page that needs none overrides `NeedsScheduler`** (Schedulers, Action Log). It is drawn at once, and hears of the
  selection through `OnSchedulerChanged`, as under `DashboardLayout`.
- **It draws the one `<ToastHost />`**, above the page. A page or a shared component draws none.

## Page anatomy

**Every page leads with what the visitor came for.** A page added feature by feature ends with its content
under its notes, its tiles and its rare actions: the History listing once started 1,023 px down.

1. **One main content.** A page names one: a listing, a chart, the thing a detail page is about. Its element
   carries `data-qz-main`.
2. **Every settled state has exactly one.** The content, or what stands in for it: an `EmptyState`, an
   `ErrorAlert`, a refusal, a "not found". `EmptyState`, `ErrorAlert`, `CalendarExclusions` and `CalendarEditor`
   take `Main="true"` for that. A loading line carries none: the marker is what says the page has settled.
   A thing that is not there is not an error: a detail page says it with `NotFoundState`, which offers the
   thing's listing and no *Retry*, and an address that names no page gets the router's "Page not found".
   The state is said once, on every detail page: the header and the tab say "Job not found", and the card under
   them says what was looked for.
3. **It starts on the first screen.** At 1440×900 the main content starts within 300 px of the window's top,
   or within 340 px under a `FilterCard` of two rows. Only the page's own controls stand above it.
4. **A notice that stays may push it down.** The budget is measured on the quiet page: the rows of the
   notices listed below are subtracted.
5. **A number is said once.** A figure a chart's header already gives is not a tile as well. A listing's
   figures are one line over it (`qz-figures`, as on History), not a row of tiles.
6. **An optional panel folds where it stands, closed.** History's chart opens under its figures. What the
   visitor opens is a display preference, kept as the theme is: in `localStorage` and in a cookie of the
   same name, which the prerender reads, so the page arrives painted with it and nothing moves afterwards.
   There is no setting that hides elements.

## Actions

- **One primary per view.** The filled button is the action the page's state calls for: *Start* while the
  scheduler is stopped, *Trigger now* on a job. A row's actions are tonal.
- **An action is offered where it applies.** *Pause* or *Resume*, by the state, where the page knows it, and
  *Reset error state* only for a trigger in error. Where the state is not known, both are offered.
- **An action sits on the thing it acts on, once.** A row that is a link has no "View details" beside it.
- **Red is the confirming button's.** On a detail page the destructive action is outlined, never filled. In a
  listing it is an item of the row's menu, and the dialog it opens has the red button.
- **A button that goes hands its focus on.** Where an action takes its own button away (Job Detail's *Pause*
  once every trigger is paused, Trigger Detail's *Reset error state* once it worked), the page focuses the
  button that took its place or stands beside it, else the heading: focus never falls to the page's body.
  Where one element can be both, as a trigger's *Pause* and *Resume* are, it is one element.
- **`MenuButton` holds a row's rare actions**, so a row keeps one line of them. It is a native popover: the
  browser draws it over a table that scrolls inside its card, closes it on Escape and on a click beside it,
  and gives focus back to the button. The stylesheet places it by anchor positioning; a browser without that
  draws it centred. A `MenuItem` that cannot be taken now takes `Refused`, its reason: it is drawn disabled,
  stays in the Tab order, and is not left out, so the list reads the same from row to row. A dialog an item
  opens gives focus back to `MenuButton.Button`: the item is gone with the list by then.

## Shapes

A page is one of three. A new page takes the shape of its kind, built from the same parts.

| Shape | Pages | Layout |
|---|---|---|
| List | Jobs, Triggers, Calendars, Schedulers, History, Agenda, Action Log | `PageHeader`, a `FilterCard`, then the listing: one table, and where it has groups, each a heading row of it (`qz-group-row`) |
| Detail | Job, Trigger, Calendar, Execution | `PageHeader`, the summary line with the key, the actions, then the thing itself, its status before what it is. A job's blocks are one `qz-detail-body`; a trigger's upcoming fires stand beside its properties (`qz-detail-columns`) |
| Monitor | Overview, Currently Executing, Cluster, Timeline, Live Logs | `PageHeader`, what needs attention, then the rest |

**A group's heading row has a header cell for its name**, and cells of their own for its actions and, on
Triggers, the box that selects its rows: a screen reader says the header for every cell of the group, so it
holds no control.

**A column a grouped listing gives up is collapsed, never `display: none`.** A group's row spans every column,
and a cell that spans a column whose cells are `display: none` keeps that column in a fixed layout, empty, at
the key's expense. The steps of both listings show the declarations: no width, no padding,
`visibility: hidden`, and no text height in its cells. `AGroupedListingCollapsesTheColumnsItGivesUp` holds it.

## Notices that stay visible

Each changes how to read what is on screen, so it is drawn whole and is never folded, moved behind a
control or cut:

- The Agenda's fidelity sentence and its "first 1,000 fires" warning.
- The Cluster page's "not clustered" note, and its mixed-versions warning.
- The Overview's sentence for a window onto an attached store, and for a cluster.
- "This node's runs only" (`HistoryScopeNote`) on History and the Timeline.
- "Declared at start-up" (`DeclaredAtStartupNote`) in every editor of a trigger.
- A refusal, and the outcome or the error of an action the visitor took.

## Widths

The dashboard is an operator's desktop tool. A change is checked at 1440, 1280, 1024 and 768 px wide, in
both themes. **Phone widths are not a target**: the stylesheet's phone rules keep a page usable there, and
nothing is designed, measured or reported for them.

**A listing's steps follow its own width**, with a container query, not the window's: an application's sidebar leaves a
page about 410 px of a 768 px window. Check there that names can be read, not only that nothing overflows.

## What holds it

| Guard | Holds |
|---|---|
| `HostBlazorNavigationTest` | In an application's own Blazor app, each page opens for whoever its endpoint admits, and reads nothing for others |
| `VisitorChangeTest`, `DashboardCircuitTest` | An open page goes with its visitor under both routers, and a circuit asks about anyone its document was not sent to |
| `OpeningPolicyServicesTest` | Every read and change of the client asks the policy that opens the dashboard |
| `PageAnatomyTest` | Each of the sixteen pages has one `[data-qz-main]` once it has read, one when its reads fail, and none while it reads |
| `DashboardStylesheetTest.EveryPageDrawsItsTitleWithThePageHeader` | Every page draws its title with `PageHeader` and marks a main content |
| `DashboardStylesheetTest.ThemeTokensPassAA` | Every colour pair a page draws passes WCAG AA in the four theme blocks |
| `DashboardStylesheetTest.AControlAndACodeNeverDrawInTheBrowsersOwnFace` | The two zero-specificity rules that give a bare `button`, `input` or `code` the dashboard's fonts |
| `MenuButtonTest` | The markup the browser opens, closes and returns focus from, and a refused item |
| A page's own bunit test | What precedes the main content in document order |
| `quartz-ui-verifier` | Where `[data-qz-main]` starts in a real browser. bunit sees order, not pixels |
