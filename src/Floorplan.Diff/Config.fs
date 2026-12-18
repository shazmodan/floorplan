/// `floorplan.json` (plan sections 4 and 11): layer rules, modules that must stay pure, projects to leave out and
/// catalog files to add. Parsed strictly: an unknown property, a wrong type or a layer that names no layer is an
/// error, never ignored.
namespace Floorplan.Diff

open System
open System.Text.Json

/// A layer of the solution: the modules in it, by name pattern, and the layers they may depend on.
type Layer =
    { /// The layer's name, unique in the file.
      Name: string
      /// Patterns of module names (`*` stands for any text, dots included), e.g. `*.Domain.*`.
      Modules: string list
      /// The layers this one's modules may depend on. A module may always depend on its own layer.
      MayDependOn: string list }

/// The contents of `floorplan.json`.
type Config =
    { /// In order: a module is in the first layer one of whose patterns matches its name.
      Layers: Layer list
      /// Patterns of module names that must stay pure (FP013).
      Pure: string list
      /// Projects to leave out of the analysis, as `--exclude` takes them.
      Exclude: string list
      /// Catalog files to add, as `--catalog` takes them, relative to the file's folder.
      Catalogs: string list }

/// Reading `floorplan.json` and matching its patterns.
module Config =
    /// No layers, no pure modules, nothing excluded, no catalogs: what applies without a file.
    let empty =
        { Layers = []
          Pure = []
          Exclude = []
          Catalogs = [] }

    /// Whether a module name matches a pattern: `*` matches any text (dots included, possibly none), every other
    /// character only itself. Case-sensitive, as .NET names are.
    let matches (pattern: string) (name: string) =
        let parts = pattern.Split '*'

        if parts.Length = 1 then
            pattern = name
        else
            let first = parts[0]
            let last = parts[parts.Length - 1]

            if name.Length < first.Length + last.Length
               || not (name.StartsWith(first, StringComparison.Ordinal))
               || not (name.EndsWith(last, StringComparison.Ordinal)) then
                false
            else
                // The middle parts, in order, each after the one before, between the first and the last.
                let limit = name.Length - last.Length
                let mutable at = first.Length
                let mutable ok = true

                for i in 1 .. parts.Length - 2 do
                    if ok then
                        let p = parts[i]
                        let found = if p = "" then at else name.IndexOf(p, at, StringComparison.Ordinal)

                        if found < 0 || found + p.Length > limit then ok <- false else at <- found + p.Length

                ok

    /// The layer a module name is in: the first whose patterns match it.
    let layerOf (config: Config) (name: string) =
        config.Layers |> List.tryFind (fun l -> l.Modules |> List.exists (fun p -> matches p name))

    /// Whether a module name is declared pure.
    let isDeclaredPure (config: Config) (name: string) =
        config.Pure |> List.exists (fun p -> matches p name)

    exception private ConfigError of string

    let private fail message = raise (ConfigError message)

    let private kindName (k: JsonValueKind) =
        match k with
        | JsonValueKind.Object -> "an object"
        | JsonValueKind.Array -> "an array"
        | JsonValueKind.String -> "a string"
        | JsonValueKind.Number -> "a number"
        | JsonValueKind.True
        | JsonValueKind.False -> "a boolean"
        | JsonValueKind.Null -> "null"
        | _ -> "nothing"

    /// The object's properties, refusing duplicates and any not in `allowed`.
    let private properties (path: string) (allowed: string list) (e: JsonElement) =
        if e.ValueKind <> JsonValueKind.Object then
            fail $"{path} must be an object, not {kindName e.ValueKind}."

        let props = e.EnumerateObject() |> Seq.toList

        for p in props do
            if not (List.contains p.Name allowed) then
                let known = allowed |> List.map (fun a -> $"\"{a}\"") |> String.concat ", "
                fail $"{path} has an unknown property \"{p.Name}\"; it takes {known}."

        match props |> List.countBy (fun p -> p.Name) |> List.tryFind (fun (_, n) -> n > 1) with
        | Some(name, _) -> fail $"{path} has the property \"{name}\" more than once."
        | None -> ()

        props |> List.map (fun p -> p.Name, p.Value) |> Map.ofList

    let private text (path: string) (e: JsonElement) =
        match e.ValueKind with
        | JsonValueKind.String when not (String.IsNullOrWhiteSpace(e.GetString())) -> e.GetString()
        | JsonValueKind.String -> fail $"{path} must not be empty."
        | k -> fail $"{path} must be a string, not {kindName k}."

    let private texts (path: string) (e: JsonElement) =
        if e.ValueKind <> JsonValueKind.Array then
            fail $"{path} must be an array of strings, not {kindName e.ValueKind}."

        e.EnumerateArray() |> Seq.mapi (fun i x -> text $"{path}[{i}]" x) |> Seq.toList

    let private optionalTexts (props: Map<string, JsonElement>) (path: string) (name: string) =
        match props.TryFind name with
        | Some e -> texts $"{path}.{name}" e
        | None -> []

    let private layer (path: string) (e: JsonElement) =
        let props = properties path [ "name"; "modules"; "mayDependOn" ] e

        let required name =
            match props.TryFind name with
            | Some v -> v
            | None -> fail $"{path} needs \"{name}\"."

        { Name = text $"{path}.name" (required "name")
          Modules = texts $"{path}.modules" (required "modules")
          MayDependOn = optionalTexts props path "mayDependOn" }

    /// Reads a `floorplan.json` document; `source` names it in messages.
    let parse (source: string) (json: string) : Result<Config, string> =
        try
            let options = JsonDocumentOptions(CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = false)
            use doc = JsonDocument.Parse(json, options)
            let props = properties source [ "$schema"; "layers"; "pure"; "exclude"; "catalogs" ] doc.RootElement

            let layers =
                match props.TryFind "layers" with
                | Some e when e.ValueKind = JsonValueKind.Array ->
                    e.EnumerateArray() |> Seq.mapi (fun i l -> layer $"{source}: layers[{i}]" l) |> Seq.toList
                | Some e -> fail $"{source}: layers must be an array, not {kindName e.ValueKind}."
                | None -> []

            match layers |> List.countBy (fun l -> l.Name) |> List.tryFind (fun (_, n) -> n > 1) with
            | Some(name, _) -> fail $"{source}: two layers are named \"{name}\"."
            | None -> ()

            for l in layers do
                if l.Modules.IsEmpty then
                    fail $"{source}: layer \"{l.Name}\" has no module patterns."

                for d in l.MayDependOn do
                    if not (layers |> List.exists (fun x -> x.Name = d)) then
                        fail $"{source}: layer \"{l.Name}\" may depend on \"{d}\", which is no layer."

            Ok
                { Layers = layers
                  Pure = optionalTexts props source "pure"
                  Exclude = optionalTexts props source "exclude"
                  Catalogs = optionalTexts props source "catalogs" }
        with
        | ConfigError message -> Error message
        | :? JsonException as e -> Error $"{source} is not valid JSON: {e.Message}"
