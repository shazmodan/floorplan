/// Milestone B: the model's schema version, its JSON Schema, and the round trip of any model through JSON.
module Floorplan.Tests.SchemaTests

open System
open System.IO
open System.Text.Json
open System.Text.Json.Nodes
open Expecto
open FsCheck
open FsCheck.FSharp
open Json.Schema
open Floorplan.Model

let private committedSchema =
    Path.Combine(ArchitectureTests.repoRoot, "schemas", "floorplan-model.schema.json")

let private schema = lazy (JsonSchema.FromText(Schema.generate ()))

/// The schema's errors for a document, empty when it is valid.
let schemaErrors (json: string) =
    let result =
        schema.Force().Evaluate(JsonDocument.Parse(json).RootElement, EvaluationOptions(OutputFormat = OutputFormat.List))

    if result.IsValid then
        []
    else
        [ for d in result.Details do
              if not (isNull d.Errors) then
                  for KeyValue(k, v) in d.Errors do
                      yield $"{d.InstanceLocation}: {k}: {v}" ]

/// Values a model holds: finite numbers (JSON has no NaN) and strings that are never null.
type ModelValues =
    static member Float() =
        ArbMap.defaults |> ArbMap.arbitrary<NormalFloat> |> Arb.convert (fun (NormalFloat f) -> f) NormalFloat

    static member String() =
        ArbMap.defaults |> ArbMap.arbitrary<string> |> Arb.filter (isNull >> not)

let private withVersion (version: string) =
    let node = JsonNode.Parse(Json.serialize false (AnalysisModel.empty "t" "now" { Name = "A"; Path = "A.sln" }))
    node["schemaVersion"] <- JsonNode.Parse version
    node.ToJsonString()

let private config =
    { FsCheckConfig.defaultConfig with
        maxTest = 200
        endSize = 8
        arbitrary = [ typeof<ModelValues> ] }

[<Tests>]
let tests =
    testList
        "Model schema"
        [ test "reads a model of the current schema version" {
              let model = AnalysisModel.empty "t" "now" { Name = "A"; Path = "A.sln" }
              Expect.equal (Json.tryDeserialize (Json.serialize true model)) (Ok model) "read"
          }

          test "a model of another schema major is refused with a readable error" {
              for version in [ "99"; "4"; "0" ] do
                  match Json.tryDeserialize (withVersion version) with
                  | Ok _ -> failtest $"schema version {version} was read"
                  | Error e ->
                      Expect.stringContains e $"schema version {version}" "names the model's version"
                      Expect.stringContains e $"{AnalysisModel.CurrentSchemaVersion}" "names the version this floorplan reads"
          }

          test "a document that is not a model is refused with a readable error" {
              for text, says in
                  [ "not json", "not valid JSON"
                    "[1,2]", "no schemaVersion"
                    "{\"toolVersion\":\"1\"}", "no schemaVersion"
                    "{\"schemaVersion\":\"5\"}", "no schemaVersion"
                    "{\"schemaVersion\":5.5}", "no schemaVersion" ] do
                  match Json.tryDeserialize text with
                  | Ok _ -> failtest $"{text} was read"
                  | Error e -> Expect.stringContains e says text

              match Json.tryDeserialize (withVersion (string AnalysisModel.CurrentSchemaVersion) |> fun j -> j.Replace("\"units\":[]", "\"units\":7")) with
              | Ok _ -> failtest "a model with a bad field was read"
              | Error e -> Expect.stringContains e "not a Floorplan model" "a bad field"

              let valid = withVersion (string AnalysisModel.CurrentSchemaVersion)

              for broken, says in
                  [ valid.Replace("\"units\":[]", "\"units\":null"), "units"
                    valid.Replace("\"units\":[],", ""), "units"
                    valid.Replace("\"toolVersion\":\"t\"", "\"toolVersion\":null"), "toolVersion"
                    valid.Replace("\"solution\":{\"name\":\"A\",", "\"solution\":{\"name\":null,"), "solution.name"
                    valid.Replace("\"presentation\":{", "\"presentation\":null,\"was\":{"), "presentation"
                    valid.Replace("\"diagnostics\":[]", "\"diagnostics\":[null]"), "diagnostics[0]" ] do
                  Expect.notEqual broken valid $"changed for {says}"

                  match Json.tryDeserialize broken with
                  | Ok _ -> failtest $"a model with a null {says} was read"
                  | Error e -> Expect.stringContains e says $"names {says}"
          }

          test "the committed schema is the generated one" {
              let committed = File.ReadAllText(committedSchema).Replace("\r\n", "\n")
              Expect.equal committed (Schema.generate ()) "schemas/floorplan-model.schema.json is up to date"
          }

          test "the schema is a valid JSON Schema 2020-12 document" {
              let result =
                  MetaSchemas.Draft202012.Evaluate(JsonDocument.Parse(Schema.generate ()).RootElement, EvaluationOptions(OutputFormat = OutputFormat.List))

              Expect.isTrue result.IsValid "valid against the 2020-12 meta-schema"
          }

          test "the schema describes enum values, nullable options and arrays" {
              let text = Schema.generate ()
              Expect.stringContains text "\"filesystem-read\"" "a union's values"
              Expect.stringContains text "\"null\"" "options may be null"
              Expect.stringContains text "\"array\"" "lists are arrays"
              Expect.stringContains text $"\"const\": {AnalysisModel.CurrentSchemaVersion}" "the schema version"
          }

          test "a model floorplan writes validates against the schema" {
              let json = Json.serialize true (CSharpTests.csharpModel.Force())
              Expect.isEmpty (schemaErrors json) "valid"

              for broken in
                  [ json.Replace("\"language\": \"csharp\"", "\"language\": \"cobol\"")
                    json.Replace($"\"schemaVersion\": {AnalysisModel.CurrentSchemaVersion}", $"\"schemaVersion\": {AnalysisModel.CurrentSchemaVersion + 1}")
                    json.Replace("\"units\": [", "\"units\": 7, \"was\": [") ] do
                  Expect.notEqual broken json "changed"
                  Expect.isNonEmpty (schemaErrors broken) "the schema refuses a bad value"
          }

          testPropertyWithConfig config "any model: serialize, read, serialize is byte-identical and valid against the schema"
          <| fun (model: AnalysisModel) ->
              let model = { model with SchemaVersion = AnalysisModel.CurrentSchemaVersion }
              let first = Json.serialize true model

              match Json.tryDeserialize first with
              | Error e -> failtest e
              | Ok read ->
                  Expect.equal (Json.serialize true read) first "byte-identical"
                  Expect.isEmpty (schemaErrors first) "valid against the schema" ]
