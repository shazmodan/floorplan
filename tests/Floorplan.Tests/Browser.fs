/// Headless browser smoke tests (plan section 9): open a rendered site and read back the DOM after scripts ran.
module Floorplan.Tests.Browser

open System
open System.Diagnostics
open System.IO

let private candidates =
    [ Environment.GetEnvironmentVariable "FLOORPLAN_BROWSER"
      @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"
      @"C:\Program Files\Microsoft\Edge\Application\msedge.exe"
      @"C:\Program Files\Google\Chrome\Application\chrome.exe"
      "/usr/bin/google-chrome"
      "/usr/bin/chromium"
      "/usr/bin/chromium-browser"
      "/usr/bin/microsoft-edge" ]

let find () =
    candidates |> List.tryFind (fun c -> not (String.IsNullOrEmpty c) && File.Exists c)

/// What loading a page showed: its DOM after scripts ran, what was logged to the console (CSP violations, errors,
/// console calls; whatever their source, apart from the browser's own extensions and tools), and whether it finished. A dialog
/// (alert, confirm, prompt) blocks a headless browser, so a page that opened one does not finish.
type PageLoad =
    { Dom: string
      Console: string list
      Completed: bool }

let private consoleLine =
    System.Text.RegularExpressions.Regex(@":CONSOLE[^\]]*\]\s*(.*)$")

/// Lines the browser logs for itself, not the page: from its extensions and devtools, and the extension-API error it
/// logs with no source while it shuts down (seen on Chromium 14x). A page's own lines carry its file:// source.
let private browserOwn (line: string) (message: string) =
    line.Contains "source: chrome-extension://"
    || line.Contains "source: devtools://"
    || message = "\"Unchecked runtime.lastError: The browser is shutting down.\", source:  (0)"

/// The page's console lines in the browser's stderr log.
let consoleOf (stderr: string) =
    stderr.Split('\n')
    |> Array.choose (fun line ->
        let m = consoleLine.Match(line.TrimEnd '\r')
        let message = if m.Success then m.Groups[1].Value.Trim() else ""
        if m.Success && not (browserOwn line message) then Some message else None)
    |> List.ofArray

/// Load the page at file `path` (with an optional #hash or ?query), waiting at most `timeoutMs`.
let load (browser: string) (path: string) (hash: string) (timeoutMs: int) =
    let url = Uri(Path.GetFullPath path).AbsoluteUri + hash
    let profile = Path.Combine(Path.GetTempPath(), "floorplan-browser-" + string (Guid.NewGuid()))

    let info =
        ProcessStartInfo(browser, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false)

    for a in
        [ "--headless"
          "--disable-gpu"
          "--no-first-run"
          "--no-sandbox"
          "--disable-extensions"
          "--enable-logging=stderr"
          "--v=0"
          $"--user-data-dir={profile}"
          "--virtual-time-budget=3000"
          "--dump-dom"
          url ] do
        info.ArgumentList.Add a

    use p = Process.Start info
    let output = p.StandardOutput.ReadToEndAsync()
    let errors = p.StandardError.ReadToEndAsync()
    let completed = p.WaitForExit timeoutMs

    if not completed then
        p.Kill true
        p.WaitForExit()

    try Directory.Delete(profile, true) with _ -> ()

    let console = consoleOf errors.Result

    { Dom = (if completed then output.Result else "")
      Console = console
      Completed = completed }

/// The DOM of the page at file `path` (with an optional #hash) after load.
let dumpDom (browser: string) (path: string) (hash: string) = (load browser path hash 60000).Dom
