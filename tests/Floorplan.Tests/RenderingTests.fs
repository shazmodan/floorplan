module Floorplan.Tests.RenderingTests

open System
open System.IO
open Expecto
open Floorplan.Model
open Floorplan.Layout
open Floorplan.Rendering

/// A model of the Shop fixture with structure and layout, built without the CLI.
let shopModel =
    lazy
        (let solution = Fixtures.shop.Force()
         let structure = StructureTests.shopStructure.Force()

         let projects =
             solution.Projects
             |> List.map (fun p ->
                 { Id = p.Id
                   Name = p.Name
                   Path = p.Path
                   Language = p.Language
                   SupportLevel = if p.Language = Language.FSharp then SupportLevel.Full else SupportLevel.Limited
                   TargetFramework = p.TargetFramework
                   IsApplication = p.IsApplication
                   IsTestProject = p.IsTestProject
                   CatalogUsed = None
                   CatalogFallback = false
                   ProjectReferences = p.ProjectReferences })

         { AnalysisModel.empty "test" "2026-11-15T00:00:00Z" { Name = "Shop"; Path = solution.Path } with
             Projects = projects
             Units = structure.Units
             Dependencies = structure.Dependencies
             Diagnostics = structure.Diagnostics
             Layout = SolutionLayout.compute projects structure.Units structure.Dependencies })

let private tempDir () =
    let d = Path.Combine(Path.GetTempPath(), "floorplan-test-" + string (Guid.NewGuid()))
    Directory.CreateDirectory d |> ignore
    d

/// The Shop model with hostile strings in it: a unit named to break out of a script element and run script, and a
/// solution name with '&', U+2028 and U+2029.
let hostileModel =
    lazy
        (let model = shopModel.Force()

         { model with
             Solution = { model.Solution with Name = "Shop \u2028\u2029 & zq" }
             Units =
                 model.Units
                 |> List.map (fun u ->
                     if u.Name = "Shop.Core.Orders" then
                         { u with Name = SiteChecks.hostile; DisplayName = SiteChecks.hostile }
                     else
                         u) })

/// The files of a site that a browser reads, not the Structurizr workspace beside it.
let private siteFiles (dir: string) =
    SiteChecks.filesUnder dir
    |> List.filter (fun (name, _) -> [ ".html"; ".js"; ".css" ] |> List.contains (Path.GetExtension name))

[<Tests>]
let tests =
    // One browser at a time across the suite (with RenderCommandTests and LandscapeTests).
    testSequencedGroup "browser"
    <| testList
        "Rendering"
        [ test "the website writes four files and the C4 model's workspace, and embeds the model as a script" {
              let dir = tempDir ()

              match (WebsiteRenderer.create ()).Render(shopModel.Force(), { Path = dir; SingleFile = false }) with
              | Error(RenderError e) -> failtest e
              | Ok() ->
                  for f in [ "index.html"; "app.css"; "app.js"; "data.js"; "workspace.dsl"; "workspace.json" ] do
                      Expect.isTrue (File.Exists(Path.Combine(dir, f))) f

                  let data = File.ReadAllText(Path.Combine(dir, "data.js"))
                  Expect.stringStarts data "window.FLOORPLAN_DATA = " "data script"
                  Expect.stringContains data "Shop.Core.Orders" "contains units"
                  Expect.stringContains data "window.FLOORPLAN_FILES" "the page knows the files beside it"

                  Expect.isLessThan
                      (File.GetLastWriteTimeUtc(Path.Combine(dir, "workspace.json")))
                      (File.GetLastWriteTimeUtc(Path.Combine(dir, "workspace.dsl")))
                      "the layout is older than the DSL, so Structurizr merges it rather than taking it as the workspace"
          }

          test "single-file output has no external references" {
              let dir = tempDir ()
              let file = WebsiteRenderer.render (shopModel.Force()) { Path = dir; SingleFile = true }
              let html = File.ReadAllText file
              Expect.isFalse (html.Contains "src=\"app.js\"") "app.js inlined"
              Expect.isFalse (html.Contains "href=\"app.css\"") "app.css inlined"
              Expect.isFalse (html.Contains "http://" && html.Contains "<script src=\"http") "no remote scripts"
              Expect.stringContains html "window.FLOORPLAN_DATA" "data inlined"
              Expect.isFalse (File.Exists(Path.Combine(dir, "workspace.dsl"))) "one file only"
          }

          test "data cannot close the script element" {
              let model =
                  { shopModel.Force() with
                      Solution = { Name = "</script><b>x"; Path = "p" } }

              let script = WebsiteRenderer.dataScript model
              Expect.isFalse (script.Contains "</script>") "escaped"
          }

          test "embedded JSON escapes <, >, &, U+2028 and U+2029, and reads back equal" {
              let raw = "{\"a\":\"</script>&\u2028\u2029>\"}"
              let json = WebsiteRenderer.escapeJson raw
              Expect.equal json "{\"a\":\"\\u003c/script\\u003e\\u0026\\u2028\\u2029\\u003e\"}" "each written as an escape"
              use doc = System.Text.Json.JsonDocument.Parse json
              Expect.equal (doc.RootElement.GetProperty("a").GetString()) "</script>&\u2028\u2029>" "reads back"
          }

          test "the site and the single file write hostile model strings escaped" {
              let model = hostileModel.Force()
              let folder = tempDir ()
              WebsiteRenderer.render model { Path = folder; SingleFile = false } |> ignore
              SiteChecks.checkEscaped (siteFiles folder) "& zq" "Shop \\u2028\\u2029 \\u0026 zq"

              let single = tempDir ()
              WebsiteRenderer.render model { Path = single; SingleFile = true } |> ignore
              SiteChecks.checkEscaped (siteFiles single) "& zq" "Shop \\u2028\\u2029 \\u0026 zq"
          }

          test "every page carries the Content-Security-Policy: the plan's, or its inline parts' hashes in one file" {
              let folder = tempDir ()
              let index = WebsiteRenderer.render (shopModel.Force()) { Path = folder; SingleFile = false }
              let html = File.ReadAllText index
              Expect.stringContains html $"content=\"{SiteChecks.sitePolicy}\"" "the plan's policy, with base-uri and form-action"
              SiteChecks.checkPolicy html

              let single = WebsiteRenderer.render (shopModel.Force()) { Path = tempDir (); SingleFile = true }
              SiteChecks.checkPolicy (File.ReadAllText single)
          }

          test "no external URLs anywhere in the generated site" {
              for singleFile in [ false; true ] do
                  let dir = tempDir ()
                  WebsiteRenderer.render (shopModel.Force()) { Path = dir; SingleFile = singleFile } |> ignore

                  for name, text in SiteChecks.filesUnder dir do
                      Expect.isEmpty (SiteChecks.externalUrls text) $"{name} (single file: {singleFile})"
          }

          test "the browser harness sees a dialog and what a page logs" {
              match Browser.find () with
              | None -> SiteChecks.noBrowser ()
              | Some browser ->
                  let dir = tempDir ()
                  let page = Path.Combine(dir, "probe.html")
                  File.WriteAllText(page, "<!doctype html><title>probe</title><script src=\"probe.js\"></script>")
                  File.WriteAllText(Path.Combine(dir, "probe.js"), "console.error('probe-logged'); alert(1);")
                  let load = Browser.load browser page "" 15000
                  Expect.isFalse load.Completed "a dialog keeps the page from finishing"
                  Expect.exists load.Console (fun l -> l.Contains "probe-logged") $"the page's console is read: %A{load.Console}"
          }

          test "the browser's own shutdown line is not the page's; the page's lines are" {
              let log =
                  String.concat
                      "\n"
                      [ "[1:2:1218/150451.1:INFO:CONSOLE(0)] \"Unchecked runtime.lastError: The browser is shutting down.\", source:  (0)"
                        "[1:2:1218/150451.2:INFO:CONSOLE(3)] \"page-error\", source: file:///C:/site/app.js (3)"
                        "[1:2:1218/150451.3:INFO:CONSOLE(0)] \"Unchecked runtime.lastError: The browser is shutting down.\", source: file:///C:/site/app.js (9)"
                        "[1:2:1218/150451.4:INFO:CONSOLE(1)] \"Refused to apply inline style\", source: file:///C:/site/index.html (1)"
                        "[1:2:1218/150451.5:INFO:CONSOLE(4)] \"Unchecked runtime.lastError: The browser is shutting down.\", source:  (0) x\", source: file:///C:/site/app.js (4)" ]

              Expect.equal
                  (Browser.consoleOf log)
                  [ "\"page-error\", source: file:///C:/site/app.js (3)"
                    "\"Unchecked runtime.lastError: The browser is shutting down.\", source: file:///C:/site/app.js (9)"
                    "\"Refused to apply inline style\", source: file:///C:/site/index.html (1)"
                    "\"Unchecked runtime.lastError: The browser is shutting down.\", source:  (0) x\", source: file:///C:/site/app.js (4)" ]
                  "only the exact sourceless shutdown line is left out, not a page line that contains it"
          }

          test "a hostile module name renders as text, opens no dialog and logs nothing, from file://" {
              match Browser.find () with
              | None -> SiteChecks.noBrowser ()
              | Some browser ->
                  for singleFile in [ false; true ] do
                      let page =
                          WebsiteRenderer.render (hostileModel.Force()) { Path = tempDir (); SingleFile = singleFile }

                      for hash in
                          [ ""
                            "#/projects"
                            "#/units"
                            "#/flow"
                            "#/architecture"
                            "#/entry-points"
                            "#/exit-points"
                            "#/diagnostics"
                            "#/unit/Shop.Core%3AShop.Core.Orders" ] do
                          let what = $"'{hash}' (single file: {singleFile})"
                          let load = Browser.load browser page hash 30000
                          Expect.isTrue load.Completed $"{what}: the page finished, so no dialog opened"
                          Expect.isEmpty load.Console $"{what}: no console errors or CSP violations: %A{load.Console}"
                          Expect.isFalse (load.Dom.Contains "<img") $"{what}: no element was made from it"

                          if hash.StartsWith "#/unit" then
                              Expect.stringContains load.Dom SiteChecks.hostileAsText $"{what}: the name is visible as text"
          }

          test "model values become class names only when they are known ones" {
              match Browser.find () with
              | None -> SiteChecks.noBrowser ()
              | Some browser ->
                  let dir = tempDir ()
                  let index = WebsiteRenderer.render (ExitPointTests.shopModel.Force()) { Path = dir; SingleFile = false }
                  // A model written by hand (render reads any model JSON): kinds and completeness that add a class.
                  let data = Path.Combine(dir, "data.js")
                  let original = File.ReadAllText data

                  let patched =
                      original
                          .Replace("\"kind\":\"container\"", "\"kind\":\"container zz-injected\"")
                          .Replace("\"completeness\":\"complete\"", "\"completeness\":\"complete zz-injected\"")
                          .Replace("\"purity\":\"pure\"", "\"purity\":\"pure zz-injected\"")
                          .Replace("\"confidence\":\"high\"", "\"confidence\":\"high zz-injected\"")

                  Expect.isTrue (patched.Contains "\"kind\":\"container zz-injected\"") "a C4 kind patched"
                  Expect.isTrue (patched.Contains "\"purity\":\"pure zz-injected\"") "a purity patched"
                  Expect.isTrue (patched.Contains "\"confidence\":\"high zz-injected\"") "a confidence patched"
                  Expect.isTrue (patched.Contains "\"completeness\":\"complete zz-injected\"") "a completeness patched"
                  File.WriteAllText(data, patched)
                  let injected = Text.RegularExpressions.Regex("class=\"[^\"]*zz-injected")

                  for hash in [ "#/architecture/containers"; "#/flow"; "#/entry-points"; "#/units"; "#/unit/Shop.Web%3AShop.Web.Handlers" ] do
                      let load = Browser.load browser index hash 30000
                      Expect.isTrue load.Completed $"{hash}: finished"
                      Expect.isEmpty load.Console $"{hash}: nothing logged: %A{load.Console}"
                      Expect.isFalse (injected.IsMatch load.Dom) $"{hash}: no class from the model's value"
          }

          test "the unit graph shows purity by colour and glyph, with a legend, and the unit page its effects" {
              match Browser.find () with
              | None -> SiteChecks.noBrowser ()
              | Some browser ->
                  let index = WebsiteRenderer.render (ExitPointTests.effectsModel.Force()) { Path = tempDir (); SingleFile = false }
                  let graph = Browser.load browser index "#/units?project=Effects.App" 30000
                  Expect.isTrue graph.Completed "the graph finished"
                  Expect.isEmpty graph.Console $"nothing logged: %A{graph.Console}"
                  Expect.stringContains graph.Dom "class=\"g-node purity-effectful" "an effectful node has its class"
                  Expect.stringContains graph.Dom "class=\"g-node purity-pure" "a pure node has its class"
                  Expect.stringContains graph.Dom "Effects.Purity.B, effectful" "the purity is in the node's accessible name"
                  Expect.stringContains graph.Dom "aria-label=\"Purity\"" "a purity legend"

                  for label in [ "Pure ("; "Logging only ("; "Unknown ("; "Effectful (" ] do
                      Expect.stringContains graph.Dom label $"the legend names {label}"

                  Expect.stringContains graph.Dom "● B" "the glyph is in the node's label, not only its colour"

                  let unitPage = Browser.load browser index "#/unit/Effects.App%3AEffects.Purity.B" 30000
                  Expect.isTrue unitPage.Completed "the unit page finished"
                  Expect.stringContains unitPage.Dom "Effectful</span>" "the unit's purity"
                  Expect.stringContains unitPage.Dom "via " "an effect through another unit"
                  Expect.stringContains unitPage.Dom "Effects.Purity.A</a>" "the unit it comes through, linked"
          }

          test "the entry points page shows how each entry point was found and how sure that is" {
              match Browser.find () with
              | None -> SiteChecks.noBrowser ()
              | Some browser ->
                  let index = WebsiteRenderer.render (ExitPointTests.shopModel.Force()) { Path = tempDir (); SingleFile = false }
                  let load = Browser.load browser index "#/entry-points" 30000
                  Expect.isTrue load.Completed "finished"
                  Expect.isEmpty load.Console $"nothing logged: %A{load.Console}"
                  Expect.stringContains load.Dom "Found by" "the column"
                  Expect.stringContains load.Dom "endpoint-routing" "a detector"
                  Expect.stringContains load.Dom "class=\"tag confidence-high\"" "a confidence"
          }

          test "hand-written purity values of any key or shape do not break the viewer" {
              match Browser.find () with
              | None -> SiteChecks.noBrowser ()
              | Some browser ->
                  let dir = tempDir ()
                  let index = WebsiteRenderer.render (ExitPointTests.effectsModel.Force()) { Path = dir; SingleFile = false }
                  let data = Path.Combine(dir, "data.js")
                  let original = File.ReadAllText data
                  let unitB = "{\"unit\":\"Effects.App:Effects.Purity.B\","
                  Expect.stringContains original unitB "B's purity entry"

                  let patched =
                      original.Replace(
                          unitB,
                          "{\"unit\":\"constructor\"},{\"unit\":\"__proto__\",\"purity\":\"pure\",\"effects\":7},"
                          + "{\"unit\":\"Effects.App:Effects.Purity.B\",\"purity\":\"effectful\",\"effects\":[{\"category\":\"__proto__\",\"direct\":false,\"via\":{}},null]},"
                          + unitB
                      )

                  File.WriteAllText(data, patched)

                  for hash in [ "#/units?project=Effects.App"; "#/unit/Effects.App%3AEffects.Purity.B" ] do
                      let load = Browser.load browser index hash 30000
                      Expect.isTrue load.Completed $"{hash}: finished"
                      Expect.isEmpty load.Console $"{hash}: nothing logged: %A{load.Console}"

                  let unitPage = Browser.load browser index "#/unit/Effects.App%3AEffects.Purity.B" 30000
                  Expect.stringContains unitPage.Dom "Purity" "the purity section still renders"
          }

          test "the JSON renderer writes the model, which reads back equal" {
              let dir = tempDir ()
              let file = Path.Combine(dir, "model.json")
              let model = shopModel.Force()

              match (JsonRenderer.create ()).Render(model, { Path = file; SingleFile = false }) with
              | Error(RenderError e) -> failtest e
              | Ok() -> Expect.equal (Json.deserialize (File.ReadAllText file)) model "round trip"
          }

          test "the site renders in a headless browser" {
              match Browser.find () with
              | None -> skiptest "No Chromium-based browser found; set FLOORPLAN_BROWSER to run browser smoke tests."
              | Some browser ->
                  let dir = tempDir ()
                  let index = WebsiteRenderer.render (shopModel.Force()) { Path = dir; SingleFile = false }

                  let overview = Browser.dumpDom browser index ""
                  Expect.stringContains overview "<h1>Shop</h1>" "overview heading"
                  Expect.stringContains overview "limited support" "C# project flagged"

                  let graph = Browser.dumpDom browser index "#/units"
                  Expect.stringContains graph "class=\"g-node" "unit nodes drawn"
                  Expect.stringContains graph "Orders" "unit label"

                  let detail = Browser.dumpDom browser index "#/unit/Shop.Core%3AShop.Core.Orders"
                  Expect.stringContains detail "<h1>Shop.Core.Orders</h1>" "unit detail"
                  Expect.stringContains detail "Validation" "lists a dependency"

                  let projects = Browser.dumpDom browser index "#/projects"
                  Expect.stringContains projects "Shop.Web" "project graph"
          }

          test "the flow view connects routes and side-effects to their units in a headless browser" {
              match Browser.find () with
              | None -> skiptest "No Chromium-based browser found; set FLOORPLAN_BROWSER to run browser smoke tests."
              | Some browser ->
                  let model = ExitPointTests.shopModel.Force()
                  Expect.isNonEmpty model.Layout.FlowGraph.Nodes "the pipeline lays out the flow graph"
                  let dir = tempDir ()
                  let index = WebsiteRenderer.render model { Path = dir; SingleFile = false }
                  let flow = Browser.dumpDom browser index "#/flow"
                  Expect.stringContains flow "class=\"g-card in\"" "entry cards drawn"
                  Expect.stringContains flow "class=\"g-card out cat-" "exit cards drawn"
                  Expect.stringContains flow "flow-unit" "unit nodes drawn"
                  Expect.stringContains flow "#/evidence/entry:" "routes link to their evidence"
                  Expect.stringContains flow "aria-current=\"page\">Flow" "Flow in the menu"
          }

          test "the architecture pages draw the four C4 levels in a headless browser" {
              match Browser.find () with
              | None -> skiptest "No Chromium-based browser found; set FLOORPLAN_BROWSER to run browser smoke tests."
              | Some browser ->
                  let model = ExitPointTests.shopModel.Force()
                  let dir = tempDir ()
                  let index = WebsiteRenderer.render model { Path = dir; SingleFile = false }

                  let context = Browser.dumpDom browser index "#/architecture"
                  Expect.stringContains context "aria-current=\"page\">Architecture" "Architecture in the menu"
                  Expect.stringContains context "c4-el c4-software-system" "the system"
                  Expect.stringContains context "c4-el c4-person" "the user"
                  Expect.stringContains context "prices.example.org" "an external system"
                  Expect.stringContains context "class=\"c4-nav\"" "the sidebar of views"
                  Expect.stringContains context "data-level=\"containers\"" "the level switcher"
                  Expect.stringContains context ">Shop.Web</span>" "the sidebar lists the containers"

                  let containers = Browser.dumpDom browser index "#/architecture/containers"
                  Expect.stringContains containers "c4-boundary" "the system's boundary"
                  Expect.stringContains containers "Shop.Worker" "a container"
                  Expect.stringContains containers "/api/orders" "the worker calls the web application"

                  let components = Browser.dumpDom browser index "#/architecture/components%3AShop.Web"
                  Expect.stringContains components "Shop.Web.Handlers" "a component"
                  Expect.stringContains components "Shop.Web [Container]" "the container's boundary"

                  let code = Browser.dumpDom browser index "#/architecture/code%3AShop.Web%7CShop.Web%3AShop.Web.Handlers"
                  Expect.stringContains code "FileNotifier" "a type"
                  Expect.stringContains code ">Shop.Web.Handlers</strong>" "the breadcrumb ends at the component"
                  Expect.stringContains code "class=\"c4-up\"" "a way up to the components"
                  Expect.stringContains code "aria-current=\"page\" title=\"Shop.Web.Handlers\"" "the sidebar marks the component's view"

                  let selected = Browser.dumpDom browser index "#/architecture/containers?select=container%3AShop.Web"
                  Expect.stringContains selected "Open its components" "the element named by the link is selected"
                  Expect.stringContains selected "class=\"ghost c4-close\"" "its details can be closed"
                  Expect.stringContains selected "class=\"c4-find\"" "elements can be found in the view"
          } ]
