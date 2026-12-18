/// The analysis model (plan section 7.1). One immutable, serializable document. Renderers read it and
/// nothing else. Nothing here is specific to F#: the graph's nodes are *units*, whose kind says what they are.
namespace Floorplan.Model

[<RequireQualifiedAccess>]
type Language =
    | FSharp
    | CSharp
    | OtherLanguage

/// How well Floorplan understands a project. `Limited` projects appear as a single unit.
[<RequireQualifiedAccess>]
type SupportLevel =
    | Full
    | Limited

[<RequireQualifiedAccess>]
type UnitKind =
    | Module
    | Namespace
    | Type
    /// A folder of files that compile to types named after their path (Razor pages and views).
    | Folder
    /// Stands in for a whole project whose language has no structure analyzer.
    | ProjectUnit

/// A source range. Lines are 1-based, columns 0-based, as in the F# compiler service.
type Location =
    { File: string
      StartLine: int
      StartColumn: int
      EndLine: int
      EndColumn: int }

type Project =
    { Id: string
      Name: string
      Path: string
      Language: Language
      SupportLevel: SupportLevel
      TargetFramework: string
      IsApplication: bool
      IsTestProject: bool
      /// The boundary catalog used for this project's assemblies, e.g. "net8.0".
      CatalogUsed: string option
      /// True when the project targets a .NET version newer than every catalog (plan section 8.2).
      CatalogFallback: bool
      ProjectReferences: string list }

/// A type known by another name than the one the compiler gives it: a Razor page's or view's type
/// (`AspNetCoreGeneratedDocument.Areas_Admin_Pages_Audit`) by its file (`Audit.cshtml`).
type TypeAlias =
    { /// The compiled type's full name, as members and type dependencies name it.
      Type: string
      /// The name people know it by, as the unit's `Types` list it.
      Name: string }

type CodeUnit =
    { Id: string
      ProjectId: string
      Kind: UnitKind
      /// Fully qualified name, e.g. "MyApp.Orders.Handlers".
      Name: string
      /// Last name segment, for labels.
      DisplayName: string
      Parent: string option
      Location: Location option
      /// The types a namespace or folder unit declares, by simple name, sorted; empty for other kinds.
      Types: string list
      /// The unit's types whose compiled name is not their unit's name and theirs (a folder's files).
      Aliases: TypeAlias list }

module CodeUnit =
    /// The full name of a type the unit lists: an alias's compiled type, else the name in the unit's namespace.
    let typeName (u: CodeUnit) (t: string) =
        match u.Aliases |> List.tryFind (fun a -> a.Name = t) with
        | Some a -> a.Type
        | None -> if u.Name = "" then t else $"{u.Name}.{t}"

type Dependency =
    { FromUnit: string
      ToUnit: string
      /// Number of symbol uses behind this edge.
      Weight: int
      CrossProject: bool
      SampleLocations: Location list }

/// One type's uses of another in the solution's own code, for the code level of the C4 model. A type is named
/// by its namespace and its outermost declared type ("Shop.Storage.Archive"), as a unit's `Types` are.
type TypeDependency =
    { FromUnit: string
      FromType: string
      ToUnit: string
      ToType: string
      /// Number of symbol uses behind this edge.
      Weight: int }

[<RequireQualifiedAccess>]
type EffectCategory =
    | HttpIn
    | HttpOut
    | Network
    | Database
    | FilesystemRead
    | FilesystemWrite
    | Process
    | Native
    | Environment
    | Nondeterminism
    /// Inbound only: work the host starts by itself, not on a request (a hosted service).
    | Background

/// One step of the evidence behind a result: a call, a comparison or a lookup.
type EvidenceStep =
    { Description: string
      /// The method the step happens in, as "Namespace.Type::Method".
      Member: string
      Assembly: string
      Location: Location option }

type Evidence = { Steps: EvidenceStep list }

/// What part of a request a predicate constrains.
[<RequireQualifiedAccess>]
type RequestPart =
    | Method
    | Path
    | PathSegment
    | SegmentCount
    | Host
    | Query
    | Header
    | Body

[<RequireQualifiedAccess>]
type PredicateOperator =
    | Equals
    | StartsWith
    | EndsWith
    | Contains
    | Matches
    /// The value is captured as a route parameter rather than compared.
    | Parameter
    | NotEquals

type Predicate =
    { Part: RequestPart
      Operator: PredicateOperator
      /// For PathSegment: the 0-based segment index.
      Index: int option
      Value: string
      Location: Location option }

[<RequireQualifiedAccess>]
type Completeness =
    | Complete
    | Partial
    | Unresolved

/// How the route of an entry point was recovered (plan section 6.4).
[<RequireQualifiedAccess>]
type RouteForm =
    | ControlFlow
    | TableLookup
    | PlatformRouting

/// How directly an exit point was established (plan risk 2): a direct call to a primitive is high; a long path
/// through a dependency, especially through virtual calls, is low. For an entry point: how sure its detection is.
[<RequireQualifiedAccess>]
type Confidence =
    | High
    | Medium
    | Low

type EntryPoint =
    { Id: string
      ApplicationId: string
      HandlerUnit: string
      HandlerMember: string
      Location: Location option
      /// Category of the inbound primitive, normally HttpIn or Network.
      Category: EffectCategory
      /// The library type the entry point is registered with or receives through, as the catalog rule that found
      /// it names it (e.g. "RabbitMQ.Client.Events.AsyncEventingBasicConsumer"), when one is known. It names who
      /// delivers a message.
      RegisteredThrough: string option
      Predicates: Predicate list
      HttpMethod: string option
      Route: string option
      Completeness: Completeness
      Forms: RouteForm list
      /// Members the platform runs before the handler for this entry point (its endpoint filters): their effects
      /// are part of its trace.
      Before: string list
      /// The analysis that found it (docs/entry-points.md), e.g. "endpoint-routing", "mvc", "main".
      Detector: string
      /// How sure Floorplan is that the entry point is real and as described: high for a registration or structure
      /// read with a complete route, lower for partial or unresolved routes and for routing recovered from request
      /// data checks.
      Confidence: Confidence
      Evidence: Evidence }

[<RequireQualifiedAccess>]
type PayloadKind =
    | Literal
    | Template
    | Dynamic

type Payload =
    { Role: string
      Kind: PayloadKind
      Value: string option }

type ExitPoint =
    { Id: string
      Category: EffectCategory
      Unit: string
      /// The user method that contains the call site.
      Member: string
      Location: Location option
      /// The catalog rule that matched, e.g. "http-out.httpclient".
      RuleId: string
      /// The base-library member that performs the effect.
      Primitive: string
      Payload: Payload option
      /// The dependency assembly the call went through, if any.
      ViaAssembly: string option
      /// For a database call through Entity Framework Core, the context type it is made on, or for where a
      /// context is given its connection string, that context; when the code shows which.
      Context: string option
      /// For a database call through a dependency whose payload says what it does (Dapper's SQL), the connection
      /// string of the connection the dependency opens, its secrets replaced; when known.
      Connection: string option
      Confidence: Confidence
      Evidence: Evidence }

type Trace =
    { EntryPointId: string
      ExitPointIds: string list }

/// How a unit's code relates to side-effects (plan section 6), from what its members call, themselves and through
/// the solution's code they call.
[<RequireQualifiedAccess>]
type Purity =
    /// No effect, no log call, and every call through an abstraction followed.
    | Pure
    /// Its only effects come through log calls.
    | LoggingOnly
    /// It has an effect other than through a log call, itself or through code it calls.
    | Effectful
    /// No effect other than through log calls is known, but it calls an abstract member of the solution's own
    /// code that no implementation was found for.
    | Unknown

/// One category of effect a unit has.
type UnitEffect =
    { Category: EffectCategory
      /// True when the unit has an exit point of the category itself.
      Direct: bool
      /// When not direct: the first unit on the shortest call path that has the effect directly (ties broken by id).
      Via: string option }

type UnitPurity =
    { Unit: string
      Purity: Purity
      /// By category, in the categories' order.
      Effects: UnitEffect list }

type Point = { X: float; Y: float }

type NodeLayout =
    { Id: string
      X: float
      Y: float
      Width: float
      Height: float
      Layer: int
      /// Ids of the units drawn as this node when a cycle was collapsed into one node.
      Members: string list }

type EdgeLayout =
    { From: string
      To: string
      Points: Point list }

type GraphLayout =
    { Width: float
      Height: float
      Nodes: NodeLayout list
      Edges: EdgeLayout list }

type Layout =
    { /// Projects and their references.
      ProjectGraph: GraphLayout
      /// Every unit, inside its project's box, in one coordinate space.
      UnitGraph: GraphLayout
      /// The project boxes of UnitGraph; node ids are project ids. Projects whose units are all unconnected have
      /// no box here, only in DetachedBoxes.
      ProjectBoxes: NodeLayout list
      /// Dependencies between units of different projects, drawn once per pair of projects, between their boxes.
      ProjectEdges: EdgeLayout list
      /// Units with no dependency in either direction, below the graph: one box per project; ids are project ids.
      DetachedBoxes: NodeLayout list
      /// Where requests enter and side-effects leave: the units that handle entry points or have exit points, the
      /// units between them, and cards listing the entry and exit points. Node ids are "unit:<unit id>",
      /// "entries:<unit id>" and "exits:<unit id>|<category>".
      FlowGraph: GraphLayout }

[<RequireQualifiedAccess>]
type DiagnosticSeverity =
    | Info
    | Warning
    | Error

type Diagnostic =
    { Severity: DiagnosticSeverity
      /// Stable code, e.g. "catalog-fallback", "blind-spot.reflection", "project-load-failed".
      Code: string
      Message: string
      ProjectId: string option
      Location: Location option }

type SolutionInfo = { Name: string; Path: string }

/// Defaults for how renderers present the results; they never change the results themselves.
type Presentation =
    { /// Categories hidden unless the viewer asks for them (plan section 4.2; --show removes some).
      HiddenCategories: EffectCategory list
      /// Exit points at or below this confidence are hidden by default.
      HiddenConfidence: Confidence list
      /// Where the viewer links a location in the solution's folder: this prefix and the file's path relative to
      /// that folder (`render --source-url`, plan section 5). Only an absolute https: URL.
      SourceUrl: string option }

/// The prefix of source links (`render --source-url`, plan section 5).
module SourceUrl =
    /// The URL when it is absolute, https:, and carries no credentials, query or fragment (the viewer appends the
    /// file's path and a line anchor to it).
    let validate (url: string) : Result<string, string> =
        match System.Uri.TryCreate(url, System.UriKind.Absolute) with
        | true, uri when uri.Scheme = System.Uri.UriSchemeHttps && uri.UserInfo = "" && uri.Host <> "" && uri.Query = "" && uri.Fragment = "" && not (url.Contains '?') && not (url.Contains '#') -> Ok url
        | _ ->
            Error
                "--source-url takes an absolute https: URL without credentials, query or fragment, the solution's folder at a commit, such as https://github.com/<owner>/<repo>/blob/<commit>/."

/// What a C4 element is (https://c4model.com): the four levels' kinds, and the people and systems around them.
[<RequireQualifiedAccess>]
type C4Kind =
    | Person
    | SoftwareSystem
    | ExternalSystem
    | Container
    | Component
    | Code

/// An element of the C4 model, derived from the analysis: what it was derived from is in `Sources`.
type C4Element =
    { Id: string
      Kind: C4Kind
      Name: string
      /// What it is built with or of, e.g. "C# · net8.0 · web application".
      Technology: string option
      Description: string
      /// The element it is part of: a container's system, a component's container, a code element's component.
      Parent: string option
      Tags: string list
      /// Ids of the projects, units, entry points and exit points it was derived from.
      Sources: string list }

/// A relationship between the most specific elements it holds between; a view shows it between the elements it
/// shows that contain them.
type C4Relationship =
    { From: string
      To: string
      /// What happens, e.g. "GET /api/orders", "sends to orders".
      Description: string
      /// How, e.g. "HTTP", "RabbitMQ.Client".
      Technology: string option
      /// Ids of the entry points, exit points and dependencies behind it.
      Sources: string list }

[<RequireQualifiedAccess>]
type C4Level =
    | Context
    | Containers
    | Components
    | Code

/// One diagram: a level of the model, of one element (the system, a container, a component).
type C4View =
    { Id: string
      Level: C4Level
      /// The element the view is of.
      Scope: string
      /// The elements it shows.
      Elements: string list
      /// The model's relationships between the elements shown: each between the shown elements that contain its
      /// ends, those with the same ends and description merged.
      Relationships: C4Relationship list
      Layout: GraphLayout }

/// The C4 model of the solution, in four levels (docs/c4-plan.md).
type C4Model =
    { Elements: C4Element list
      Relationships: C4Relationship list
      Views: C4View list }

type AnalysisModel =
    { SchemaVersion: int
      ToolVersion: string
      GeneratedAt: string
      Solution: SolutionInfo
      Projects: Project list
      Units: CodeUnit list
      Dependencies: Dependency list
      /// Uses between types, where a language's analyzer gives them (C#): the code level's "uses".
      TypeDependencies: TypeDependency list
      EntryPoints: EntryPoint list
      ExitPoints: ExitPoint list
      Traces: Trace list
      /// Every unit's purity, sorted by unit id.
      Purity: UnitPurity list
      Layout: Layout
      Presentation: Presentation
      /// The C4 model of the solution, derived from everything above.
      Architecture: C4Model
      Diagnostics: Diagnostic list }

module AnalysisModel =
    /// 2: the C4 model (Architecture). 3: dependencies between types, and what an entry point is registered
    /// through. 4: the Entity Framework Core context of a database exit point.
    /// 5: the connection a dependency opens for a database exit point. 6: every unit's purity (Purity).
    /// 7: how each entry point was found and how sure that is (Detector, Confidence).
    [<Literal>]
    let CurrentSchemaVersion = 7

    let emptyArchitecture =
        { Elements = []
          Relationships = []
          Views = [] }

    let emptyGraph =
        { Width = 0.0
          Height = 0.0
          Nodes = []
          Edges = [] }

    let emptyLayout =
        { ProjectGraph = emptyGraph
          UnitGraph = emptyGraph
          ProjectBoxes = []
          ProjectEdges = []
          DetachedBoxes = []
          FlowGraph = emptyGraph }

    let empty toolVersion generatedAt solution =
        { SchemaVersion = CurrentSchemaVersion
          ToolVersion = toolVersion
          GeneratedAt = generatedAt
          Solution = solution
          Projects = []
          Units = []
          Dependencies = []
          TypeDependencies = []
          EntryPoints = []
          ExitPoints = []
          Traces = []
          Purity = []
          Layout = emptyLayout
          Presentation =
            { HiddenCategories = [ EffectCategory.Environment; EffectCategory.Nondeterminism ]
              HiddenConfidence = [ Confidence.Low ]
              SourceUrl = None }
          Architecture = emptyArchitecture
          Diagnostics = [] }

module EffectCategory =
    let all =
        [ EffectCategory.HttpIn
          EffectCategory.HttpOut
          EffectCategory.Network
          EffectCategory.Database
          EffectCategory.FilesystemRead
          EffectCategory.FilesystemWrite
          EffectCategory.Process
          EffectCategory.Native
          EffectCategory.Environment
          EffectCategory.Nondeterminism
          EffectCategory.Background ]

    /// The catalog's spelling, e.g. "filesystem-read".
    let name =
        function
        | EffectCategory.HttpIn -> "http-in"
        | EffectCategory.HttpOut -> "http-out"
        | EffectCategory.Network -> "network"
        | EffectCategory.Database -> "database"
        | EffectCategory.FilesystemRead -> "filesystem-read"
        | EffectCategory.FilesystemWrite -> "filesystem-write"
        | EffectCategory.Process -> "process"
        | EffectCategory.Native -> "native"
        | EffectCategory.Environment -> "environment"
        | EffectCategory.Nondeterminism -> "nondeterminism"
        | EffectCategory.Background -> "background"

    let tryParse (text: string) = all |> List.tryFind (fun c -> name c = text)

    /// Categories the website hides unless asked (plan section 4.2).
    let hiddenByDefault = [ EffectCategory.Environment; EffectCategory.Nondeterminism ]

/// One solution of a landscape (docs/landscape-plan.md): a system.
type LandscapeSolution =
    { Name: string
      /// Its folder under the landscape site's solutions/, and its system's id, "system:<slug>".
      Slug: string
      /// Its solution file, relative to the analyzed folder.
      Path: string
      Languages: Language list
      Frameworks: string list
      Applications: int
      Projects: int
      EntryPoints: int
      /// The exit points shown by default.
      ExitPoints: int
      Errors: int
      Warnings: int
      /// Why it could not be analyzed, when it was not.
      Failure: string option }

/// A call one system of a landscape makes that another one receives.
type Interaction =
    { FromSystem: string
      FromContainer: string
      /// The member that makes the call.
      FromMember: string
      ToSystem: string
      ToContainer: string
      /// The member that handles it.
      ToMember: string
      /// The route or queue it reaches, as the receiver has it.
      What: string
      /// For HTTP: the methods the call can be, the call's own when its member names one, else the route's.
      Methods: string list
      /// The address as the caller's code has it.
      Called: string
      Description: string
      Technology: string option
      /// How the two ends were matched: "queue", "landscape-file", "host" or "route-only".
      MatchedBy: string
      /// Matched by route only: two deployments can run the same route, so the link is probable.
      Probable: bool
      /// The exit point and the entry point, as "<slug>:<id>".
      Sources: string list }

/// What a source "<slug>:<id>" of the landscape is, and its page in that solution's site.
type LandscapeSource =
    { Id: string
      Label: string
      /// The page in the solution's site, e.g. "#/evidence/exit:<id>".
      Page: string }

/// A folder of solutions analyzed as one landscape of systems (docs/landscape-plan.md).
type Landscape =
    { SchemaVersion: int
      ToolVersion: string
      GeneratedAt: string
      /// The analyzed folder's name, and its path.
      Name: string
      Path: string
      Solutions: LandscapeSolution list
      /// Solutions found in another solution's folder and not analyzed, relative to the analyzed folder.
      Nested: string list
      /// The C4 model of the landscape: its systems, their containers, and the people and systems around them.
      Architecture: C4Model
      Interactions: Interaction list
      Sources: LandscapeSource list
      /// Every solution's errors and warnings, each message starting with "[<solution>]", and the landscape's own.
      Diagnostics: Diagnostic list }
