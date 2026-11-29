/// The C4 model of an analyzed solution (docs/c4-plan.md): its four levels, derived from the analysis model's
/// projects, units, dependencies, entry points and exit points. Nothing here knows a language or a library: an
/// external system is named after what the analysis found (a URL's host, the namespace of the primitive that
/// reaches it), never after a list of known products.
module Floorplan.Architecture.C4

open System
open System.Collections.Generic
open Floorplan.Model
open Floorplan.Layout

/// The id of the element that stands for the solution.
[<Literal>]
let SystemId = "system"

/// The type part of a member, "Namespace.Type::Method" -> "Namespace.Type".
let private typeOf (memberName: string) =
    match memberName.IndexOf "::" with
    | -1 -> memberName
    | i -> memberName.Substring(0, i)

/// The namespace of a member's type, nested types included in their outer type.
let private namespaceOf (memberName: string) =
    let outer = (typeOf memberName).Split('/').[0]

    match outer.LastIndexOf '.' with
    | -1 -> ""
    | i -> outer.Substring(0, i)

/// A namespace of the platform itself, whose primitives name no system of their own.
let private isPlatform (ns: string) = ns = "System" || ns.StartsWith "System."

/// The host of an absolute URL at the start of a payload.
let private hostOf (payload: Payload option) =
    match payload |> Option.bind (fun p -> p.Value) with
    | Some value when value.StartsWith "http://" || value.StartsWith "https://" ->
        let rest = value.Substring(value.IndexOf "//" + 2)
        let host = rest.Split([| '/'; '?'; '#'; '{' |]).[0]
        if host = "" || host.Contains "…" then None else Some host
    | _ -> None

/// An external system: its id, name, technology, and what it is.
type private External =
    { Key: string
      Name: string
      Description: string }

let private generic (key: string) (name: string) (description: string) =
    { Key = key
      Name = name
      Description = description }

/// What the solution itself declares and builds, which names no external system: its namespaces and assemblies.
type private Solution =
    { Namespaces: Set<string>
      Assemblies: Set<string> }

/// The library a primitive belongs to, when it is neither the platform's nor the solution's own (a Refit
/// interface is declared in the solution).
let private libraryIn (solution: Solution) (x: ExitPoint) =
    let ns = namespaceOf x.Primitive
    if ns = "" || isPlatform ns || solution.Namespaces.Contains ns then None else Some ns

/// One library's namespaces named once: a namespace under another library's (Azure.Storage.Blobs.Specialized
/// under Azure.Storage.Blobs) is that library.
let private rootsOf (libraries: string list) =
    let all = libraries |> List.distinct

    fun (ns: string) ->
        all
        |> List.filter (fun other -> other <> ns && ns.StartsWith(other + "."))
        |> List.sortBy (fun other -> other.Length)
        |> List.tryHead
        |> Option.defaultValue ns

/// What an exit point reaches: the system the call talks to, not the library it goes through.
let private externalOf (library: ExitPoint -> string option) (x: ExitPoint) : External =
    match x.Category with
    | EffectCategory.HttpOut ->
        match hostOf x.Payload, library x with
        | Some host, _ -> generic $"http:{host}" host "An HTTP service"
        | None, Some lib -> generic $"library:{lib}" lib "A service reached through its client library"
        | None, None -> generic "http" "HTTP services" "HTTP services whose address is not known"
    | EffectCategory.Database ->
        match library x with
        | Some lib -> generic $"library:{lib}" lib "A database reached through its client library"
        | None -> generic "database" "Database" "A database reached through the platform's data access"
    | EffectCategory.Network ->
        match library x with
        | Some lib -> generic $"library:{lib}" lib "A service reached through its client library"
        | None -> generic "network" "Network" "Hosts reached over the network"
    | EffectCategory.FilesystemRead
    | EffectCategory.FilesystemWrite -> generic "filesystem" "File system" "Files and directories"
    | EffectCategory.HttpIn
    | EffectCategory.Background -> generic "other" "Other systems" "Systems the application reaches"
    | EffectCategory.Process -> generic "processes" "Operating system" "Processes the application starts or inspects"
    | EffectCategory.Native -> generic "native" "Native libraries" "Code outside .NET, called through P/Invoke"
    | EffectCategory.Environment -> generic "environment" "Environment" "Environment variables and the machine"
    | EffectCategory.Nondeterminism -> generic "clock" "Clock and randomness" "Time and random numbers"

/// What a call of a category does, as a relationship's description.
let private verb (category: EffectCategory) =
    match category with
    | EffectCategory.HttpOut -> "sends HTTP requests"
    | EffectCategory.Database -> "reads and writes data"
    | EffectCategory.Network -> "sends and receives over the network"
    | EffectCategory.FilesystemRead -> "reads files"
    | EffectCategory.FilesystemWrite -> "writes files"
    | EffectCategory.Process -> "starts or inspects processes"
    | EffectCategory.Native -> "calls native code"
    | EffectCategory.Environment -> "reads the environment"
    | EffectCategory.Nondeterminism -> "reads the clock or random numbers"
    | EffectCategory.HttpIn -> "receives HTTP requests"
    | EffectCategory.Background -> "runs background work"

/// How a call of a category is made, from the library it goes through.
let private technologyOf (solution: Solution) (library: ExitPoint -> string option) (x: ExitPoint) =
    match x.ViaAssembly |> Option.filter (fun a -> not (solution.Assemblies.Contains a)), library x with
    | Some via, _ -> Some via
    | None, Some lib -> Some lib
    | None, None ->
        match x.Category with
        | EffectCategory.HttpOut -> Some "HTTP"
        | _ -> None

/// Technologies joined for a label: the first few, and how many more there are.
let private joined (technologies: string list) =
    match technologies |> List.distinct |> List.sort with
    | [] -> None
    | few when few.Length <= 3 -> Some(String.Join(", ", few))
    | many -> Some(String.Join(", ", List.truncate 3 many) + $" and {many.Length - 3} more")

/// The library an entry point is registered with or receives through, when it is neither the platform's nor
/// the solution's own.
let private entryLibraryIn (solution: Solution) (e: EntryPoint) =
    e.RegisteredThrough
    |> Option.bind (fun t ->
        let ns = namespaceOf t
        if ns = "" || isPlatform ns || solution.Namespaces.Contains ns then None else Some ns)

/// Who or what makes an entry point run, and what it does: a person for HTTP; for a message, the system its
/// library reaches (the same element as the calls sent through that library), the network when the platform's
/// own sockets receive it, or a message broker when nothing names it; the file system for a watched folder.
/// Background work starts by itself and has no caller.
let private callerOf (library: EntryPoint -> string option) (e: EntryPoint) : (C4Kind * External * string) option =
    match e.Category with
    | EffectCategory.HttpIn ->
        Some(C4Kind.Person, generic "user" "User" "A person or client calling the HTTP endpoints", "sends HTTP requests to")
    | EffectCategory.Network ->
        match library e, e.RegisteredThrough with
        | Some lib, _ ->
            Some(C4Kind.ExternalSystem, generic $"library:{lib}" lib "A service reached through its client library", "delivers messages to")
        | None, Some through when isPlatform (namespaceOf through) ->
            Some(C4Kind.ExternalSystem, generic "network" "Network" "Hosts reached over the network", "sends messages to")
        | None, _ ->
            Some(
                C4Kind.ExternalSystem,
                generic "messaging" "Message broker" "The broker or service that delivers messages",
                "delivers messages to"
            )
    | EffectCategory.FilesystemRead
    | EffectCategory.FilesystemWrite ->
        Some(C4Kind.ExternalSystem, generic "filesystem" "File system" "Files and directories", "notifies of changed files")
    | _ -> None

/// The exit points shown by default: the website hides some categories and low-confidence ones.
let private shown (model: AnalysisModel) (x: ExitPoint) =
    not (model.Presentation.HiddenCategories |> List.contains x.Category)
    && not (model.Presentation.HiddenConfidence |> List.contains x.Confidence)

let private element (id: string) (kind: C4Kind) (name: string) (description: string) : C4Element =
    { Id = id
      Kind = kind
      Name = name
      Technology = None
      Description = description
      Parent = None
      Tags = []
      Sources = [] }

/// "A" or "An" before a word, by how it is said: "an F# module", "a C# namespace".
let private article (word: string) =
    if word.Length > 0 && "AEFHILMNORSXaeiou".IndexOf word[0] >= 0 && (word.Length = 1 || not (Char.IsLower word[1]) || "aeiou".IndexOf (Char.ToLower word[0]) >= 0) then "An" else "A"

let private languageName (language: Language) =
    match language with
    | Language.FSharp -> "F#"
    | Language.CSharp -> "C#"
    | Language.OtherLanguage -> "other language"

let private idOf (kind: C4Kind) (ext: External) =
    (if kind = C4Kind.Person then "person:" else "external:") + ext.Key

/// The id of a project's container.
let containerId (projectId: string) = "container:" + projectId

/// A relationship as found, before relationships with the same ends and description are merged.
type private Link =
    { From: string
      To: string
      Description: string
      Technology: string option
      Source: string }

let private merge (links: Link list) : C4Relationship list =
    links
    |> List.groupBy (fun l -> l.From, l.To, l.Description)
    |> List.map (fun ((from, target, description), ls) ->
        { From = from
          To = target
          Description = description
          Technology = joined (ls |> List.choose (fun l -> l.Technology))
          Sources = ls |> List.map (fun l -> l.Source) |> List.distinct |> List.sort })
    |> List.sortBy (fun r -> r.From, r.To, r.Description)

/// The path of a URL, without its scheme and host: what another application's route would be.
let private pathOf (url: string) =
    if url.StartsWith "http://" || url.StartsWith "https://" then
        let rest = url.Substring(url.IndexOf "//" + 2)

        match rest.IndexOf '/' with
        | -1 -> "/"
        | i -> rest.Substring i
    elif url.StartsWith "/" then
        url
    else
        "/" + url

/// What an application is, from how its code is started: the kinds of its entry points.
let private kindsOf (entries: EntryPoint list) =
    let has (categories: EffectCategory list) =
        entries |> List.exists (fun e -> List.contains e.Category categories)

    [ if has [ EffectCategory.HttpIn ] then "web application"
      if has [ EffectCategory.Network ] then "message consumer"
      if has [ EffectCategory.FilesystemRead; EffectCategory.FilesystemWrite ] then "file watcher"
      if has [ EffectCategory.Background ] then "background worker" ]

let private sentence (kinds: string list) =
    match kinds with
    | [] -> "An application"
    | [ one ] -> $"A {one}"
    | many -> "A " + String.Join(", ", List.take (many.Length - 1) many) + " and " + List.last many

/// Another system of a landscape (docs/landscape-plan.md): its slug and name.
type OtherSystem = { Slug: string; Name: string }

/// What a landscape found about the solution's calls: the exit points another system of it receives (with what the
/// call does there, e.g. "sends HTTP requests to /orders/{id}"), and the entry points other systems call.
type Known =
    { Sends: Map<string, OtherSystem * string>
      Receives: Map<string, OtherSystem list> }

/// Nothing known: a solution analyzed alone.
let alone = { Sends = Map.empty; Receives = Map.empty }

/// The external system that stands for another system of the landscape.
let private landscapeSystem (other: OtherSystem) =
    { Key = $"system:{other.Slug}"
      Name = other.Name
      Description = $"The {other.Name} system, in the same landscape" }

/// Everything the levels are derived from, worked out once.
type private Facts =
    { Known: Known
      Model: AnalysisModel
      Exits: ExitPoint list
      Solution: Solution
      Library: ExitPoint -> string option
      /// The library an entry point receives through, named as `Library` names an exit point's.
      EntryLibrary: EntryPoint -> string option
      /// The containers each exit point belongs to: its application's, or for library code, the applications
      /// whose entry points reach it (every one that references the library, when none is traced to it).
      ContainersOf: ExitPoint -> string list
      /// The projects that are containers: applications, and libraries no application references.
      Containers: Project list
      /// The units of a container's code: its project's and those of every project it references.
      UnitsOf: string -> Set<string> }

let private factsOf (known: Known) (model: AnalysisModel) : Facts =
    let exits = model.ExitPoints |> List.filter (shown model)

    let solution =
        { Namespaces = model.Units |> List.map (fun u -> u.Name) |> Set.ofList
          Assemblies = model.Projects |> List.map (fun p -> p.Name) |> Set.ofList }

    let root =
        rootsOf ((exits |> List.choose (libraryIn solution)) @ (model.EntryPoints |> List.choose (entryLibraryIn solution)))
    let projects = model.Projects |> List.filter (fun p -> not p.IsTestProject)
    let byId = projects |> List.map (fun p -> p.Id, p) |> Map.ofList
    let projectOfUnit = model.Units |> List.map (fun u -> u.Id, u.ProjectId) |> Map.ofList

    // Every project a project references, directly or not, itself included.
    let rec closure (seen: Set<string>) (id: string) =
        if seen.Contains id then
            seen
        else
            match byId.TryFind id with
            | Some p -> p.ProjectReferences |> List.fold closure (seen.Add id)
            | None -> seen.Add id

    let applications = projects |> List.filter (fun p -> p.IsApplication)
    let closures = applications |> List.map (fun a -> a.Id, closure Set.empty a.Id) |> Map.ofList

    let usedBy (projectId: string) =
        applications |> List.filter (fun a -> closures[a.Id].Contains projectId) |> List.map (fun a -> a.Id)

    let applicationOfEntry = model.EntryPoints |> List.map (fun e -> e.Id, e.ApplicationId) |> Map.ofList

    let reachedBy =
        model.Traces
        |> List.collect (fun t ->
            match applicationOfEntry.TryFind t.EntryPointId with
            | Some app -> t.ExitPointIds |> List.map (fun x -> x, app)
            | None -> [])
        |> List.groupBy fst
        |> List.map (fun (x, apps) -> x, apps |> List.map snd |> Set.ofList)
        |> Map.ofList

    let containers =
        applications @ (projects |> List.filter (fun p -> not p.IsApplication && (usedBy p.Id).IsEmpty))

    let containersOf (x: ExitPoint) =
        match projectOfUnit.TryFind x.Unit with
        | None -> []
        | Some p when byId.TryFind p |> Option.exists (fun p -> p.IsApplication) -> [ containerId p ]
        | Some p ->
            let users = usedBy p
            let traced = users |> List.filter (fun a -> reachedBy.TryFind x.Id |> Option.exists (fun s -> s.Contains a))

            match traced, users with
            | _ :: _, _ -> traced |> List.map containerId
            | [], _ :: _ -> users |> List.map containerId
            | [], [] -> [ containerId p ]

    { Known = known
      Model = model
      Exits = exits
      Solution = solution
      Library = fun x -> libraryIn solution x |> Option.map root
      EntryLibrary = fun e -> entryLibraryIn solution e |> Option.map root
      ContainersOf = containersOf
      Containers = containers
      UnitsOf =
        let byContainer =
            containers
            |> List.map (fun p ->
                let own = closure Set.empty p.Id
                containerId p.Id, model.Units |> List.filter (fun u -> own.Contains u.ProjectId) |> List.map (fun u -> u.Id) |> Set.ofList)
            |> Map.ofList

        fun c -> byContainer.TryFind c |> Option.defaultValue Set.empty }

/// The id of a unit's component in a container: a library's unit is a component of each container that has it.
let componentId (container: string) (unitId: string) = $"component:{container.Substring 10}|{unitId}"

/// The type a member is declared by, as people know it: compiler-generated nested types (an async method's state
/// machine, a lambda's closure class, an F# closure) stand for the type they are nested in.
let codeTypeOf (memberName: string) =
    let parts = (typeOf memberName).Split('/')

    let generated (name: string) =
        name.StartsWith "<" || name.Contains "@" || name.Contains "$" || name.Contains "__"

    parts |> Array.skip 1 |> Array.takeWhile (generated >> not) |> Array.append [| parts[0] |] |> String.concat "/"

/// The id of a type's code element in a component.
let codeId (componentKey: string) (typeName: string) = $"code:{componentKey.Substring 10}|{typeName}"

/// The simple name of a type, without namespace or enclosing types.
let private simpleName (typeName: string) =
    let last = typeName.Split('/') |> Array.last
    match last.LastIndexOf '.' with
    | -1 -> last
    | i -> last.Substring(i + 1)

/// Level 1 to 4: the solution as one system, its containers, their components and their code, who calls them
/// and what they use.
let private elementsAndLinks (facts: Facts) : C4Element list * Link list =
    let model = facts.Model
    let units = model.Units |> List.map (fun u -> u.Id, u) |> Map.ofList

    // The component of a unit in a container, or the container itself for a unit it does not have.
    let partOf (container: string) (unitId: string) =
        if (facts.UnitsOf container).Contains unitId then componentId container unitId else container

    // The code element of a member in its unit's component.
    let codeOf (container: string) (unitId: string) (memberName: string) =
        match partOf container unitId with
        | c when c.StartsWith "component:" -> codeId c (codeTypeOf memberName)
        | other -> other
    let applications = model.Projects |> List.filter (fun p -> p.IsApplication)

    let system =
        { element SystemId C4Kind.SoftwareSystem model.Solution.Name
              $"The {model.Solution.Name} solution: {applications.Length} applications in {model.Projects.Length} projects" with
            Sources = model.Projects |> List.map (fun p -> p.Id) }

    let containerElements =
        facts.Containers
        |> List.map (fun p ->
            let entries = model.EntryPoints |> List.filter (fun e -> e.ApplicationId = p.Id)
            let kinds = if p.IsApplication then kindsOf entries else [ "library" ]
            let description = if p.IsApplication then sentence kinds else "A library no application references"

            { element (containerId p.Id) C4Kind.Container p.Name description with
                Technology = Some $"{languageName p.Language} · {p.TargetFramework}"
                Parent = Some SystemId
                Tags = kinds
                Sources = p.Id :: (entries |> List.map (fun e -> e.Id)) })

    // One application sends what another receives: a message to a queue it consumes (every consumer of the
    // queue, unless the two go through different libraries, which are different brokers), or a request to its route, when the URL names no host but a local one or the application's own name
    // and exactly one other application has the route. Only exact matches of known text.
    let localHost (url: string) (application: string) =
        match hostOf (Some { Role = ""; Kind = PayloadKind.Literal; Value = Some url }) with
        | None -> true
        | Some host ->
            let name = host.Split(':').[0].ToLowerInvariant()
            name = "localhost" || name = "127.0.0.1" || name = application.ToLowerInvariant()

    let between =
        [ for x in facts.Exits do
              match x.Category, x.Payload with
              | EffectCategory.Network, Some { Kind = PayloadKind.Literal; Value = Some queue } ->
                  for e in model.EntryPoints do
                      let sameBroker =
                          match facts.Library x, facts.EntryLibrary e with
                          | Some sent, Some received -> sent = received
                          | _ -> true

                      if e.Category = EffectCategory.Network && e.Route = Some queue && sameBroker then
                          for c in facts.ContainersOf x do
                              if c <> containerId e.ApplicationId then
                                  yield
                                      { From = codeOf c x.Unit x.Member
                                        To = codeOf (containerId e.ApplicationId) e.HandlerUnit e.HandlerMember
                                        Description = $"sends messages to {queue}"
                                        Technology = technologyOf facts.Solution facts.Library x
                                        Source = x.Id }
              | EffectCategory.HttpOut, Some { Kind = PayloadKind.Literal; Value = Some url } ->
                  let path = pathOf url

                  for c in facts.ContainersOf x do
                      let receivers =
                          model.EntryPoints
                          |> List.filter (fun e -> e.Category = EffectCategory.HttpIn && e.Route = Some path && containerId e.ApplicationId <> c)

                      match receivers |> List.map (fun e -> e.ApplicationId) |> List.distinct with
                      | [ application ] when localHost url application ->
                          yield
                              { From = codeOf c x.Unit x.Member
                                To = codeOf (containerId application) receivers.Head.HandlerUnit receivers.Head.HandlerMember
                                Description = $"sends HTTP requests to {path}"
                                Technology = technologyOf facts.Solution facts.Library x
                                Source = x.Id }
                      | _ -> ()
              | _ -> () ]

    // A call matched to another application goes there, not to an external system.
    let matched = between |> List.map (fun l -> l.Source) |> Set.ofList

    // A message sent through no library of its own (a call to an Orleans grain's interface) to an address the
    // solution receives at goes to the system that delivers it there.
    let deliveredBy (x: ExitPoint) =
        match x.Category, x.Payload, facts.Library x with
        | EffectCategory.Network, Some { Kind = PayloadKind.Literal; Value = Some address }, None ->
            model.EntryPoints
            |> List.filter (fun e -> e.Category = EffectCategory.Network && e.Route = Some address)
            |> List.choose facts.EntryLibrary
            |> List.distinct
            |> function
                | [ lib ] -> Some(generic $"library:{lib}" lib "A service reached through its client library")
                | _ -> None
        | _ -> None

    // A database call that goes to a database its connection strings name goes to that database, as a landscape
    // names it too ("ledger on db.internal:5432"), rather than to "Database" or the library it goes through.
    let databases = Databases.named (fun _ -> true) [ { Slug = ""; Model = model } ]

    let databaseOf (x: ExitPoint) =
        databases.TryFind("", x.Id)
        |> Option.map (fun (id, name) -> generic (id.Substring "external:".Length) name "A database its connection strings name")

    // A call another system of the landscape receives goes to that system.
    let outbound =
        facts.Exits
        |> List.filter (fun x -> not (matched.Contains x.Id))
        |> List.map (fun x ->
            match facts.Known.Sends.TryFind x.Id with
            | Some(other, _) -> landscapeSystem other, x
            | None ->
                match databaseOf x with
                | Some database -> database, x
                | None -> defaultArg (deliveredBy x) (externalOf facts.Library x), x)

    // An entry point another system of the landscape calls: that system, beside whoever else calls it.
    let inbound =
        model.EntryPoints
        |> List.collect (fun e ->
            let callers =
                facts.Known.Receives.TryFind e.Id
                |> Option.defaultValue []
                |> List.map (fun other ->
                    let verb = if e.Category = EffectCategory.HttpIn then "sends HTTP requests to" else "sends messages to"
                    (C4Kind.ExternalSystem, landscapeSystem other), verb, e)

            (callerOf facts.EntryLibrary e |> Option.map (fun (kind, ext, verb) -> (kind, ext), verb, e) |> Option.toList) @ callers)

    let externals =
        (outbound |> List.map (fun (ext, x) -> (C4Kind.ExternalSystem, ext), x.Id))
        @ (inbound |> List.map (fun (c, _, e) -> c, e.Id))
        |> List.groupBy (fun ((kind, ext), _) -> idOf kind ext)
        |> List.map (fun (id, items) ->
            let (kind, ext), _ = items.Head

            { element id kind ext.Name ext.Description with
                Tags = (if ext.Key.StartsWith "system:" then [ "in the landscape" ] else [])
                Sources = items |> List.map snd |> List.distinct |> List.sort })

    let uses =
        outbound
        |> List.collect (fun (ext, x) ->
            facts.ContainersOf x
            |> List.map (fun c ->
                { From = codeOf c x.Unit x.Member
                  To = idOf C4Kind.ExternalSystem ext
                  Description = facts.Known.Sends.TryFind x.Id |> Option.map snd |> Option.defaultValue (verb x.Category)
                  Technology = technologyOf facts.Solution facts.Library x
                  Source = x.Id }))

    let calls =
        inbound
        |> List.map (fun ((kind, ext), verb, e) ->
            { From = idOf kind ext
              To = codeOf (containerId e.ApplicationId) e.HandlerUnit e.HandlerMember
              Description = verb
              Technology = (if e.Category = EffectCategory.HttpIn then Some "HTTP" else facts.EntryLibrary e)
              Source = e.Id })

    // Whether a type is one a unit declares: a namespace's own type, a module itself or a type in it. A type whose
    // namespace has no unit (code generated from a file structure analysis does not map back) is left out.
    let declares (unitId: string) (typeName: string) =
        match units.TryFind unitId with
        | Some u when u.Kind = UnitKind.Module ->
            typeName = u.Name || (typeName.StartsWith(u.Name + "/") && not (typeName.Substring(u.Name.Length + 1).Contains "/"))
        | Some u when u.Aliases |> List.exists (fun a -> a.Type = typeName) -> true
        | Some u when u.Kind = UnitKind.Namespace ->
            let ns = match typeName.LastIndexOf '.' with -1 -> "" | i -> typeName.Substring(0, i)
            ns = u.Name
        | _ -> false

    // Uses between the types of a container's code, where the analyzer gives them (C#): "uses" at the code level.
    let typeUses =
        [ for c in facts.Containers do
              let id = containerId c.Id
              let own = facts.UnitsOf id

              for d in model.TypeDependencies do
                  if own.Contains d.FromUnit && own.Contains d.ToUnit && declares d.FromUnit d.FromType && declares d.ToUnit d.ToType then
                      yield
                          { From = codeId (componentId id d.FromUnit) d.FromType
                            To = codeId (componentId id d.ToUnit) d.ToType
                            Description = "uses"
                            Technology = None
                            Source = $"{d.FromType} -> {d.ToType}" } ]

    let byTypes =
        model.TypeDependencies |> List.filter (fun d -> d.FromUnit <> d.ToUnit) |> List.map (fun d -> d.FromUnit, d.ToUnit) |> Set.ofList

    // Dependencies between the units of a container's code that no use between their types gives (F# modules,
    // whose analyzer gives none).
    let uses' =
        [ for c in facts.Containers do
              let id = containerId c.Id
              let own = facts.UnitsOf id

              for d in model.Dependencies do
                  if d.FromUnit <> d.ToUnit && own.Contains d.FromUnit && own.Contains d.ToUnit
                     && not (byTypes.Contains((d.FromUnit, d.ToUnit))) then
                      yield
                          { From = componentId id d.FromUnit
                            To = componentId id d.ToUnit
                            Description = "uses"
                            Technology = None
                            Source = $"{d.FromUnit} -> {d.ToUnit}" } ]

    // A technology that only repeats the name of the system it reaches ("RabbitMQ.Client" to RabbitMQ.Client)
    // says nothing.
    let links =
        (calls @ uses @ between @ uses' @ typeUses)
        |> List.map (fun l ->
            match l.Technology with
            | Some t when l.To = $"external:library:{t}" || l.From = $"external:library:{t}" -> { l with Technology = None }
            | _ -> l)

    let components =
        [ for c in facts.Containers do
              let id = containerId c.Id

              for unitId in facts.UnitsOf id |> Set.toList do
                  let u = units[unitId]
                  let componentKey = componentId id unitId
                  let project = model.Projects |> List.tryFind (fun p -> p.Id = u.ProjectId)

                  let kind =
                      match u.Kind with
                      | UnitKind.Module -> "module"
                      | UnitKind.Namespace -> "namespace"
                      | UnitKind.Type -> "type"
                      | UnitKind.Folder -> "folder"
                      | UnitKind.ProjectUnit -> "project"

                  let language = project |> Option.map (fun p -> languageName p.Language) |> Option.defaultValue ""
                  let mine (id: string) = id = componentKey || id.StartsWith(codeId componentKey "")
                  let inside (id: string) = id.StartsWith "component:" || id.StartsWith "code:"
                  let handles = links |> List.exists (fun l -> mine l.To && not (mine l.From) && not (l.Description = "uses"))
                  let reaches = links |> List.exists (fun l -> mine l.From && not (inside l.To))
                  let projectName = project |> Option.map (fun p -> p.Name) |> Option.defaultValue u.ProjectId

                  let name = if u.Name = "" then u.DisplayName else u.Name

                  yield
                      { element componentKey C4Kind.Component name $"{article language} {language} {kind} of {projectName}" with
                          Technology = Some $"{language} {kind}"
                          Parent = Some id
                          Tags =
                            [ if u.ProjectId <> c.Id then $"library {projectName}"
                              if handles then "handles requests"
                              if reaches then "reaches out" ]
                          Sources = [ unitId ] } ]

    // Each component's types: those its unit declares, and those of the members that are entry or exit points.
    // A type with an alias is shown by it (a Razor page by its file).
    let aliases =
        model.Units |> List.collect (fun u -> u.Aliases) |> List.map (fun a -> a.Type, a.Name) |> Map.ofList

    let code =
        let named =
            [ for c in facts.Containers do
                  let id = containerId c.Id

                  for unitId in facts.UnitsOf id |> Set.toList do
                      let u = units[unitId]
                      let componentKey = componentId id unitId

                      match u.Kind with
                      | UnitKind.Module -> yield componentKey, u.Name
                      | _ -> for t in u.Types -> componentKey, CodeUnit.typeName u t ]

        let fromLinks =
            links
            |> List.collect (fun l -> [ l.From; l.To ])
            |> List.filter (fun id -> id.StartsWith "code:")
            |> List.map (fun id ->
                let rest = id.Substring 5
                let cut = rest.LastIndexOf '|'
                "component:" + rest.Substring(0, cut), rest.Substring(cut + 1))

        (named @ fromLinks)
        |> List.distinct
        |> List.map (fun (componentKey, typeName) ->
            let key = codeId componentKey typeName
            let handles = links |> List.exists (fun l -> l.To = key && l.Description <> "uses")
            let reaches = links |> List.exists (fun l -> l.From = key && l.Description <> "uses")
            let unitKind = components |> List.tryFind (fun c -> c.Id = componentKey) |> Option.bind (fun c -> c.Technology)
            let isModule = unitKind |> Option.exists (fun t -> t.EndsWith " module") && not (typeName.Contains "/")

            let name = aliases.TryFind typeName |> Option.defaultValue (simpleName typeName)

            { element key C4Kind.Code name typeName with
                Technology = (if isModule then unitKind else Some "type")
                Parent = Some componentKey
                Tags =
                  [ if handles then "handles requests"
                    if reaches then "reaches out" ]
                Sources = [ typeName ] })
        |> List.sortBy (fun e -> e.Id)

    system :: containerElements @ components @ code @ (externals |> List.sortBy (fun e -> e.Id)), links

/// The model's links as one view shows them: each end moved up to the shown element that contains it, links
/// within one shown element dropped, and the rest merged.
let private lifted (elements: Map<string, C4Element>) (shown: string list) (links: Link list) =
    let shownSet = Set.ofList shown

    let rec within (id: string) (guard: int) =
        if shownSet.Contains id then
            Some id
        elif guard > 16 then
            None
        else
            match elements.TryFind id |> Option.bind (fun e -> e.Parent) with
            | Some parent -> within parent (guard + 1)
            | None -> None

    links
    |> List.choose (fun l ->
        match within l.From 0, within l.To 0 with
        | Some f, Some t when f <> t -> Some { l with From = f; To = t }
        | _ -> None)
    |> merge

/// The size of an element's box in a diagram: room for its name, its kind and technology, and its description.
let boxWidth = 240.0
let boxHeight = 120.0

/// At most this many elements around a view's parts side by side; more wrap into further rows.
let rowLength = 6

/// The edges that close a cycle, found by a depth-first search in a fixed order: without them the graph is
/// acyclic, so the layout keeps every element a box of its own rather than collapsing a cycle into one.
let internal closingCycles (nodes: string list) (edges: (string * string) list) =
    let out = edges |> List.groupBy fst |> List.map (fun (a, es) -> a, es |> List.map snd |> List.sort) |> Map.ofList
    let state = Dictionary<string, int>() // 1 on the stack, 2 done
    let closing = HashSet<string * string>()

    let rec visit (n: string) =
        state[n] <- 1

        for m in out.TryFind n |> Option.defaultValue [] do
            match state.TryGetValue m with
            | true, 1 -> closing.Add((n, m)) |> ignore
            | true, _ -> ()
            | _ -> visit m

        state[n] <- 2

    for n in List.sort nodes do
        if not (state.ContainsKey n) then
            visit n

    closing

/// Elements in the order of walks along their relationships: each walk starts at an element with the fewest
/// relationships (the end of a chain) and goes on to the related element with the fewest, so that a chain of
/// elements comes out in its order. Unrelated elements come last, each in its given order.
let internal chainOrder (elements: string list) (related: (string * string) list) : string list =
    let neighbours (x: string) =
        related |> List.choose (fun (a, b) -> if a = x then Some b elif b = x then Some a else None) |> List.distinct

    let degree = elements |> List.map (fun x -> x, (neighbours x).Length) |> Map.ofList
    let placed = HashSet<string>()
    let order = ResizeArray<string>()

    let rec walk (x: string) =
        placed.Add x |> ignore
        order.Add x

        neighbours x
        |> List.filter (fun n -> degree.ContainsKey n && not (placed.Contains n))
        |> List.sortBy (fun n -> degree[n], List.findIndex ((=) n) elements)
        |> List.tryHead
        |> Option.iter walk

    let rec next () =
        let left = elements |> List.filter (fun x -> not (placed.Contains x) && degree[x] > 0)

        match left |> List.sortBy (fun x -> degree[x], List.findIndex ((=) x) elements) with
        | first :: _ ->
            walk first
            next ()
        | [] -> ()

    next ()
    List.ofSeq order @ (elements |> List.filter (placed.Contains >> not))

/// A view laid out by the layered layout, used below what uses it, with the scope's parts (the system, a
/// container's components, a component's types) in layers of their own, so a boundary drawn around them contains
/// nothing else: the elements that mostly call into the parts above them, those the parts mostly use below them.
/// Two invisible anchors hold the layers in that order: one above the parts nothing else in the scope calls, and
/// one below the parts that call nothing else in it, which every element below hangs from. A relationship against
/// that order (a part calling an element above it), or one closing a cycle among the parts, is drawn straight.
/// With `sideBySide`, the parts' relationships to one another do not layer them: the parts stand in rows, and those
/// relationships are drawn straight, or over the row when parts stand between their ends.
let private laidOutWith (sideBySide: bool) (view: C4View) (parts: Set<string>) : GraphLayout =
    let pairs = view.Relationships |> List.map (fun r -> r.From, r.To) |> List.distinct
    let inside = view.Elements |> List.filter parts.Contains
    let around = view.Elements |> List.filter (parts.Contains >> not)

    let innerPairs =
        if sideBySide then [] else pairs |> List.filter (fun (a, b) -> parts.Contains a && parts.Contains b)
    let closing = closingCycles inside innerPairs

    let callsIn (id: string) = pairs |> List.filter (fun (a, b) -> a = id && parts.Contains b) |> List.length
    let calledFrom (id: string) = pairs |> List.filter (fun (a, b) -> b = id && parts.Contains a) |> List.length
    let above = around |> List.filter (fun id -> callsIn id > 0 && callsIn id >= calledFrom id) |> Set.ofList
    let below = around |> List.filter (above.Contains >> not)

    // Edges the layout routes: among the parts, without those closing a cycle; from above into the parts; from
    // the parts to below.
    let routed =
        pairs
        |> List.filter (fun (a, b) ->
            (not sideBySide && parts.Contains a && parts.Contains b && not (closing.Contains((a, b))))
            || (above.Contains a && parts.Contains b)
            || (parts.Contains a && not (parts.Contains b) && not (above.Contains b)))

    let top = "\u0000top"
    let bottom = "\u0000bottom"
    let anchor (side: string) (row: int) = $"\u0000{side}{row}"
    let innerRouted = routed |> List.filter (fun (a, b) -> parts.Contains a && parts.Contains b)
    let sources = inside |> List.filter (fun p -> not (innerRouted |> List.exists (fun (_, b) -> b = p)))
    let sinks = inside |> List.filter (fun p -> not (innerRouted |> List.exists (fun (a, _) -> a = p)))

    // The elements around the parts in rows of at most `rowLength`, each row hanging from an invisible anchor
    // under the row before it (above the parts, the farthest row first), so a view with many external systems
    // grows down rather than across.
    let belowRows = below |> List.chunkBySize rowLength
    let aboveRows = above |> Set.toList |> List.chunkBySize rowLength

    let rowAnchors =
        (belowRows
         |> List.mapi (fun i row ->
             let a = if i = 0 then bottom else anchor "below" i
             (row |> List.map (fun b -> a, b)) @ (if i = 0 then [] else belowRows[i - 1] |> List.map (fun b -> b, a))))
        @ (aboveRows
           |> List.mapi (fun i row ->
               if i = 0 then
                   []
               else
                   let a = anchor "above" i
                   (row |> List.map (fun x -> x, a)) @ (aboveRows[i - 1] |> List.map (fun x -> a, x))))
        |> List.concat
        // When the parts take more than one row, the nearest row above hangs above the top anchor, so no element
        // above is drawn among them. (It costs a layer, so a single row of parts goes without.)
        |> List.append (
            if innerRouted.IsEmpty && inside.Length <= rowLength then
                []
            else
                aboveRows |> List.tryHead |> Option.defaultValue [] |> List.map (fun x -> x, top)
        )

    // Parts related to no other part (the containers of a system whose applications do not call each other) in
    // rows too, each row under the one before it; the rest of the parts keep the layers their relationships give.
    let alone = inside |> List.filter (fun p -> List.contains p sources && List.contains p sinks)
    let aloneRows = alone |> List.chunkBySize rowLength

    let aloneAnchors =
        aloneRows
        |> List.mapi (fun i row ->
            if i = 0 then
                []
            else
                let a = anchor "parts" i
                (aloneRows[i - 1] |> List.map (fun p -> p, a)) @ (row |> List.map (fun p -> a, p)))
        |> List.concat

    let anchors =
        (sources |> List.filter (fun p -> not (List.contains p alone) || List.contains p aloneRows.Head) |> List.map (fun p -> top, p))
        @ (sinks |> List.map (fun p -> p, bottom))
        @ rowAnchors
        @ aloneAnchors

    // Side by side, the parts in the order of a walk along their relationships, so that related parts stand next to
    // each other and a line between them passes no other.
    let ordered =
        if sideBySide then
            chainOrder inside (pairs |> List.filter (fun (a, b) -> a <> b && parts.Contains a && parts.Contains b))
        else
            []

    let anchorIds =
        anchors |> List.collect (fun (a, b) -> [ a; b ]) |> List.filter (fun id -> id.StartsWith("\u0000", StringComparison.Ordinal)) |> List.distinct

    // Side by side, each part is laid out wider than it is drawn, so that the label of a line between neighbours
    // fits between them (the site wraps it at 34 characters, about 220 units); the rows around keep their gaps.
    let laidWidth (id: string) =
        if sideBySide && parts.Contains id then boxWidth + 180.0 else boxWidth

    let graph =
        Layered.layout
            { Layered.defaults with LayerGap = 110.0; NodeGap = 48.0; Ordered = ordered }
            ((view.Elements |> List.map (fun id -> Layered.node id (laidWidth id) boxHeight))
             @ (top :: bottom :: anchorIds |> List.distinct |> List.map (fun id -> Layered.node id 1.0 1.0)))
            ((routed @ anchors) |> List.map (fun (a, b) -> Layered.edge a b))

    // A part laid out wider is drawn at its width around the same centre, the ends of its lines drawn in with it.
    let laid = graph.Nodes |> List.map (fun n -> n.Id, n) |> Map.ofList

    let narrowed (n: NodeLayout) =
        if n.Width > boxWidth && laidWidth n.Id > boxWidth then
            { n with X = n.X + (n.Width - boxWidth) / 2.0; Width = boxWidth }
        else
            n

    let drawnIn (id: string) (p: Point) =
        match laid.TryFind id with
        | Some n when laidWidth id > boxWidth ->
            let centre = n.X + n.Width / 2.0
            { p with X = centre + (p.X - centre) * boxWidth / n.Width }
        | _ -> p

    let graph =
        { graph with
            Nodes = graph.Nodes |> List.map narrowed
            Edges =
                graph.Edges
                |> List.map (fun e ->
                    match e.Points with
                    | [] -> e
                    | first :: _ ->
                        let last = List.last e.Points
                        let inner = e.Points |> List.skip 1 |> List.truncate (e.Points.Length - 2)
                        { e with Points = drawnIn e.From first :: inner @ [ drawnIn e.To last ] }) }

    let nodes = graph.Nodes |> List.filter (fun n -> not (n.Id.StartsWith("\u0000", StringComparison.Ordinal)))
    let at = nodes |> List.map (fun n -> n.Id, n) |> Map.ofList
    let routedSet = Set.ofList routed

    let edges =
        graph.Edges |> List.filter (fun e -> routedSet.Contains((e.From, e.To)))

    let sameRow (s: NodeLayout) (t: NodeLayout) = s.Y < t.Y + t.Height && t.Y < s.Y + s.Height

    let straight =
        pairs
        |> List.filter (routedSet.Contains >> not)
        |> List.choose (fun (a, b) ->
            match at.TryFind a, at.TryFind b with
            | Some s, Some t ->
                let points =
                    if sideBySide && sameRow s t then
                        let left, right = if s.X < t.X then s, t else t, s

                        let between =
                            nodes
                            |> List.exists (fun n -> n.Id <> a && n.Id <> b && sameRow n s && n.X > left.X && n.X < right.X)

                        if between then
                            // Over the row, clear of the parts between.
                            let top = (min s.Y t.Y) - 45.0

                            [ { X = s.X + s.Width / 2.0; Y = s.Y }
                              { X = (s.X + s.Width / 2.0 + t.X + t.Width / 2.0) / 2.0; Y = top }
                              { X = t.X + t.Width / 2.0; Y = t.Y } ]
                        elif t.X > s.X then
                            [ { X = s.X + s.Width; Y = s.Y + s.Height / 2.0 }; { X = t.X; Y = t.Y + t.Height / 2.0 } ]
                        else
                            [ { X = s.X; Y = s.Y + s.Height / 2.0 }; { X = t.X + t.Width; Y = t.Y + t.Height / 2.0 } ]
                    elif t.Y > s.Y then
                        [ { X = s.X + s.Width / 2.0; Y = s.Y + s.Height }; { X = t.X + t.Width / 2.0; Y = t.Y } ]
                    else
                        [ { X = s.X + s.Width / 2.0; Y = s.Y }; { X = t.X + t.Width / 2.0; Y = t.Y + t.Height } ]

                Some { From = a; To = b; Points = points }
            | _ -> None)

    { graph with Nodes = nodes; Edges = edges @ straight }

/// A view laid out with its parts layered by their relationships to one another (see laidOutWith).
let internal laidOut (view: C4View) (parts: Set<string>) : GraphLayout = laidOutWith false view parts

/// A view laid out with its parts side by side in rows, whatever their relationships to one another: a
/// landscape's systems, which often call each other both ways, so that layering them stacks them in a column.
let internal laidOutSideBySide (view: C4View) (parts: Set<string>) : GraphLayout = laidOutWith true view parts

/// The C4 model of the solution the analysis model describes, in a landscape when `known` says what of it.
let deriveIn (known: Known) (model: AnalysisModel) : C4Model =
    let facts = factsOf known model
    let elements, links = elementsAndLinks facts
    let byId = elements |> List.map (fun e -> e.Id, e) |> Map.ofList

    let ofKind (kinds: C4Kind list) =
        elements |> List.filter (fun e -> List.contains e.Kind kinds) |> List.map (fun e -> e.Id)

    let outside = ofKind [ C4Kind.Person; C4Kind.ExternalSystem ]

    // A view of a scope: its parts (the system itself in its context) and the elements around them, with the
    // relationships that touch the parts.
    let view (id: string) (level: C4Level) (scope: string) (shown: string list) =
        let parts =
            if level = C4Level.Context then
                Set.singleton scope
            else
                shown |> List.filter (fun e -> byId[e].Parent = Some scope) |> Set.ofList

        let v =
            { Id = id
              Level = level
              Scope = scope
              Elements = shown
              Relationships =
                lifted byId shown links |> List.filter (fun r -> parts.Contains r.From || parts.Contains r.To)
              Layout = AnalysisModel.emptyGraph }

        { v with Layout = laidOut v parts }

    let containers = ofKind [ C4Kind.Container ]

    // A container's components, and the elements outside it they are related to.
    let componentsView (container: string) =
        let own = elements |> List.filter (fun e -> e.Parent = Some container) |> List.map (fun e -> e.Id)
        let around = outside @ (containers |> List.filter (fun c -> c <> container))
        let all = lifted byId (own @ around) links
        let ownSet = Set.ofList own

        let related =
            around
            |> List.filter (fun a -> all |> List.exists (fun r -> (r.From = a && ownSet.Contains r.To) || (r.To = a && ownSet.Contains r.From)))

        view $"components:{container.Substring 10}" C4Level.Components container (own @ related)

    // A component's code elements, and the elements outside it they are related to.
    let codeView (componentKey: string) =
        let own = elements |> List.filter (fun e -> e.Parent = Some componentKey) |> List.map (fun e -> e.Id)
        let container = byId[componentKey].Parent.Value

        let around =
            outside
            @ (containers |> List.filter (fun c -> c <> container))
            @ (elements |> List.filter (fun e -> e.Kind = C4Kind.Component && e.Id <> componentKey) |> List.map (fun e -> e.Id))

        let all = lifted byId (own @ around) links
        let ownSet = Set.ofList own

        let related =
            around
            |> List.filter (fun a -> all |> List.exists (fun r -> (r.From = a && ownSet.Contains r.To) || (r.To = a && ownSet.Contains r.From)))

        view $"code:{componentKey.Substring 10}" C4Level.Code componentKey (own @ related)

    // Components with code of their own: a C# namespace's types, an F# module.
    let componentKeys =
        elements
        |> List.filter (fun e -> e.Kind = C4Kind.Component && elements |> List.exists (fun c -> c.Parent = Some e.Id))
        |> List.map (fun e -> e.Id)

    { Elements = elements
      Relationships = merge links
      Views =
        [ view "context" C4Level.Context SystemId (SystemId :: outside)
          view "containers" C4Level.Containers SystemId (containers @ outside) ]
        @ (containers |> List.map componentsView)
        @ (componentKeys |> List.map codeView) }

/// The C4 model of a solution analyzed alone.
let derive (model: AnalysisModel) : C4Model = deriveIn alone model

/// The model as text, one line per element and relationship, then each view with its relationships, for people
/// and golden files.
let describe (c4: C4Model) : string list =
    let kind (k: C4Kind) = Json.unionName k

    let relationship (r: C4Relationship) =
        let tech = r.Technology |> Option.defaultValue "-"
        $"{r.From} -> {r.To} | {r.Description} | {tech} | {r.Sources.Length} sources"

    [ for e in c4.Elements do
          let tech = e.Technology |> Option.defaultValue "-"
          let parent = e.Parent |> Option.defaultValue "-"
          let tags = if e.Tags.IsEmpty then "-" else String.Join(",", e.Tags)
          yield $"{kind e.Kind} | {e.Id} | {e.Name} | {tech} | in {parent} | {tags} | {e.Sources.Length} sources"
      for r in c4.Relationships do
          yield relationship r
      for v in c4.Views do
          yield
              $"view {v.Id} | {Json.unionName v.Level} of {v.Scope} | {v.Elements.Length} elements | {v.Layout.Width:F0} x {v.Layout.Height:F0}"

          for r in v.Relationships do
              yield "  " + relationship r ]
