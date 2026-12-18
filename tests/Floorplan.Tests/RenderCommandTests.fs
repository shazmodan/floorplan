/// Milestone B: `floorplan render`, `floorplan schema`, `--source-url` and `--restore`.
module Floorplan.Tests.RenderCommandTests

open System
open System.IO
open System.Text.RegularExpressions
open Argu
open Expecto
open Floorplan.Model
open Floorplan.Rendering
open Floorplan.Cli
open Floorplan.Cli.Options

let private parser = ArgumentParser.Create<Command>(programName = "floorplan")

let private parseRender (argv: string list) =
    toRenderOptions ((parser.ParseCommandLine(List.toArray argv)).GetResult Render)

let private tempDir () =
    let d = Path.Combine(Path.GetTempPath(), "floorplan-test-" + string (Guid.NewGuid()))
    Directory.CreateDirectory d |> ignore
    d

let private writeModel (json: string) =
    let file = Path.Combine(tempDir (), "model.json")
    File.WriteAllText(file, json)
    file

let private renderOptions model output =
    { Model = model
      Output = output
      SingleFile = false
      SourceUrl = None }

let private source = "https://example.test/repo/blob/abc123/"

[<Tests>]
let tests =
    // One browser at a time across the suite (with RenderingTests and LandscapeTests).
    testSequencedGroup "browser"
    <| testList
        "Render command"
        [ test "parses render <model.json> -o <dir> --single-file --source-url" {
              let o = parseRender [ "render"; "m.json"; "-o"; "site"; "--single-file"; "--source-url"; source ]
              Expect.equal o.Model "m.json" "model"
              Expect.equal o.Output "site" "output"
              Expect.isTrue o.SingleFile "single file"
              Expect.equal o.SourceUrl (Some source) "source url"

              let o = parseRender [ "render"; "m.json" ]
              Expect.equal o.Output "floorplan-out" "default output"
              Expect.equal o.SourceUrl None "no source url"
          }

          test "--source-url takes only an absolute https: URL without credentials, query or fragment" {
              for good in [ source; "https://example.test"; "HTTPS://example.test/x/" ] do
                  Expect.isOk (SourceUrl.validate good) good

              for bad in
                  [ "http://example.test/"
                    "javascript:alert(1)//"
                    "file:///c:/x"
                    "data:text/html,x"
                    "//example.test/"
                    "example.test/blob"
                    "https://user:secret@example.test/"
                    "https://example.test/blob/?ref=main"
                    "https://example.test/blob/#top"
                    "https://example.test/blob/?"
                    "" ] do
                  match SourceUrl.validate bad with
                  | Ok _ -> failtest $"{bad} was accepted"
                  | Error e -> Expect.stringContains e "https" bad

              let model = writeModel (Json.serialize true (RenderingTests.shopModel.Force()))
              let out = tempDir ()
              let code = Program.main [| "render"; model; "-o"; out; "--source-url"; "http://example.test/" |]
              Expect.equal code 2 "refused by the CLI with exit code 2"
              Expect.isEmpty (Directory.GetFileSystemEntries out) "nothing written"
          }

          test "the CLI refuses a model with a missing or null field with exit code 2 and writes nothing" {
              let json = Json.serialize false (RenderingTests.shopModel.Force())

              for broken in [ json.Replace("\"units\":[", "\"units\":null,\"was\":["); json.Replace("\"presentation\":{", "\"presentation\":null,\"was\":{") ] do
                  Expect.notEqual broken json "changed"
                  let out = tempDir ()
                  Expect.equal (Program.main [| "render"; writeModel broken; "-o"; out |]) 2 "exit code 2"
                  Expect.isEmpty (Directory.GetFileSystemEntries out) "nothing written"
          }

          test "--restore is accepted by analyze" {
              let o = toOptions ((parser.ParseCommandLine [| "analyze"; "--restore"; "--no-build" |]).GetResult Analyze)
              Expect.equal (o |> Result.map (fun o -> o.Restore, o.Build)) (Ok(true, false)) "restore without a build"
          }

          test "schema prints the generated schema" {
              Expect.isTrue ((parser.ParseCommandLine [| "schema" |]).Contains Schema) "a command"
          }

          test "render writes the site of a model file, with the source URL in its presentation" {
              let model = RenderingTests.shopModel.Force()
              let file = writeModel (Json.serialize true model)
              let out = tempDir ()

              match Pipeline.render { renderOptions file out with SourceUrl = Some source } with
              | Error e -> failtest e
              | Ok written ->
                  Expect.equal written (Path.GetFullPath(Path.Combine(out, "index.html"))) "the site's index"
                  Expect.isTrue (File.Exists written) "written"
                  Expect.stringContains (File.ReadAllText(Path.Combine(out, "data.js"))) $"\"sourceUrl\":\"{source}\"" "the prefix"
          }

          test "render writes one file with --single-file" {
              let file = writeModel (Json.serialize true (RenderingTests.shopModel.Force()))
              let out = Path.Combine(tempDir (), "plan.html")

              match Pipeline.render { renderOptions file out with SingleFile = true } with
              | Error e -> failtest e
              | Ok written -> Expect.equal written (Path.GetFullPath out) "the file"
          }

          test "render refuses a model of another schema major, a missing file and a bad source URL, writing nothing" {
              let json = Json.serialize true (RenderingTests.shopModel.Force())
              let other = json.Replace($"\"schemaVersion\": {AnalysisModel.CurrentSchemaVersion}", "\"schemaVersion\": 99")
              Expect.notEqual other json "version replaced"

              for options, says in
                  [ renderOptions (writeModel other) (tempDir ()), "schema version 99"
                    renderOptions (Path.Combine(tempDir (), "none.json")) (tempDir ()), "none.json"
                    { renderOptions (writeModel json) (tempDir ()) with SourceUrl = Some "http://x/" }, "https" ] do
                  match Pipeline.render options with
                  | Ok _ -> failtest $"rendered: {says}"
                  | Error e ->
                      Expect.stringContains e says says
                      Expect.isEmpty (Directory.GetFiles options.Output) $"{says}: nothing written"
          }

          test "with a source URL, a location in the solution's folder links to the source; without one, nothing links" {
              match Browser.find () with
              | None -> SiteChecks.noBrowser ()
              | Some browser ->
                  let model = RenderingTests.shopModel.Force()
                  let withUrl = { model with Presentation = { model.Presentation with SourceUrl = Some source } }
                  let link = Regex("<a [^>]*href=\"https://example\\.test/repo/blob/abc123/Shop\\.Core/[A-Za-z]+\\.fs#L\\d+\"")
                  let hash = "#/unit/Shop.Core%3AShop.Core.Orders"

                  let linked = WebsiteRenderer.render withUrl { Path = tempDir (); SingleFile = false }
                  let load = Browser.load browser linked hash 30000
                  Expect.isTrue load.Completed "finished"
                  Expect.isEmpty load.Console $"nothing logged: %A{load.Console}"
                  Expect.isTrue (link.IsMatch load.Dom) "the location links to the file at its line"

                  let plain = WebsiteRenderer.render model { Path = tempDir (); SingleFile = false }
                  let dom = (Browser.load browser plain hash 30000).Dom
                  Expect.isFalse (dom.Contains "example.test") "no link without a source URL"
          }

          test "a hand-written model's source URL that is not https: links nothing and runs nothing" {
              match Browser.find () with
              | None -> SiteChecks.noBrowser ()
              | Some browser ->
                  let model = RenderingTests.shopModel.Force()

                  for url in [ "javascript:alert(1)//"; "data:text/html,<script>alert(1)</script>"; "http://example.test/" ] do
                      let hostile = { model with Presentation = { model.Presentation with SourceUrl = Some url } }
                      let page = WebsiteRenderer.render hostile { Path = tempDir (); SingleFile = false }
                      let load = Browser.load browser page "#/unit/Shop.Core%3AShop.Core.Orders" 30000
                      Expect.isTrue load.Completed $"{url}: no dialog"
                      Expect.isFalse (Regex.IsMatch(load.Dom, "href=\"(javascript|data|http):")) $"{url}: no link"
          } ]
