/// The databases a solution's calls go to, named by the connection strings it opens, as a solution's C4 model and a
/// landscape both show them: one element per database, "ledger on db.internal:5432", whichever shows it.
module Floorplan.Architecture.Databases

open Floorplan.Model

/// A solution whose database calls are named: its slug (any name, unique among those named together) and model.
type Solution = { Slug: string; Model: AnalysisModel }

/// The exit points the website shows by default.
let private shown (model: AnalysisModel) (x: ExitPoint) =
    not (model.Presentation.HiddenCategories |> List.contains x.Category)
    && not (model.Presentation.HiddenConfidence |> List.contains x.Confidence)

/// A named database's element id.
let elementId (key: string) = $"external:database:{key}"

/// The databases the calls of one or more solutions go to, each named by the server and database in the connection
/// strings of the connections made to it (ConnectionString.database), and kept when `keep` says so of the solutions
/// that connect to it (the landscape keeps those more than one system uses). Each database call that goes to one,
/// by its solution and exit point, with the database's element id and name: the connections opened to it; a call on
/// an Entity Framework Core context whose connections all name it; and every other database call of a project (or,
/// for a project with no connection of its own, a solution) whose connections all name it.
let named (keep: string list -> bool) (parts: Solution list) : Map<string * string, string * string> =
    let projectOf (p: Solution) =
        let units = p.Model.Units |> List.map (fun u -> u.Id, u.ProjectId) |> Map.ofList
        fun (x: ExitPoint) -> units.TryFind x.Unit

    // Each known connection: its database, the solution, the project and the source.
    let connections =
        [ for p in parts do
              let project = projectOf p

              for x in p.Model.ExitPoints |> List.filter (shown p.Model) do
                  match x.Category, x.Payload, x.Connection with
                  | EffectCategory.Database, Some { Role = "connection"; Kind = PayloadKind.Literal; Value = Some text }, _
                  | EffectCategory.Database, _, Some text ->
                      match ConnectionString.database text with
                      | Some(key, name) -> yield key, name, p.Slug, project x, (p.Slug, x.Id)
                      | None -> ()
                  | _ -> () ]

    let shared =
        connections
        |> List.groupBy (fun (key, _, _, _, _) -> key)
        |> List.filter (fun (_, cs) -> keep (cs |> List.map (fun (_, _, slug, _, _) -> slug) |> List.distinct))
        |> List.map (fun (key, cs) ->
            let _, name, _, _, _ = cs.Head
            key, (elementId key, name))
        |> Map.ofList

    // A project whose connections all name one shared database: its other database uses go there as well. A
    // project with no connection of its own (a library whose Entity Framework Core context the application
    // registers) does the same with its solution's connections.
    let onlyOne (cs: (string * string * string * string option * (string * string)) list) =
        match cs |> List.map (fun (key, _, _, _, _) -> key) |> List.distinct with
        | [ key ] when shared.ContainsKey key -> Some shared[key]
        | _ -> None

    let only =
        connections
        |> List.groupBy (fun (_, _, slug, project, _) -> slug, project)
        |> List.choose (fun ((slug, project), cs) ->
            match project, onlyOne cs with
            | Some project, Some element -> Some((slug, project), element)
            | _ -> None)
        |> Map.ofList

    // Every connection made, whether or not its database is known: the solution, its project and its Entity
    // Framework Core context. A dependency's call that opens its own (Dapper's) is one.
    let made =
        [ for p in parts do
              let project = projectOf p

              for x in p.Model.ExitPoints |> List.filter (shown p.Model) do
                  match x.Category, x.Payload, x.Connection with
                  | EffectCategory.Database, Some { Role = "connection" }, _
                  | EffectCategory.Database, _, Some _ -> yield p.Slug, project x, x.Context
                  | _ -> () ]

    // Projects that make a connection of their own.
    let connected =
        made |> List.choose (fun (slug, project, _) -> project |> Option.map (fun pr -> slug, pr)) |> Set.ofList

    // A context given connection strings that all name one shared database: the calls made on it go there, whatever
    // other databases its project or solution connects to. A context given another (or one not known) has its calls
    // go to no shared database.
    let contextOf =
        let ids = parts |> List.map (fun p -> p.Slug, p.Model.ExitPoints |> List.map (fun x -> (p.Slug, x.Id), x.Context) |> Map.ofList) |> Map.ofList
        let contextOfSource (slug: string) (source: string * string) = ids[slug].TryFind source |> Option.flatten

        let known =
            connections
            |> List.choose (fun ((_, _, slug, _, source) as c) -> contextOfSource slug source |> Option.map (fun context -> (slug, context), c))
            |> List.groupBy fst
            |> List.map (fun (k, cs) -> k, onlyOne (List.map snd cs))
            |> Map.ofList

        made
        |> List.choose (fun (slug, _, context) -> context |> Option.map (fun c -> slug, c))
        |> List.distinct
        |> List.map (fun k -> k, known.TryFind k |> Option.flatten)
        |> Map.ofList

    let solutionOnly =
        connections
        |> List.groupBy (fun (_, _, slug, _, _) -> slug)
        |> List.choose (fun (slug, cs) -> onlyOne cs |> Option.map (fun element -> slug, element))
        |> Map.ofList

    let databaseOf slug project =
        match only.TryFind(slug, project) with
        | Some element -> Some element
        | None when not (connected.Contains(slug, project)) -> solutionOnly.TryFind slug
        | None -> None

    [ for (key, _, _, _, source) in connections do
          match shared.TryFind key with
          | Some element -> yield source, element
          | None -> ()

      for p in parts do
          let project = projectOf p

          for x in p.Model.ExitPoints |> List.filter (shown p.Model) do
              // A call that opens its own connection (Dapper's) goes where that connection goes, above.
              if x.Category = EffectCategory.Database && x.Connection.IsNone then
                  let element =
                      match x.Context |> Option.bind (fun c -> contextOf.TryFind(p.Slug, c)) with
                      | Some ofContext -> ofContext
                      | None -> project x |> Option.bind (databaseOf p.Slug)

                  match element with
                  | Some element -> yield (p.Slug, x.Id), element
                  | None -> () ]
    |> Map.ofList
