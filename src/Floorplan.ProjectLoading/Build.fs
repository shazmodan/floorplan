/// Runs the .NET SDK. The analysis reads built assemblies, so the solution must build (plan section 3.1).
module Floorplan.ProjectLoading.Build

open System
open System.Diagnostics
open System.IO
open System.Text.RegularExpressions
open Floorplan.Model

type CommandResult = { ExitCode: int; Output: string }

/// Runs `dotnet`, calling `onLine` with each line MSBuild writes to `log` while it runs (when given).
let private run (arguments: string list) (log: (string * (string -> unit)) option) : CommandResult =
    let info =
        ProcessStartInfo("dotnet", RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false)

    for a in arguments do
        info.ArgumentList.Add a

    // Keep the build output readable and independent of the user's terminal settings.
    info.Environment["DOTNET_CLI_UI_LANGUAGE"] <- "en"
    info.Environment["DOTNET_NOLOGO"] <- "1"

    use proc = Process.Start info
    let output = proc.StandardOutput.ReadToEndAsync()
    let errors = proc.StandardError.ReadToEndAsync()

    match log with
    | None -> proc.WaitForExit()
    | Some(file, onLine) ->
        // Follow the log as MSBuild writes it: new complete lines since the last read.
        let position = ref 0L
        let partial = ref ""

        let readNew () =
            try
                if File.Exists file then
                    use stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite ||| FileShare.Delete)

                    if stream.Length > position.Value then
                        stream.Seek(position.Value, SeekOrigin.Begin) |> ignore
                        use reader = new StreamReader(stream)
                        let text = partial.Value + reader.ReadToEnd()
                        position.Value <- stream.Length
                        let lines = text.Split('\n')
                        partial.Value <- lines[lines.Length - 1]

                        for line in lines[.. lines.Length - 2] do
                            onLine (line.TrimEnd '\r')
            with :? IOException ->
                ()

        while not (proc.WaitForExit 200) do
            readNew ()

        proc.WaitForExit()
        readNew ()

        if partial.Value <> "" then
            onLine partial.Value

        try
            File.Delete file
        with :? IOException ->
            ()

    { ExitCode = proc.ExitCode
      Output = output.Result + errors.Result }

let dotnet (arguments: string list) : CommandResult = run arguments None

/// The variables Ionide's `Init.init` sets in this process to point MSBuild at the SDK of a solution's folder. The
/// first three also steer a `dotnet build` started with them; DOTNET_HOST_PATH only names dotnet itself.
let msbuildVariables =
    [ "MSBUILD_EXE_PATH"; "MSBuildExtensionsPath"; "MSBuildSDKsPath"; "DOTNET_HOST_PATH" ]

/// An MSBuild, NuGet or compiler error with its code: "error MSB4236:", "error NU1101:", or "Errors: MSB4276:" as
/// a detailed log lists the errors an evaluation inside a task gave.
let private errorLine = Regex(@"\b(error|Errors:)\s+[A-Z]{2,}\d{3,}:", RegexOptions.Compiled)

/// The distinct error lines of MSBuild output, trimmed, in order.
let errorLines (output: string) =
    output.Split('\n')
    |> Array.map (fun l -> l.Trim())
    |> Array.filter errorLine.IsMatch
    |> Array.distinct
    |> Array.toList

/// What to add to a failed build's output when MSBuild reported no error. A restore that fails while it evaluates
/// the solution says why only at detailed verbosity, so `detailedRestore` runs one to find out; the MSBuild
/// variables set in the environment are named, since they make `dotnet` build with another SDK.
let explainSilentFailure (path: string) (detailedRestore: unit -> string) (environment: string -> string) =
    let found = errorLines (detailedRestore ())

    let variables =
        msbuildVariables
        |> List.filter ((<>) "DOTNET_HOST_PATH")
        |> List.choose (fun v ->
            match environment v with
            | null
            | "" -> None
            | value -> Some $"\n  {v}={value}")

    let reason =
        match found with
        | [] -> $"MSBuild failed without reporting an error. `dotnet build \"{path}\" -v d` shows more."
        | lines ->
            let quoted = lines |> List.map (fun l -> $"\n  {l}") |> String.concat ""
            $"MSBuild failed without reporting an error; a detailed restore says:{quoted}"

    let environmentNote =
        if variables.IsEmpty then
            ""
        else
            let listed = String.concat "" variables
            $"\nThese variables, set in the environment, point MSBuild at a particular SDK:{listed}"

    reason + environmentNote

/// A failed command's result, with an explanation added when MSBuild gave no error.
let private explained (path: string) (result: CommandResult) =
    if result.ExitCode = 0 || not (errorLines result.Output).IsEmpty then
        result
    else
        let detailedRestore () =
            (dotnet [ "restore"; path; "-v"; "d"; "-nologo" ]).Output

        let note = explainSilentFailure path detailedRestore Environment.GetEnvironmentVariable
        { result with Output = $"{result.Output.TrimEnd()}\n\n{note}" }

/// A project MSBuild has built, as its minimal log says: "  Name -> path".
let private built = Regex(@"^\s+(\S+) -> (.+)$", RegexOptions.Compiled)

/// Builds the solution, reporting each project as it is built. The console output keeps errors only; a log file
/// at minimal verbosity, followed while the build runs, says which projects are done.
let build (path: string) (configuration: string) =
    let log = Path.Combine(Path.GetTempPath(), $"floorplan-build-{Guid.NewGuid():N}.log")
    let count = ref 0

    let onLine (line: string) =
        let m = built.Match line

        if m.Success then
            count.Value <- count.Value + 1

            // The output folder names the target framework of a project built for several.
            let framework =
                try
                    Path.GetFileName(Path.GetDirectoryName(m.Groups[2].Value.Trim()))
                with _ ->
                    ""

            let target = if framework.StartsWith "net" then $" for {framework}" else ""
            Progress.report $"Built {m.Groups[1].Value}{target} ({count.Value} so far)"

    let result =
        run
            [ "build"; path; "-c"; configuration; "-v"; "q"; "-nologo"; "-clp:NoSummary;ErrorsOnly"
              $"-flp:logfile={log};verbosity=minimal" ]
            (Some(log, onLine))

    // The log is deleted once the build is done: the line that names it would point nowhere.
    let output =
        result.Output.Split('\n')
        |> Array.filter (fun l -> not (l.TrimStart().StartsWith "FileLogger wrote to:"))
        |> String.concat "\n"

    { result with Output = output } |> explained path

let restore (path: string) =
    dotnet [ "restore"; path; "-v"; "q"; "-nologo" ] |> explained path
