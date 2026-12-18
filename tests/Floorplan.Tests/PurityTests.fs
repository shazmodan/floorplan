module Floorplan.Tests.PurityTests

open Expecto
open Floorplan.Model
open Floorplan.Analysis
open Floorplan.Analysis.Purity

let private unit (id: string) : CodeUnit =
    { Id = id
      ProjectId = "P"
      Kind = UnitKind.Module
      Name = id
      DisplayName = id
      Parent = None
      Location = None
      Types = []
      Aliases = [] }

let private exit (id: string) (unitId: string) (memberName: string) (category: EffectCategory) : ExitPoint =
    { Id = id
      Category = category
      Unit = unitId
      Member = memberName
      Location = None
      RuleId = "rule"
      Primitive = "primitive"
      Payload = None
      ViaAssembly = None
      Context = None
      Connection = None
      Confidence = Confidence.High
      Evidence = { Steps = [] } }

let private fact (memberName: string) (unitId: string) (calls: string list) : MemberFacts =
    { Member = memberName
      Unit = Some unitId
      Calls = calls
      Logs = false
      Unresolved = [] }

let private ofUnit (results: UnitPurity list) (id: string) =
    match results |> List.filter (fun r -> r.Unit = id) with
    | [ r ] -> r
    | rs -> failtestf "expected one result for %s, found %d" id rs.Length

/// The plan's Effects fixture (M4 acceptance), as facts: A reads a file, B calls A, C is pure, D calls an interface
/// member only, E logs only, F reads the clock.
let private planFixture () =
    let units = [ "A"; "B"; "C"; "D"; "E"; "F" ] |> List.map unit

    let members =
        [ fact "A::read" "A" []
          fact "B::run" "B" [ "A::read" ]
          fact "C::add" "C" []
          { fact "D::save" "D" [] with Unresolved = [ "D.IStore::Save" ] }
          { fact "E::note" "E" [] with Logs = true }
          fact "F::now" "F" [] ]

    let exits =
        [ exit "exit-1" "A" "A::read" EffectCategory.FilesystemRead
          exit "exit-2" "F" "F::now" EffectCategory.Nondeterminism ]

    classify units members exits Set.empty

[<Tests>]
let tests =
    testList
        "purity"
        [ test "a direct effect makes a unit effectful, its effect direct" {
              let a = ofUnit (planFixture ()) "A"
              Expect.equal a.Purity Purity.Effectful "A"
              Expect.equal a.Effects [ { Category = EffectCategory.FilesystemRead; Direct = true; Via = None } ] "A's effect"
          }

          test "a unit that calls an effectful unit has its effect, via that unit" {
              let b = ofUnit (planFixture ()) "B"
              Expect.equal b.Purity Purity.Effectful "B"
              Expect.equal b.Effects [ { Category = EffectCategory.FilesystemRead; Direct = false; Via = Some "A" } ] "B's effect"
          }

          test "a unit with no effect, log call or unresolved call is pure" {
              let c = ofUnit (planFixture ()) "C"
              Expect.equal c.Purity Purity.Pure "C"
              Expect.isEmpty c.Effects "no effects"
          }

          test "an unresolved abstract call and no known effect is unknown" {
              Expect.equal (ofUnit (planFixture ()) "D").Purity Purity.Unknown "D"
          }

          test "log calls and nothing else are logging-only" {
              Expect.equal (ofUnit (planFixture ()) "E").Purity Purity.LoggingOnly "E"
          }

          test "the clock is an effect (nondeterminism)" {
              let f = ofUnit (planFixture ()) "F"
              Expect.equal f.Purity Purity.Effectful "F"
              Expect.equal (f.Effects |> List.map (fun e -> e.Category)) [ EffectCategory.Nondeterminism ] "F's category"
          }

          test "every unit has one result, sorted by id" {
              let results = planFixture ()
              Expect.equal (results |> List.map (fun r -> r.Unit)) [ "A"; "B"; "C"; "D"; "E"; "F" ] "units"
          }

          test "mutual recursion with an effect on one side makes both effectful and ends" {
              let units = [ unit "Ping"; unit "Pong" ]

              let members =
                  [ fact "Ping::ping" "Ping" [ "Pong::pong" ]
                    fact "Pong::pong" "Pong" [ "Ping::ping" ] ]

              let results = classify units members [ exit "exit-1" "Pong" "Pong::pong" EffectCategory.FilesystemWrite ] Set.empty
              Expect.equal (ofUnit results "Ping").Purity Purity.Effectful "Ping"
              Expect.equal (ofUnit results "Pong").Purity Purity.Effectful "Pong"
              Expect.equal (ofUnit results "Ping").Effects [ { Category = EffectCategory.FilesystemWrite; Direct = false; Via = Some "Pong" } ] "via Pong"
          }

          test "a cycle with no effect is pure" {
              let units = [ unit "X"; unit "Y" ]
              let members = [ fact "X::x" "X" [ "Y::y" ]; fact "Y::y" "Y" [ "X::x" ] ]
              let results = classify units members [] Set.empty
              Expect.equal (results |> List.map (fun r -> r.Purity)) [ Purity.Pure; Purity.Pure ] "both pure"
          }

          test "via names the nearest unit with the effect, ties by id" {
              let units = [ "Top"; "Mid"; "Far"; "Near2"; "Near1" ] |> List.map unit

              let members =
                  [ fact "Top::run" "Top" [ "Mid::run"; "Near2::run"; "Near1::run" ]
                    fact "Mid::run" "Mid" [ "Far::run" ]
                    fact "Far::run" "Far" []
                    fact "Near2::run" "Near2" []
                    fact "Near1::run" "Near1" [] ]

              let exits =
                  [ exit "exit-1" "Far" "Far::run" EffectCategory.HttpOut
                    exit "exit-2" "Near2" "Near2::run" EffectCategory.HttpOut
                    exit "exit-3" "Near1" "Near1::run" EffectCategory.HttpOut ]

              let top = ofUnit (classify units members exits Set.empty) "Top"
              Expect.equal top.Effects [ { Category = EffectCategory.HttpOut; Direct = false; Via = Some "Near1" } ] "nearest, then lowest id"
          }

          test "a direct effect wins over the same category through a callee" {
              let units = [ unit "A"; unit "B" ]
              let members = [ fact "A::run" "A" [ "B::run" ]; fact "B::run" "B" [] ]

              let exits =
                  [ exit "exit-1" "A" "A::run" EffectCategory.Database
                    exit "exit-2" "B" "B::run" EffectCategory.Database ]

              let a = ofUnit (classify units members exits Set.empty) "A"
              Expect.equal a.Effects [ { Category = EffectCategory.Database; Direct = true; Via = None } ] "direct"
          }

          test "effects are listed in the categories' order" {
              let units = [ unit "A" ]

              let exits =
                  [ exit "exit-1" "A" "A::run" EffectCategory.Nondeterminism
                    exit "exit-2" "A" "A::run" EffectCategory.HttpOut ]

              let a = ofUnit (classify units [ fact "A::run" "A" [] ] exits Set.empty) "A"
              Expect.equal (a.Effects |> List.map (fun e -> e.Category)) [ EffectCategory.HttpOut; EffectCategory.Nondeterminism ] "order"
          }

          test "the effects of log calls make a unit logging-only, and are listed" {
              let units = [ unit "E"; unit "Caller" ]

              let members =
                  [ { fact "E::note" "E" [] with Logs = true }
                    fact "Caller::run" "Caller" [ "E::note" ] ]

              let results = classify units members [ exit "exit-1" "E" "E::note" EffectCategory.FilesystemWrite ] (Set.ofList [ "exit-1" ])
              let e = ofUnit results "E"
              Expect.equal e.Purity Purity.LoggingOnly "E"
              Expect.equal e.Effects [ { Category = EffectCategory.FilesystemWrite; Direct = true; Via = None } ] "listed"
              Expect.equal (ofUnit results "Caller").Purity Purity.LoggingOnly "logging propagates to callers"
          }

          test "a log exit point counts for every member its evidence names" {
              let units = [ unit "E"; unit "Caller" ]

              let members =
                  [ { fact "E::first" "E" [] with Logs = true }
                    { fact "E::second" "E" [] with Logs = true }
                    fact "Caller::run" "Caller" [ "E::second" ] ]

              let step m : EvidenceStep = { Description = "logs"; Member = m; Assembly = "App"; Location = None }
              let x = { exit "exit-1" "E" "E::first" EffectCategory.Network with Evidence = { Steps = [ step "E::first"; step "E::second"; step "Lib::Write" ] } }
              let caller = ofUnit (classify units members [ x ] (Set.ofList [ "exit-1" ])) "Caller"
              Expect.equal caller.Effects [ { Category = EffectCategory.Network; Direct = false; Via = Some "E" } ] "via E's second log call"
          }

          test "an effect besides log calls is effectful" {
              let units = [ unit "A" ]
              let members = [ { fact "A::run" "A" [] with Logs = true } ]
              let a = ofUnit (classify units members [ exit "exit-1" "A" "A::run" EffectCategory.Process ] Set.empty) "A"
              Expect.equal a.Purity Purity.Effectful "effectful"
          }

          test "a known effect wins over an unresolved call" {
              let units = [ unit "A" ]
              let members = [ { fact "A::run" "A" [] with Unresolved = [ "I::M" ] } ]
              let a = ofUnit (classify units members [ exit "exit-1" "A" "A::run" EffectCategory.Process ] Set.empty) "A"
              Expect.equal a.Purity Purity.Effectful "effectful"
          }

          test "an unresolved call wins over log calls, and propagates to callers" {
              let units = [ unit "A"; unit "B" ]
              let members = [ { fact "A::run" "A" [] with Unresolved = [ "I::M" ]; Logs = true }; fact "B::run" "B" [ "A::run" ] ]
              let results = classify units members [] Set.empty
              Expect.equal (ofUnit results "A").Purity Purity.Unknown "A"
              Expect.equal (ofUnit results "B").Purity Purity.Unknown "B"
          }

          test "an exit point counts for its unit even when its member is attributed elsewhere" {
              let units = [ unit "A"; unit "B" ]
              let a = ofUnit (classify units [ fact "B::run" "B" [] ] [ exit "exit-1" "A" "B::run" EffectCategory.Process ] Set.empty) "A"
              Expect.equal a.Effects [ { Category = EffectCategory.Process; Direct = true; Via = None } ] "direct in A"
          } ]

/// The Effects fixture's Effects.Purity modules, analyzed.
let private fixture (name: string) =
    let model = ExitPointTests.effectsModel.Force()
    let id = $"Effects.App:Effects.Purity.{name}"

    match model.Purity |> List.tryFind (fun p -> p.Unit = id) with
    | Some p -> p
    | None -> failtestf "no purity for %s; units: %A" id (model.Purity |> List.map (fun p -> p.Unit))

[<Tests>]
let fixtureTests =
    testSequenced
    <| testList
        "purity of the Effects fixture"
        [ test "A reads a file directly" {
              let a = fixture "A"
              Expect.equal a.Purity Purity.Effectful "A"
              Expect.equal a.Effects [ { Category = EffectCategory.FilesystemRead; Direct = true; Via = None } ] "A"
          }

          test "B has A's file effect, via A" {
              let b = fixture "B"
              Expect.equal b.Purity Purity.Effectful "B"
              Expect.equal b.Effects [ { Category = EffectCategory.FilesystemRead; Direct = false; Via = Some "Effects.App:Effects.Purity.A" } ] "B"
          }

          test "C is pure" { Expect.equal (fixture "C").Purity Purity.Pure "C" }

          test "an interface call resolved to a pure implementation is followed, and pure" {
              Expect.equal (fixture "G").Purity Purity.Pure "G"
          }

          test "D calls an interface member only and is unknown" { Expect.equal (fixture "D").Purity Purity.Unknown "D" }

          test "E logs only" { Expect.equal (fixture "E").Purity Purity.LoggingOnly "E" }

          test "F reads the clock" {
              let f = fixture "F"
              Expect.equal f.Purity Purity.Effectful "F"
              Expect.equal (f.Effects |> List.map (fun e -> e.Category)) [ EffectCategory.Nondeterminism ] "F"
          }

          test "mutually recursive Ping and Pong are both effectful" {
              Expect.equal (fixture "Cycle.Ping").Purity Purity.Effectful "Ping"
              Expect.equal (fixture "Cycle.Pong").Purity Purity.Effectful "Pong"
          }

          test "printfn is an effect (the console)" {
              let p = fixture "Printer"
              Expect.equal p.Purity Purity.Effectful "Printer"
          }

          test "every unit of the model has a purity" {
              let model = ExitPointTests.effectsModel.Force()
              Expect.equal (model.Purity |> List.map (fun p -> p.Unit)) (model.Units |> List.map (fun u -> u.Id)) "one per unit, in id order"
          } ]
