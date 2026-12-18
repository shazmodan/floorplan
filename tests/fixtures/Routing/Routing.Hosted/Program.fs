module Routing.Hosted.Program

open Microsoft.Extensions.DependencyInjection
open Microsoft.Extensions.Hosting

[<EntryPoint>]
let main args =
    let builder = Host.CreateApplicationBuilder(args)
    builder.Services.AddHostedService<Worker.Heartbeat>() |> ignore
    builder.Build().Run()
    0
