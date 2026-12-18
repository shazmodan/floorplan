# Progress — floorplan

## Current
Milestone: M7 — Gate integration (in agent-gates)
Status: waits for plan 01 and plan 05; nothing left to do in this repository for plan 03

## Milestones (plan 03 folded in by ADR-001)
- [x] M0 — Adopt plan 03 (merged 2026-12-18): docs/plan.md, workflow copy, CLAUDE.md, PROGRESS.md, DECISIONS.md (ADR-001)
- [x] A — Viewer hardening (§5) (merged 2026-12-18; ADR-002): CSP meta tag; escape `<`, `>`, `&`, U+2028, U+2029 in embedded JSON; browser test that a hostile module name renders as text and no dialog fires; test that the site has no external URLs
- [x] B — Model and CLI (merged 2026-12-18; ADR-003): unknown schema major → readable error; `floorplan schema` + `schemas/floorplan-model.schema.json`; `floorplan render <model.json> -o <dir> [--source-url https://…]`; `--restore`; round-trip property test (≥200 cases)
- [x] C — Purity (§6) (merged 2026-12-18; ADR-004): per-module `purity` (pure / logging-only / effectful / unknown) and effects `direct`/`via` in the model; viewer colours with a legend that does not rely on colour alone
- [x] D — Diff and layer rules (§11, merged 2026-12-18; ADR-005; tag v0.3.0 is the owner's): `floorplan.json` (layers, pure, catalog extensions; strict parsing); `Floorplan.Diff` FP001–FP003, FP010–FP013, FP030; `floorplan diff --format text|json|sarif`; golden tests per rule; SARIF 2.1.0 schema validation
- [x] E — Entry points (§10, merged 2026-12-18; ADR-006; tag v0.4.0 is the owner's): `detector` and `confidence` fields; FP020/FP021; `docs/entry-points.md`
- [ ] M7 — Gate integration (in agent-gates; waits for plan 01 and plan 05)

## Follow-ups (non-blocking review findings, ideas)
- 00 §2 conformance deferred by ADR-001: Fantomas check and `TreatWarningsAsErrors=true` across the existing code.
- License: left to the owner (TODO.md).
- A review: `SiteChecks.noBrowser` fails browser tests only when `CI` is set (GitHub Actions sets it); revisit if another CI system is used.
- A review: the console/CSP browser check covers only the routes the tests visit; add a route to the hostile-name test when a view is added.
- B review: `src/Floorplan.Model/Model.fs` holds one Latin-1 byte (0xB7, "·") in the C4Element Technology comment, already there on main; convert the file to UTF-8 separately.
- B: the browser harness now ignores Chromium's own sourceless "Unchecked runtime.lastError: The browser is shutting down." console line (tested by `the browser's own shutdown line is not the page's`). The Windows CI browser tests also flaked twice (main after A: no console read; B: a page not finished in 30 s) and passed on rerun; if it recurs, raise the harness timeouts or give Windows its own budget.
- D: tag `v0.3.0` is left to the owner (00 §6: tags after the milestone's merge).
- D: SARIF paths are relative to the solution's folder; plan 05's `floorplan-diff` step must prefix them when the solution is not at the repository root, and should pass `--config` explicitly.
- D review (accepted, ADR-005): catalog paths in floorplan.json are checked as written, not through symbolic links; `diff` trusts the model's solution path to find floorplan.json; no size limit on models.
- E: schema is now 7 (entry point detector and confidence), so models written before E must be analyzed again; diff fingerprints of every rule changed once (length-prefixed keys).
- C: schema is now 6 (purity); `render` reads 6 only, so models written before C must be analyzed again.
- C review: member facts are keyed by display name, as traces are, so overloads of one method share facts (their calls and log calls are merged). Correctness, not safety; revisit if purity of overloads diverges in practice.
- B review: `render` reads models of schema 5 only; when the schema gets a new major, decide whether to read the previous one (migration).

## Notes for the next session
- Tests: `dotnet build Floorplan.slnx -c Release` then `dotnet run --project tests/Floorplan.Tests -c Release --no-build -- --summary` (Expecto).
- Browser tests use Chromium through `tests/Floorplan.Tests/Browser.fs` and are skipped when it is absent.
