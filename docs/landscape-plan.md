# Analyzing a folder of solutions (a system landscape): plan

Date: 2026-11-24. Status: done (see **Iterations**; what is left is in TODO.md). The owner took the four proposals in **Decisions**.
A mock of the website was generated outside the repository before the work started (see **Mock**).

## Goal

`floorplan analyze C:\Projects\` where `C:\Projects` holds a folder per system, each with its solution:

```
C:\Projects\SystemA\SystemA.sln
C:\Projects\SystemB\SystemB.sln
C:\Projects\SystemC\SystemC.sln
```

Every solution is analyzed as `floorplan analyze SystemA.sln` would analyze it, and on top of that Floorplan
derives one C4 model of the whole landscape: the systems, how they talk to each other (System A sends HTTP
requests to System B's `/orders/{id}`, System B sends messages to the queue System C consumes), the people who use
them, and the external systems they share. The website opens on that landscape. A **Solutions** menu lists the
solutions, and each one opens today's site for that solution (Overview, Projects, Namespaces, Flow, Architecture,
Entry points, Exit points, Diagnostics), with a way back.

As everywhere in Floorplan, the landscape is derived, not configured: a link between two systems is shown because
the code of one sends what the code of the other receives, and each link keeps the exit point and the entry point
it was derived from. Configuration by hand stays optional (see **Matching**, step 2).

Not goals: deployment diagrams, analyzing repositories that are not on disk, and languages Floorplan does not
read today.

## How it works today, and what it builds on

- `Discovery.resolve` turns a folder into its single solution (or single F# project). A folder with no solution
  and no project is an error today, so giving that case a meaning breaks nothing.
- `Pipeline.buildModel` turns one loaded solution into an `AnalysisModel`, with its C4 model (`C4.derive`).
  It can run once per solution unchanged. The analysis cache (summaries per assembly and closure) is already
  shared between runs, so package assemblies common to several solutions are summarized once.
- `C4.derive` already links two applications in one solution: a message to a queue another application consumes,
  and an HTTP request to a route exactly one other application has, when the URL's host is a local one or the
  application's name. Orleans grain calls go to the system that delivers them. The landscape matches the same
  kinds of evidence, across solutions instead of within one.
- `WebsiteRenderer` writes one site per model. The landscape site is a new set of pages beside it, and each
  solution keeps the site it has today.

## Design

### 1. Finding the solutions

A folder with a solution or project directly in it keeps today's meaning. A folder with neither is searched for
solutions (`*.sln`, `*.slnx`) in its subfolders:

- Folders named `bin`, `obj`, `node_modules`, `.git`, `.vs`, `artifacts`, and hidden folders are skipped.
- A folder with both `X.sln` and `X.slnx` counts once (the `.slnx`, as `resolve` prefers today).
- The search stops at a folder that has a solution: solutions in its subfolders (a `samples/` or `tools/`
  solution) belong to the same system and are not further systems. They are listed as skipped, and
  `--solutions` names them when wanted.
- New options: `--solutions <names>` and `--exclude-solutions <names>` (comma-separated, like `--include`),
  and the existing `--include`, `--exclude`, `--include-tests`, `--framework`, `--configuration`, `--no-build`
  and `--catalog` apply to every solution.

Each solution found is a **system**, named after its solution file (see **Decisions**).

### 2. Analyzing each solution

One run of `Pipeline.buildModel` per solution, one after the other (memory: a big solution's program is
disposed of before the next one is loaded). The status line shows `Solution 2 of 5: SystemB`. A solution that
fails to load or build doesn't stop the others; it is listed with its errors, and the run fails at the end as
today. Each solution's model is written as soon as it is done (its site, or its JSON), and the landscape keeps
only what it needs: projects, entry points, exit points with their payloads, and the C4 model.

Parallel runs (`--parallel 2`) are a later option, once the memory of a run is measured (done 2026-11-26, see the
Log).

### 3. The landscape model

A new module `Floorplan.Architecture.Landscape`, beside `C4`, derives a `C4Model` from the solutions' models:

- **Systems**: one `SoftwareSystem` per solution (`system:<slug>`), with its containers inside
  (`container:<slug>/<project>`), so the landscape can be shown at two levels: systems, and containers grouped
  in their systems.
- **People and external systems**: those of every solution, merged by the key `C4.derive` already gives them
  (a URL's host, a library's name). An external system two solutions use is one element with links from both,
  so it shows that they share it.
- **Links between systems**: from matching each solution's exit points against the other solutions' entry
  points (next section). A matched exit point is a link to the system that receives it, not to an external
  system.
- **Sources**: every element and link keeps its sources as `<slug>:<id>` (an exit point, an entry point, a
  project in that solution), so the website links each one to the evidence page in that solution's site.

The new types are the landscape's own (`Landscape` = solutions + `C4Model` + diagnostics), and each solution's
`AnalysisModel` stays as it is, so the schema of today's output doesn't change.

### 4. Matching what one system sends to what another receives

In order, the first that applies decides; only exact matches of text the analysis found:

1. **Messages**: a network exit point whose payload is a queue or topic name that another system's network entry
   point receives, through the same library (a different library is a different broker), as within one solution
   today. Also gRPC services, WCF SOAP actions and Orleans grain interfaces, which are already named the same on
   both sides.
2. **A landscape file**, optional: `floorplan.landscape.json` in the analyzed folder maps hosts (and config keys)
   to systems, for hosts that name nothing (`https://10.2.3.4`, `https://api.contoso.com`):
   `{ "hosts": { "api.contoso.com": "SystemB" } }`. A call to a host it maps goes to that system's route, and
   nowhere else.
3. **HTTP with a host that names the system**: an HTTP exit point with a literal URL whose path matches one of
   another system's routes (a route parameter matches any segment: `/orders/17` and `/orders/{id}`; a segment
   only known at run time matches only a parameter), and whose host names that system or one of its
   applications (`systemb`, `system-b`, `systemb-api.internal`, compared without case, dashes and dots).
4. **HTTP to a route only one system has**: the same, when the host names nothing known, the caller's own
   system doesn't have the route, exactly one other system has it, and the route is specific (not `/`, not
   `/health`, not made only of parameters). Shown as a *probable* link (dashed, marked "route only"), because
   two deployments can run the same route.
5. **Shared data**: a database (the same server and database name in a connection string) or folder that two
   systems use is one external element both link to, so the integration through it shows. Not a link between the
   systems themselves.

Everything else stays an external system named by its host, as today. HTTP URLs whose host comes from
configuration but whose value Floorplan can't read are the common case in real systems: reading more of the
configuration (TODO 2) makes steps 3 and 4 find more.

### 5. Views

- **Landscape**: every system, the people who use them, and the external systems more than one system uses.
  External systems only one system uses are left out by default (there can be dozens), with a switch to show
  them all.
- **System context, in the landscape**: one system, the systems it talks to (both ways), its people and its
  external systems.
- **Containers across systems**: every container, grouped in a boundary per system, with the links between
  them. This is the view that answers "how does A talk to B": which application, which call, which route or
  queue. It needs the layered layout to draw several boundaries (today it draws one around the scope's parts).
- From any system, its own site's Architecture page goes on to its containers, components and code.

Layout reuses `C4.laidOut` (made internal to the assembly). The Structurizr DSL export gets a landscape
workspace: every system with its containers, and a `systemLandscape` view.

### 6. Output

```
floorplan-out/
  index.html, app.css, app.js     the landscape site
  data.js                         the landscape model (small: no solution's details)
  workspace.dsl, workspace.json   the landscape as a Structurizr workspace
  solutions/
    systema/                      SystemA's site, as today's run writes it
      index.html, data.js, ...
    systemb/
    ...
```

- One site per solution keeps each `data.js` as large as it is today, and pages load only the solution opened.
- `--format json` writes `landscape.json` and `solutions/<slug>/floorplan.json`.
- `--single-file` writes one file for the landscape, with every solution's data in it, when the total is small
  enough. Otherwise it fails and says to use the folder output (decided when measured).

### 7. Website

- The landscape site's menu: **Solutions** (a table: system, solution path, applications, projects, entry
  points, exit points, links in and out, errors), **Landscape** (the views above, with the Architecture page's
  navigation: sidebar, level switcher, Up, find, details), **Interactions** (every link between systems as a
  table: from system, application and member, to system, application and handler, what (route, queue), how,
  how it was matched, each with links to the evidence in both solutions' sites), **Diagnostics** (per solution).
- Each solution's site gets, when it is part of a landscape, a **Solutions** item first in its menu and the
  landscape's name in its title, linking back. Its Architecture page shows another system of the landscape as
  that system (linking to its site), not as an external system named by host.
- Solution sites stay usable alone (opened from their folder, or copied elsewhere).

## Iterations

Each iteration is a branch of its own, ends with every test green, and is merged on its own, as in
docs/c4-plan.md.

| # | Iteration | Branch | Status |
|---|---|---|---|
| 1 | Find the solutions in a folder, analyze each one into `solutions/<slug>/`, write a landscape index listing them | `claude/landscape-discovery` | done |
| 2 | The landscape model: systems, shared externals, links by messages and by HTTP (a naming host, the landscape file, route only); JSON and `describe` goldens | `claude/landscape-model` | done |
| 3 | Landscape views and their layout (boundaries per system), Structurizr landscape workspace | `claude/landscape-views` | done |
| 4 | The landscape site: Solutions, Landscape, Interactions, Diagnostics; back links and cross links in solution sites | `claude/landscape-website` | done |
| 5 | More matching: shared databases and folders (the landscape file and route-only links came with iteration 2) | `claude/landscape-matching`, `claude/landscape-shared-databases` | done |
| 6 | Documentation, TODO, review on the demo projects (each solution's C4 model knowing the other systems came with iteration 4) | `claude/landscape-docs` | done |

Tests: a new fixture folder `tests/fixtures/Landscape/` with three small solutions made to talk to each other:
HTTP to a host that names the system, HTTP by route only, a queue, a shared database, and one call that matches
nothing. The existing `tests/fixtures/` folder is itself a folder of six solutions, and serves as the test that
unrelated solutions give no links.

## Decisions

The owner took every proposal (2026-11-24):

1. **A solution is a system** (it is what gets built and deployed together). When a top-level folder has several
   solutions, they are several systems; the Solutions page shows each one's path, so those of one folder stand
   together.
2. **Probable links (route only) are shown, dashed**, and marked "route only".
3. **The landscape file** (`floorplan.landscape.json`) is read, and optional.
4. **Solutions inside a solution's folder** (samples, tools) are skipped unless named with `--solutions`, as
   described in **Finding the solutions**.

## Mock

`landscape-mock/index.html` at the repository root (listed in `.gitignore`, not committed) is the website as
`floorplan analyze tests\fixtures` could write it. The six fixture folders are a folder of solutions like the
one in **Goal**.

- `solutions/<slug>/`: each solution's site is today's real output, with one addition: a **◂ Solutions** link
  and a solution switcher before the menu (the switcher keeps the page you are on).
- The landscape pages (**Solutions**, **Landscape**, **Interactions**, **Diagnostics**) are drawn by a copy of
  today's `app.js` with the landscape added (marked `MOCK`). The Landscape is the Architecture page: level 1 is
  every system; opening a system shows its containers inside a boundary, with the containers of other systems
  it talks to outside it; opening a container goes to that solution's site.
- The landscape's data came from a prototype of **Matching** (steps 1 to 4) run on the six analysis models,
  laid out by `C4.laidOut` itself. The scripts are in `landscape-mock/_prototype/` (`build.py` derives the
  landscape, `layout.fsx` lays it out, `site.py` writes the site).

What the prototype found on the fixtures:

- **Route-only matching needs limits.** At first it matched gRPC's catch-all route
  (`/{unimplementedService}/{unimplementedMethod}`) and matched `/products/{id}` to `/Products/Details/{id?}`.
  A route made only of parameters now matches nothing, and a segment the caller only knows at run time (`{…}`)
  matches only a route parameter. One probable link is left: `CSharp.Clients` calls `/products`, which only
  `Routing.Conventional` has.
- **Common routes are ambiguous.** `GET /api/orders` is in four of the six solutions, so route-only matching
  rightly finds nothing for it. That is why steps 2 and 3 (the landscape file, a host that names the system)
  matter. With a sample landscape file mapping `api.example.org` to Routing, three calls from CSharp and
  Effects go to Routing.
- **Generic external systems aren't shared.** The file system, the operating system, "a database" or "HTTP
  services whose address is not known" are each system's own. Merged, they connected every system to every
  other. Only named externals (a host, a library) are merged.
- **An exit point doesn't record its HTTP method.** A call to `/orders/{id}` matches a route that takes
  DELETE, GET, PATCH and PUT. The Interactions table shows the methods the route accepts. Recording the method
  where the call names it (`GetAsync`, `DeleteAsync`) belongs in iteration 2.

## Log

- 2026-11-24: plan written, mock generated from a prototype of the matching on the six fixture solutions.
  No product code yet.
- 2026-11-24, iteration 1: `Discovery.findSolutions` and `isFolderOfSolutions`; `Pipeline.runLandscape` analyzes
  each solution in turn (a solution that fails is listed with why, and the run fails at the end) and writes
  `solutions/<slug>/` and the landscape (`Landscape` in Floorplan.Model, derived by
  `Floorplan.Architecture.Landscape`). The landscape's site is the same `app.js`, which shows the landscape's own
  pages when `window.FLOORPLAN_LANDSCAPE` is set; a solution's site in a landscape gets `FLOORPLAN_LANDSCAPE_LINK`
  and shows the way back and a solution switcher (moved here from iteration 4, as the index is no use without
  it). The Interactions page is in place, empty until iteration 2. `--single-file` with a folder is refused for
  now: one file holding every solution's data was not measured. New fixture `tests/fixtures/Landscape/` (Orders,
  Billing, Shipping, and `Billing/samples/Billing.Samples.slnx` as a nested solution). Analyzing
  `tests/fixtures` (nine solutions now) takes about 3 minutes without the cache.
- 2026-11-24, iteration 2: `Landscape.derive` builds the landscape's C4 model (systems, their containers, people
  and external systems; a host's or library's element shared, the file system, the network or "a database" each
  system's own) and matches calls between systems with steps 1 to 4 of **Matching** at once: the prototype had
  shown the four belong together (the landscape file and route-only matching only make sense beside the other
  two). The HTTP method of a call is taken from the member it calls when that names one (`GetStringAsync`,
  `PutAsync`), and a route that does not take it is no match; an interface the solution declares (Refit's) names
  none. A matched exit point's relationship to the external system goes, and an external system nothing reaches any
  more is left out. Golden `landscape.txt`: on the fixture, one link of each kind. The six older fixture solutions
  give one link, by route only (CSharp.Clients calls `/products`, which only Routing.Conventional has).
- 2026-11-24, iteration 3: the landscape's views. `context` (every system, and the people and external systems
  more than one of them uses), `context-all` (every external system too), `containers` (every container, in a
  boundary per system) and `containers:<slug>` (a system's containers, with the containers of other systems and
  the external systems they talk to); all of scope `landscape` but the last. The view of every container is laid
  out in two steps: each system becomes a box sized for its containers (rows of at most three), the boxes and the
  elements around them go through the layered layout, and the relationships are drawn straight between the
  boxes, so the boundaries never overlap. The others use `C4.laidOut`, now internal to the assembly. The website's
  Architecture page shows them when the data is a landscape: level 1 is "Landscape", level 2 a system's
  containers (or every system's), a container opens its solution's site at its components, a system's details
  link to its site, and a relationship matched by route only is dashed and labelled "probable: route only". The
  Structurizr export writes `systemLandscape` views and tags probable relationships ("Probable", dashed); the view
  of every container is left out of it (Structurizr has no view of several systems' containers). A system's own
  external systems are named with it in the landscape ("File system (Billing)").
- 2026-11-24, iteration 4: most of the website had come with iterations 1 (Solutions, Interactions, the way back)
  and 3 (Landscape). What was left were the cross links: each solution's own C4 model now knows the other systems
  of its landscape (`C4.deriveIn`, given `Landscape.knownOf`): a call another system receives goes to an element
  standing for that system (`external:system:<slug>`, tagged "in the landscape", with what the call does there),
  not to the host it is called at, and an entry point another system calls has that system among its callers.
  In a solution's site, such an element opens the other system's site. The landscape is derived from the models
  as analyzed; only the sites (and `floorplan.json` files) get the models derived again in the landscape.
- 2026-11-24, iteration 5: shared folders. A file exit point's absolute path (a template's up to its first hole)
  gives its folder, a watched folder's entry point the folder itself; a folder more than one system uses is one
  element (`external:folder:<path>`, tagged "shared folder", a Windows path compared in any case), and those uses go
  there instead of to each system's own file system. Relative paths name no folder: each process has its own
  working folder. **Shared databases are not matched yet**: the analysis does not record a connection string
  (`DbConnection.Open` has no payload, and real connection strings come from configuration), so there is nothing
  to compare; a database reached through a named client library is already one element per library. This waits
  for TODO 2 (reading more of the configuration). The fixture's Billing and Shipping now both write to
  `/srv/exchange`.
- 2026-11-24, iteration 6: README and TODO. Review on the owner's two demo projects, put side by side in a
  scratch folder (junctions, nothing committed): the first was analyzed; the second could not be restored here
  (its private package feed is unreachable from this machine), so it was listed as not analyzed with the restore
  error, the landscape was still written, and the run failed at the end, as designed. The two do not call each
  other, and no link was found. Left for later (TODO.md): shared databases after connection strings are read,
  `--single-file` for a folder, solutions analyzed in parallel.
- 2026-11-25, shared databases (after TODO 2 made configuration readable). `DbConnection.Open`, `OpenAsync`,
  `BeginTransaction` and `ChangeDatabase` (and `IDbConnection`'s) now have a payload, role `connection`: the
  connection's `ConnectionString`, or its constructor's argument, so `new NpgsqlConnection(configuration
  .GetConnectionString("Ledger"))` shows the string `appsettings.json` gives. Every payload of that role has its
  secrets replaced by `…` (`Password`, `Pwd`, keys, tokens; `ConnectionString.redact` in Floorplan.Model), so no
  output holds them. A literal connection string names a database by its server (with its port; `tcp:` and SQL
  Server's `,port` read) and database, compared without case; `localhost`, `.`, `(local)`, `(localdb)` name none,
  as each process has its own. A database more than one system connects to is one element
  (`external:database:<server>/<database>`, tagged "shared database", named "ledger on db.internal:5432"); the
  connections go there, and so does every other database use (the commands) of a project whose connections all
  name that one database. The fixture's Billing (from `appsettings.json`) and Shipping (inline, other keys and
  case) share `ledger`. Not read: Entity Framework Core's `UseSqlServer(connectionString)` and the like (a context's
  uses are not tied to its registration), Dapper on a connection it opens itself, `DbDataSource`s and connection
  strings built with a `DbConnectionStringBuilder`. Of the effects a call into a dependency reaches in one
  category, one whose payload says what it does (Dapper's SQL) is shown before one that only says where it goes
  (the connection it opens), as the first full run showed Dapper's calls turned into `IDbConnection::Open`.
- 2026-11-25, Entity Framework Core's databases. Where a context is given its connection string (`UseSqlServer`,
  `UseNpgsql`, `UseSqlite`, `UseMySql`, `UseOracle`, and `AddSqlServer<T>` and the like) is now a database exit
  point with the string as its payload, role `connection`; it is read inside `AddDbContext`'s lambda, from
  `appsettings.json` too. The context's calls are not tied to it (they go through the context's own service
  container, and which context a call is made on is not followed), so a project with no connection of its own
  (the library that holds the context) sends its database uses to the shared database its solution's
  connections all name. The fixture's Orders now has Orders.Data, whose `SaveChanges` reaches `ledger` through
  the context Orders.Api registers with `UseNpgsql`. Left: several contexts on several databases in one solution
  (their calls go to none), and Dapper on a connection it opens itself.
- 2026-11-25, `--single-file` for a folder of solutions. One HTML file holds the landscape and every solution's
  model, each as JSON in a `<script type="application/json">` element ("<" escaped), so only the one shown is
  parsed. The file is the landscape; with `?solution=<slug>` it is that solution's site (a small script picks the
  model and sets `FLOORPLAN_DATA` and `FLOORPLAN_LANDSCAPE_LINK`, or `FLOORPLAN_LANDSCAPE`), and every link
  between the sites (`siteHref` in app.js) stays in the file. No `workspace.dsl`, as with one solution. Measured:
  the fixture's three solutions are 0.3 MB; a real solution's model is 2-4 MB (the admin demo's `data.js` 3.8 MB).
  A file over 64 MB (some twenty real solutions) is refused with its size, to be written as a folder
  (`WebsiteRenderer.singleFileLimit`). `Pipeline.writeLandscape` writes a derived landscape, so tests write it
  without analyzing again.
- 2026-11-25, several Entity Framework Core contexts in one solution. An exit point has a new field, `Context`
  (schema version 4): for a database call through EF Core, the context type it is made on, and for where a
  connection string is given, the context it is given to (`EfContexts.fs` in Floorplan.Analysis: the call's type
  arguments, the context whose `OnConfiguring` makes it, the `AddDbContext<T>` lambda it is in, including a
  cached one, what the call's arguments are made from, through a query an application's method returns, and else
  the one context the type's fields hold). The landscape sends a call to its context's database when the
  context's connection strings all name one shared database, to none when they name another, and only a call
  with no context (or a context given no connection string) falls back to its project's or solution's. The
  fixture's Orders now has a second context, `StockContext`, on a stock database Shipping connects to as well;
  its repository's `First` and `SaveChanges` go there, `OrdersContext`'s to the ledger. Not known: a query
  reached through an interface (`IOrders.All()`).
- 2026-11-26, Dapper on a connection it opens itself. A call into a dependency whose database effects include
  both a command (shown, with its SQL) and the connection's `Open` with a literal connection string now keeps
  that string too, in a new exit point field, `Connection` (schema version 5; secrets replaced, shown on the
  evidence page). Dapper's `Open` of the connection it is given already resolved through Dapper's code to the
  caller's `new NpgsqlConnection("...")`; it was only dropped for the SQL. The landscape counts such a call as a
  connection, so it goes to its own connection's database, whatever else its project connects to. The fixture's
  Shipping, which connects to two databases, gained `Restock`: `SqlMapper.Execute` on a connection to the stock
  database. When the landscape splits a solution's relationship (its database calls) between shared databases,
  each part's technology is that of its own calls, so the ledger link is not labelled Dapper because the stock one
  is. Not read: a plain ADO.NET command on a connection opened elsewhere (`DbCommand.Connection`).
- 2026-11-26, solutions analyzed in parallel. Measured first (Release build, `--no-cache`, peak working set of
  the process): the admin demo 19 s and 561 MB; the Landscape fixture's three solutions 33 s and 841 MB; the
  20-project `CSharp.slnx` alone 97 s and 3.7 GB. So a run's memory is that of its largest solution, and n at once
  can take n times it. `--parallel <n>` (default 1) runs n workers, each taking the next solution from loading to
  its model, so at most n are in memory; loading (the build and MSBuild's evaluation, in this process through
  Ionide.ProjInfo, which is not safe on two threads, and often of projects two solutions share) stays one at a
  time behind a lock. Progress reports carry their solution (`Progress.within`, an `AsyncLocal`). On the whole
  `tests/fixtures` folder (nine solutions): 273 s and 4.2 GB one at a time, 163 s and 7.2 GB with 2, 145 s and
  5.8 GB with 4 (the C# solution is most of the run); every output file identical to the run one at a time.
- 2026-11-29, one process per solution. On the owner's folder of solutions the builds failed: Ionide's `Init.init`
  sets MSBuild's variables (`MSBUILD_EXE_PATH`, `MSBuildSDKsPath`, ...) in the process for the SDK of the
  solution's folder, and they reached the next solution's `dotnet build`, which then built with that SDK; with
  different SDKs pinned in global.json its restore failed, with no error at the default verbosity.
  `SolutionLoader.load` now gives the variables back, and a silent failure is explained by a detailed restore.
  MSBuild itself, though, is loaded into a process once, for the first solution. So each solution is now analyzed
  in a floorplan process of its own (`SolutionProcess`: `dotnet exec floorplan.dll analyze <solution> --format
  json` with the landscape's options), whose model the landscape reads back; its steps are relayed with the
  solution's prefix, and its `error:` message is the solution's failure. The processes still take turns to build
  and load, through a lock file named in `FLOORPLAN_LOAD_LOCK`, as solutions often share projects; `--parallel n`
  waits for n processes at once.
- 2026-11-29, clearer diagrams. The landscape's systems call each other both ways, so layering them by their calls
  stacked them in a column that only fit the screen with unreadable text. The landscape views now stand the systems
  side by side (`C4.laidOutSideBySide`; the containers view's system boxes likewise), in the order of a walk along
  their relationships (`C4.chainOrder`, kept by the new `Layered.Settings.Ordered`), each laid out wider than it is
  drawn so that the label of the line between neighbours fits between them; a line past a system in between arcs
  over the row. On the website, two elements related both ways get one line with an arrowhead at each end, its
  label naming each way (dashed when either way is matched by route only); a label with no room along its line goes
  beside it; Fit keeps the diagram clear of the legend; the Flow page's toolbar keeps to one line; entry points have
  a colour of their own; long names in tables break at their joints.
- 2026-11-29, databases named alike. A solution's own C4 model showed "Database" or the client library
  ("Microsoft.EntityFrameworkCore") where the landscape showed "ledger on db.internal:5432". The matching that
  names a database (a connection's string, a call's Entity Framework Core context, its project's or solution's only
  database) moved from `Landscape.sharedDatabases` to `Databases.named`, which keeps what its caller asks: the
  landscape the databases more than one system uses, a solution's model every database it names. A named database
  is one element in the landscape whichever system names it (its id is not suffixed with the system), and the
  library its calls go through is the relationship's technology.
