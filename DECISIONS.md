# Decisions — floorplan

Lightweight ADRs, newest first. See docs/00-shared-workflow.md §9.

## ADR-001 — Adopt the existing repository and fold plan 03 into it (2026-12-18)

**Context.** Plan 03 (`docs/plan.md`) says: "if [the repo] already exists, continue in it … keep existing content, and fold this plan in through an ADR instead of overwriting". `floorplan` already exists, with about 380 commits on `main`, its own architecture (`src/Floorplan.*`), model, effects catalogs, entry/exit-point detection, a viewer and a C4 view. Its earlier plans are in `floorplan-implementation-plan.md` and `docs/*.md`.

**Decision.** Keep the existing product and its design. Plan 03 counts as done where the existing code already meets the *intent* of a milestone. The remaining work is only the gaps listed below. The new milestones (A–E) replace plan 03's M0–M6 numbering in `PROGRESS.md`. Acceptance criteria in `docs/plan.md` stay unedited (hard rule §8). Where a gap milestone meets a criterion differently, a later ADR says so.

**How the existing code maps to plan 03**

| Plan 03 | Existing | Status |
|---|---|---|
| §4 project loading | Ionide.ProjInfo; own `.sln`/`.slnx` discovery (`Floorplan.ProjectLoading/Discovery.fs`), not SolutionPersistence | kept (deviation: own solution parser) |
| §4 tests excluded by default, `--include-tests`, `--exclude` | yes (`SolutionLoader.fs`, `Options.fs`) | done |
| §4 `--restore`, `--config` | missing; catalog rules can already be added with `--catalog <file>` | gap → B, D (D reconciles `--catalog` with `floorplan.json`) |
| §6 model `schemaVersion` semver | integer `CurrentSchemaVersion = 5` (`Model.fs`) | kept as integer = major version (deviation). Unknown major → error is a gap → B |
| §6 module `purity`, effects `direct`/`via` | effects propagate over the call graph (`EffectAnalysis.fs`); there is no per-module purity or `via` in the model | gap → C |
| §6 effect kinds | own categories (http-out, database, filesystem-read/write, process, native, environment, nondeterminism, background, …) and per-TFM JSON catalogs (`Floorplan.Catalog/catalogs`) | kept (deviation: plan kinds map onto these; the FP rules use the existing categories) |
| §6 entry points `confidence`/`detector` | entry points have `Completeness`; exit points have `Confidence` | gap → E |
| §7 `analyze`, `-o`, `--format site\|json` | yes | done |
| §7 `render`, `diff`, `schema`, `--source-url` | missing | gap → B, D |
| §8 architecture | different project split (Structure, Analysis, Architecture, Layout, Rendering, IL…), same extract → analyze → present layering | kept (deviation: no renames) |
| §9 effects catalog + propagation | yes, richer than the plan (catalog extends/add/remove per TFM) | done; extension through `floorplan.json` is a gap → D |
| §10 entry-point detectors | framework routing, attribute routes, hosted services, queues, timers, `main` (`docs/framework-routing.md`, `docs/controller-routing.md`) | done apart from `detector`/`confidence` fields → E |
| §11 diff rules FP001–FP030, layer rules, `floorplan.json` | missing | gap → D (the main new work, needed by plan 05) |
| §12 viewer: plain JS, embedded model, offline | yes | done |
| §5 CSP meta tag; escape `>`, `&`, U+2028, U+2029 in embedded JSON | missing (`data.js` escapes only `</`; the landscape JSON blocks escape every `<`; nothing escapes `>`, `&`, U+2028, U+2029) | gap → A (security, first) |
| §5 `--source-url` limited to `https:` | missing | gap → B |
| M3 Playwright XSS and `file://` tests | browser smoke tests through Chromium (`tests/Floorplan.Tests/Browser.fs`, skipped when Chromium is absent) | gap → A: use the existing harness; no Microsoft.Playwright dependency unless it cannot assert the criterion (ADR then) |
| M3 node `--test` layout tests | layout is in F# (`Floorplan.Layout`) and is tested there | not applicable (deviation) |
| M7 gate integration | lives in `agent-gates`, after plan 05 | waits for plan 01/05 |

**Conformance with 00 §2 that is *not* adopted now**
- **License:** the repository has none, and `TODO.md` leaves the choice to the owner. A license change is a stop condition (00 §7), so no MIT `LICENSE` is added.
- **Fantomas, `TreatWarningsAsErrors=true`, CPM, MinVer:** CPM is in place. Reformatting and turning warnings into errors across the whole existing code base is a large unrelated diff, so it is deferred to a follow-up, recorded in `PROGRESS.md`. New projects added by the gap milestones use the 00 §2 settings.
- **Branch names:** `feature/<summary>` / `fix/<summary>` (the owner's standing convention) instead of `m<N>-<name>`, as in agent-gates ADR-001.
- **Repository visibility:** the repository is already public. That is the owner's choice and is left unchanged.

**Consequences.** Floorplan reaches plan 03's v0.3 "diff + layer rules" (needed by the gate runner) without rewriting a working product. The model keeps its own categories, so plan 05's integration consumes Floorplan's categories and not the plan's kind list.

**Deviation from plan:** yes (§4 solution parsing, §6 schema version and effect kinds, §8 project layout, §12/M3 node tests, 00 §2 license/formatting).

## ADR-002 — Viewer hardening: a hashed policy in single files, and the existing browser harness (2026-12-18)

**Context.** Plan 03 §5 asks for the Content-Security-Policy `default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:` and for embedded model JSON that escapes `<`, `>`, `&`, U+2028 and U+2029. M3's acceptance asks for a Microsoft.Playwright test that a hostile module name renders as text with no dialog, and that the page loads from `file://` with no console errors. Floorplan also writes single files (`--single-file`, for a solution and for a landscape), whose scripts and style are inline. `'self'` does not allow inline scripts or styles, and `'unsafe-inline'` would allow injected ones too.

**Decision.**
- Pages whose scripts and style are files beside them (the folder site of a solution or of a landscape) carry the plan's policy, plus `base-uri 'none'; form-action 'none'`; `index.html` holds it. `default-src` does not cover those two directives, so without them an injected `<base>` or `<form>` would not be blocked. Adding them only tightens the policy (review finding, both reviewers).
- A single file carries `default-src 'none'; script-src 'sha256-<data>' 'sha256-<app>'; style-src 'sha256-<css>'; img-src 'self' data:; base-uri 'none'; form-action 'none'`: the same policy, with `'self'` replaced by the hashes of exactly its own inline scripts and style. The bodies are written with LF only, because a browser normalizes line endings before it hashes. The JSON blocks of a landscape file are `type="application/json"` and do not run, so the policy does not list them.
- All embedded JSON goes through `WebsiteRenderer.escapeJson`. System.Text.Json's default encoder already escapes these characters, so this is a second layer that does not depend on serializer settings. The old landscape `Replace("<", "\u003c")` did nothing: in F#, `"\u003c"` is `<` itself.
- The viewer sets inline styles through the CSSOM (`node.style.cssText`), which the policy allows. It refuses style attributes. Model values become class names only from an allow-list (C4 kinds, completeness), or as a single token after a fixed prefix (`cat-`, `confidence-`). A hand-written model therefore cannot add classes.
- A malformed `?solution=` query in a landscape file falls back to the landscape, instead of throwing.
- The browser tests use the existing Chromium harness (`tests/Floorplan.Tests/Browser.fs`), not Microsoft.Playwright, as ADR-001 foresaw. The harness now reads the page's console from `--enable-logging=stderr`, which includes CSP violations. It also reports whether the page finished: a dialog blocks headless `--dump-dom` until the harness kills it, so "finished" means "no dialog opened". A control test (`the browser harness sees a dialog and what a page logs`) shows that both signals work, so the hostile-name test cannot pass vacuously. The new browser tests are skipped where no Chromium-based browser is installed. When `CI` is set, they fail instead, so CI proves the criteria. The hostile-name test visits every route of a solution's site and of a landscape. Routes it does not reach are not covered by the console check.

**Consequences.** Every page Floorplan writes has a policy that blocks injected script and style, including single files opened from `file://`. A test fails if an inline body changes without its hash, or if a route the tests visit writes a style attribute. No new test dependency.

**Deviation from plan:** yes (§5 policy in single files; M3 Playwright → existing Chromium harness).

## ADR-003 — Milestone B: the schema version stays an integer major, `--restore` states what Floorplan already does, source links are relative to the solution's folder (2026-12-18)

**Context.** Milestone B asks for a readable error on an unknown schema major, `floorplan schema`, `floorplan render` with `--source-url`, `--restore`, and a round-trip property test. ADR-001 kept `schemaVersion` as an integer that is the major version. Floorplan always restores packages: `dotnet build` restores, and `--no-build` runs `dotnet restore` (`SolutionLoader.fs`). Locations in the model are absolute paths on the analyzing machine.

**Decision.**
- `Json.tryDeserialize` reads `schemaVersion` before anything else. Any other integer than `CurrentSchemaVersion` (5) is refused, older majors too, with a message naming both versions. A document without an integer `schemaVersion`, or one that is not JSON or not a model, is refused with a message, never an exception. That includes a missing property or a JSON null in a field that is not an option: after deserializing, a check walks the records and names the first such field (`units`, `diagnostics[0]`). `render` exits 2 on these (00 §10: tool error). `Program.main` also turns any other exception into one line and exit code 2.
- The schema is generated by reflection from the model's F# types, the same rules `Json.fs` writes by (records → objects, fieldless unions → enums of their spelling, options → value or null and not required, lists → arrays). `schemas/floorplan-model.schema.json` is a copy; a test fails when it differs from the generated one. Tests validate with JsonSchema.Net (test dependency only), including a fixture model and every FsCheck model.
- The round-trip property uses Expecto.FsCheck (FsCheck 3, test dependency only), 200 cases, finite floats (JSON has no NaN) and non-null strings, because analysis never produces null strings or NaN.
- `--restore` is accepted and documented as stating the default. It does not change what runs. Plan 03 makes restoring opt-in; turning it off by default would break loading, because Ionide.ProjInfo needs `project.assets.json`.
- `--source-url` is stored in `presentation.sourceUrl` (an additive field of schema 5, null by default), because renderers read only the model. `Pipeline.render` is the one place that validates `--source-url`: an absolute `https:` URL with a host and no credentials, query or fragment, because the viewer appends the path and `#L<line>`. `render` always replaces the field with its own option, so a hand-written model's value never reaches the viewer through `render`. The viewer still treats it as untrusted: a link is made only for a location under the solution file's folder (compared ignoring case only for a Windows path: a drive letter or a UNC share), with no empty, `.` or `..` path segment, each segment URL-encoded, built with `URL` and kept only when its protocol is `https:`. The prefix is the solution's folder at a commit, not the repository root. `#L<line>` is appended (GitHub and GitLab line anchors).

**Consequences.** Older models must be analyzed again; there is no migration. Models of schema 5 written before this change have no `sourceUrl`, which reads as null. The schema lists the field as optional, so they still validate.

**Deviation from plan:** yes (§7 `--restore` opt-in → always restores; §6 schema version integer, from ADR-001).

## ADR-004 — Milestone C: purity per unit, from the call graph the effect analysis already builds (2026-12-18)

**Context.** Plan §6 asks for a per-module `purity` (`pure`, `logging-only`, `effectful`, `unknown`) and effects with `direct` and `via`; §12 asks the viewer to colour by purity with a legend that does not rely on colour alone. Floorplan's effects are exit points (call sites in user code) found over an IL call graph. Log calls are not a category: their exit points are what the configured loggers reach, and a log call with no followed sink has none. There is no list of unresolved abstract calls.

**Decision.**
- The model gets `purity: [{ unit, purity, effects: [{ category, direct, via }] }]`, one entry per unit, sorted by unit id. Schema version 6 (a new required array; models of schema 5 must be analyzed again, as ADR-003 says for any major).
- `ExitPoints.analyze` also returns facts per user member: the unit it belongs to (by its first sequence point), the user members it calls or makes to run later (every call-graph edge except static constructors, as `Traces` follows), whether it makes a log call (the catalog's logger rules, generated and delegate loggers included), and the abstract members of the solution's own assemblies it calls (`callvirt`) that the call graph resolved to no implementation. It marks the exit points that are log calls' effects.
- `Purity.classify` (pure, tested on hand-made facts) runs a breadth-first search from all sources at once over callers, per category, so cycles end and each member gets its nearest source. A category is `direct` when the unit has an exit point of it, else `via` the unit of the nearest exit point (ties by unit id). A log exit point counts for every user member its evidence names (they are grouped per unit). Purity: `effectful` when the unit reaches an exit point that is not a log call's; else `unknown` when it reaches an unresolved abstract call; else `logging-only` when it reaches a log call or a log exit point; else `pure`. Logging and unknowns propagate to callers like effects.
- The viewer draws each unit with a colour and a glyph in its label (○ pure, ◔ logging only, ? unknown, ● effectful), names the purity in the node's accessible name and tooltip, and shows a legend with glyph, name and count. A node for a cycle shows the least pure of its units. The side panel and the unit page list the purity and each effect, direct or via a linked unit. A purity value that is not one of the four becomes `unknown` and no class is made from it.

**Deviation from plan:** yes. Effect kinds are Floorplan's categories (ADR-001): the clock is `nondeterminism`, `printfn` reaches `System.Console` and is `environment`, and logging is not a category, so "logging-only" is decided by log calls and log exit points. `unknown` covers abstract members of the solution's own code only: function-typed parameters and framework abstractions are followed by the call graph where it can, and treating every unresolved one as unknown would mark most F# code. A call the call graph resolved to at least one implementation is followed and is not unknown, even if implementations outside the analyzed assemblies exist; calls through delegates and function values are never unknown. A `logging-only` unit still lists the categories its log calls reach (the loggers' sinks), and the viewer says so. Effects are per category with one `via`, not per call, so `effects` lists no API or location (the exit points have those). Spellings are kebab-case as everywhere in the model (`logging-only`).

## ADR-005 — Milestone D: `floorplan diff`, layer rules and `floorplan.json` (2026-12-18)

**Context.** Plan §11 and M5 ask for `Floorplan.Diff` with FP001–FP003, FP010–FP013 and FP030, `floorplan diff --format text|json|sarif`, layer rules and pure modules in a strictly parsed `floorplan.json` (§4: also excludes and catalog extensions), golden tests per rule, no findings for moved code, FP013 with exit code 1, and SARIF valid against the vendored 2.1.0 schema. ADR-001 left D to reconcile `--catalog` with `floorplan.json`. Plan 05 runs `floorplan analyze` on head and base and then `floorplan diff --format sarif`.

**Decision.**
- `src/Floorplan.Diff` (references only `Floorplan.Model`; warnings as errors and XML docs, per 00 §2 for new projects; language-neutral by the architecture test) holds three pure modules: `Config` (parsing, `*` patterns), `Rules` (findings) and `Report` (text, JSON, SARIF). The CLI shell reads the files.
- **Rules compare the two models.** Modules are matched by unit id (project and full name, no lines), so moved code gives nothing. FP010 reports only dependencies the old model lacked, FP012 only cycles no old cycle contained, FP013 only modules that had no effect before: `diff` reports what a change introduces, as the gate's baseline comparison expects. An existing violation is not repeated on every change.
- FP001 follows §11 exactly (pure → anything else; logging-only → effectful); unknown → effectful is not a worsening. FP013 counts `effectful` and `logging-only` (both have effects); `unknown` has none known, and FP001 already reports pure → unknown. FP003 compares exit-point categories across the solution; its fingerprint is the rule and the category, since it is about the solution, not a module. FP002 is one finding per module listing the new categories.
- **Layers:** a module is in the first layer one of whose patterns matches its full name; `*` matches any text, dots included; matching is case-sensitive. Same-layer dependencies, and dependencies from or to a module in no layer, break no rule.
- **Fingerprints:** SHA-256 of the rule id and its keys (module ids, in order; or the category), first 32 hex characters; never lines or messages.
- **SARIF:** one run, every rule with its default level, results located at the first module's file relative to the solution's folder (`uriBaseId` `%SRCROOT%`, segments URI-encoded, no location when the file is outside it), `partialFingerprints["floorplanFingerprint/v1"]`. The official schema (`tests/schemas/sarif-schema-2.1.0.json`, from oasis-tcs/sarif-spec) is draft-04, which JsonSchema.Net does not read; it uses only the top-level `id` and no boolean `exclusiveMinimum`/`exclusiveMaximum`, so the test reads it as draft-07 with `$id`, which validates the same.
- **`floorplan.json`:** `layers`, `pure`, `exclude` (joins `--exclude`), `catalogs` (catalog files relative to the file, joining `--catalog`: the catalog extension is the existing catalog file format rather than a second inline one), and `$schema`. Comments are allowed (the catalogs have them); anything else is refused with the property's path: unknown or repeated properties, wrong types, empty strings, layers without patterns, duplicate layer names, `mayDependOn` naming no layer, trailing commas. `analyze` reads `--config`, else `floorplan.json` in the solution's folder; landscape runs pass `--config` on to each solution's process, which otherwise finds its own. `diff` reads `--config`, else `floorplan.json` in the current directory (where the gate runs), else no rules.
- `diff` writes to standard output or `-o <file>`; exit 0 without error findings, 1 with any, 2 for an unreadable model or configuration (00 §10). Every rule has `docs/rules/<ID>.md`.

**Consequences.** Plan 05's `floorplan-diff` step can run `floorplan diff old.json new.json --format sarif` from the repository root and gate on exit code 1. SARIF paths are relative to the solution's folder; when that is not the repository root, the gate must prefix it. Tag `v0.3.0` is left to the owner.

**Deviation from plan:** yes (diff-only semantics for FP010/FP012/FP013; catalog extensions as files; SARIF schema read as draft-07; FP003 fingerprint by category).
