/// The reports of `floorplan diff`: text for people, JSON for tools, and SARIF 2.1.0 for code-scanning tools. A
/// finding is located at its first module's file, relative to the solution's folder, with `/` separators.
namespace Floorplan.Diff

open System
open System.IO
open System.Text
open System.Text.Json
open Floorplan.Model

/// The output formats of `diff`.
[<RequireQualifiedAccess>]
type ReportFormat =
    | Text
    | Json
    | Sarif

/// Writing findings.
module Report =
    let private severityName (s: Severity) =
        match s with
        | Severity.Error -> "error"
        | Severity.Warning -> "warning"
        | Severity.Note -> "note"

    /// A path in the solution's folder, relative to it with `/` separators; None when it is outside. A Windows path
    /// (drive letter or UNC share) is compared ignoring case.
    let relativePath (solutionPath: string) (file: string) =
        let norm (p: string) = p.Replace('\\', '/')
        let folder = norm (solutionPath.Substring(0, max 0 (solutionPath.Replace('\\', '/').LastIndexOf '/')))
        let f = norm file
        let windows = folder.Length >= 2 && (folder[1] = ':' || folder.StartsWith "//")
        let comparison = if windows then StringComparison.OrdinalIgnoreCase else StringComparison.Ordinal
        let prefix = folder.TrimEnd('/') + "/"

        if folder <> "" && f.StartsWith(prefix, comparison) then
            let rest = f.Substring prefix.Length
            let segments = rest.Split '/'

            if segments |> Array.exists (fun s -> s = "" || s = "." || s = "..") then None else Some rest
        else
            None

    /// Where findings are located: each one's first module's file, in the new model or, for a removed module, the
    /// old. Built once per report, so a report takes time linear in the models' size.
    let locator (oldModel: AnalysisModel) (newModel: AnalysisModel) : Finding -> string option =
        let index (m: AnalysisModel) =
            let d = Collections.Generic.Dictionary<string, Location>()

            for u in m.Units do
                match u.Location with
                | Some l -> d.TryAdd(u.Id, l) |> ignore
                | None -> ()

            d

        let inNew, inOld = index newModel, index oldModel

        fun f ->
            match List.tryHead f.Units with
            | None -> None
            | Some id ->
                match inNew.TryGetValue id with
                | true, l -> relativePath newModel.Solution.Path l.File
                | _ ->
                    match inOld.TryGetValue id with
                    | true, l -> relativePath oldModel.Solution.Path l.File
                    | _ -> None

    /// The file a finding is located at (see `locator`).
    let locationOf (oldModel: AnalysisModel) (newModel: AnalysisModel) (f: Finding) = locator oldModel newModel f

    /// Text safe for a terminal or a CI log: control characters, line and paragraph separators and other format
    /// characters from the models become \uXXXX, so a module name cannot start a line, a workflow command or an
    /// escape sequence.
    let safe (text: string) =
        let b = StringBuilder(text.Length)

        for c in text do
            match Char.GetUnicodeCategory c with
            | Globalization.UnicodeCategory.Control
            | Globalization.UnicodeCategory.LineSeparator
            | Globalization.UnicodeCategory.ParagraphSeparator
            | Globalization.UnicodeCategory.Format -> b.Append(sprintf "\\u%04X" (int c)) |> ignore
            | _ -> b.Append c |> ignore

        b.ToString()

    let private counts (findings: Finding list) =
        let n s = findings |> List.filter (fun f -> f.Severity = s) |> List.length
        n Severity.Error, n Severity.Warning, n Severity.Note

    /// One line per finding, then a summary line.
    let text (oldModel: AnalysisModel) (newModel: AnalysisModel) (findings: Finding list) =
        let b = StringBuilder()
        let locate = locator oldModel newModel

        for f in findings do
            let where =
                match locate f with
                | Some p -> safe p + ": "
                | None -> ""

            b.Append($"{where}{severityName f.Severity} {f.RuleId}: {safe f.Message}\n") |> ignore

        let e, w, n = counts findings

        if findings.IsEmpty then
            b.Append("No findings.\n") |> ignore
        else
            let count k word = if k = 1 then $"1 {word}" else $"{k} {word}s"
            b.Append($"""{count e "error"}, {count w "warning"}, {count n "note"}.""" + "\n") |> ignore

        b.ToString()

    let private write (build: Utf8JsonWriter -> unit) =
        use stream = new MemoryStream()

        (use writer = new Utf8JsonWriter(stream, JsonWriterOptions(Indented = true))
         build writer)

        Encoding.UTF8.GetString(stream.ToArray()) + "\n"

    /// `{ "findings": [...], "errors": n, "warnings": n, "notes": n }`.
    let json (oldModel: AnalysisModel) (newModel: AnalysisModel) (findings: Finding list) =
        let locate = locator oldModel newModel

        write (fun w ->
            w.WriteStartObject()
            w.WriteStartArray "findings"

            for f in findings do
                w.WriteStartObject()
                w.WriteString("ruleId", f.RuleId)
                w.WriteString("severity", severityName f.Severity)
                w.WriteString("message", safe f.Message)
                w.WriteStartArray "units"

                for u in f.Units do
                    w.WriteStringValue u

                w.WriteEndArray()

                match locate f with
                | Some p -> w.WriteString("path", p)
                | None -> w.WriteNull "path"

                w.WriteString("fingerprint", f.Fingerprint)
                w.WriteEndObject()

            w.WriteEndArray()
            let e, wn, n = counts findings
            w.WriteNumber("errors", e)
            w.WriteNumber("warnings", wn)
            w.WriteNumber("notes", n)
            w.WriteEndObject())

    /// A SARIF 2.1.0 log with one run. Each result's location is its module's file, relative to `%SRCROOT%`, the
    /// solution's folder; its partial fingerprint is the finding's.
    let sarif (toolVersion: string) (oldModel: AnalysisModel) (newModel: AnalysisModel) (findings: Finding list) =
        let uri (path: string) =
            path.Split '/' |> Array.map Uri.EscapeDataString |> String.concat "/"

        let locate = locator oldModel newModel
        let ruleIndex = Rules.all |> List.mapi (fun i r -> r.Id, i) |> Map.ofList

        write (fun w ->
            w.WriteStartObject()
            w.WriteString("$schema", "https://json.schemastore.org/sarif-2.1.0.json")
            w.WriteString("version", "2.1.0")
            w.WriteStartArray "runs"
            w.WriteStartObject()
            w.WriteStartObject "tool"
            w.WriteStartObject "driver"
            w.WriteString("name", "floorplan")
            w.WriteString("version", toolVersion)
            w.WriteStartArray "rules"

            for r in Rules.all do
                w.WriteStartObject()
                w.WriteString("id", r.Id)
                w.WriteString("name", r.Name)
                w.WriteStartObject "shortDescription"
                w.WriteString("text", r.Description)
                w.WriteEndObject()
                w.WriteStartObject "defaultConfiguration"
                w.WriteString("level", severityName r.Severity)
                w.WriteEndObject()
                w.WriteEndObject()

            w.WriteEndArray()
            w.WriteEndObject()
            w.WriteEndObject()
            w.WriteStartArray "results"

            for f in findings do
                w.WriteStartObject()
                w.WriteString("ruleId", f.RuleId)
                w.WriteNumber("ruleIndex", ruleIndex[f.RuleId])
                w.WriteString("level", severityName f.Severity)
                w.WriteStartObject "message"
                w.WriteString("text", safe f.Message)
                w.WriteEndObject()

                match locate f with
                | Some p ->
                    w.WriteStartArray "locations"
                    w.WriteStartObject()
                    w.WriteStartObject "physicalLocation"
                    w.WriteStartObject "artifactLocation"
                    w.WriteString("uri", uri p)
                    w.WriteString("uriBaseId", "%SRCROOT%")
                    w.WriteEndObject()
                    w.WriteEndObject()
                    w.WriteEndObject()
                    w.WriteEndArray()
                | None -> ()

                w.WriteStartObject "partialFingerprints"
                w.WriteString("floorplanFingerprint/v1", f.Fingerprint)
                w.WriteEndObject()
                w.WriteEndObject()

            w.WriteEndArray()
            w.WriteEndObject()
            w.WriteEndArray()
            w.WriteEndObject())

    /// The report in a format.
    let render (format: ReportFormat) (toolVersion: string) (oldModel: AnalysisModel) (newModel: AnalysisModel) (findings: Finding list) =
        match format with
        | ReportFormat.Text -> text oldModel newModel findings
        | ReportFormat.Json -> json oldModel newModel findings
        | ReportFormat.Sarif -> sarif toolVersion oldModel newModel findings
