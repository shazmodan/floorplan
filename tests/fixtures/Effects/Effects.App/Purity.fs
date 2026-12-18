/// Purity (plan 03 M4 acceptance): A reads a file, B calls A, C is pure, D calls an interface member only,
/// E logs only, F reads the clock; Ping and Pong call each other and one of them writes a file; Printer prints.
module Effects.Purity

open System
open System.IO
open Microsoft.Extensions.Logging

module A =
    let read (path: string) = File.ReadAllText path

module B =
    let firstLine (path: string) = (A.read path).Split('\n').[0]

module C =
    let add (x: int) (y: int) = x + y

type IStore =
    abstract Save: string -> unit

module D =
    let save (store: IStore) (text: string) = store.Save text

module E =
    let note (logger: ILogger) (text: string) = logger.LogInformation("Noted {Text}", text)

module F =
    let stamp () = DateTime.UtcNow

module rec Cycle =
    module Ping =
        let ping (n: int) = if n <= 0 then () else Pong.pong (n - 1)

    module Pong =
        let pong (n: int) =
            File.AppendAllText("pong.txt", string n)
            Ping.ping (n - 1)

module Printer =
    let show (x: int) = printfn "%d" x

/// An interface call the call graph resolves to a pure implementation: followed, so not unknown.
type IGreeter =
    abstract Greet: string -> string

type PlainGreeter() =
    interface IGreeter with
        member _.Greet name = "Hello " + name

module G =
    let greet (g: IGreeter) = g.Greet "you"
    let run () = greet (PlainGreeter())
