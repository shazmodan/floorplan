# Progress — floorplan

## Current
Milestone: B — Model and CLI (branch feature/model-schema-and-render)
Status: implementing

Plan for B:
- B.1 `Json.tryDeserialize`: reads `schemaVersion` first; another major (or no number, or bad JSON) → a readable error, never an exception. Tests in ModelTests.
- B.2 `Floorplan.Model/Schema.fs`: JSON Schema (2020-12) generated from the model's types; `schemas/floorplan-model.schema.json` committed and tested equal; `floorplan schema` prints it. Tests: committed = generated; a fixture's model validates (JsonSchema.Net, tests only).
- B.3 Round-trip property (Expecto.FsCheck, 200 cases): serialize → deserialize → serialize is byte-identical, and each validates against the schema.
- B.4 `floorplan render <model.json> -o <dir> [--single-file] [--source-url https://…]`: exit 2 on tool errors (§10). `Presentation.SourceUrl`; only absolute `https:` URLs without credentials; the viewer links a location under the solution's folder to `<prefix><relative path>#L<line>`, built with `URL` and checked for `https:` again. Tests: CLI parse, render end to end, http/javascript prefixes refused, browser test of the link.
- B.5 `--restore` on analyze (ADR-003: floorplan already always restores; the flag is accepted for plan 03's CLI and documented).

Done on the branch (self-check below): B.1–B.5 implemented, ADR-003 written, README updated.

## Milestones (plan 03 folded in by ADR-001)
- [x] M0 — Adopt plan 03 (merged 2026-12-18): docs/plan.md, workflow copy, CLAUDE.md, PROGRESS.md, DECISIONS.md (ADR-001)
- [x] A — Viewer hardening (§5) (merged 2026-12-18; ADR-002): CSP meta tag; escape `<`, `>`, `&`, U+2028, U+2029 in embedded JSON; browser test that a hostile module name renders as text and no dialog fires; test that the site has no external URLs
- [ ] B — Model and CLI: unknown schema major → readable error; `floorplan schema` + `schemas/floorplan-model.schema.json`; `floorplan render <model.json> -o <dir> [--source-url https://…]`; `--restore`; round-trip property test (≥200 cases)
- [ ] C — Purity (§6): per-module `purity` (pure / logging-only / effectful / unknown) and effects `direct`/`via` in the model; viewer colours with a legend that does not rely on colour alone
- [ ] D — Diff and layer rules (§11, tag v0.3.0 is the owner's): `floorplan.json` (layers, pure, catalog extensions; strict parsing); `Floorplan.Diff` FP001–FP003, FP010–FP013, FP030; `floorplan diff --format text|json|sarif`; golden tests per rule; SARIF 2.1.0 schema validation
- [ ] E — Entry points (§10): `detector` and `confidence` fields; FP020/FP021; `docs/entry-points.md`
- [ ] M7 — Gate integration (in agent-gates; waits for plan 01 and plan 05)

## Follow-ups (non-blocking review findings, ideas)
- 00 §2 conformance deferred by ADR-001: Fantomas check and `TreatWarningsAsErrors=true` across the existing code.
- License: left to the owner (TODO.md).
- A review: `SiteChecks.noBrowser` fails browser tests only when `CI` is set (GitHub Actions sets it); revisit if another CI system is used.
- A review: the console/CSP browser check covers only the routes the tests visit; add a route to the hostile-name test when a view is added.
- B review: `src/Floorplan.Model/Model.fs` holds one Latin-1 byte (0xB7, "·") in the C4Element Technology comment, already there on main; convert the file to UTF-8 separately.
- B: the browser harness now ignores Chromium's own sourceless "Unchecked runtime.lastError: The browser is shutting down." console line (tested by `the browser's own shutdown line is not the page's`). The Windows CI browser tests also flaked twice (main after A: no console read; B: a page not finished in 30 s) and passed on rerun; if it recurs, raise the harness timeouts or give Windows its own budget.
- B review: `render` reads models of schema 5 only; when the schema gets a new major, decide whether to read the previous one (migration).

## Notes for the next session
- Tests: `dotnet build Floorplan.slnx -c Release` then `dotnet run --project tests/Floorplan.Tests -c Release --no-build -- --summary` (Expecto).
- Browser tests use Chromium through `tests/Floorplan.Tests/Browser.fs` and are skipped when it is absent.
