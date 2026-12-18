/// A hosted service (plan 03 §10, detector hosted-service): the host runs ExecuteAsync when it starts.
module Routing.Hosted.Worker

open System
open System.IO
open System.Threading
open System.Threading.Tasks
open Microsoft.Extensions.Hosting

type Heartbeat() =
    inherit BackgroundService()

    override _.ExecuteAsync(stoppingToken: CancellationToken) =
        task {
            while not stoppingToken.IsCancellationRequested do
                File.AppendAllText("heartbeat.log", DateTime.UtcNow.ToString "O")
                do! Task.Delay(TimeSpan.FromMinutes 1.0, stoppingToken)
        }
