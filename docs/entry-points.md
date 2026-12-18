# Entry points: detectors and confidence

An entry point is where something outside the application starts code in it: an HTTP request, a message, a host
starting a service, a timer, or the process itself. Every entry point in the model (`entryPoints` in
`floorplan-model.schema.json`, schema 7 and later) names the **detector** that found it and a **confidence**.

Detectors read compiled IL and catalog rules (`catalogs/*.json`). None of them names a web framework's types in
Floorplan's code: frameworks are described by catalog rules or followed by running their code symbolically
(plan §10; the architecture test "no framework names in src" enforces this).

## Confidence

| Confidence | Meaning |
| --- | --- |
| high | A registration, attribute or type structure the platform itself uses names the handler, and the route is complete. |
| medium | The handler is certain but the route is partial (a prefix from a caller, a pattern parameter Floorplan could not read), or the routing was recovered from code rather than read from a registration. |
| low | The handler was found but nothing about how it is reached could be resolved. |

`confidenceOf` in `src/Floorplan.Analysis/EntryPointAnalysis.fs` is the rule:

- `main` and `hosted-service` read the program's structure: always high.
- `route-literal`, `route-table` and `framework-routing` recover routing from code (comparisons of request data, a
  lookup table, a request delegate's own code run symbolically): at most medium, because the checks may be something
  other than routing and a symbolic run may mis-follow a library. A `route-literal` entry with no HTTP method is low.
- Every other detector: high with a complete route, medium with a partial one, low with none.

## Detectors

| Detector | What it finds | Typical confidence |
| --- | --- | --- |
| `endpoint-routing` | Handlers registered with the platform's routing by a catalog rule with `handler` and `route-template` payloads: minimal APIs (`MapGet`, `MapPost`, groups with prefixes), Falco-style endpoint lists, and other `Map*` calls the catalogs describe. Where a registration's route depends on a caller (a `MapGroup` prefix passed in), the application's startup is run symbolically to compose it. | high; medium when a group prefix comes from a caller |
| `mvc` | Controller actions, found the way MVC finds them (public concrete `...Controller` classes or `[Controller]`), routed by attribute routes or the conventional routes the application maps. | high |
| `razor-pages` | Razor Pages handler methods (`OnGet`, `OnPostSave`, ...) of pages mapped by `MapRazorPages`, at the page's route. | high |
| `razor-components` | Routed Blazor components (`@page`) mapped by `MapRazorComponents`, and their event handlers. | high |
| `signalr-hub` | Public methods of hubs mapped by `MapHub<T>(pattern)`. The route is partial: the invocation's target, not the HTTP method, picks the method. | medium |
| `wcf` | `[OperationContract]` methods of services a CoreWCF host exposes, at their action. | high |
| `grpc` | Methods a gRPC service mapped by `MapGrpcService<T>()` overrides, at `POST /{service}/{method}`. | high |
| `hosted-service` | `StartAsync`/`ExecuteAsync` of services registered with `AddHostedService<T>()`, and other background types a catalog rule names (Quartz jobs, Hangfire recurring jobs, channel readers). | high |
| `message-consumer` | `Consume` of consumers a bus registers (`AddConsumer<T>()`), at the message type. | high |
| `message-handler` | Delegates added to a messaging client's receive event (`consumer.Received += handler`), at the queue when it can be read. | high; low without a queue |
| `topic-subscription` | Methods with a topic subscription attribute (`[Topic("pubsub", "orders")]`). | high |
| `scanned-handlers` | Handlers a library finds by scanning assemblies (mediator handlers, Orleans grains), as the catalog describes. | high |
| `functions` | Azure Functions (`[Function]`, `[FunctionName]`) with their trigger: HTTP route and methods, queue or schedule. | high |
| `route-table` | Handlers looked up in a table keyed by request data (a dictionary of path to handler). | medium |
| `route-literal` | Handlers called on a branch that request data decides (`if ctx.Request.Path = "/orders" then ...`): the route is recovered from the comparisons. This is the "route literal" detector of plan §10. | medium; low without an HTTP method or route |
| `framework-routing` | Routing inside the code of a request delegate handed to the platform (`Run`, a framework's middleware), found by running the request pipeline symbolically: Giraffe and Saturn routes composed from function values. (Falco and Oxpecker map ASP.NET Core endpoints, so their routes are `endpoint-routing`.) | medium; low when unresolved |
| `main` | The process start, when nothing else starts the application: a command-line tool or batch job. | high |

## Known misses

- Routes built at run time from configuration or a database are not found; their handlers may appear as
  `route-literal` or not at all.
- Reflection-based registration that no catalog rule describes (a custom `IEndpointRouteBuilder` extension in a
  dependency Floorplan cannot read, assemblies loaded at run time) is missed.
- A symbolic run that runs out of budget in a library's setup code gives `framework-routing` entries a partial
  route, or none.
- `route-literal` can report a branch on request data that is not routing (a content-type check) as an entry
  point; that is why it is at most medium.
- Middleware that answers some requests itself (a health check written by hand) is found by `route-literal`
  only when it compares the path; otherwise it is part of every entry point's trace, not an entry point.
- Only applications (executables, web projects, function apps) have entry points; a library's public API is not
  one.
