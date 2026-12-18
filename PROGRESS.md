# Progress — floorplan

## Current
Milestone: B — Model and CLI
Status: not started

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

## Notes for the next session
- Tests: `dotnet build Floorplan.slnx -c Release` then `dotnet run --project tests/Floorplan.Tests -c Release --no-build -- --summary` (Expecto).
- Browser tests use Chromium through `tests/Floorplan.Tests/Browser.fs` and are skipped when it is absent.
