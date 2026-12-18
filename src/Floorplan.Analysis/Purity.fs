/// Per-unit purity (plan section 6, milestone C): which effects a unit has, itself or through the solution's code
/// it calls, and whether it is pure, logs only, has effects, or calls through abstractions that were not followed.
/// It reads only facts about members and the exit points, so it is independent of how those were found.
module Floorplan.Analysis.Purity

open System
open System.Collections.Generic
open Floorplan.Model

/// What one member of the solution's own code does, as the effect analysis saw it. Members are named by their
/// display name ("Namespace.Type::Method"), as exit points name them.
type MemberFacts =
    { Member: string
      /// The unit the member belongs to, when it could be attributed.
      Unit: string option
      /// Members of the solution's own code it calls, or whose bodies it makes to run later (lambdas, async).
      Calls: string list
      /// True when it makes a log call.
      Logs: bool
      /// Abstract members of the solution's own code it calls that no implementation was found for.
      Unresolved: string list }

/// The purity of every unit. `logged` holds the ids of the exit points that are log calls' effects.
let classify (units: CodeUnit list) (members: MemberFacts list) (exits: ExitPoint list) (logged: Set<string>) : UnitPurity list =
    let callers = Dictionary<string, ResizeArray<string>>()

    for m in members do
        for c in List.distinct m.Calls do
            match callers.TryGetValue c with
            | true, cs -> cs.Add m.Member
            | _ -> callers[c] <- ResizeArray [ m.Member ]

    let known = HashSet<string>(members |> Seq.map (fun m -> m.Member))

    // The members an exit point's calls are in: its own, and for a log call's effects, which are reported once per
    // unit, every member of the solution's code its evidence names.
    let membersOf (x: ExitPoint) =
        if logged.Contains x.Id then
            x.Member :: [ for s in x.Evidence.Steps do if known.Contains s.Member then yield s.Member ] |> List.distinct
        else
            [ x.Member ]

    let better (d1: int, u1: string) (d2: int, u2: string) =
        d1 < d2 || (d1 = d2 && String.CompareOrdinal(u1, u2) < 0)

    /// For every member that reaches a source, the nearest one: its distance in calls and its unit (ties by unit
    /// id). A breadth-first search from all sources at once, over callers, so cycles end.
    let nearest (sources: (string * string) seq) =
        let best = Dictionary<string, int * string>()

        let mutable layer =
            sources
            |> Seq.groupBy fst
            |> Seq.map (fun (m, us) -> m, (us |> Seq.map snd |> Seq.sortWith (fun a b -> String.CompareOrdinal(a, b)) |> Seq.head))
            |> Seq.toList

        let mutable distance = 0

        for (m, u) in layer do
            best[m] <- (0, u)

        while not layer.IsEmpty do
            distance <- distance + 1
            let next = Dictionary<string, string>()

            for (m, u) in layer do
                match callers.TryGetValue m with
                | true, cs ->
                    for c in cs do
                        if not (best.ContainsKey c) then
                            match next.TryGetValue c with
                            | true, v when String.CompareOrdinal(v, u) <= 0 -> ()
                            | _ -> next[c] <- u
                | _ -> ()

            layer <- [ for kv in next -> kv.Key, kv.Value ]

            for (m, u) in layer do
                best[m] <- (distance, u)

        best

    let sourcesOf (xs: ExitPoint seq) =
        xs |> Seq.collect (fun x -> membersOf x |> List.map (fun m -> m, x.Unit))

    let byCategory =
        EffectCategory.all
        |> List.map (fun c -> c, nearest (sourcesOf (exits |> Seq.filter (fun x -> x.Category = c))))

    let effects = nearest (sourcesOf (exits |> Seq.filter (fun x -> not (logged.Contains x.Id))))

    let logs =
        nearest (
            Seq.append
                (members |> Seq.filter (fun m -> m.Logs) |> Seq.map (fun m -> m.Member, ""))
                (sourcesOf (exits |> Seq.filter (fun x -> logged.Contains x.Id)))
        )

    let unresolved =
        nearest (members |> Seq.filter (fun m -> not m.Unresolved.IsEmpty) |> Seq.map (fun m -> m.Member, ""))

    let membersByUnit =
        members
        |> List.choose (fun m -> m.Unit |> Option.map (fun u -> u, m.Member))
        |> List.groupBy fst
        |> List.map (fun (u, ms) -> u, ms |> List.map snd |> List.distinct)
        |> dict

    let ownExits = exits |> List.groupBy (fun x -> x.Unit) |> dict

    units
    |> List.sortWith (fun a b -> String.CompareOrdinal(a.Id, b.Id))
    |> List.map (fun u ->
        let mine =
            match membersByUnit.TryGetValue u.Id with
            | true, ms -> ms
            | _ -> []

        let own =
            match ownExits.TryGetValue u.Id with
            | true, xs -> xs
            | _ -> []

        let reaches (found: Dictionary<string, int * string>) = mine |> List.exists found.ContainsKey

        let unitEffects =
            byCategory
            |> List.choose (fun (c, found) ->
                if own |> List.exists (fun x -> x.Category = c) then
                    Some { Category = c; Direct = true; Via = None }
                else
                    mine
                    |> List.choose (fun m ->
                        match found.TryGetValue m with
                        | true, r -> Some r
                        | _ -> None)
                    |> List.fold (fun acc r -> match acc with Some a when not (better r a) -> acc | _ -> Some r) None
                    |> Option.map (fun (_, via) -> { Category = c; Direct = false; Via = Some via }))

        let purity =
            if reaches effects || own |> List.exists (fun x -> not (logged.Contains x.Id)) then Purity.Effectful
            elif reaches unresolved then Purity.Unknown
            elif reaches logs || not own.IsEmpty then Purity.LoggingOnly
            else Purity.Pure

        { Unit = u.Id
          Purity = purity
          Effects = unitEffects })
