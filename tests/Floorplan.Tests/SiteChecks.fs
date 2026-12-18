/// Checks of a generated site's hardening (plan section 5, milestone A): the Content-Security-Policy, the escaping of
/// embedded JSON, and that nothing in it points outside the site.
module Floorplan.Tests.SiteChecks

open System
open System.IO
open System.Security.Cryptography
open System.Text
open System.Text.RegularExpressions
open Expecto

/// A model string that would run script if any page inserted it as HTML, or ended a script element with it.
let hostile = "</script><img src=x onerror=alert(1)>"

/// How the hostile string reads inside embedded JSON.
let hostileEscaped = "\\u003c/script\\u003e\\u003cimg src=x onerror=alert(1)\\u003e"

/// How a browser's DOM dump shows the hostile string as text.
let hostileAsText = "&lt;/script&gt;&lt;img src=x onerror=alert(1)&gt;"

/// The policy of plan section 5, which a page whose scripts and styles are files beside it carries as is.
let planPolicy =
    "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:"

/// The plan's policy with base-uri and form-action, which default-src does not cover (ADR-002).
let sitePolicy = planPolicy + "; base-uri 'none'; form-action 'none'"

/// Where no browser is installed a browser test is skipped, but not on CI, where it must prove its criterion.
let noBrowser () =
    if String.IsNullOrEmpty(Environment.GetEnvironmentVariable "CI") then
        skiptest "No Chromium-based browser found; set FLOORPLAN_BROWSER to run browser smoke tests."
    else
        failtest "No Chromium-based browser found on CI; set FLOORPLAN_BROWSER."

let private meta =
    Regex("<meta http-equiv=\"Content-Security-Policy\" content=\"([^\"]*)\">")

let private inlineScript = Regex("<script>(.*?)</script>", RegexOptions.Singleline)
let private inlineStyle = Regex("<style>(.*?)</style>", RegexOptions.Singleline)

let private hash (body: string) =
    "'sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes body)) + "'"

/// The page's policy, by directive.
let policyOf (html: string) =
    let m = meta.Match html
    Expect.isTrue m.Success "the page has a Content-Security-Policy meta tag"
    let head = html.IndexOf "</head>"
    Expect.isTrue (m.Index < head && m.Index < html.IndexOf "<script") "the policy comes before every script, in the head"

    m.Groups[1].Value.Split(';', StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries)
    |> Array.map (fun d ->
        let parts = d.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        parts[0], List.ofArray parts[1..])
    |> Map.ofArray

/// A page that loads its scripts and styles from files carries the plan's policy exactly; one that inlines them
/// (a single file) allows exactly its own inline scripts and styles by hash, and nothing else.
let checkPolicy (html: string) =
    let policy = policyOf html
    let scripts = inlineScript.Matches html |> Seq.map (fun m -> hash m.Groups[1].Value) |> List.ofSeq
    let styles = inlineStyle.Matches html |> Seq.map (fun m -> hash m.Groups[1].Value) |> List.ofSeq

    for m in Seq.append (inlineScript.Matches html) (inlineStyle.Matches html) do
        Expect.isFalse (m.Groups[1].Value.Contains '\r') "inline bodies have only LF, as a browser reads them before hashing"

    if scripts.IsEmpty && styles.IsEmpty then
        Expect.equal (meta.Match(html).Groups[1].Value) sitePolicy "the plan's policy, with base-uri and form-action"
    else
        Expect.equal (policy |> Map.tryFind "default-src") (Some [ "'none'" ]) "nothing by default"
        Expect.equal (policy |> Map.tryFind "img-src") (Some [ "'self'"; "data:" ]) "images as the plan allows"
        Expect.equal (policy |> Map.tryFind "script-src" |> Option.map Set.ofList) (Some(Set.ofList scripts)) "exactly its inline scripts"
        Expect.equal (policy |> Map.tryFind "style-src" |> Option.map Set.ofList) (Some(Set.ofList styles)) "exactly its inline styles"
        Expect.equal (policy |> Map.tryFind "base-uri") (Some [ "'none'" ]) "no base element"
        Expect.equal (policy |> Map.tryFind "form-action") (Some [ "'none'" ]) "no form submission"
        Expect.equal (policy |> Map.keys |> Set.ofSeq) (Set.ofList [ "default-src"; "script-src"; "style-src"; "img-src"; "base-uri"; "form-action" ]) "no other directive"

/// XML namespace names, which identify and are never fetched.
let private namespaces =
    set [ "http://www.w3.org/2000/svg"; "http://www.w3.org/1999/xlink"; "http://www.w3.org/1999/xhtml" ]

let private url =
    Regex(@"(?i)\b(?:https?|ftp|wss?):\/\/[^\s""'<>)\\]*|(?:src|href|action|url)\s*[=(]\s*[""']?\/\/[^\s""'<>)]*|@import\b[^;]*")

/// Every URL in `text` that points outside the site: absolute URLs of a network scheme, protocol-relative
/// src/href/action/url() values, and any CSS @import. Relative paths inside the site are not external.
let externalUrls (text: string) =
    url.Matches text |> Seq.map (fun m -> m.Value) |> Seq.filter (namespaces.Contains >> not) |> List.ofSeq

/// Every file a render wrote under `dir`, with its text.
let filesUnder (dir: string) =
    Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
    |> Array.map (fun f -> Path.GetRelativePath(dir, f), File.ReadAllText f)
    |> List.ofArray

/// The hostile string, and `&`, U+2028 and U+2029 in model data, are written escaped in every file.
let checkEscaped (files: (string * string) list) (rawMarker: string) (escapedMarker: string) =
    for name, text in files do
        Expect.isFalse (text.Contains "<img src=x") $"{name}: the hostile string is not written raw"
        Expect.isFalse (text.Contains '\u2028' || text.Contains '\u2029') $"{name}: no raw line or paragraph separator"
        Expect.isFalse (text.Contains rawMarker) $"{name}: no raw '&' from model data"

    let all = files |> List.map snd |> String.concat "\n"
    // The serializer writes some escapes itself, with upper-case hex digits.
    Expect.isTrue (all.Contains(hostileEscaped, StringComparison.OrdinalIgnoreCase)) "the hostile string is there, escaped"
    Expect.isTrue (all.Contains(escapedMarker, StringComparison.OrdinalIgnoreCase)) "'&', U+2028 and U+2029 are there, escaped"
