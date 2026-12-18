# 03 — Floorplan

**Repo:** `floorplan` (if it already exists, continue in it: read its `PROGRESS.md`, keep existing content, and fold this plan in through an ADR instead of overwriting).
**Read first:** `00-shared-workflow.md`.
**Package:** `Floorplan` (dotnet tool) · **Command:** `floorplan` · **Diff rule prefix:** `FP`
**Integration milestone** (M7) happens in the `agent-gates` repo.

---

## 1. Purpose

Floorplan analyzes a .NET solution (F# first) and produces a **map of the architecture as the code actually implements it**: which modules depend on which, where the code talks to the outside world (HTTP, databases, files, clock, console…), which modules are pure, and where requests enter the system. The map is a versioned JSON model plus a static HTML site to explore it. A `diff` command compares two models, so reviewers and agents see architectural changes a line-by-line diff hides.

**Unique selling point:** an accurate architecture and side-effect map of F# code with **no annotations and no framework assumptions**, delivered as a plain static site. Existing tools show type/namespace dependencies (NDepend: C#-centric, paid) or hand-drawn diagrams that go stale. Nothing answers "where does this code base touch the outside world, and through which modules?" for F#.

**Value:** new team members and agents get a true map before changing anything; reviewers see when a pure module became effectful or a layer boundary was crossed; it supports the F# ideal of a pure core with effects at the edges.

## 2. Requirements carried over from the human (do not change without an ADR)

- Analyzes a whole solution (`.sln`; also `.slnx`, which .NET 10 creates by default).
- Framework-agnostic: detect entry and exit points through the underlying .NET APIs, not Giraffe/Falco/Saturn specifics.
- Supports analyzing projects targeting .NET 8 and .NET 10, designed with future .NET versions in mind.
- Output: a website in plain HTML, CSS and JavaScript with **no framework dependencies**. Other outputs (console, image) possibly later.
- Full C# support is a future phase, but the design must keep it in mind.
- Test projects can be excluded from the analysis.

## 3. Product structure and versions

Three separate concerns, three layers of code:
1. **Extract** — language-specific (F# now, C# later) → language-neutral **code facts**.
2. **Analyze** — pure, language-neutral: facts → **Floorplan model** (graph, effects, purity, entry points).
3. **Present / compare** — HTML viewer and `diff`, which only read the model.

Releases:
- **v0.1** — module graph + viewer.
- **v0.2** — outbound side effects and purity.
- **v0.3** — diff and layer rules (needed by the gate runner).
- **v0.4** — inbound entry points.

## 4. Pre-made decisions

| Topic | Decision |
|---|---|
| Project loading | **Ionide.ProjInfo** (design-time build) to get `FSharpProjectOptions` per project. Solution parsing for `.sln` and `.slnx` via **Microsoft.VisualStudio.SolutionPersistence** (spike: confirm it handles both). |
| Analysis engine | FSharp.Compiler.Service **type-checked** project results; symbol uses via `GetAllUsesOfAllSymbols` (spike for the current API and memory/performance on a 1 000-file solution). |
| Node granularity | **Module** = an F# module, or a type declared directly in a namespace (record, union, class, interface). Nested modules are their own nodes with a `parent`. Functions/members are tracked internally for effect propagation but are not graph nodes in v1. |
| Tests | Test projects excluded by default (detected by `IsTestProject=true` or a reference to `Microsoft.NET.Test.Sdk`); `--include-tests` includes them; `--exclude <glob>` excludes any project by path. |
| Restore | `analyze` requires restored projects. `--restore` runs `dotnet restore` first; otherwise a missing restore produces a clear error. |
| Effects | A JSON **effects catalog** (embedded, extendable via `floorplan.json`) maps .NET API symbols to effect kinds. |
| Model | JSON with `schemaVersion` (semver). Additive changes = minor; breaking = major. Schema published as `schemas/floorplan-model.schema.json`. |
| Viewer | Vanilla JS (ES2020 modules), CSS, SVG. Hand-written layered graph layout. Works offline from `file://`. No CDN, no npm runtime dependencies. Node.js is a **dev-only** dependency for JS unit tests (`node --test`). |
| Config | Optional `floorplan.json` at solution root: excludes, catalog extensions, layer rules. Strict parsing. |

## 5. Trust model

- `analyze` loads projects through design-time MSBuild evaluation, which **executes MSBuild targets from the repository**. That is the same trust as `dotnet build`; the README must say so.
- `render` and `diff` only read JSON; they must never execute anything and must treat every string in the model as hostile (it comes from analyzed code: module names, route strings, file paths).
- HTML output: all text inserted via `textContent`/attribute setters, never `innerHTML` with model data; the embedded model JSON escapes `<`, `>`, `&`, U+2028, U+2029 so `</script>` cannot break out; a Content-Security-Policy meta tag: `default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:`.
- File links in the viewer are repo-relative text (optionally a configured `--source-url` prefix such as a GitHub blob URL); only `https:` prefixes allowed.

## 6. Data model (schema 1.x, grows by milestone)

```json
{
  "schemaVersion": "1.0.0",
  "generator": { "name": "floorplan", "version": "0.1.0" },
  "solution": {
    "path": "MySolution.slnx",
    "projects": [ { "id": "p:Auth", "name": "Auth", "path": "src/Auth/Auth.fsproj",
                    "language": "fsharp", "targetFrameworks": ["net8.0"], "isTest": false } ]
  },
  "modules": [
    { "id": "m:Auth.TokenService", "name": "Auth.TokenService", "kind": "module",
      "project": "p:Auth", "parent": null,
      "location": { "path": "src/Auth/TokenService.fs", "startLine": 1, "endLine": 140 },
      "dependsOn": [ { "target": "m:Auth.Claims", "references": 7 } ],
      "effects": [
        { "kind": "sql", "api": "Microsoft.Data.SqlClient.SqlCommand.ExecuteReaderAsync",
          "direct": false, "via": "m:Infrastructure.Db", "location": { "path": "src/Auth/TokenService.fs", "startLine": 61 } }
      ],
      "purity": "effectful",
      "metrics": { "functions": 12, "lines": 140 } }
  ],
  "entryPoints": [
    { "id": "e:POST /token", "kind": "http", "method": "POST", "route": "/token",
      "handler": { "module": "m:Auth.Handlers", "symbol": "Auth.Handlers.issueToken" },
      "location": { "path": "src/Api/Program.fs", "startLine": 33 },
      "confidence": "high", "detector": "endpoint-routing" }
  ],
  "diagnostics": [ { "level": "warning", "message": "Project X skipped: not restored" } ]
}
```

- `purity`: `pure` (no effects, no unknowns), `logging-only`, `effectful`, `unknown` (calls through abstractions that could not be resolved, and no known effects).
- Effect kinds (v0.2): `http`, `sql`, `database`, `file`, `console`, `clock`, `random`, `environment`, `process`, `network`, `logging`, `threading` (sleep/delay), `other`.
- All ids are deterministic strings; arrays are sorted (by id) so models diff cleanly in git.

### Code facts (internal, language-neutral; the C# extractor will produce the same)

```fsharp
type Decl = { Id: string; Name: string; Kind: DeclKind; Project: string; Parent: string option; Location: Loc }
type Unit = { Id: string; Module: string; Name: string; Location: Loc }        // function or member
type Ref  = { FromUnit: string; ToUnit: string; Location: Loc }                 // call/reference between solution units
type ExternalUse = { FromUnit: string; Api: string; Assembly: string; Location: Loc }
type AbstractCall = { FromUnit: string; Target: string; Location: Loc }        // interface/abstract member or function-typed parameter
type Literal = { FromUnit: string; Value: string; Location: Loc; CallSite: string } // string literals passed to calls (routes)
type Attr = { OnDecl: string; Name: string; Args: string list }
type CodeFacts = { Projects: …; Decls: Decl list; Units: Unit list; Refs: Ref list; ExternalUses: ExternalUse list
                   AbstractCalls: AbstractCall list; Literals: Literal list; Attrs: Attr list }
```

## 7. CLI

```
floorplan <solution> [-o site/]                 analyze + render in one go (default output ./floorplan/)
floorplan analyze <solution> -o floorplan.json  [--include-tests] [--exclude <glob>]... [--restore] [--config floorplan.json]
floorplan render <model.json> -o <dir>          [--source-url https://github.com/u/r/blob/<sha>/]
floorplan diff <old.json> <new.json>            [--format text|json|sarif] [--config floorplan.json]
floorplan schema                                print the model JSON schema
```
Exit codes per 00 §10. `diff` exits 1 when it finds errors (FP-rules at error severity), 0 otherwise.

## 8. Architecture

```
src/Floorplan.Model/            model types, JSON (de)serialization, schema version, schema generation
src/Floorplan.Facts/            CodeFacts types (language-neutral)
src/Floorplan.Extractor.FSharp/ solution/project loading, FCS checking, facts extraction (IO + FCS)
src/Floorplan.Analysis/         pure: facts -> model (graph, catalog matching, propagation, purity, entry points)
src/Floorplan.Diff/             pure: model * model * config -> Finding list (uses SARIF writer; copy the minimal writer from AgentGates.Core or reference the AgentGates.Core package once published — ADR)
src/Floorplan.Render.Html/      site generator; JS/CSS as embedded resources
src/Floorplan.Cli/              Argu commands
web/                            viewer source: index.html, app.js (+ modules), layout.js, style.css
web/test/                       node --test unit tests for layout and model-view functions
tests/Floorplan.*.Tests/        unit tests (no network)
tests/Floorplan.IntegrationTests/  builds fixture solutions (needs NuGet restore; see 00 §11)
tests/fixtures/                 Basic, Effects, MinimalApi, Giraffe, Falco, Saturn, Hosted, Slnx
```

## 9. Effects catalog (v0.2)

`src/Floorplan.Analysis/effects-catalog.json`, entries:
```json
{ "kind": "http", "match": "System.Net.Http.HttpClient.*" }
```
`match` is a full-name pattern on the external symbol (`Namespace.Type.Member`), `*` only at the end. Initial catalog (extend in tests as needed):

- `http`: `System.Net.Http.HttpClient.*`, `System.Net.Http.HttpMessageInvoker.*`, `System.Net.WebRequest.*`
- `sql`: `Microsoft.Data.SqlClient.*`, `System.Data.SqlClient.*`, `Dapper.SqlMapper.*`
- `database`: `System.Data.Common.Db*`, `Npgsql.*`, `Microsoft.EntityFrameworkCore.DbContext.SaveChanges*`, `Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.*Async`
- `file`: `System.IO.File.*`, `System.IO.Directory.*`, `System.IO.FileStream.*`, `System.IO.FileInfo.*`, `System.IO.StreamReader..ctor`, `System.IO.StreamWriter..ctor`
- `console`: `System.Console.*`, `Microsoft.FSharp.Core.ExtraTopLevelOperators.PrintFormatLine*`, `…PrintFormat*` (printf/printfn)
- `clock`: `System.DateTime.get_Now`, `System.DateTime.get_UtcNow`, `System.DateTime.get_Today`, `System.DateTimeOffset.get_Now`, `System.DateTimeOffset.get_UtcNow`, `System.Diagnostics.Stopwatch.*`, `System.TimeProvider.GetUtcNow`
- `random`: `System.Random.*`, `System.Guid.NewGuid`, `System.Security.Cryptography.RandomNumberGenerator.*`
- `environment`: `System.Environment.*`
- `process`: `System.Diagnostics.Process.*`
- `network`: `System.Net.Sockets.*`, `System.Net.Dns.*`
- `logging`: `Microsoft.Extensions.Logging.*`, `Serilog.*`
- `threading`: `System.Threading.Thread.Sleep`, `System.Threading.Tasks.Task.Delay`

Spike in M4: confirm how FCS names property getters, constructors and F# operator-based APIs (`printfn`) and adjust patterns.

**Propagation:** build the unit call graph from `Refs`; compute strongly connected components; propagate effect sets to callers until a fixpoint. A module's effects = union over its units, each with `direct` and `via` (the first module on the path that has the direct effect). `AbstractCalls` with no known effects make the unit `unknown` unless it has known effects.

## 10. Entry points (v0.4) — layered, framework-agnostic

Each detector works on .NET/ASP.NET Core primitives or plain literals, never on a specific F# web framework's API:

| Detector | Detects | Confidence |
|---|---|---|
| `main` | `[<EntryPoint>]` function | high |
| `hosted-service` | types implementing `Microsoft.Extensions.Hosting.IHostedService` or inheriting `BackgroundService` | high |
| `endpoint-routing` | calls to `Map`, `MapGet`, `MapPost`, `MapPut`, `MapDelete`, `MapPatch`, `MapMethods`, `MapGroup` (prefix composition) on ASP.NET Core endpoint route builders, with a literal route | high |
| `mvc` | `[<Route>]`/`[<HttpGet>]`… on `ControllerBase` subclasses | high |
| `middleware` | terminal `Run`, `UseMiddleware<T>` | medium |
| `route-literal` | in projects referencing `Microsoft.AspNetCore.*`: a call with a string literal argument starting with `/`, combined with a reference to a solution function in the same expression or pipeline (handler). HTTP method from an identifier named after a verb (`GET`, `get`, `POST`…) in the same expression → medium; otherwise low, method `ANY`. | medium/low |

Handler resolution: the solution unit(s) referenced in the delegate/handler argument. From the handler, the viewer can show the path to effects using the call graph.

Validation fixtures (integration tests): minimal API, Giraffe, Falco, Saturn, a hosted service, a console `main`. Expected results are recorded per fixture with the detector and confidence; the test checks routes, methods and handler modules. **The goal is honest confidence, not 100 % recall:** a route found by `route-literal` must be marked low/medium.

## 11. Diff rules (v0.3)

| ID | Sev | Change |
|---|---|---|
| FP001 | W | Module purity worsened: `pure` → `logging-only`/`effectful`/`unknown`, or `logging-only` → `effectful`. Message names the effect kinds and `via`. |
| FP002 | N | New effect kind in an already-effectful module. |
| FP003 | W | New external system kind in the solution (e.g. first `process` use). |
| FP010 | E | Dependency violates a layer rule in `floorplan.json`. |
| FP011 | N | New module dependency (not violating rules). |
| FP012 | W | New dependency cycle between modules (across files/projects). |
| FP013 | E | Effect in a module that `floorplan.json` declares `pure`. |
| FP020 | N | New entry point. (v0.4) |
| FP021 | W | Entry point removed. (v0.4) |
| FP030 | N | Module added / removed. |

Layer rules in `floorplan.json`:
```json
{ "layers": [
    { "name": "Domain", "modules": ["*.Domain.*"], "mayDependOn": [] },
    { "name": "Application", "modules": ["*.Application.*"], "mayDependOn": ["Domain"] },
    { "name": "Infrastructure", "modules": ["*.Infrastructure.*"], "mayDependOn": ["Domain", "Application"] }
  ],
  "pure": ["*.Domain.*"] }
```
`pure` lists modules that must stay `pure`; any effect there → FP013 (error).

Findings carry fingerprints computed from rule + module ids (never line numbers). SARIF output uses the module's file as location.

## 12. Viewer (v0.1, extended per version)

- `index.html`, `app.js` (ES modules), `layout.js`, `style.css`, `model.json`, plus the model embedded in `index.html` as `<script type="application/json" id="model">` (escaped per §5) so `file://` works without fetch.
- **Graph view:** layered layout (cycle breaking by reversing DFS back edges; longest-path layering; barycenter ordering, 4 sweeps; simple coordinate assignment); projects drawn as clusters; edge thickness by reference count; SVG with pan/zoom via `viewBox`. Above 300 modules, start collapsed to project level with expand on click.
- **Side panel:** selected module's dependencies in/out, effects with file:line (and `via`), entry points, metrics.
- **Search:** filter modules by name; highlight neighbours.
- **v0.2:** colour by purity with a legend that does not rely on colour alone (icons/patterns); "Effects" view grouping modules by effect kind.
- **v0.4:** "Entry points" view: table of routes; selecting one highlights handler → … → effectful modules.
- Keyboard navigable, table alternative for the graph, works in current Chrome, Firefox, Edge, Safari.

## 13. Milestones

### M0 — Scaffolding and spikes
- T0.1 Repo per 00 §1–2 (or adopt existing repo per header note). Copy plan to `docs/plan.md`.
- T0.2 **Spike A:** load `.sln` and `.slnx` (net8.0 and net10.0 F# projects) with SolutionPersistence + Ionide.ProjInfo; record API and gotchas (MSBuild locator, SDK resolution, multi-targeting: analyze the **first** target framework unless `--framework` given — ADR).
- T0.3 **Spike B:** FCS type-check of a fixture project, `GetAllUsesOfAllSymbols`, how to identify declaring entity, assembly, property getters, constructors, `printfn`; time and memory on a generated 1 000-file solution.
- T0.4 Fixture solutions `Basic` and `Slnx` + integration test project with a CI restore step (00 §11).

Acceptance:
- Spike results in `DECISIONS.md`, including measured time/memory.
- CI runs unit tests and integration tests on Windows and Linux.

### M1 — Model, facts, serialization
- T1.1 `Floorplan.Model` types, deterministic JSON (sorted arrays, stable property order), schema generation + `floorplan schema`.
- T1.2 `Floorplan.Facts` types.
- T1.3 Round-trip property tests.

Acceptance:
- Serialize → deserialize → serialize is byte-identical (FsCheck, ≥200 cases).
- Generated JSON validates against the generated schema.
- Unknown `schemaVersion` major → readable error in `render`/`diff`.

### M2 — F# extractor and module graph (v0.1 core)
- T2.1 Solution + project loading with `--include-tests`, `--exclude`, `--restore`, clear diagnostics for unrestored or failing projects (skip and record, don't crash).
- T2.2 Facts: declarations (modules, namespace-level types, nested modules), units, refs between solution units.
- T2.3 Analysis: module graph with reference counts.
- T2.4 `floorplan analyze`.

Acceptance:
- `Basic` fixture (3 projects, 8 modules, known dependencies incl. one cross-project) → model equals golden `Basic.floorplan.json`.
- Test project excluded by default, included with flag.
- `.slnx` fixture produces the same model as its `.sln` twin.
- A project that fails to load → diagnostic in model, other projects still analyzed, exit 0 (exit 1 only if no project loaded).
- Output is deterministic across runs and OSes (golden test runs on both).

### M3 — Viewer v1 (tag v0.1.0)
- T3.1 Site generator with embedded resources and safe JSON embedding.
- T3.2 `layout.js` + graph view + side panel + search, per §12.
- T3.3 JS unit tests (`node --test`) for layout (no overlapping nodes in a layer, all edges between existing nodes, deterministic output for the same input) and for view-model functions.
- T3.4 `floorplan <solution>` shortcut; README with screenshots (generate them with the agent's browser tool if available, else describe).
- T3.5 Tag `v0.1.0` after merge.

Acceptance:
- A model containing module name `</script><img src=x onerror=alert(1)>` renders as literal text (integration test loads the page in a headless browser via Microsoft.Playwright and asserts no dialog fires and the text is visible).
- Page loads from `file://` with the CSP meta tag and no console errors (Playwright).
- Layout of a 300-module synthetic model completes in < 1 s in Node.
- No external URLs anywhere in the generated site (test greps the output).

### M4 — Effects and purity (tag v0.2.0)
- T4.1 Catalog loading + extension via `floorplan.json`; spike results applied to patterns.
- T4.2 Facts: external uses, abstract calls.
- T4.3 SCC-based propagation, purity classification, `via`.
- T4.4 Viewer: purity colouring + legend + Effects view.
- T4.5 Tag `v0.2.0`.

Acceptance:
- `Effects` fixture: module A calls `File.ReadAllText` (direct file), B calls A (transitive file via A), C is pure, D calls an interface member only (unknown), E uses `ILogger` only (logging-only), F uses `DateTime.UtcNow` (clock). Model matches golden.
- Mutual recursion between two units, one with an effect → both effectful, no infinite loop.
- `printfn` counts as `console`.

### M5 — Diff and layer rules (tag v0.3.0)
- T5.1 `Floorplan.Diff` with FP001–FP003, FP010–FP013, FP030; config loading for layers and pure modules.
- T5.2 `floorplan diff` with text/json/SARIF output.
- T5.3 Tag `v0.3.0`.

Acceptance:
- Golden tests per rule using pairs of hand-written models.
- Renaming nothing but shifting lines in a module → no findings.
- Effect added to a module listed in `pure` → FP013 error, exit 1.
- SARIF validates against the SARIF 2.1.0 schema (vendored).

### M6 — Entry points (tag v0.4.0)
- T6.1 Facts: attributes, literals at call sites, base types/interfaces.
- T6.2 Detectors per §10, including `MapGroup` prefix composition.
- T6.3 Viewer Entry points view with handler → effects path highlight.
- T6.4 FP020/FP021 in diff.
- T6.5 `docs/entry-points.md`: what each detector finds, confidence meaning, known misses.
- T6.6 Tag `v0.4.0`.

Acceptance:
- Fixtures MinimalApi, Giraffe, Falco, Saturn, Hosted, Console: expected entry points (route, method, handler module, detector, confidence) match recorded expectations. Every expected **high** entry is found; `route-literal` results are never marked high.
- No detector references a Giraffe/Falco/Saturn type or namespace (test scans `Floorplan.Analysis` source for those names).

### M7 — Gate runner integration (in `agent-gates`)
- T7.1 Builtin step `floorplan-diff`: run `floorplan analyze` on head and in the baseline worktree (reuse plan 05's worktree), then `floorplan diff --format sarif`; cache the base model with the baseline cache.
- T7.2 `gate init` adds the step when F# projects exist; hints for FP rules.

Acceptance:
- Gate fixture where a branch adds `File.ReadAllText` to a module listed as `pure` → FP013 regression in `gate --full`; unrelated branch → none.
- Missing `floorplan` tool → install instructions, not a crash.

## 14. Definition of done

M0–M7 merged; tags v0.1.0–v0.4.0; README with trust model, screenshots, schema docs, detector docs; viewer verified with Playwright; deterministic output; integration with the gate merged in `agent-gates`.

## 15. Future work

C# extractor producing the same `CodeFacts`; console and image outputs; colouring modules by complexity (reusing the scoring library from plan 02); resolving abstract calls to implementations via DI registration analysis; function-level drill-down.
