module Floorplan.Tests.CliTests

open System
open System.IO
open Argu
open Expecto
open Floorplan.Model
open Floorplan.Cli
open Floorplan.Cli.Options

let private parse (argv: string list) =
    let parser = ArgumentParser.Create<Command>(programName = "floorplan")
    let results = parser.ParseCommandLine(List.toArray argv)
    toOptions (results.GetResult Analyze)

[<Tests>]
let tests =
    testSequenced
    <| testList
        "CLI"
        [ test "--parallel: how many solutions of a folder at once, 1 or more" {
              Expect.equal (parse [ "analyze" ] |> Result.map (fun o -> o.Parallel)) (Ok 1) "one at a time by default"
              Expect.equal (parse [ "analyze"; "--parallel"; "3" ] |> Result.map (fun o -> o.Parallel)) (Ok 3) "given"
              Expect.isError (parse [ "analyze"; "--parallel"; "0" ]) "none at once is no run"
          }

          test "parses the analyze options of plan section 7.3" {
              match
                  parse
                      [ "analyze"; "App.sln"; "-o"; "out"; "--include"; "A,B"; "--exclude"; "C"; "--include-tests"
                        "-f"; "net8.0"; "-c"; "Release"; "--format"; "json"; "--single-file"; "--catalog"; "x.json"
                        "--show"; "environment"; "--no-build" ]
              with
              | Error e -> failtest e
              | Ok o ->
                  Expect.equal o.Path (Some "App.sln") "path"
                  Expect.equal o.Output "out" "output"
                  Expect.equal o.Include [ "A"; "B" ] "include"
                  Expect.equal o.Exclude [ "C" ] "exclude"
                  Expect.isTrue o.IncludeTests "tests"
                  Expect.equal o.Framework (Some "net8.0") "framework"
                  Expect.equal o.Configuration "Release" "configuration"
                  Expect.equal o.Format Json "format"
                  Expect.isTrue o.SingleFile "single file"
                  Expect.equal o.Catalogs [ "x.json" ] "catalog"
                  Expect.equal o.Show [ EffectCategory.Environment ] "show"
                  Expect.isFalse o.Build "no build"
          }

          test "a solution's process of a landscape is given the landscape's options" {
              let options =
                  { Options.defaults with
                      Path = Some "landscape"
                      Include = [ "A"; "B" ]
                      Exclude = [ "C" ]
                      Solutions = [ "One" ]
                      ExcludeSolutions = [ "Two" ]
                      Parallel = 3
                      IncludeTests = true
                      Framework = Some "net8.0"
                      Configuration = "Release"
                      SingleFile = true
                      Catalogs = [ "x.json" ]
                      Show = [ EffectCategory.Environment; EffectCategory.Nondeterminism ]
                      Build = false
                      Cache = false
                      Quiet = true }

              // What it is asked to analyze and write; it shows its steps, which the landscape relays.
              let expected =
                  { options with
                      Path = Some "One.sln"
                      Output = "out"
                      Format = Json
                      Solutions = []
                      ExcludeSolutions = []
                      Parallel = 1
                      SingleFile = false
                      Catalogs = [ Path.GetFullPath "x.json" ]
                      Quiet = false }

              Expect.equal (parse (SolutionProcess.arguments options "One.sln" "out")) (Ok expected) "parses back"
              Expect.equal (parse (SolutionProcess.arguments Options.defaults "One.sln" "out")) (Ok { Options.defaults with Path = Some "One.sln"; Output = "out"; Format = Json }) "defaults"
          }

          test "a solution's process: its steps are relayed, and why it wrote no model is its error" {
              Expect.equal (SolutionProcess.progressStep "[ 12.3s] Building B.sln") (Some "Building B.sln") "a step"
              Expect.equal (SolutionProcess.progressStep "[123.0s] Done") (Some "Done") "a later one"
              Expect.isNone (SolutionProcess.progressStep "2 projects, 2 units") "not a step"

              let lines = [ "2 projects"; "error: No project could be analyzed."; "  A.csproj: The project did not build." ]
              Expect.equal (SolutionProcess.failureOf 1 lines) "No project could be analyzed.\n  A.csproj: The project did not build." "its error"

              let crashed = SolutionProcess.failureOf -532462766 [ "Unhandled exception. System.Exception: boom" ]
              Expect.stringStarts crashed "The analysis process exited with code -532462766." "a crash"
              Expect.stringContains crashed "boom" "with what it wrote"
          }

          test "defaults" {
              match parse [ "analyze" ] with
              | Error e -> failtest e
              | Ok o ->
                  Expect.equal o.Path None "path"
                  Expect.equal o.Output "floorplan-out" "output"
                  Expect.equal o.Configuration "Debug" "configuration"
                  Expect.equal o.Format Site "format"
                  Expect.isTrue o.Build "builds"
          }

          test "--silent prints nothing, --quiet only errors and the output's path" {
              match parse [ "analyze"; "--silent" ], parse [ "analyze"; "--quiet" ], parse [ "analyze" ] with
              | Ok silent, Ok quiet, Ok neither ->
                  Expect.isTrue (silent.Silent && silent.Quiet) "silent is also quiet"
                  Expect.isTrue (quiet.Quiet && not quiet.Silent) "quiet is not silent"
                  Expect.isFalse (neither.Quiet || neither.Silent) "neither by default"
              | _ -> failtest "did not parse"
          }

          test "a silent run writes nothing to stdout or stderr" {
              let out = Path.Combine(Path.GetTempPath(), "floorplan-cli-" + string (Guid.NewGuid()))
              let stdout, stderr = Console.Out, Console.Error
              use captured = new StringWriter()
              Console.SetOut captured
              Console.SetError captured

              let code =
                  try
                      Program.main [| "analyze"; Fixtures.path "Shop/Shop.slnx"; "-o"; out; "--no-build"; "--no-cache"; "--silent" |]
                  finally
                      Console.SetOut stdout
                      Console.SetError stderr

              Expect.equal code 0 "succeeded"
              Expect.equal (string captured) "" "nothing printed"
              Expect.isTrue (File.Exists(Path.Combine(out, "index.html"))) "the site is still written"
          }

          test "rejects unknown categories" {
              match parse [ "analyze"; "--show"; "bogus" ] with
              | Error e -> Expect.stringContains e "bogus" "names the bad category"
              | Ok _ -> failtest "accepted"
          }

          test "prints a few warnings of each kind, and how many more there are" {
              let diagnostic severity code message =
                  { Severity = severity
                    Code = code
                    Message = message
                    ProjectId = None
                    Location = None }

              let lines =
                  Pipeline.consoleDiagnostics
                      2
                      ([ for i in 1..5 -> diagnostic DiagnosticSeverity.Warning "blind-spot.dynamic" $"dynamic {i}" ]
                       @ [ diagnostic DiagnosticSeverity.Warning "blind-spot.reflection" "reflection"
                           diagnostic DiagnosticSeverity.Info "catalog" "not printed" ]
                       @ [ for i in 1..3 -> diagnostic DiagnosticSeverity.Error "project-load-failed" $"error {i}" ])

              Expect.equal
                  lines
                  [ "warning: dynamic 1"
                    "warning: dynamic 2"
                    "warning: ... and 3 more like these (blind-spot.dynamic); the output lists them all."
                    "warning: reflection"
                    "error: error 1"
                    "error: error 2"
                    "error: error 3" ]
                  "lines"
          }

          test "analyzes the Shop fixture end to end" {
              let out = Path.Combine(Path.GetTempPath(), "floorplan-cli-" + string (Guid.NewGuid()))

              let options =
                  { Options.defaults with
                      Path = Some(Fixtures.path "Shop/Shop.slnx")
                      Output = out
                      Build = false
                      Cache = false
                      Quiet = true }

              // Every step reported, by the pipeline and by the stages inside it.
              let reported = Collections.Concurrent.ConcurrentQueue<string>()
              Progress.listen reported.Enqueue

              let result =
                  try
                      Pipeline.run reported.Enqueue options
                  finally
                      Progress.stop ()

              let steps = List.ofSeq reported

              for expected in
                  [ "Restoring packages of Shop.slnx"
                    "Loading project Shop.Web"
                    "Structure of Shop.Web: type-checking its F# code"
                    "Structure of Shop.Storage: compiling its C# code"
                    "Building the call graph"
                    "Exit points of Shop.Web (4 of 5)"
                    "Entry points of Shop.Worker (2 of 2)"
                    "Writing site output" ] do
                  Expect.contains steps expected "a step reported"

              match result with
              | Error e -> failtest e
              | Ok outcome ->
                  Expect.isFalse outcome.HadFailures "no failures"
                  Expect.isTrue (File.Exists outcome.Written) "index.html written"
                  Expect.equal outcome.Model.Projects.Length 5 "projects"
                  Expect.isNonEmpty outcome.Model.Layout.UnitGraph.Nodes "layout"
                  Expect.equal outcome.Model.SchemaVersion AnalysisModel.CurrentSchemaVersion "schema version"
          }

          test "prints a failed build once, not with every project" {
              let root = Path.Combine(Path.GetTempPath(), "floorplan-broken-" + string (Guid.NewGuid()))

              let write (relative: string) (text: string) =
                  let file = Path.Combine(root, relative)
                  Directory.CreateDirectory(Path.GetDirectoryName file) |> ignore
                  File.WriteAllText(file, text)

              let project (references: string) =
                  $"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup>{references}</ItemGroup></Project>"""

              // The repo's SDK, as for the fixtures: MSBuild is loaded once per process, and a newer SDK installed
              // on the machine (the Ubuntu runner has 11) would otherwise be picked outside the repo.
              write "global.json" (File.ReadAllText(Path.Combine(ArchitectureTests.repoRoot, "global.json")))
              write "Broken.slnx""""<Solution><Project Path="Lib/Lib.csproj" /><Project Path="App/App.csproj" /></Solution>"""
              write "Lib/Lib.csproj" (project "")
              write "Lib/Lib.cs" "public class Lib { int x = \"not a number\"; }"
              write "App/App.csproj" (project """<ProjectReference Include="../Lib/Lib.csproj" />""")
              write "App/App.cs" "public class App { }"

              let options =
                  { Options.defaults with
                      Path = Some(Path.Combine(root, "Broken.slnx"))
                      Output = Path.Combine(root, "out")
                      Cache = false
                      Quiet = true }

              try
                  match Pipeline.run ignore options with
                  | Ok _ -> failtest "analyzed a solution that does not build"
                  | Error e ->
                      let count (text: string) = e.Split(text).Length - 1
                      Expect.equal (count "The build failed:") 1 $"the build log is printed once, in:\n{e}"
                      Expect.equal (count "The project did not build.") 2 $"each project is listed, in:\n{e}"
                      Expect.stringContains e "CS0029" "the compiler error is shown"
              finally
                  try Directory.Delete(root, true) with _ -> ()
          } ]
