/// The website (plan section 7.2): plain HTML, CSS and JavaScript that opens from file:// with no network. Beside
/// it, the C4 model as a Structurizr DSL workspace (not with --single-file, which writes one file).
module Floorplan.Rendering.WebsiteRenderer

open System.IO
open System.Reflection
open Floorplan.Model

let private asset (name: string) =
    let assembly = Assembly.GetExecutingAssembly()
    use stream = assembly.GetManifestResourceStream $"site/{name}"

    if isNull stream then
        failwith $"Missing embedded site asset {name}."

    use reader = new StreamReader(stream)
    reader.ReadToEnd()

/// JSON to embed in a page (plan section 5): "<", ">", "&", U+2028 and U+2029 written as escapes, so nothing in it
/// can end a script element, start a comment or a character reference, or end a line in older JavaScript. They can
/// only stand inside JSON strings, where the escapes mean the same characters, so the JSON reads back unchanged.
let escapeJson (json: string) =
    let text = System.Text.StringBuilder(json.Length)

    for c in json do
        match c with
        | '<' -> text.Append @"\u003c" |> ignore
        | '>' -> text.Append @"\u003e" |> ignore
        | '&' -> text.Append @"\u0026" |> ignore
        | '\u2028' -> text.Append @"\u2028" |> ignore
        | '\u2029' -> text.Append @"\u2029" |> ignore
        | c -> text.Append c |> ignore

    text.ToString()

/// The model as a script, because browsers block fetch() of local files, its JSON escaped (escapeJson).
let dataScript (model: AnalysisModel) =
    let json = escapeJson (Json.serialize false model)
    $"window.FLOORPLAN_DATA = {json};\n"

/// A solution's place in a landscape of solutions (docs/landscape-plan.md): its site links back to the landscape
/// and to the other solutions' sites, which are its siblings.
type LandscapeLink =
    { Landscape: string
      /// The solution's own slug, and every solution's name and slug, in the landscape's order.
      Current: string
      Solutions: (string * string) list }

let private linkScript (link: LandscapeLink) =
    let solutions =
        link.Solutions |> List.map (fun (name, slug) -> {| name = name; slug = slug |})

    let json =
        escapeJson (Json.serializeValue false {| landscape = link.Landscape; current = link.Current; solutions = solutions |})

    $"window.FLOORPLAN_LANDSCAPE_LINK = {json};\n"

/// The page's Content-Security-Policy (plan section 5), as index.html carries it for scripts and styles in files
/// beside it; base-uri and form-action, which default-src does not cover, added (ADR-002).
let policy =
    "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; base-uri 'none'; form-action 'none'"

let private policyTag (value: string) =
    $"<meta http-equiv=\"Content-Security-Policy\" content=\"{value}\">"

let private sha256 (body: string) =
    let digest =
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes body)

    $"'sha256-{System.Convert.ToBase64String digest}'"

/// One page with its style and scripts inline (a single file). They have no file to come from, so the policy allows
/// exactly them, by hash, in place of 'self' (ADR-002).
let private inline' (html: string) (css: string) (js: string) (data: string) =
    // A browser reads CR LF and lone CR as LF before it hashes an element's text, so the bodies have only LF.
    let lf (text: string) = text.Replace("\r\n", "\n").Replace('\r', '\n')
    let scriptBody (body: string) = "\n" + lf (body.Replace("</script", "<\\/script")) + "\n"
    let styleBody = "\n" + lf css + "\n"
    let dataBody, jsBody = scriptBody data, scriptBody js

    let hashed =
        $"default-src 'none'; script-src {sha256 dataBody} {sha256 jsBody}; style-src {sha256 styleBody}; img-src 'self' data:; base-uri 'none'; form-action 'none'"

    let page =
        html
            .Replace(policyTag policy, policyTag hashed)
            .Replace("<link rel=\"stylesheet\" href=\"app.css\">", "<style>" + styleBody + "</style>")
            .Replace("<script src=\"data.js\"></script>", "<script>" + dataBody + "</script>")
            .Replace("<script src=\"app.js\"></script>", "<script>" + jsBody + "</script>")

    if not (page.Contains(policyTag hashed)) then
        failwith "The site's index.html has no Content-Security-Policy to replace."

    page

/// The site of one solution, in a landscape when it is part of one.
let renderIn (link: LandscapeLink option) (model: AnalysisModel) (output: OutputTarget) =
    let html = asset "index.html"
    let css = asset "app.css"
    let js = asset "app.js"
    let data = dataScript model + (link |> Option.map linkScript |> Option.defaultValue "")

    if output.SingleFile then
        let file =
            if Path.GetExtension(output.Path).ToLowerInvariant() = ".html" then
                output.Path
            else
                Path.Combine(output.Path, "floorplan.html")

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath file)) |> ignore
        File.WriteAllText(file, inline' html css js data)
        file
    else
        Directory.CreateDirectory output.Path |> ignore
        File.WriteAllText(Path.Combine(output.Path, "index.html"), html)
        File.WriteAllText(Path.Combine(output.Path, "app.css"), css)
        File.WriteAllText(Path.Combine(output.Path, "app.js"), js)
        // The files beside the site, which its pages link to (not in a single file, which has none).
        let files = $"window.FLOORPLAN_FILES = [\"{StructurizrDsl.FileName}\", \"{StructurizrDsl.LayoutFileName}\"];\n"
        File.WriteAllText(Path.Combine(output.Path, "data.js"), data + files)
        // Structurizr merges a workspace.json older than the DSL into it, and takes one that is not as the whole
        // workspace. Written one after the other, both can get the same time, so the layout is dated back.
        let layout = Path.Combine(output.Path, StructurizrDsl.LayoutFileName)
        let dsl = Path.Combine(output.Path, StructurizrDsl.FileName)
        File.WriteAllText(layout, StructurizrDsl.writeLayout model)
        File.WriteAllText(dsl, StructurizrDsl.write model)
        File.SetLastWriteTimeUtc(layout, File.GetLastWriteTimeUtc(dsl).AddSeconds -2.0)
        Path.Combine(output.Path, "index.html")

let render (model: AnalysisModel) (output: OutputTarget) = renderIn None model output

/// The landscape's site: the same pages, which show a landscape when the data is one (docs/landscape-plan.md).
let renderLandscape (landscape: Landscape) (dir: string) =
    Directory.CreateDirectory dir |> ignore
    File.WriteAllText(Path.Combine(dir, "index.html"), asset "index.html")
    File.WriteAllText(Path.Combine(dir, "app.css"), asset "app.css")
    File.WriteAllText(Path.Combine(dir, "app.js"), asset "app.js")
    let json = escapeJson (Json.serializeValue false landscape)
    let files = $"window.FLOORPLAN_FILES = [\"{StructurizrDsl.FileName}\", \"{StructurizrDsl.LayoutFileName}\"];\n"
    File.WriteAllText(Path.Combine(dir, "data.js"), $"window.FLOORPLAN_LANDSCAPE = {json};\n" + files)

    // The landscape as a Structurizr workspace, its probable relationships (matched by route only) dashed.
    let probableSources =
        landscape.Interactions |> List.filter (fun i -> i.Probable) |> List.collect (fun i -> i.Sources) |> Set.ofList

    let probable =
        landscape.Architecture.Relationships
        |> List.filter (fun r -> not r.Sources.IsEmpty && r.Sources |> List.forall probableSources.Contains)
        |> List.map (fun r -> r.From, r.To, r.Description)
        |> Set.ofList

    let title = landscape.Name
    let layout = Path.Combine(dir, StructurizrDsl.LayoutFileName)
    let dsl = Path.Combine(dir, StructurizrDsl.FileName)
    File.WriteAllText(layout, StructurizrDsl.writeLayoutC4 title landscape.Architecture)
    File.WriteAllText(dsl, StructurizrDsl.writeC4 title probable landscape.Architecture)
    File.SetLastWriteTimeUtc(layout, File.GetLastWriteTimeUtc(dsl).AddSeconds -2.0)
    Path.Combine(dir, "index.html")

/// What one file may hold of a landscape: past it, the landscape is written as a folder. A browser reads the whole
/// file however much of it a page shows; a solution's model is a few megabytes, so this is some twenty of them.
let singleFileLimit = 64L * 1024L * 1024L

/// JSON inside a `<script type="application/json">` element, escaped (escapeJson) so nothing in it can end the
/// element or start a comment.
let private jsonBlock (id: string) (json: string) =
    $"<script type=\"application/json\" id=\"{id}\">" + escapeJson json + "</script>\n"

/// The landscape in one HTML file (`--single-file`): its pages, and every solution's site, which the file opens as
/// `<file>?solution=<slug>`. Each model is kept as JSON and only the one shown is read. Refused, with the size, when
/// the file would be larger than `limit`.
let renderLandscapeFile (landscape: Landscape) (models: (string * AnalysisModel) list) (path: string) (limit: int64) : Result<string, string> =
    let file =
        if Path.GetExtension(path).ToLowerInvariant() = ".html" then path
        else Path.Combine(path, "floorplan.html")

    let solutions =
        landscape.Solutions |> List.map (fun s -> {| name = s.Name; slug = s.Slug |})

    let link =
        Json.serializeValue false {| landscape = landscape.Name; solutions = solutions |}

    let blocks =
        jsonBlock "floorplan-landscape" (Json.serializeValue false landscape)
        + (models |> List.map (fun (slug, model) -> jsonBlock $"floorplan-solution:{slug}" (Json.serialize false model)) |> String.concat "")

    // Which page the file is: the solution its query names, or the landscape.
    let choose =
        "(function () {\n"
        + "  var m = /[?&]solution=([^&#]*)/.exec(location.search), slug = null;\n"
        + "  try { slug = m ? decodeURIComponent(m[1]) : null; } catch (e) { slug = null; }\n"
        + "  function read(id) { var e = document.getElementById(id); return e ? JSON.parse(e.textContent) : null; }\n"
        + "  var model = slug ? read(\"floorplan-solution:\" + slug) : null;\n"
        + "  window.FLOORPLAN_SINGLE_FILE = true;\n"
        + "  if (model) {\n"
        + "    var link = " + escapeJson link + ";\n"
        + "    link.current = slug;\n"
        + "    window.FLOORPLAN_DATA = model;\n"
        + "    window.FLOORPLAN_LANDSCAPE_LINK = link;\n"
        + "  } else window.FLOORPLAN_LANDSCAPE = read(\"floorplan-landscape\");\n"
        + "})();\n"

    // The models go before the script that reads them; with "<" escaped, none can match what inline' replaces.
    let page = (asset "index.html").Replace("<script src=\"data.js\"></script>", blocks + "<script src=\"data.js\"></script>")
    let html = inline' page (asset "app.css") (asset "app.js") choose

    let size = int64 (System.Text.Encoding.UTF8.GetByteCount html)

    if size > limit then
        let mb (n: int64) = float n / (1024.0 * 1024.0)
        Error(sprintf "The landscape would be %.0f MB in one file, more than the %.0f MB one file is allowed; write it as a folder (without --single-file)." (mb size) (mb limit))
    else
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath file)) |> ignore
        File.WriteAllText(file, html)
        Ok file

let create () =
    { new IRenderer with
        member _.Name = "site"

        member _.Render(model, output) =
            try
                render model output |> ignore
                Ok()
            with e ->
                Error(RenderError e.Message) }
