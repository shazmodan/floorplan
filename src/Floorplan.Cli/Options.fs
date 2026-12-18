/// Command-line arguments (plan section 7.3).
module Floorplan.Cli.Options

open System
open Argu
open Floorplan.Model

type OutputFormat =
    | Site
    | Json

type AnalyzeArgs =
    | [<MainCommand; Unique>] Path of path: string
    | [<AltCommandLine("-o"); Unique>] Output of dir: string
    | Include of projects: string
    | Exclude of projects: string
    | Solutions of names: string
    | Exclude_Solutions of names: string
    | [<Unique>] Parallel of solutions: int
    | Include_Tests
    | [<AltCommandLine("-f"); Unique>] Framework of tfm: string
    | [<AltCommandLine("-c"); Unique>] Configuration of name: string
    | [<Unique>] Format of OutputFormat
    | Single_File
    | Catalog of file: string
    | [<Unique>] Config of file: string
    | Show of categories: string
    | No_Build
    | Restore
    | No_Cache
    | Quiet
    | Silent

    interface IArgParserTemplate with
        member a.Usage =
            match a with
            | Path _ ->
                "the solution (.sln, .slnx) or project to analyze, or a folder of solutions to analyze as one landscape. Default: the solution in the current directory."
            | Output _ -> "output directory. Default: ./floorplan-out"
            | Include _ -> "analyze only these projects (comma-separated) and what they reference."
            | Exclude _ -> "leave out these projects (comma-separated)."
            | Solutions _ -> "in a folder of solutions: analyze only these solutions (comma-separated names), nested ones too."
            | Exclude_Solutions _ -> "in a folder of solutions: leave out these solutions (comma-separated names)."
            | Parallel _ ->
                "in a folder of solutions: analyze this many at once (built one at a time). Each takes the memory of its own run, a few GB for a large one. Default: 1"
            | Include_Tests -> "include test projects, which are excluded by default."
            | Framework _ -> "preferred target framework for multi-targeting projects."
            | Configuration _ -> "build configuration. Default: Debug"
            | Format _ -> "output format. Default: site"
            | Single_File -> "write the website as one self-contained HTML file."
            | Catalog _ -> "additional boundary catalog rules (JSON)."
            | Config _ ->
                "floorplan.json to read: projects to exclude and catalog files to add. Default: floorplan.json in the solution's folder, if there is one."
            | Show _ -> "show categories hidden by default (comma-separated, e.g. environment,nondeterminism)."
            | No_Build -> "do not build; analyze the assemblies already built."
            | Restore ->
                "restore packages before loading the projects. Floorplan always restores (the build restores, and --no-build restores), so this states it."
            | No_Cache -> "do not read or write the analysis cache (FLOORPLAN_CACHE, default in local app data)."
            | Quiet -> "print only errors and the path of the output."
            | Silent -> "print nothing; the exit code says whether the run succeeded."

type RenderArgs =
    | [<MainCommand; ExactlyOnce>] Model of model: string
    | [<AltCommandLine("-o"); Unique>] Output of dir: string
    | Single_File
    | [<Unique>] Source_Url of url: string

    interface IArgParserTemplate with
        member a.Usage =
            match a with
            | Model _ -> "the analysis model to render, as written by analyze --format json (model.json)."
            | Output _ -> "output directory, or the file with --single-file. Default: ./floorplan-out"
            | Single_File -> "write the website as one self-contained HTML file."
            | Source_Url _ ->
                "link locations to the source: an https: URL of the solution's folder at a commit, such as https://github.com/<owner>/<repo>/blob/<commit>/."

/// The formats of `diff`'s report.
[<RequireQualifiedAccess>]
type DiffFormat =
    | Text
    | Json
    | Sarif

type DiffArgs =
    | [<MainCommand; ExactlyOnce>] Models of old: string * ``new``: string
    | [<Unique>] Format of DiffFormat
    | [<Unique>] Config of file: string
    | [<AltCommandLine("-o"); Unique>] Output of file: string

    interface IArgParserTemplate with
        member a.Usage =
            match a with
            | Models _ -> "the old and the new analysis model, as written by analyze --format json (model.json)."
            | Format _ -> "report format. Default: text"
            | Config _ -> "floorplan.json with layer rules and pure modules. Default: floorplan.json in the current directory, if there is one."
            | Output _ -> "write the report to this file. Default: standard output"

type Command =
    | [<CliPrefix(CliPrefix.None)>] Analyze of ParseResults<AnalyzeArgs>
    | [<CliPrefix(CliPrefix.None)>] Render of ParseResults<RenderArgs>
    | [<CliPrefix(CliPrefix.None)>] Diff of ParseResults<DiffArgs>
    | [<CliPrefix(CliPrefix.None)>] Schema
    | [<CliPrefix(CliPrefix.DoubleDash)>] Version

    interface IArgParserTemplate with
        member c.Usage =
            match c with
            | Analyze _ -> "analyze a solution and write the website or the analysis model."
            | Render _ -> "write the website of an analysis model file; reads JSON only and runs nothing."
            | Diff _ -> "compare two analysis models: purity, dependencies, layer rules (FP001-FP030). Exit code 1 when a finding is an error."
            | Schema -> "print the JSON Schema of the analysis model."
            | Version -> "print the version."

type AnalyzeOptions =
    { Path: string option
      Output: string
      Include: string list
      Exclude: string list
      /// In a folder of solutions: the solutions to analyze (by name; empty: every one found), and those left out.
      Solutions: string list
      ExcludeSolutions: string list
      /// In a folder of solutions: how many are analyzed at once.
      Parallel: int
      IncludeTests: bool
      Framework: string option
      Configuration: string
      Format: OutputFormat
      SingleFile: bool
      Catalogs: string list
      /// floorplan.json to read, when given; else the one in the solution's folder, if any.
      Config: string option
      Show: EffectCategory list
      Build: bool
      /// --restore was given; packages are restored either way.
      Restore: bool
      Cache: bool
      Quiet: bool
      /// Nothing is printed, errors and the output's path included.
      Silent: bool }

let private splitList (values: string list) =
    values
    |> List.collect (fun v -> v.Split([| ','; ';' |], StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries) |> List.ofArray)

let toOptions (args: ParseResults<AnalyzeArgs>) : Result<AnalyzeOptions, string> =
    let show = args.GetResults Show |> splitList

    let categories, unknown =
        show |> List.map (fun s -> s, EffectCategory.tryParse s) |> List.partition (snd >> Option.isSome)

    let parallel = args.GetResult(Parallel, defaultValue = 1)

    if parallel < 1 then
        Error $"--parallel takes a number of solutions, 1 or more, not {parallel}."
    elif not unknown.IsEmpty then
        let names = EffectCategory.all |> List.map EffectCategory.name |> String.concat ", "
        let bad = unknown |> List.map fst |> String.concat ", "
        Error $"Unknown category: {bad}. Known categories: {names}."
    else
        Ok
            { Path = args.TryGetResult Path
              Output = args.GetResult(AnalyzeArgs.Output, defaultValue = "floorplan-out")
              Include = args.GetResults Include |> splitList
              Exclude = args.GetResults Exclude |> splitList
              Solutions = args.GetResults Solutions |> splitList
              ExcludeSolutions = args.GetResults Exclude_Solutions |> splitList
              Parallel = parallel
              IncludeTests = args.Contains Include_Tests
              Framework = args.TryGetResult Framework
              Configuration = args.GetResult(Configuration, defaultValue = "Debug")
              Format = args.GetResult(AnalyzeArgs.Format, defaultValue = Site)
              SingleFile = args.Contains AnalyzeArgs.Single_File
              Catalogs = args.GetResults Catalog
              Config = args.TryGetResult AnalyzeArgs.Config
              Show = categories |> List.choose snd
              Build = not (args.Contains No_Build)
              Restore = args.Contains Restore
              Cache = not (args.Contains No_Cache)
              Quiet = args.Contains Quiet || args.Contains Silent
              Silent = args.Contains Silent }

let defaults =
    { Path = None
      Output = "floorplan-out"
      Include = []
      Exclude = []
      Solutions = []
      ExcludeSolutions = []
      Parallel = 1
      IncludeTests = false
      Framework = None
      Configuration = "Debug"
      Format = Site
      SingleFile = false
      Catalogs = []
      Config = None
      Show = []
      Build = true
      Restore = false
      Cache = true
      Quiet = false
      Silent = false }

type RenderOptions =
    { /// The model file.
      Model: string
      Output: string
      SingleFile: bool
      SourceUrl: string option }

type DiffOptions =
    { Old: string
      New: string
      Format: DiffFormat
      Config: string option
      Output: string option }

let toDiffOptions (args: ParseResults<DiffArgs>) : DiffOptions =
    let oldModel, newModel = args.GetResult Models

    { Old = oldModel
      New = newModel
      Format = args.GetResult(DiffArgs.Format, defaultValue = DiffFormat.Text)
      Config = args.TryGetResult DiffArgs.Config
      Output = args.TryGetResult DiffArgs.Output }

/// The render options as given; `Pipeline.render` validates them (the source URL with SourceUrl.validate).
let toRenderOptions (args: ParseResults<RenderArgs>) : RenderOptions =
    { Model = args.GetResult Model
      Output = args.GetResult(RenderArgs.Output, defaultValue = "floorplan-out")
      SingleFile = args.Contains Single_File
      SourceUrl = args.TryGetResult Source_Url }
