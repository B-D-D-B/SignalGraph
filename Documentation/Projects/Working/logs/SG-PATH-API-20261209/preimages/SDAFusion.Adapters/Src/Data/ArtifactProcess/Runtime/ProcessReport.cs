using System.Text.Json.Nodes;

namespace ArtifactProcess;
public static class ProcessReport
{
    // Opening/copying a file never verifies a destination. Retain historical receipts.
    public static JsonObject Open(string sidecarOrTemplate, string artifact, Schema schema)
    {
        schema.Validate(sidecarOrTemplate);
        var process = JsonNode.Parse(sidecarOrTemplate)!.AsObject();
        string? previousName = (string? )process["Process"]!["Name"];
        if (previousName != "{{Identity.FullName}}" && previousName != artifact)
            throw new ContractException("IdentityMismatch");
        process["Process"]!["Name"] = artifact;
        foreach (var entry in process["Process"]!["Parts"]!.AsObject())
            entry.Value!["Ingestion"]!["VerificationStatus"] = "Unknown";
        return process;
    }

    public static void Observe(JsonObject report, string part, string? exactSource, string? revision, string encoding = "Utf8")
    {
        var entry = report["Process"]!["Parts"]![part]!;
        var observation = entry["Content"]!;
        observation["DateStamp"] = DateTime.UtcNow.ToString("O");
        observation["SourceRevision"] = revision;
        observation["ContentHash"] = null;
        observation["SourceByteHash"] = null;
        observation["JsonKind"] = null;
        if (exactSource is null)
        {
            observation["Status"] = "Missing";
            return;
        }

        try
        {
            observation["SourceByteHash"] = Content.SourceHash(exactSource, encoding);
            var nodes = Content.Scan(exactSource);
            bool found = part == Content.Core.Name || nodes.ContainsKey("/Semantic/Environments");
            observation["JsonKind"] = part == Content.Core.Name ? "Object" : found ? nodes["/Semantic/Environments"].ValueKind.ToString() : "Missing";
            observation["ContentHash"] = Content.PartHash(exactSource, part);
            Content.ValidateSource(exactSource, part, (string)report["Process"]!["Name"]!, (string)report["Process"]!["Name"]! + Content.Part(part).Suffix + ".Json", encoding, (string)observation["SourceByteHash"]!);
            observation["Status"] = "Present";
        }
        catch (ContractException error)
        {
            observation["Status"] = error.Message == "MissingSource" ? "Missing" : "Invalid";
        }
        catch (System.Text.Json.JsonException)
        {
            observation["Status"] = "Invalid";
        }

        if (entry["Dispatch"]!["OperationId"] is not null)
            entry["Dispatch"]!["Dirty"] = true;
    }

    public static void VerificationFailed(JsonObject report)
    {
        foreach (var part in report["Process"]!["Parts"]!.AsObject())
            part.Value!["Ingestion"]!["VerificationStatus"] = "Unknown";
    }

    // The caller supplies only a successful, scoped query from the configured current destination.
    // Mutation acknowledgements are never accepted by this method.
    public static void ApplyVerifiedQuery(JsonObject report, JsonObject query, string sourceCode)
    {
        if ((string? )query["SourceCode"] != sourceCode || (string? )query["ArtifactName"] != (string? )report["Process"]!["Name"])
            throw new ContractException("IdentityMismatch");
        foreach (var item in query["Parts"]!.AsArray())
        {
            string name = (string)item!["Name"]!;
            Content.Part(name);
            var local = report["Process"]!["Parts"]![name]!;
            var ingestion = item["Ingestion"]!.DeepClone();
            // Keep a newer, different local unresolved attempt even when the SQL mirror is stale.
            var pending = local["Ingestion"]!["LastAttempt"];
            if (pending is not null && (string? )pending["Status"] is "Pending" or "Running" or "Unknown" && !Requests.SameOperationId((string? )pending["OperationId"], (string? )ingestion["LastAttempt"]?["OperationId"]))
                ingestion["LastAttempt"] = pending.DeepClone();
            local["Ingestion"] = ingestion;
        }
    }

    public static void PatchGeneration(JsonObject report, JsonObject journal, string part)
    {
        var record = journal["Generations"]?[part];
        if (record is null)
            return;
        var generation = report["Process"]!["Parts"]![part]!["Generation"]!;
        string status = (string)record["Status"]!;
        generation["LastAttempt"] = new JsonObject
        {
            ["OperationId"] = record["OperationId"]!.DeepClone(),
            ["Status"] = status == "Published" ? "Complete" : status == "Prepared" ? "Running" : status,
            ["StartedDateStamp"] = record["StartedUtc"]!.DeepClone(),
            ["CompletedDateStamp"] = status == "Published" ? record["LastSuccess"]?["DateStamp"]?.DeepClone() : record["CompletedUtc"]?.DeepClone(),
            ["ContentHash"] = record["CandidateHash"]?.DeepClone(),
            ["PartVersion"] = 1,
            ["HashVersion"] = 1,
            ["Error"] = null
        };
        if (record["LastSuccess"] is not null)
            generation["LastSuccess"] = record["LastSuccess"]!.DeepClone();
    }

    public static void PatchDispatch(JsonObject report, JsonObject journal, string part)
    {
        var entry = report["Process"]!["Parts"]![part]!;
        var delivery = journal["Deliveries"]?[part];
        if (delivery is null)
        {
            entry["Dispatch"] = new JsonObject
            {
                ["State"] = "Idle",
                ["OperationId"] = null,
                ["WorkFingerprint"] = null,
                ["Dirty"] = false,
                ["CommitOutcome"] = "NotCommitted",
                ["RetryCycle"] = 0,
                ["CycleAttempts"] = 0,
                ["TotalAttempts"] = 0
            };
            return;
        }

        foreach (string key in new[]
        {
            "State",
            "OperationId",
            "WorkFingerprint",
            "Dirty",
            "CommitOutcome",
            "RetryCycle",
            "CycleAttempts",
            "TotalAttempts"
        })
            entry["Dispatch"]![key] = delivery[key]!.DeepClone();
        var envelope = JsonNode.Parse((string)delivery["Envelope"]!)!;
        entry["Ingestion"]!["LastAttempt"] = new JsonObject
        {
            ["OperationId"] = delivery["OperationId"]!.DeepClone(),
            ["Action"] = envelope["Action"]!.DeepClone(),
            ["Status"] = (string? )delivery["State"] == "Queued" ? "Pending" : (string? )delivery["State"] == "Running" ? "Running" : "Unknown",
            ["ResultCode"] = null,
            ["StartedDateStamp"] = delivery["EnqueuedUtc"]!.DeepClone(),
            ["CompletedDateStamp"] = null,
            ["ContentHash"] = envelope["ContentHash"]?.DeepClone(),
            ["PartVersion"] = envelope["PartVersion"]!.DeepClone(),
            ["HashVersion"] = envelope["HashVersion"]!.DeepClone(),
            ["MappingVersion"] = envelope["MappingVersion"]!.DeepClone(),
            ["Error"] = null
        };
    }

    public static string WorkFingerprint(string part, string action, string? hash, int hashVersion, int partVersion, int mappingVersion, string? invalidSourceByteHash = null, string? identityObservation = null, string? configurationIdentity = null)
    {
        var tuple = new JsonObject
        {
            ["PartName"] = part,
            ["Action"] = action,
            ["ContentHash"] = hash,
            ["HashVersion"] = hashVersion,
            ["PartVersion"] = partVersion,
            ["MappingVersion"] = mappingVersion
        };
        if (invalidSourceByteHash is not null || identityObservation is not null)
        {
            tuple["SourceByteHash"] = invalidSourceByteHash;
            tuple["IdentityObservation"] = identityObservation;
        }

        // Configuration correction is a separate blocker identity, not a content hash mutation.
        if (configurationIdentity is not null)
            tuple["ConfigurationIdentity"] = configurationIdentity;
        return Content.TextHash(tuple.ToJsonString(Content.JsonOptions));
    }
}
