/// Entry points of every application: handlers from platform registrations (form C), from tables (form B)
/// and from request-data tracking with the conditions on the way to them (form A).
module Floorplan.Analysis.EntryPointAnalysis

open Floorplan.Model
open Floorplan.IL
open Floorplan.Analysis.Taint
open Floorplan.Analysis.EntryPoints
open Floorplan.Analysis.RouteRecovery

let private entryFor
    (ctx: AppContext)
    (handler: MethodRef)
    (category: EffectCategory)
    (registeredThrough: string option)
    (predicates: Predicate list)
    (forms: RouteForm list)
    (steps: EvidenceStep list)
    : EntryPoint option =
    let set = ctx.Program.Set
    let point = firstPoint set handler

    let projectId =
        match set.Origin handler.Type.Assembly with
        | User pid -> pid
        | _ -> ctx.Project.ProjectId

    ctx.Program.Attributor.Attribute(projectId, handler, point)
    |> Option.map (fun unit ->
        let httpMethod, route, completeness = assemble predicates
        let route = route |> Option.map (nameFromHandler set handler)

        { Id = ""
          ApplicationId = ctx.Project.ProjectId
          HandlerUnit = unit.Id
          HandlerMember = handler.Display
          Location = point |> Option.map Attribution.toLocation
          Category = category
          RegisteredThrough = registeredThrough
          Predicates = predicates
          HttpMethod = httpMethod
          Route = route
          Completeness = completeness
          Forms = if predicates.IsEmpty then [] else forms
          // Set by EntryPointAnalysis.analyze, by the analysis that found it (docs/entry-points.md).
          Detector = ""
          Confidence = Confidence.Low
          Before = []
          Evidence = { Steps = steps } })

/// Entry points for handlers found by request-data tracking, one per call path, with their predicates.
let private trackedEntries (ctx: AppContext) (recovery: Recovery) (handlers: FoundHandler list) =
    handlers
    |> List.collect (fun h ->
        let baseEntry = unresolvedEntry ctx h

        match baseEntry with
        | None -> []
        | Some e ->
            let local =
                if h.Guards.IsEmpty then [] else recovery.PathPredicates(h.Caller, h.CallIndex)

            recovery.Upward(h.Caller, 0)
            |> List.map (fun up ->
                let compared = (local @ up) |> List.distinct
                let parameters = if h.Guards.IsEmpty then [] else recovery.Parameters(h.Caller, h.CallIndex, compared)
                compared @ parameters)
            |> List.distinct
            |> List.choose (fun predicates -> entryFor ctx h.Handler e.Category e.RegisteredThrough predicates [ RouteForm.ControlFlow ] e.Evidence.Steps))

/// For one handler: entries without any condition are dropped when another has some, and an entry whose
/// conditions are all contained in another entry's adds nothing.
let private prune (es: EntryPoint list) =
    let es =
        if es |> List.exists (fun e -> e.Route.IsSome || not e.Predicates.IsEmpty) then
            es |> List.filter (fun e -> e.Route.IsSome || not e.Predicates.IsEmpty)
        else
            es

    let shape (e: EntryPoint) =
        e.Predicates |> List.map (fun p -> p.Part, p.Operator, p.Index, p.Value) |> Set.ofList

    es
    |> List.filter (fun e ->
        not (es |> List.exists (fun other -> not (obj.ReferenceEquals(other, e)) && Set.isProperSubset (shape e) (shape other))))

/// The detector names (docs/entry-points.md): which analysis found an entry point.
module Detector =
    [<Literal>]
    let EndpointRouting = "endpoint-routing"

    [<Literal>]
    let Mvc = "mvc"

    [<Literal>]
    let RazorPages = "razor-pages"

    [<Literal>]
    let RazorComponents = "razor-components"

    [<Literal>]
    let SignalRHub = "signalr-hub"

    [<Literal>]
    let Wcf = "wcf"

    [<Literal>]
    let Grpc = "grpc"

    [<Literal>]
    let HostedService = "hosted-service"

    [<Literal>]
    let MessageConsumer = "message-consumer"

    [<Literal>]
    let MessageHandler = "message-handler"

    [<Literal>]
    let TopicSubscription = "topic-subscription"

    [<Literal>]
    let ScannedHandlers = "scanned-handlers"

    [<Literal>]
    let Functions = "functions"

    [<Literal>]
    let RouteTable = "route-table"

    [<Literal>]
    let RouteLiteral = "route-literal"

    [<Literal>]
    let FrameworkRouting = "framework-routing"

    [<Literal>]
    let Main = "main"

    /// Every detector, as docs/entry-points.md lists them.
    let all =
        [ EndpointRouting; Mvc; RazorPages; RazorComponents; SignalRHub; Wcf; Grpc; HostedService; MessageConsumer
          MessageHandler; TopicSubscription; ScannedHandlers; Functions; RouteTable; RouteLiteral; FrameworkRouting; Main ]

/// How sure a detection is (docs/entry-points.md, plan §10 "honest confidence").
/// - `main` and `hosted-service` read the program's structure (its entry point, a registered service type): high,
///   whatever address the entry point has.
/// - Routing recovered from code rather than read from a registration is at most medium: `route-literal` (comparisons
///   of request data with literals), `route-table` (a lookup table) and `framework-routing` (a request delegate's own
///   code, run symbolically): the checks may be something else than routing, and the run may mis-follow a library.
///   A `route-literal` entry with no HTTP method is low (plan §10: no verb, low).
/// - Every other detector reads a registration, an attribute or a type's structure: high with a complete route,
///   medium with a partial one, low with none it could resolve.
let confidenceOf (detector: string) (completeness: Completeness) (httpMethod: string option) =
    let byRoute =
        match completeness with
        | Completeness.Complete -> Confidence.High
        | Completeness.Partial -> Confidence.Medium
        | Completeness.Unresolved -> Confidence.Low

    let capped = if byRoute = Confidence.High then Confidence.Medium else byRoute

    match detector with
    | Detector.Main
    | Detector.HostedService -> Confidence.High
    | Detector.RouteLiteral -> if httpMethod.IsNone then Confidence.Low else capped
    | Detector.RouteTable
    | Detector.FrameworkRouting -> capped
    | _ -> byRoute

/// The entry points with the detector that found them and its confidence.
let private detected (detector: string) (es: EntryPoint list) =
    es |> List.map (fun e -> { e with Detector = detector; Confidence = confidenceOf detector e.Completeness e.HttpMethod })

let private sortKey (e: EntryPoint) =
    e.ApplicationId, defaultArg e.Route "~", defaultArg e.HttpMethod "", e.HandlerMember

/// All entry points of all applications.
let analyze (program: EffectAnalysis.Program) (input: AnalysisInput) : EntryPoint list =
    let applications = input.Projects |> List.filter (fun p -> p.IsApplication)

    applications
    |> List.mapi (fun i p -> i, p)
    |> List.collect (fun (i, project) ->
        Progress.report $"Entry points of {project.ProjectId} ({i + 1} of {applications.Length})"
        let methods = reachableUserMethods program project
        let matcher = program.MatcherFor project
        let taint = Taint.analyze program.Set (program.GraphFor project) matcher program.Recognizers (List.ofSeq methods.Values)

        let ctx =
            { Project = project
              Program = program
              Matcher = matcher
              Methods = methods
              Taint = taint }

        let recovery = Recovery ctx

        let background =
            backgroundEntries ctx
            |> List.groupBy (fun e -> e.Category = EffectCategory.Background)
            |> List.collect (fun (hosted, es) -> detected (if hosted then Detector.HostedService else Detector.MessageConsumer) es)

        let platform =
            detected Detector.EndpointRouting (platformEntries ctx)
            @ detected Detector.Mvc (controllerEntries ctx)
            @ detected Detector.RazorPages (razorPageEntries ctx)
            @ detected Detector.RazorComponents (componentEntries ctx @ componentEventEntries ctx)
            @ detected Detector.SignalRHub (hubEntries ctx)
            @ detected Detector.Wcf (wcfEntries ctx)
            @ detected Detector.Grpc (grpcEntries ctx)
            @ background
            @ detected Detector.MessageHandler (messageEntries ctx)
            @ detected Detector.TopicSubscription (subscriptionEntries ctx)
            @ detected Detector.ScannedHandlers (scannedEntries ctx)
            @ detected Detector.Functions (functionEntries ctx)

        let tables =
            tableEntries ctx recovery
            |> List.choose (fun (handler, predicates, steps) ->
                entryFor ctx handler EffectCategory.HttpIn None predicates [ RouteForm.TableLookup ] steps)
            |> detected Detector.RouteTable

        let known =
            (platform @ tables) |> List.map (fun e -> e.HandlerMember) |> Set.ofList

        let foundHandlers = trackedHandlers ctx

        // Code a routed handler runs: a branch on request data there is the handler's own logic (a check of the
        // content type), not routing, so what it calls is not a handler of its own.
        let routedCode =
            let routed =
                (platform @ tables) |> List.filter (fun e -> e.Route.IsSome) |> List.map (fun e -> e.HandlerMember) |> Set.ofList

            let seen = System.Collections.Generic.HashSet<string>()

            let stack =
                System.Collections.Generic.Stack<MethodRef>(
                    methods.Values |> Seq.filter (fun m -> routed.Contains m.Ref.Display) |> Seq.map (fun m -> m.Ref)
                )

            while stack.Count > 0 do
                let m = stack.Pop()

                if seen.Add m.Key then
                    for e in (program.GraphFor project).Callees m do
                        if methods.ContainsKey e.Target.Key && not (seen.Contains e.Target.Key) then
                            stack.Push e.Target

            seen

        let tracked =
            foundHandlers
            |> List.filter (fun h -> not (known.Contains h.Handler.Display))
            |> List.filter (fun h -> not (routedCode.Contains h.Caller.Ref.Key))
            |> List.distinctBy (fun h -> h.Handler.Key, h.Caller.Ref.Key, h.CallIndex)
            |> trackedEntries ctx recovery
            |> detected Detector.RouteLiteral

        // Routing inside dependencies, found by running the application symbolically. A user function the
        // platform reaches unconditionally that dispatches on request data itself is a router, not a handler:
        // its handlers come from the analysis above.
        let routers =
            foundHandlers |> List.filter (fun h -> not h.Guards.IsEmpty) |> List.map (fun h -> h.Caller.Ref.Display) |> Set.ofList

        let symbolic, pipelines = FrameworkRouting.analyze ctx

        let symbolic =
            symbolic
            |> List.filter (fun e -> not (e.Predicates.IsEmpty && routers.Contains e.HandlerMember))
            // Several symbolic paths to one handler: keep the most specific ones.
            |> List.groupBy (fun e -> e.HandlerMember)
            |> List.collect (fun (_, es) -> prune es)
            // A route the run followed from an endpoint registration (MapGet, MapGroup prefixes, endpoint filters) is
            // endpoint routing; one it followed through a request delegate's own code (a framework's router) is not.
            |> List.groupBy (fun e -> e.Forms = [ RouteForm.PlatformRouting ])
            |> List.collect (fun (endpoint, es) -> detected (if endpoint then Detector.EndpointRouting else Detector.FrameworkRouting) es)

        // A symbolic entry with no conditions adds nothing for a handler other analyses already report.
        let reported = (platform @ tables @ tracked) |> List.map (fun e -> e.HandlerMember) |> Set.ofList

        let symbolic =
            symbolic |> List.filter (fun e -> not (e.Predicates.IsEmpty && reported.Contains e.HandlerMember))

        // A request pipeline the application wrote, whose routing was followed through its code: request data
        // tracking cannot follow it (the router is a function value), and the handlers it found without a route
        // in the pipeline's own code (mapping the request, writing the response) are its plumbing.
        let plumbing =
            let seen = System.Collections.Generic.HashSet<string>()
            let stack = System.Collections.Generic.Stack<MethodRef>(pipelines)

            while stack.Count > 0 do
                let m = stack.Pop()

                if seen.Add m.Display then
                    for e in (program.GraphFor project).Callees m do
                        if methods.ContainsKey e.Target.Key && not (seen.Contains e.Target.Display) then
                            stack.Push e.Target

            seen

        // Where request data tracking found routes in such a pipeline's code (the router is called directly, not as
        // a function value), they stand, and the pipeline's symbolic routes add nothing.
        let trackedRoutes = tracked |> List.exists (fun e -> e.Route.IsSome && plumbing.Contains e.HandlerMember)

        let tracked, symbolic =
            if trackedRoutes then
                tracked, symbolic |> List.filter (fun e -> not (plumbing.Contains e.HandlerMember))
            else
                tracked |> List.filter (fun e -> e.Route.IsSome || not e.Predicates.IsEmpty || not (plumbing.Contains e.HandlerMember)), symbolic

        // An HTTP route the symbolic run found for a handler supersedes the registration scan's: the run follows a
        // group's prefix from a caller and the endpoint filters, which the scan does not. The scan's stands where the
        // run found none (it ran out of budget in a library's setup code).
        let symbolicRouted =
            symbolic |> List.filter (fun e -> e.Category = EffectCategory.HttpIn && e.Route.IsSome) |> List.map (fun e -> e.HandlerMember) |> Set.ofList

        let platform =
            platform
            |> List.filter (fun e ->
                not (e.Category = EffectCategory.HttpIn && e.Forms = [ RouteForm.PlatformRouting ] && symbolicRouted.Contains e.HandlerMember))

        let all = platform @ tables @ tracked @ symbolic

        // A registration whose route the static scan could not recover (a group from a caller) adds nothing when
        // another analysis found the route of the same handler and method.
        let routed =
            all |> List.filter (fun e -> e.Route.IsSome) |> List.map (fun e -> e.HandlerMember, e.HttpMethod) |> Set.ofList

        // Code an endpoint filter runs (its lambda, an async lambda's state machine) is part of the endpoints it
        // filters, which list it as run before their handler: it is no entry point of its own.
        let filterCode =
            let starts = all |> List.collect (fun e -> e.Before) |> Set.ofList
            let seen = System.Collections.Generic.HashSet<string>()

            let stack =
                System.Collections.Generic.Stack<MethodRef>(
                    methods.Values |> Seq.filter (fun m -> starts.Contains m.Ref.Display) |> Seq.map (fun m -> m.Ref)
                )

            while stack.Count > 0 do
                let m = stack.Pop()

                if seen.Add m.Display then
                    for e in (program.GraphFor project).Callees m do
                        if methods.ContainsKey e.Target.Key && not (seen.Contains e.Target.Display) then
                            stack.Push e.Target

            seen

        let found =
            all
            |> List.filter (fun e -> e.Route.IsSome || not (filterCode.Contains e.HandlerMember))
            |> List.filter (fun e ->
                e.Route.IsSome
                || e.Forms <> [ RouteForm.PlatformRouting ]
                || not (routed.Contains(e.HandlerMember, e.HttpMethod)))

        // An application nothing starts but the process itself (a command-line tool, a batch job): its entry point
        // is where the process starts, and its trace is what it does.
        if found.IsEmpty then
            program.Users
            |> List.tryFind (fun (p, _) -> p.ProjectId = project.ProjectId)
            |> Option.bind (fun (_, a) -> a.EntryPoint)
            |> Option.bind (fun main ->
                entryFor
                    ctx
                    main
                    EffectCategory.Background
                    None
                    []
                    []
                    [ { Description = $"The process starts at {main.Display}: nothing in the application is started by a request, a host or a library"
                        Member = main.Display
                        Assembly = main.Type.Assembly
                        Location = firstPoint program.Set main |> Option.map Attribution.toLocation } ])
            // Nothing to recover: the process start is all there is.
            |> Option.map (fun e -> { e with Completeness = Completeness.Complete; Detector = Detector.Main; Confidence = Confidence.High })
            |> Option.toList
        else
            found)
    |> List.distinctBy (fun e -> e.ApplicationId, e.HandlerMember, e.Route, e.HttpMethod)
    |> List.sortBy sortKey
    |> List.mapi (fun i e -> { e with Id = $"entry-{i + 1}" })
