/// The JSON Schema (2020-12) of the analysis model, generated from its types as Json.fs writes them: records as objects
/// with camelCase properties, fieldless unions as their kebab-case strings, options as the value or null, lists as
/// arrays. `floorplan schema` prints it; schemas/floorplan-model.schema.json is a copy that a test keeps current.
module Floorplan.Model.Schema

open System
open System.Collections.Generic
open System.Text.Json
open System.Text.Json.Nodes
open Microsoft.FSharp.Reflection

let private typeOf (name: string) : JsonNode = JsonObject(dict [ "type", JsonValue.Create name :> JsonNode ])

let private refTo (name: string) : JsonNode = JsonObject(dict [ "$ref", JsonValue.Create $"#/$defs/{name}" :> JsonNode ])

let private isGeneric (definition: Type) (t: Type) =
    t.IsGenericType && t.GetGenericTypeDefinition() = definition

let private isFieldlessUnion (t: Type) =
    FSharpType.IsUnion(t, true)
    && FSharpType.GetUnionCases(t, true) |> Array.forall (fun c -> c.GetFields().Length = 0)

/// The schema of the analysis model, indented, with LF line ends and a final newline.
let generate () : string =
    let defs = SortedDictionary<string, JsonNode>(StringComparer.Ordinal)
    let defined = Dictionary<string, Type>()

    let rec schemaOf (t: Type) : JsonNode =
        if t = typeof<string> then typeOf "string"
        elif t = typeof<int> || t = typeof<int64> then typeOf "integer"
        elif t = typeof<float> then typeOf "number"
        elif t = typeof<bool> then typeOf "boolean"
        elif isGeneric typedefof<option<_>> t then
            let value = schemaOf (t.GetGenericArguments()[0])
            JsonObject(dict [ "anyOf", JsonArray(value, typeOf "null") :> JsonNode ])
        elif isGeneric typedefof<list<_>> t then
            JsonObject(dict [ "type", JsonValue.Create "array" :> JsonNode; "items", schemaOf (t.GetGenericArguments()[0]) ])
        elif FSharpType.IsRecord(t, true) || isFieldlessUnion t then
            define t
            refTo t.Name
        else
            failwith $"The model schema has no rule for {t.FullName}; add one to Schema.fs."

    and define (t: Type) =
        match defined.TryGetValue t.Name with
        | true, other when other <> t -> failwith $"Two model types are named {t.Name}: {other.FullName} and {t.FullName}."
        | true, _ -> ()
        | _ ->
            defined[t.Name] <- t

            defs[t.Name] <-
                if isFieldlessUnion t then
                    let names = FSharpType.GetUnionCases(t, true) |> Array.map (fun c -> JsonValue.Create(Json.caseName c) :> JsonNode)
                    JsonObject(dict [ "enum", JsonArray(names) :> JsonNode ]) :> JsonNode
                else
                    record t

    and record (t: Type) : JsonNode =
        let fields = FSharpType.GetRecordFields(t, true)
        let properties = JsonObject()

        for f in fields do
            let name = JsonNamingPolicy.CamelCase.ConvertName f.Name

            properties[name] <-
                if t = typeof<AnalysisModel> && f.Name = "SchemaVersion" then
                    JsonObject(dict [ "type", JsonValue.Create "integer" :> JsonNode; "const", JsonValue.Create AnalysisModel.CurrentSchemaVersion ]) :> JsonNode
                else
                    schemaOf f.PropertyType

        let required =
            fields
            |> Array.filter (fun f -> not (isGeneric typedefof<option<_>> f.PropertyType))
            |> Array.map (fun f -> JsonValue.Create(JsonNamingPolicy.CamelCase.ConvertName f.Name) :> JsonNode)

        JsonObject(
            dict
                [ "type", JsonValue.Create "object" :> JsonNode
                  "properties", properties
                  "required", JsonArray(required) ]
        )

    let root = schemaOf typeof<AnalysisModel>

    let document =
        JsonObject(
            dict
                [ "$schema", JsonValue.Create "https://json-schema.org/draft/2020-12/schema" :> JsonNode
                  "title", JsonValue.Create $"Floorplan analysis model, schema version {AnalysisModel.CurrentSchemaVersion}"
                  "$ref", root["$ref"].DeepClone()
                  "$defs", JsonObject(defs |> Seq.map (fun (KeyValue(k, v)) -> KeyValuePair(k, v))) ]
        )

    document.ToJsonString(JsonSerializerOptions(WriteIndented = true, NewLine = "\n")) + "\n"
