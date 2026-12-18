/// The diff rules (plan section 11): what changed between two analysis models of one solution that a reviewer
/// should know about. Pure: models and the configuration in, findings out. Modules are matched by id, which holds
/// no line numbers, so code that only moves gives no findings.
namespace Floorplan.Diff

open System
open System.Security.Cryptography
open System.Text
open Floorplan.Model

/// How much a finding matters. `diff` exits 1 when any finding is an error.
[<RequireQualifiedAccess>]
type Severity =
    | Error
    | Warning
    | Note

/// One finding of a rule.
type Finding =
    { /// The rule, e.g. "FP013".
      RuleId: string
      Severity: Severity
      Message: string
      /// The modules it is about, by unit id; the first is the one it is reported at.
      Units: string list
      /// Stable across runs and line moves: from the rule and the ids (modules, or a category) it is about.
      Fingerprint: string }

/// A rule's description, for reports.
type RuleInfo =
    { Id: string
      /// A short PascalCase name, as SARIF's `name`.
      Name: string
      Severity: Severity
      Description: string }

/// The rules and their application.
module Rules =
    /// Every rule `diff` applies, in id order.
    let all =
        [ { Id = "FP001"; Name = "PurityWorsened"; Severity = Severity.Warning
            Description = "A module's purity worsened: pure to logging-only, effectful or unknown, or logging-only to effectful." }
          { Id = "FP002"; Name = "NewEffectKind"; Severity = Severity.Note
            Description = "An effectful module has a new kind of effect." }
          { Id = "FP003"; Name = "NewExternalSystemKind"; Severity = Severity.Warning
            Description = "The solution has a kind of effect it had nowhere before (e.g. its first process start)." }
          { Id = "FP010"; Name = "LayerViolation"; Severity = Severity.Error
            Description = "A new dependency breaks a layer rule of floorplan.json." }
          { Id = "FP011"; Name = "NewDependency"; Severity = Severity.Note
            Description = "A new dependency between modules that breaks no layer rule." }
          { Id = "FP012"; Name = "NewDependencyCycle"; Severity = Severity.Warning
            Description = "Modules newly depend on each other in a cycle." }
          { Id = "FP013"; Name = "EffectInPureModule"; Severity = Severity.Error
            Description = "A module that floorplan.json declares pure has an effect." }
          { Id = "FP020"; Name = "NewEntryPoint"; Severity = Severity.Note
            Description = "A new entry point: a route, a message handler, a hosted service or a process start." }
          { Id = "FP021"; Name = "EntryPointRemoved"; Severity = Severity.Warning
            Description = "An entry point the old model had is gone: whatever called it no longer reaches it." }
          { Id = "FP030"; Name = "ModuleAddedOrRemoved"; Severity = Severity.Note
            Description = "A module was added or removed." } ]

    let private info id = all |> List.find (fun r -> r.Id = id)

    /// The fingerprint of a finding: SHA-256 of the rule and its keys, in hex (32 characters).
    let fingerprint (ruleId: string) (keys: string list) =
        // Each part is prefixed with its length, so no two key lists give the same input (a key may hold "\n").
        let input = (ruleId :: keys) |> List.map (fun k -> $"{k.Length}:{k}") |> String.concat ""
        let bytes = Encoding.UTF8.GetBytes input
        Convert.ToHexString(SHA256.HashData bytes).Substring(0, 32).ToLowerInvariant()

    let private finding ruleId message (units: string list) (keys: string list) =
        { RuleId = ruleId
          Severity = (info ruleId).Severity
          Message = message
          Units = units
          Fingerprint = fingerprint ruleId keys }

    let private categoryText (c: EffectCategory) = EffectCategory.name c

    /// The modules of every strongly connected component with more than one module (Tarjan's algorithm,
    /// iterative), each sorted, over the dependencies between distinct modules.
    let cycles (dependencies: (string * string) list) : string list list =
        let edges =
            dependencies
            |> List.filter (fun (a, b) -> a <> b)
            |> List.groupBy fst
            |> List.map (fun (a, es) -> a, es |> List.map snd |> List.distinct |> List.sort |> List.toArray)
            |> Map.ofList

        let nodes = dependencies |> List.collect (fun (a, b) -> [ a; b ]) |> List.distinct |> List.sort
        let index = Collections.Generic.Dictionary<string, int>()
        let low = Collections.Generic.Dictionary<string, int>()
        let onStack = Collections.Generic.HashSet<string>()
        let stack = Collections.Generic.Stack<string>()
        let mutable next = 0
        let result = ResizeArray<string list>()

        for root in nodes do
            if not (index.ContainsKey root) then
                // Each frame: a node and the position of the next successor to visit.
                let work = Collections.Generic.Stack<string * int>()
                index[root] <- next
                low[root] <- next
                next <- next + 1
                stack.Push root
                onStack.Add root |> ignore
                work.Push((root, 0))

                while work.Count > 0 do
                    let v, i = work.Pop()
                    let succ = defaultArg (edges.TryFind v) [||]

                    if i < succ.Length then
                        work.Push((v, i + 1))
                        let w = succ[i]

                        if not (index.ContainsKey w) then
                            index[w] <- next
                            low[w] <- next
                            next <- next + 1
                            stack.Push w
                            onStack.Add w |> ignore
                            work.Push((w, 0))
                        elif onStack.Contains w then
                            low[v] <- min low[v] index[w]
                    else
                        if low[v] = index[v] then
                            let comp = ResizeArray<string>()
                            let mutable go = true

                            while go do
                                let w = stack.Pop()
                                onStack.Remove w |> ignore
                                comp.Add w
                                go <- w <> v

                            if comp.Count > 1 then
                                result.Add(comp |> Seq.sort |> Seq.toList)

                        if work.Count > 0 then
                            let parent, _ = work.Peek()
                            low[parent] <- min low[parent] low[v]

        result |> Seq.sortBy (fun c -> c.Head) |> Seq.toList

    /// The findings of every rule, from the old model to the new one, sorted by rule, then module.
    let apply (config: Config) (oldModel: AnalysisModel) (newModel: AnalysisModel) : Finding list =
        let oldUnits = oldModel.Units |> List.map (fun u -> u.Id, u) |> Map.ofList
        let newUnits = newModel.Units |> List.map (fun u -> u.Id, u) |> Map.ofList

        let nameOf (id: string) =
            match newUnits.TryFind id |> Option.orElse (oldUnits.TryFind id) with
            | Some u when u.Name <> "" -> u.Name
            | Some u -> u.DisplayName
            | None -> id

        // What layer and pure patterns match: the module's full name, as written (empty for a global namespace).
        let patternName (id: string) =
            match newUnits.TryFind id |> Option.orElse (oldUnits.TryFind id) with
            | Some u -> u.Name
            | None -> id

        // Categories the model hides by default (environment, nondeterminism) are not external systems.
        let shown (c: EffectCategory) = not (List.contains c newModel.Presentation.HiddenCategories)

        let oldPurity = oldModel.Purity |> List.map (fun p -> p.Unit, p) |> Map.ofList
        let newPurity = newModel.Purity |> List.map (fun p -> p.Unit, p) |> Map.ofList

        let effectText (e: UnitEffect) =
            match e.Via with
            | Some via when not e.Direct -> $"{categoryText e.Category} (via {nameOf via})"
            | _ -> $"{categoryText e.Category} (direct)"

        let effectsText (effects: UnitEffect list) =
            if effects.IsEmpty then "no known effect" else effects |> List.map effectText |> String.concat ", "

        let purityText (p: Purity) = Json.unionName p

        // FP001: purity worsened.
        let fp001 =
            [ for KeyValue(id, now) in newPurity do
                  match oldPurity.TryFind id with
                  | Some before ->
                      let worse =
                          match before.Purity, now.Purity with
                          | Purity.Pure, p -> p <> Purity.Pure
                          | Purity.LoggingOnly, Purity.Effectful -> true
                          | _ -> false

                      if worse then
                          yield
                              finding
                                  "FP001"
                                  $"{nameOf id} was {purityText before.Purity} and is now {purityText now.Purity}: {effectsText now.Effects}."
                                  [ id ]
                                  [ id ]
                  | None -> () ]

        // FP002: a new kind of effect in a module that already had effects.
        let fp002 =
            [ for KeyValue(id, now) in newPurity do
                  match oldPurity.TryFind id with
                  | Some before when before.Purity = Purity.Effectful && now.Purity = Purity.Effectful ->
                      let had = before.Effects |> List.map (fun e -> e.Category) |> set
                      let added = now.Effects |> List.filter (fun e -> shown e.Category && not (had.Contains e.Category))

                      if not added.IsEmpty then
                          yield finding "FP002" $"{nameOf id} has a new kind of effect: {effectsText added}." [ id ] [ id ]
                  | _ -> () ]

        // FP003: a category of exit point the solution had nowhere before.
        let fp003 =
            let had = oldModel.ExitPoints |> List.map (fun x -> x.Category) |> set

            newModel.ExitPoints
            |> List.filter (fun x -> shown x.Category && not (had.Contains x.Category))
            |> List.groupBy (fun x -> x.Category)
            |> List.sortBy (fun (c, _) -> List.findIndex ((=) c) EffectCategory.all)
            |> List.map (fun (c, xs) ->
                let units = xs |> List.map (fun x -> x.Unit) |> List.distinct |> List.sort
                let names = units |> List.map nameOf |> String.concat ", "
                finding "FP003" $"The solution has its first {categoryText c} effect, in {names}." units [ categoryText c ])

        // FP010: every dependency of the new model that breaks a layer rule; FP011: new ones that break none.
        let pairs (m: AnalysisModel) =
            m.Dependencies |> List.filter (fun d -> d.FromUnit <> d.ToUnit) |> List.map (fun d -> d.FromUnit, d.ToUnit) |> List.distinct

        let oldPairs = set (pairs oldModel)
        let added = pairs newModel |> List.filter (fun p -> not (oldPairs.Contains p)) |> List.sort

        let violation (a: string, b: string) =
            match Config.layerOf config (patternName a), Config.layerOf config (patternName b) with
            | Some la, Some lb when la.Name <> lb.Name && not (List.contains lb.Name la.MayDependOn) -> Some(la, lb)
            | _ -> None

        let fp010 =
            pairs newModel
            |> List.sort
            |> List.choose (fun (a, b) ->
                violation (a, b)
                |> Option.map (fun (la, lb) ->
                    let allowed =
                        if la.MayDependOn.IsEmpty then "none" else String.concat ", " la.MayDependOn

                    let verb = if oldPairs.Contains(a, b) then "depends" else "now depends"

                    finding
                        "FP010"
                        $"{nameOf a} ({la.Name}) {verb} on {nameOf b} ({lb.Name}); {la.Name} may depend on: {allowed}."
                        [ a; b ]
                        [ a; b ]))

        let fp011 =
            added
            |> List.filter (fun p -> (violation p).IsNone)
            |> List.map (fun (a, b) -> finding "FP011" $"{nameOf a} now depends on {nameOf b}." [ a; b ] [ a; b ])

        // FP012: a cycle of modules that no cycle of the old model contained.
        let fp012 =
            let before = cycles (pairs oldModel) |> List.map set

            cycles (pairs newModel)
            |> List.filter (fun c -> not (before |> List.exists (fun b -> Set.isSubset (set c) b)))
            |> List.map (fun c ->
                let names = c |> List.map nameOf |> String.concat ", "
                finding "FP012" $"These modules now depend on each other in a cycle: {names}." c c)

        // FP013: every module of the new model that is declared pure and has an effect.
        let fp013 =
            let hasEffect (p: UnitPurity) =
                p.Purity = Purity.Effectful || p.Purity = Purity.LoggingOnly

            [ for KeyValue(id, now) in newPurity do
                  if hasEffect now && Config.isDeclaredPure config (patternName id) then
                      yield
                          finding
                              "FP013"
                              $"{nameOf id} is declared pure in floorplan.json but is {purityText now.Purity}: {effectsText now.Effects}."
                              [ id ]
                              [ id ] ]

        // FP020, FP021: entry points added and removed. Their ids are positions, so they are matched by what they
        // are: the application, the category, the method and route, and the handler.
        let entryKey (e: EntryPoint) =
            [ e.ApplicationId
              Json.unionName e.Category
              defaultArg e.HttpMethod "-"
              defaultArg e.Route "-"
              e.HandlerMember ]

        let entryText (e: EntryPoint) =
            let what =
                match e.HttpMethod, e.Route with
                | Some m, Some r -> $"{m} {r}"
                | None, Some r -> r
                | Some m, None -> m
                | None, None -> Json.unionName e.Category

            $"{what} in {e.ApplicationId}, handled by {nameOf e.HandlerUnit}"

        // A detector is a short lower-case name (docs/entry-points.md); anything else in a hand-written model is not
        // repeated in the report.
        let detectorName (d: string) =
            if System.Text.RegularExpressions.Regex.IsMatch(d, "^[a-z][a-z0-9-]{0,39}\\z") then d else "unknown"

        let oldEntries = oldModel.EntryPoints |> List.map (fun e -> entryKey e, e) |> Map.ofList
        let newEntries = newModel.EntryPoints |> List.map (fun e -> entryKey e, e) |> Map.ofList

        let fp020 =
            [ for KeyValue(key, e) in newEntries do
                  if not (oldEntries.ContainsKey key) then
                      yield
                          finding
                              "FP020"
                              $"New entry point: {entryText e} (found by {detectorName e.Detector}, {Json.unionName e.Confidence} confidence)."
                              [ e.HandlerUnit ]
                              key ]

        let fp021 =
            [ for KeyValue(key, e) in oldEntries do
                  if not (newEntries.ContainsKey key) then
                      yield finding "FP021" $"Entry point removed: {entryText e}." [ e.HandlerUnit ] key ]

        // FP030: modules added and removed.
        let fp030 =
            [ for KeyValue(id, _) in newUnits do
                  if not (oldUnits.ContainsKey id) then
                      yield finding "FP030" $"Module added: {nameOf id}." [ id ] [ "added"; id ]
              for KeyValue(id, _) in oldUnits do
                  if not (newUnits.ContainsKey id) then
                      yield finding "FP030" $"Module removed: {nameOf id}." [ id ] [ "removed"; id ] ]

        fp001 @ fp002 @ fp003 @ fp010 @ fp011 @ fp012 @ fp013 @ fp020 @ fp021 @ fp030
        |> List.sortBy (fun f -> f.RuleId, (List.tryHead f.Units |> Option.defaultValue ""), f.Message)

    /// Whether any finding is an error: `diff` then exits 1.
    let hasErrors (findings: Finding list) =
        findings |> List.exists (fun f -> f.Severity = Severity.Error)
