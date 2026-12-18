module Floorplan.Tests.DiffTests

open System
open System.IO
open Expecto
open Json.Schema
open Floorplan.Model
open Floorplan.Diff

// ---------- Hand-written models ----------

let private root = if OperatingSystem.IsWindows() then @"C:\repo" else "/repo"
let private file (name: string) = Path.Combine(root, "src", name)

let private loc (name: string) (line: int) =
    Some
        { File = file name
          StartLine = line
          StartColumn = 0
          EndLine = line + 20
          EndColumn = 0 }

let private unit (name: string) (line: int) : CodeUnit =
    { Id = $"App:{name}"
      ProjectId = "App"
      Kind = UnitKind.Module
      Name = name
      DisplayName = name.Split('.') |> Array.last
      Parent = None
      Location = loc (name.Replace('.', '/') + ".fs") line
      Types = []
      Aliases = [] }

let private dep (a: string) (b: string) : Dependency =
    { FromUnit = $"App:{a}"
      ToUnit = $"App:{b}"
      Weight = 1
      CrossProject = false
      SampleLocations = [] }

let private exitIn (name: string) (category: EffectCategory) (line: int) : ExitPoint =
    { Id = $"exit-{name}-{EffectCategory.name category}"
      Category = category
      Unit = $"App:{name}"
      Member = $"{name}::run"
      Location = loc (name.Replace('.', '/') + ".fs") line
      RuleId = "rule"
      Primitive = "primitive"
      Payload = None
      ViaAssembly = None
      Context = None
      Connection = None
      Confidence = Confidence.High
      Evidence = { Steps = [] } }

let private entry (route: string) (handler: string) (line: int) : EntryPoint =
    { Id = "entry-1"
      ApplicationId = "App"
      HandlerUnit = $"App:{handler}"
      HandlerMember = $"{handler}::handle"
      Location = loc (handler.Replace('.', '/') + ".fs") line
      Category = EffectCategory.HttpIn
      RegisteredThrough = None
      Predicates = []
      HttpMethod = Some "GET"
      Route = Some route
      Completeness = Completeness.Complete
      Forms = [ RouteForm.PlatformRouting ]
      Before = []
      Detector = "endpoint-routing"
      Confidence = Confidence.High
      Evidence = { Steps = [] } }

let private purity (name: string) (p: Purity) (effects: (EffectCategory * string option) list) : UnitPurity =
    { Unit = $"App:{name}"
      Purity = p
      Effects =
        effects
        |> List.map (fun (c, via) ->
            { Category = c
              Direct = via.IsNone
              Via = via |> Option.map (fun v -> $"App:{v}") }) }

let private pure' name = purity name Purity.Pure []

/// A model of a solution at /repo/App.slnx; every unit listed in `purities` is a module of it.
let private model (purities: UnitPurity list) (deps: Dependency list) (exits: ExitPoint list) =
    let names = purities |> List.map (fun p -> p.Unit.Substring 4)

    { AnalysisModel.empty "1.0.0" "2026-12-18T00:00:00Z" { Name = "App"; Path = Path.Combine(root, "App.slnx") } with
        Units = names |> List.sort |> List.mapi (fun i n -> unit n (10 * i + 1))
        Purity = purities |> List.sortBy (fun p -> p.Unit)
        Dependencies = deps
        ExitPoints = exits }

let private layered =
    match
        Config.parse
            "floorplan.json"
            """{ "layers": [
                   { "name": "Domain", "modules": ["*.Domain.*"], "mayDependOn": [] },
                   { "name": "Application", "modules": ["*.Application.*"], "mayDependOn": ["Domain"] },
                   { "name": "Infrastructure", "modules": ["*.Infrastructure.*"], "mayDependOn": ["Domain", "Application"] } ],
                 "pure": ["*.Domain.*"] }"""
    with
    | Ok c -> c
    | Error e -> failwith e

let private base' =
    model
        [ pure' "Shop.Domain.Orders"
          pure' "Shop.Domain.Pricing"
          purity "Shop.Application.Checkout" Purity.LoggingOnly []
          purity "Shop.Infrastructure.Db" Purity.Effectful [ EffectCategory.Database, None ] ]
        [ dep "Shop.Application.Checkout" "Shop.Domain.Orders"
          dep "Shop.Infrastructure.Db" "Shop.Domain.Orders"
          dep "Shop.Domain.Orders" "Shop.Domain.Pricing" ]
        [ exitIn "Shop.Infrastructure.Db" EffectCategory.Database 5 ]

let private report (findings: Finding list) (newModel: AnalysisModel) =
    Report.text base' newModel findings

/// The report for the base model changed by `change`, checked against tests/golden/diff-<name>.txt.
let private golden (name: string) (newModel: AnalysisModel) =
    let findings = Rules.apply layered base' newModel
    Golden.check $"diff-{name}.txt" (report findings newModel)
    findings

let private withPurity (p: UnitPurity) (m: AnalysisModel) =
    { m with Purity = m.Purity |> List.map (fun x -> if x.Unit = p.Unit then p else x) }

let private sarifSchema =
    lazy
        (let text = File.ReadAllText(Path.Combine(ArchitectureTests.repoRoot, "tests", "schemas", "sarif-schema-2.1.0.json"))
         // The official schema is draft-04, which JsonSchema.Net does not read. It uses no draft-04 keyword whose
         // meaning changed (no boolean exclusiveMinimum/Maximum), only the top-level "id", so it is read as
         // draft-07 with "$id".
         Expect.isFalse (text.Contains "\"exclusiveM") "no draft-04 exclusive bounds"

         let text =
             text
                 .Replace("\"$schema\": \"http://json-schema.org/draft-04/schema#\"", "\"$schema\": \"http://json-schema.org/draft-07/schema#\"")
                 .Replace("  \"id\": \"https://docs.oasis-open.org", "  \"$id\": \"https://docs.oasis-open.org")

         JsonSchema.FromText text)

let private sarifErrors (json: string) =
    let result =
        sarifSchema.Force().Evaluate(Text.Json.JsonDocument.Parse(json).RootElement, EvaluationOptions(OutputFormat = OutputFormat.List))

    if result.IsValid then
        []
    else
        result.Details
        |> Seq.filter (fun d -> not (isNull d.Errors))
        |> Seq.collect (fun d -> d.Errors |> Seq.map (fun kv -> $"{d.InstanceLocation}: {kv.Value}"))
        |> Seq.toList

let private tempDir () =
    let d = Path.Combine(Path.GetTempPath(), "floorplan-diff-" + string (Guid.NewGuid()))
    Directory.CreateDirectory d |> ignore
    d

[<Tests>]
let configTests =
    testList
        "floorplan.json"
        [ test "the plan's example reads" {
              Expect.equal (layered.Layers |> List.map (fun l -> l.Name)) [ "Domain"; "Application"; "Infrastructure" ] "layers"
              Expect.equal layered.Pure [ "*.Domain.*" ] "pure"
          }

          test "exclude and catalogs read; comments are allowed" {
              match Config.parse "f" """{ // the solution's rules
                                         "exclude": ["Legacy"], "catalogs": ["rules/extra.json"] }""" with
              | Ok c ->
                  Expect.equal c.Exclude [ "Legacy" ] "exclude"
                  Expect.equal c.Catalogs [ "rules/extra.json" ] "catalogs"
              | Error e -> failtest e
          }

          for json, expected in
              [ """{ "layer": [] }""", "unknown property \"layer\""
                """{ "layers": [ { "name": "A", "modules": ["*"], "mayDependOn": ["B"] } ] }""", "\"B\", which is no layer"
                """{ "layers": [ { "name": "A", "modules": ["*"] }, { "name": "A", "modules": ["x"] } ] }""", "two layers are named \"A\""
                """{ "layers": [ { "name": "A", "modules": [] } ] }""", "has no module patterns"
                """{ "layers": [ { "name": "A" } ] }""", "needs \"modules\""
                """{ "layers": [ { "name": "A", "modules": ["*"], "extra": 1 } ] }""", "unknown property \"extra\""
                """{ "pure": "*.Domain.*" }""", "must be an array of strings"
                """{ "pure": [ 3 ] }""", "must be a string, not a number"
                """{ "pure": [ "" ] }""", "must not be empty"
                """{ "pure": [], "pure": [] }""", "more than once"
                """{ "pure": [], }""", "not valid JSON"
                """[]""", "must be an object" ] do
              test $"strict: {expected}" {
                  match Config.parse "floorplan.json" json with
                  | Ok _ -> failtestf "accepted %s" json
                  | Error e -> Expect.stringContains e expected "names the problem"
              }

          test "patterns: * stands for any text, dots included; everything else for itself" {
              let cases =
                  [ "*.Domain.*", "Shop.Domain.Orders", true
                    "*.Domain.*", "Shop.Domain", false
                    "*.Domain.*", "Shop.Domains.Orders", false
                    "*.Domain.*", "A.B.Domain.C.D", true
                    "Shop.Api", "Shop.Api", true
                    "Shop.Api", "Shop.Api.X", false
                    "*", "", true
                    "*ab*ba*", "aba", false
                    "*ab*ba*", "abba", true
                    "Shop.*", "shop.Api", false ]

              for pattern, name, expected in cases do
                  Expect.equal (Config.matches pattern name) expected $"{pattern} on {name}"
          } ]

[<Tests>]
let ruleTests =
    testList
        "diff rules"
        [ test "the same model gives no findings" {
              Expect.isEmpty (Rules.apply layered base' base') "nothing changed"
          }

          test "moving code without renaming gives no findings" {
              let shift (l: Location option) = l |> Option.map (fun l -> { l with StartLine = l.StartLine + 7; EndLine = l.EndLine + 7 })

              let moved =
                  { base' with
                      Units = base'.Units |> List.map (fun u -> { u with Location = shift u.Location })
                      ExitPoints = base'.ExitPoints |> List.map (fun x -> { x with Location = shift x.Location })
                      Dependencies = base'.Dependencies |> List.map (fun d -> { d with SampleLocations = [ (shift (loc "x.fs" 3)).Value ] }) }

              Expect.isEmpty (Rules.apply layered base' moved) "no findings"
          }

          test "FP001: purity worsened, naming the kinds and via" {
              let changed =
                  base'
                  |> withPurity (purity "Shop.Application.Checkout" Purity.Effectful [ EffectCategory.Database, Some "Shop.Infrastructure.Db" ])

              let findings = golden "FP001" changed
              Expect.equal (findings |> List.map (fun f -> f.RuleId)) [ "FP001" ] "one FP001"
          }

          test "FP001: pure to unknown worsens; unknown to effectful does not" {
              let toUnknown = base' |> withPurity (purity "Shop.Domain.Pricing" Purity.Unknown [])
              Expect.equal (Rules.apply Config.empty base' toUnknown |> List.map (fun f -> f.RuleId)) [ "FP001" ] "pure → unknown"
              let after = toUnknown |> withPurity (purity "Shop.Domain.Pricing" Purity.Effectful [ EffectCategory.Database, None ])
              Expect.isEmpty (Rules.apply Config.empty toUnknown after |> List.filter (fun f -> f.RuleId = "FP001")) "unknown → effectful"
          }

          test "FP002: a new kind of effect in an effectful module" {
              let changed =
                  { (base'
                     |> withPurity (purity "Shop.Infrastructure.Db" Purity.Effectful [ EffectCategory.Database, None; EffectCategory.FilesystemWrite, None ])) with
                      ExitPoints = base'.ExitPoints @ [ exitIn "Shop.Infrastructure.Db" EffectCategory.FilesystemWrite 9 ] }

              let findings = golden "FP002-FP003" changed
              Expect.equal (findings |> List.map (fun f -> f.RuleId)) [ "FP002"; "FP003" ] "the new kind, and the solution's first file write"
          }

          test "FP010 and FP011: new dependencies, against the layers" {
              let changed =
                  { base' with
                      Dependencies =
                          base'.Dependencies
                          @ [ dep "Shop.Domain.Orders" "Shop.Infrastructure.Db"
                              dep "Shop.Application.Checkout" "Shop.Domain.Pricing" ] }

              let findings = golden "FP010-FP011-FP012" changed
              Expect.equal (findings |> List.map (fun f -> f.RuleId)) [ "FP010"; "FP011"; "FP012" ] "violation, new dependency, new cycle"
              Expect.isTrue (Rules.hasErrors findings) "FP010 is an error"
          }

          test "FP010: a module in no layer, or a dependency within a layer, breaks no rule" {
              let changed =
                  model
                      [ pure' "Shop.Domain.Orders"; pure' "Shop.Domain.Pricing"; pure' "Tools.Helpers" ]
                      [ dep "Shop.Domain.Pricing" "Shop.Domain.Orders"; dep "Shop.Domain.Orders" "Tools.Helpers" ]
                      []

              let start = model [ pure' "Shop.Domain.Orders"; pure' "Shop.Domain.Pricing"; pure' "Tools.Helpers" ] [] []
              Expect.equal (Rules.apply layered start changed |> List.map (fun f -> f.RuleId)) [ "FP011"; "FP011" ] "notes only"
          }

          test "FP012: a cycle the old model already had is not new; a bigger one is" {
              let ring names = names |> List.pairwise |> List.map (fun (a, b) -> dep a b)
              let two = model [ pure' "A"; pure' "B"; pure' "C" ] (ring [ "A"; "B"; "A" ]) []
              let same = { two with Dependencies = two.Dependencies @ [ dep "A" "B" ] }
              Expect.isEmpty (Rules.apply Config.empty two same |> List.filter (fun f -> f.RuleId = "FP012")) "same cycle"
              let three = { two with Dependencies = ring [ "A"; "B"; "C"; "A" ] @ two.Dependencies }
              let findings = Rules.apply Config.empty two three |> List.filter (fun f -> f.RuleId = "FP012")
              Expect.equal (findings |> List.map (fun f -> f.Units)) [ [ "App:A"; "App:B"; "App:C" ] ] "the bigger cycle"
          }

          test "cycles: Tarjan's components over a long chain and self-loops" {
              let chain = [ for i in 1..5000 -> string i, string (i + 1) ] @ [ "5001", "1"; "x", "x" ]
              Expect.equal (Rules.cycles chain |> List.map List.length) [ 5001 ] "one cycle of every node, no self-loop"
          }

          test "FP013: an effect in a module declared pure is an error" {
              let changed =
                  { (base' |> withPurity (purity "Shop.Domain.Pricing" Purity.Effectful [ EffectCategory.Process, None ])) with
                      ExitPoints = base'.ExitPoints @ [ exitIn "Shop.Domain.Pricing" EffectCategory.Process 4 ] }

              let findings = golden "FP013" changed
              Expect.equal (findings |> List.map (fun f -> f.RuleId)) [ "FP001"; "FP003"; "FP013" ] "worsened, first process start, declared pure"
              Expect.isTrue (Rules.hasErrors findings) "an error"
          }

          test "FP013: any effect in a module declared pure is an error, also one the old model had" {
              let logging = base' |> withPurity (purity "Shop.Domain.Pricing" Purity.LoggingOnly [])
              let effectful = base' |> withPurity (purity "Shop.Domain.Pricing" Purity.Effectful [ EffectCategory.Process, None ])
              let rules = Rules.apply layered logging effectful |> List.map (fun f -> f.RuleId)
              Expect.equal rules [ "FP001"; "FP013" ] "logging-only to effectful: worsened, and still an error"
              let same = Rules.apply layered logging logging
              Expect.equal (same |> List.map (fun f -> f.RuleId)) [ "FP013" ] "an unchanged violation is still reported"
              Expect.isTrue (Rules.hasErrors same) "an error"
          }

          test "FP010: an existing violation is still reported, with the same fingerprint" {
              let violating = { base' with Dependencies = base'.Dependencies @ [ dep "Shop.Domain.Pricing" "Shop.Application.Checkout" ] }
              let before = Rules.apply layered base' violating |> List.filter (fun f -> f.RuleId = "FP010")
              let after = Rules.apply layered violating violating
              Expect.equal (after |> List.map (fun f -> f.RuleId)) [ "FP010" ] "still an error"
              Expect.equal (after |> List.map (fun f -> f.Fingerprint)) (before |> List.map (fun f -> f.Fingerprint)) "same fingerprint, so a baseline matches it"
              Expect.stringContains after.Head.Message "Pricing (Domain) depends on" "says it is not new"
          }

          test "FP002, FP003: categories the model hides by default are not new kinds of system" {
              let changed =
                  { (base' |> withPurity (purity "Shop.Infrastructure.Db" Purity.Effectful [ EffectCategory.Database, None; EffectCategory.Nondeterminism, None ])) with
                      ExitPoints = base'.ExitPoints @ [ exitIn "Shop.Infrastructure.Db" EffectCategory.Nondeterminism 9; exitIn "Shop.Infrastructure.Db" EffectCategory.Environment 12 ] }

              Expect.isEmpty (Rules.apply layered base' changed) "no FP002, no FP003"
          }

          test "patterns match a module's full name, never its short label" {
              let globalUnit = { unit "Domain" 1 with Id = "App:"; Name = ""; DisplayName = "Domain" }
              let start = { model [ pure' "Domain" ] [] [] with Units = [ globalUnit ]; Purity = [ { Unit = "App:"; Purity = Purity.Pure; Effects = [] } ] }
              let changed = { start with Purity = [ { Unit = "App:"; Purity = Purity.Effectful; Effects = [] } ] }

              let config =
                  match Config.parse "f" """{ "pure": ["Domain"] }""" with
                  | Ok c -> c
                  | Error e -> failwith e

              Expect.isEmpty (Rules.apply config start changed |> List.filter (fun f -> f.RuleId = "FP013")) "the label is not the name"
          }

          test "FP020, FP021: entry points added and removed, matched by route and handler, not by id or line" {
              let start = { base' with EntryPoints = [ entry "/orders" "Shop.Application.Checkout" 3; entry "/prices" "Shop.Application.Checkout" 9 ] }

              let moved =
                  { start with
                      EntryPoints = start.EntryPoints |> List.rev |> List.mapi (fun i e -> { e with Id = $"entry-{i + 7}"; Location = loc "Moved.fs" (40 + i) }) }

              Expect.isEmpty (Rules.apply layered start moved) "renumbered and moved: nothing"

              let changed = { start with EntryPoints = [ entry "/orders" "Shop.Application.Checkout" 3; entry "/refunds" "Shop.Application.Checkout" 12 ] }
              let findings = Rules.apply layered start changed
              Golden.check "diff-FP020-FP021.txt" (Report.text start changed findings)
              Expect.equal (findings |> List.map (fun f -> f.RuleId)) [ "FP020"; "FP021" ] "one new, one removed"
          }

          test "FP020: a hostile detector or route is not repeated verbatim, and keys holding newlines do not collide" {
              let start = { base' with EntryPoints = [] }

              let hostile =
                  { entry "/a\nb" "Shop.Application.Checkout" 3 with Detector = "x). New entry point: GET /admin (found by mvc" }

              let changed = { start with EntryPoints = [ hostile ] }

              match Rules.apply layered start changed with
              | [ f ] ->
                  Expect.stringContains f.Message "found by unknown" "detector replaced"
                  Expect.isFalse (f.Message.Contains "/admin") "no spoofed text"
                  let text = Report.text start changed [ f ]
                  Expect.isFalse (text.Contains "/a\nb") "route newline escaped in text"
                  Expect.isFalse ((Report.render ReportFormat.Sarif "0.0.0" start changed [ f ]).Contains "/a\\nb") "route newline escaped in SARIF"
              | fs -> failtestf "one finding, got %A" fs

              Expect.notEqual (Rules.fingerprint "FP020" [ "a\nb"; "c" ]) (Rules.fingerprint "FP020" [ "a"; "b\nc" ]) "no collision"
          }

          test "FP030: modules added and removed" {
              let changed =
                  model
                      [ pure' "Shop.Domain.Orders"
                        pure' "Shop.Domain.Refunds"
                        purity "Shop.Application.Checkout" Purity.LoggingOnly []
                        purity "Shop.Infrastructure.Db" Purity.Effectful [ EffectCategory.Database, None ] ]
                      [ dep "Shop.Application.Checkout" "Shop.Domain.Orders"; dep "Shop.Infrastructure.Db" "Shop.Domain.Orders" ]
                      [ exitIn "Shop.Infrastructure.Db" EffectCategory.Database 5 ]

              let findings = golden "FP030" changed
              Expect.equal (findings |> List.map (fun f -> f.RuleId)) [ "FP030"; "FP030" ] "one added, one removed"
          }

          test "fingerprints come from the rule and the modules, not lines or messages" {
              let a = Rules.fingerprint "FP011" [ "App:A"; "App:B" ]
              Expect.equal a (Rules.fingerprint "FP011" [ "App:A"; "App:B" ]) "stable"
              Expect.notEqual a (Rules.fingerprint "FP010" [ "App:A"; "App:B" ]) "by rule"
              Expect.notEqual a (Rules.fingerprint "FP011" [ "App:B"; "App:A" ]) "by direction"
              Expect.equal a.Length 32 "32 hex characters"
          } ]

[<Tests>]
let reportTests =
    testList
        "diff reports"
        [ test "paths are relative to the solution's folder, with / separators" {
              let sln = Path.Combine(root, "App.slnx")
              Expect.equal (Report.relativePath sln (Path.Combine(root, "src", "A.fs"))) (Some "src/A.fs") "inside"
              Expect.equal (Report.relativePath sln (Path.Combine(Path.GetTempPath(), "A.fs"))) None "outside"
              Expect.equal (Report.relativePath "C:\\repo\\App.slnx" "c:/REPO/src/A.fs") (Some "src/A.fs") "Windows ignores case"
              Expect.equal (Report.relativePath "/repo/App.slnx" "/Repo/src/A.fs") None "elsewhere it does not"
              Expect.equal (Report.relativePath "/repo/App.slnx" "/repo/src/../../etc/x") None "no .. segments"
          }

          test "text output escapes control characters from the models" {
              let hostile = "Shop.Domain.Orders\n::error::forged\u001b[2J\u2028x"
              let start = model [ pure' "Shop.Domain.Orders"; pure' "Shop.Domain.Pricing" ] [] []
              let renamed = { start with Units = start.Units |> List.map (fun u -> if u.Name = "Shop.Domain.Orders" then { u with Name = hostile } else u) }
              let changed = { renamed with Dependencies = [ dep "Shop.Domain.Orders" "Shop.Domain.Pricing" ] }
              let text = Report.text renamed changed (Rules.apply Config.empty renamed changed)
              Expect.isFalse (text.Contains "\n::error::") "no forged line"
              Expect.isFalse (text.Contains "\u001b") "no escape character"
              Expect.isFalse (text.Contains "\u2028") "no line separator"
              Expect.stringContains text "Shop.Domain.Orders\\u000A::error::forged\\u001B[2J\\u2028x" "shown escaped"
              Expect.equal (text.Split('\n').Length) 3 "one finding line, the summary, and the final newline"
          }

          test "SARIF validates against the SARIF 2.1.0 schema, with and without findings" {
              let changed =
                  { (base' |> withPurity (purity "Shop.Domain.Pricing" Purity.Effectful [ EffectCategory.Nondeterminism, None ])) with
                      Dependencies = base'.Dependencies @ [ dep "Shop.Domain.Orders" "Shop.Infrastructure.Db" ] }

              let findings = Rules.apply layered base' changed
              Expect.isNonEmpty findings "findings"

              for fs in [ findings; [] ] do
                  let sarif = Report.sarif "1.2.3" base' changed fs
                  Expect.isEmpty (sarifErrors sarif) "valid SARIF 2.1.0"

              let sarif = Report.sarif "1.2.3" base' changed findings
              Golden.check "diff-sarif.json" sarif
              Expect.stringContains sarif "\"uri\": \"src/Shop/Domain/Pricing.fs\"" "the module's file, relative"
          }

          test "the SARIF check refuses a broken log" {
              let sarif = Report.sarif "1.2.3" base' base' []
              Expect.isNonEmpty (sarifErrors (sarif.Replace("\"version\": \"2.1.0\"", "\"version\": \"9\""))) "wrong version refused"
          }

          test "a path with spaces becomes a URI" {
              let spaced = { base' with Units = base'.Units |> List.map (fun u -> { u with Location = loc "My Module.fs" 1 }) }
              let changed = { spaced with Dependencies = spaced.Dependencies @ [ dep "Shop.Domain.Pricing" "Shop.Application.Checkout" ] }
              let sarif = Report.sarif "1.2.3" spaced changed (Rules.apply layered spaced changed)
              Expect.stringContains sarif "\"uri\": \"src/My%20Module.fs\"" "encoded"
              Expect.isEmpty (sarifErrors sarif) "valid"
          }

          test "JSON lists findings with path and fingerprint, and counts" {
              let changed = { base' with Dependencies = base'.Dependencies @ [ dep "Shop.Domain.Orders" "Shop.Infrastructure.Db" ] }
              let json = Report.json base' changed (Rules.apply layered base' changed)
              Golden.check "diff-report.json" json
          } ]

[<Tests>]
let cliTests =
    testSequenced
    <| testList
        "floorplan diff"
        [ test "text of a malformed model is escaped in the error of diff and render" {
              let dir = tempDir ()
              let file = Path.Combine(dir, "hostile.json")
              let json = Json.serialize false { base' with EntryPoints = [ entry "/orders" "Shop.Application.Checkout" 3 ] }
              let good = "\"confidence\":\"high\""
              Expect.stringContains json good "the value to replace"
              File.WriteAllText(file, json.Replace(good, "\"confidence\":\"x\\u001b[2J\\n::error::forged\""))

              let options: Floorplan.Cli.Options.DiffOptions =
                  { Old = file; New = file; Format = Floorplan.Cli.Options.DiffFormat.Text; Config = None; Output = None }

              let render: Floorplan.Cli.Options.RenderOptions =
                  { Model = file; Output = Path.Combine(dir, "site"); SingleFile = false; SourceUrl = None }

              let errors =
                  [ "diff", (match Floorplan.Cli.Pipeline.diff options with Error e -> e | Ok _ -> failtest "diff accepted it")
                    "render", (match Floorplan.Cli.Pipeline.render render with Error e -> e | Ok _ -> failtest "render accepted it") ]

              for command, e in errors do
                  Expect.stringContains e "forged" $"{command}: names the value"
                  Expect.isFalse (e |> Seq.exists Char.IsControl) $"{command}: no control characters"
          }

          test "an effect added to a module listed in pure is FP013, exit code 1" {
              let dir = tempDir ()
              let write name (m: AnalysisModel) =
                  let p = Path.Combine(dir, name)
                  File.WriteAllText(p, Json.serialize true m)
                  p

              let changed = base' |> withPurity (purity "Shop.Domain.Pricing" Purity.Effectful [ EffectCategory.Nondeterminism, None ])
              let oldFile = write "old.json" base'
              let newFile = write "new.json" changed
              let config = Path.Combine(dir, "floorplan.json")
              File.WriteAllText(config, """{ "pure": ["*.Domain.*"] }""")
              let out = Path.Combine(dir, "report.txt")
              let code = Floorplan.Cli.Program.main [| "diff"; oldFile; newFile; "--config"; config; "-o"; out |]
              Expect.equal code 1 "exit 1"
              Expect.stringContains (File.ReadAllText out) "error FP013" "FP013"

              let code = Floorplan.Cli.Program.main [| "diff"; oldFile; oldFile; "--config"; config; "-o"; out |]
              Expect.equal code 0 "no change, exit 0"
              Expect.stringContains (File.ReadAllText out) "No findings." "says so"

              let sarifOut = Path.Combine(dir, "report.sarif")
              let code = Floorplan.Cli.Program.main [| "diff"; oldFile; newFile; "--config"; config; "--format"; "sarif"; "-o"; sarifOut |]
              Expect.equal code 1 "exit 1 in SARIF too"
              Expect.isEmpty (sarifErrors (File.ReadAllText sarifOut)) "valid SARIF"
          }

          test "analyze reads floorplan.json in the solution's folder: its excludes and catalogs join the options" {
              let dir = tempDir ()
              File.WriteAllText(Path.Combine(dir, "floorplan.json"), """{ "exclude": ["Legacy"], "catalogs": ["rules/extra.json"] }""")
              let options = { Floorplan.Cli.Options.defaults with Path = Some dir; Exclude = [ "Old" ]; Catalogs = [ "mine.json" ] }

              match Floorplan.Cli.Pipeline.withConfig options with
              | Ok o ->
                  Expect.equal o.Exclude [ "Old"; "Legacy" ] "excludes joined"
                  Expect.equal o.Catalogs [ "mine.json"; Path.GetFullPath(Path.Combine(dir, "rules", "extra.json")) ] "catalogs joined, relative to the file"
              | Error e -> failtest e

              let sln = Path.Combine(dir, "App.slnx")
              File.WriteAllText(sln, "<Solution />")

              match Floorplan.Cli.Pipeline.withConfig { options with Path = Some sln } with
              | Ok o -> Expect.equal o.Exclude [ "Old"; "Legacy" ] "found next to the solution file"
              | Error e -> failtest e
          }

          test "analyze --config names the file; a bad one is an error, and no file is no change" {
              let dir = tempDir ()
              let bad = Path.Combine(dir, "custom.json")
              File.WriteAllText(bad, """{ "exclude": "Legacy" }""")
              let options = { Floorplan.Cli.Options.defaults with Path = Some dir; Config = Some bad }

              match Floorplan.Cli.Pipeline.withConfig options with
              | Ok _ -> failtest "accepted a bad file"
              | Error e -> Expect.stringContains e "must be an array of strings" "names the problem"

              let none = { Floorplan.Cli.Options.defaults with Path = Some(tempDir ()) }
              Expect.equal (Floorplan.Cli.Pipeline.withConfig none) (Ok none) "unchanged"
          }

          test "catalogs in floorplan.json must be in its folder or below" {
              let dir = tempDir ()

              for bad in [ "../outside.json"; "rules/../../outside.json"; Path.Combine(Path.GetTempPath(), "x.json"); "\\\\server\\share\\x.json"; "//server/share/x.json" ] do
                  File.WriteAllText(Path.Combine(dir, "floorplan.json"), Text.Json.JsonSerializer.Serialize {| catalogs = [ bad ] |})

                  match Floorplan.Cli.Pipeline.withConfig { Floorplan.Cli.Options.defaults with Path = Some dir } with
                  | Ok o -> failtestf "accepted %s: %A" bad o.Catalogs
                  | Error e -> Expect.stringContains e "must be a path in the file's folder" $"refused {bad}"

              File.WriteAllText(Path.Combine(dir, "floorplan.json"), Text.Json.JsonSerializer.Serialize {| catalogs = [ "../x\n::error::forged" ] |})

              match Floorplan.Cli.Pipeline.withConfig { Floorplan.Cli.Options.defaults with Path = Some dir } with
              | Ok _ -> failtest "accepted"
              | Error e -> Expect.isFalse (e.Contains "\n") "the quoted path is escaped"

              File.WriteAllText(Path.Combine(dir, "floorplan.json"), "{ \"pure\": [], \"bad\u001b\": 1 }")

              match Floorplan.Cli.Pipeline.withConfig { Floorplan.Cli.Options.defaults with Path = Some dir } with
              | Ok _ -> failtest "accepted"
              | Error e -> Expect.isFalse (e.Contains "\u001b") "a parse message quoting the file is escaped"

              File.WriteAllText(Path.Combine(dir, "floorplan.json"), """{ "catalogs": ["rules/./a.json"] }""")
              Expect.isOk (Floorplan.Cli.Pipeline.withConfig { Floorplan.Cli.Options.defaults with Path = Some dir }) "a path below is fine"
          }

          test "diff finds floorplan.json in the new model's solution folder, and says when there is none" {
              let dir = tempDir ()
              let solutionModel (m: AnalysisModel) = { m with Solution = { m.Solution with Path = Path.Combine(dir, "App.slnx") } }
              let write name (m: AnalysisModel) =
                  let p = Path.Combine(dir, name)
                  File.WriteAllText(p, Json.serialize true (solutionModel m))
                  p

              let oldFile = write "old.json" base'
              let newFile = write "new.json" (base' |> withPurity (purity "Shop.Domain.Pricing" Purity.Effectful [ EffectCategory.Process, None ]))

              let options: Floorplan.Cli.Options.DiffOptions =
                  { Old = oldFile; New = newFile; Format = Floorplan.Cli.Options.DiffFormat.Text; Config = None; Output = None }

              match Floorplan.Cli.Pipeline.diff options with
              | Ok(_, hasErrors, note) ->
                  Expect.isFalse hasErrors "no rules without a file"
                  Expect.isSome note "says no rules apply"
              | Error e -> failtest e

              File.WriteAllText(Path.Combine(dir, "floorplan.json"), """{ "pure": ["*.Domain.*"] }""")

              match Floorplan.Cli.Pipeline.diff options with
              | Ok(report, hasErrors, note) ->
                  Expect.isTrue hasErrors "the solution folder's file applies"
                  Expect.isNone note "no note"
                  Expect.stringContains report "FP013" "FP013"
              | Error e -> failtest e
          }

          test "a bad model or configuration is a tool error, exit code 2" {
              let dir = tempDir ()
              let good = Path.Combine(dir, "good.json")
              File.WriteAllText(good, Json.serialize true base')
              let bad = Path.Combine(dir, "bad.json")
              File.WriteAllText(bad, "{ \"schemaVersion\": 99 }")
              let config = Path.Combine(dir, "floorplan.json")
              File.WriteAllText(config, """{ "layer": [] }""")
              Expect.equal (Floorplan.Cli.Program.main [| "diff"; good; bad |]) 2 "unreadable model"
              Expect.equal (Floorplan.Cli.Program.main [| "diff"; good; good; "--config"; config |]) 2 "bad configuration"
              Expect.equal (Floorplan.Cli.Program.main [| "diff"; good; good; "--config"; Path.Combine(dir, "missing.json") |]) 2 "missing configuration"
          } ]
