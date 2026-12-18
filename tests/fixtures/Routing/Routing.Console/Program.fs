/// A command-line tool (plan 03 §10, detector main): nothing starts it but the process.
module Routing.Console.Program

open System.IO

[<EntryPoint>]
let main args =
    let path = if args.Length > 0 then args[0] else "input.txt"
    let lines = File.ReadAllLines path
    printfn "%d lines" lines.Length
    0
