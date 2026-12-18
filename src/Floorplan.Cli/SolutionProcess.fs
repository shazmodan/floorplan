/// Each solution of a folder of solutions analyzed in a floorplan process of its own (docs/landscape-plan.md).
/// MSBuild is loaded into a process once, for the SDK the first solution it loads asks for; in a process of its own,
/// each solution is built and evaluated with the SDK its global.json asks for, as `floorplan analyze <solution>`
/// would. The process writes the model as JSON, which the landscape reads back.
module Floorplan.Cli.SolutionProcess

open System
open System.Diagnostics
open System.IO
open System.Text
open System.Text.RegularExpressions
open System.Threading
open Floorplan.Model
open Floorplan.Cli.Options

/// The variable that hands a solution's process the lock file the solutions take turns with to build and load.
let lockVariable = "FLOORPLAN_LOAD_LOCK"

/// Runs `work` in this process's turn to build and load, when a landscape run started it with a lock file: solutions
/// in one folder often share projects, and two builds of one project at once would collide.
let inLoadingTurn (work: unit -> 'T) : 'T =
    match Environment.GetEnvironmentVariable lockVariable with
    | null
    | "" -> work ()
    | file ->
        let mutable turn: FileStream option = None
        let mutable reported = false

        while turn.IsNone do
            try
                turn <- Some(new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            with
            | :? IOException
            | :? UnauthorizedAccessException ->
                if not reported then
                    Progress.report "Waiting for another solution to finish loading"
                    reported <- true

                Thread.Sleep 200

        use _ = turn.Value
        work ()

/// The arguments of `floorplan` that analyze one solution with the landscape's options and write its model to
/// `output` as JSON.
let arguments (options: AnalyzeOptions) (solution: string) (output: string) =
    let joined name values =
        if List.isEmpty values then [] else [ name; String.concat "," values ]

    let flag name on = if on then [ name ] else []

    [ "analyze"; solution; "--output"; output; "--format"; "json"; "--configuration"; options.Configuration ]
    @ (options.Framework |> Option.map (fun f -> [ "--framework"; f ]) |> Option.defaultValue [])
    @ joined "--include" options.Include
    @ joined "--exclude" options.Exclude
    @ joined "--show" (options.Show |> List.map EffectCategory.name)
    @ (options.Catalogs |> List.collect (fun c -> [ "--catalog"; Path.GetFullPath c ]))
    @ (options.Config |> Option.map (fun c -> [ "--config"; Path.GetFullPath c ]) |> Option.defaultValue [])
    @ flag "--include-tests" options.IncludeTests
    @ flag "--no-build" (not options.Build)
    @ flag "--no-cache" (not options.Cache)

/// A step the process reports, as its status line writes it when stderr is not a terminal: "[ 12.3s] message".
let private step = Regex(@"^\[\s*\d+(?:\.\d+)?s\] (.*)$", RegexOptions.Compiled)

let progressStep (line: string) =
    let m = step.Match line
    if m.Success then Some m.Groups[1].Value else None

/// Why a process wrote no model, from what it wrote to stderr besides its steps: its "error: " message and what
/// follows it, or, when it wrote none (it crashed), its exit code and its last lines.
let failureOf (exitCode: int) (lines: string list) =
    match lines |> List.tryFindIndex (fun l -> l.StartsWith "error: ") with
    | Some i ->
        let message = lines |> List.skip i

        (message.Head.Substring "error: ".Length :: message.Tail |> String.concat "\n").TrimEnd()
    | None ->
        let tail = lines |> List.skip (max 0 (lines.Length - 20)) |> String.concat "\n"
        $"The analysis process exited with code {exitCode}.\n{tail}".TrimEnd()

/// floorplan itself, run as `dotnet exec floorplan.dll` wherever it was started from: an installed tool, the build
/// output or a test.
let private floorplanDll = typeof<AnalyzeOptions>.Assembly.Location

/// One solution analyzed in a process of its own, which builds and loads in its turn of `lockFile`: its model, or
/// why there is none, and whether some of it could not be analyzed. Its steps go to `say`.
let analyze (say: string -> unit) (options: AnalyzeOptions) (lockFile: string) (solution: string) : Result<AnalysisModel, string> * bool =
    let output = Path.Combine(Path.GetTempPath(), "floorplan-solution-" + string (Guid.NewGuid()))

    let info =
        ProcessStartInfo(
            "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        )

    for a in [ "exec"; floorplanDll ] @ arguments options solution output do
        info.ArgumentList.Add a

    info.Environment[lockVariable] <- lockFile

    let others = ResizeArray<string>()

    try
        use proc = new Process(StartInfo = info)

        proc.ErrorDataReceived.Add(fun e ->
            match e.Data with
            | null -> ()
            | line ->
                match progressStep line with
                | Some message -> say message
                | None -> lock others (fun () -> others.Add line))

        proc.Start() |> ignore
        proc.BeginErrorReadLine()
        // Only the path of what it wrote: known already.
        proc.StandardOutput.ReadToEnd() |> ignore
        proc.WaitForExit()

        let file = Path.Combine(output, "floorplan.json")

        if File.Exists file then
            Ok(Json.deserialize (File.ReadAllText file)), proc.ExitCode <> 0
        else
            Error(failureOf proc.ExitCode (List.ofSeq others)), false
    finally
        try
            Directory.Delete(output, true)
        with _ ->
            ()
