using System.Text.Json;
using System.Text.Json.Nodes;
using SovereignTrust.AtomicFiles;

namespace ArtifactProcess;
public sealed record HostConfiguration(string Mode, string Root, string SourceCode, string Destination, string RecoveryEpoch, string? PublisherSid = null);
/// <summary>Synchronous ST host. A registered jacket supplies configuration; requests contain
/// only resource identities and domain actions. No source document chooses code or destinations.</summary>
public sealed class Host
{
    private readonly HostConfiguration config;
    private readonly Schema processSchema, resultSchema;
    private readonly string template;
    private readonly Dictionary<string, string[]> curation;
    public Host(string configuration, string processSchemaText, string resultSchemaText, string templateText, string ownershipManifest)
    {
        config = JsonSerializer.Deserialize<HostConfiguration>(configuration) ?? throw new ContractException("ConfigurationRequired");
        // Ordinary activation requires a distinct publisher identity/host boundary that is
        // deliberately not represented by a caller-supplied IsSecure boolean.
        string full = Path.GetFullPath(config.Root);
        if (config.Mode == "IsolatedTest")
        {
            if (!full.Replace('\\', '/').Contains("/.artifact-process-tests/", StringComparison.OrdinalIgnoreCase) || !Guid.TryParse(Path.GetFileName(full), out _))
                throw new ContractException("IsolatedNamespaceRequired");
        }
        else if (config.Mode == "SingleMachinePublisher")
            PublisherAuthority.Validate(full, config.PublisherSid ?? throw new ContractException("PublisherIdentityRequired"));
        else
            throw new ContractException("DeploymentAuthorityNotInstalled");
        // This release only admits the already approved development source/destination.
        if (config.SourceCode != "ArtifactProcessLimited.Tests" || config.Destination != "sda-dev.database.windows.net/sda-fusion" || string.IsNullOrWhiteSpace(config.RecoveryEpoch))
            throw new ContractException("UnapprovedDevelopmentBinding");
        processSchema = new(processSchemaText);
        resultSchema = new(resultSchemaText);
        template = templateText;
        curation = JsonSerializer.Deserialize<Dictionary<string, string[]>>(ownershipManifest)!;
    }

    private Coordinator Open(AtomicStore store, string name, string container, bool recovery)
    {
        Content.ValidatePath(container + "/" + name + ".Json", name + ".Json");
        store.Resolve(container + "/" + name + ".Json");
        var scope = new CoordinatorScope(config.SourceCode, store.Identity, container.ToUpperInvariant(), name, config.Destination, config.RecoveryEpoch);
        string key = Content.SourceHash(JsonSerializer.Serialize(new { config.SourceCode, store.Identity, Container = container.ToUpperInvariant(), Artifact = name.ToUpperInvariant() }));
        string path = Path.Combine(config.Root, ".st-publication", "domain", key + ".journal");
        return new Coordinator(path, name, recovery ? new DeadProcessProof() : null, scope)
        {
            ResultSchema = resultSchema
        };
    }

    private static string Required(JsonObject request, string key) => (string? )request[key] ?? throw new ContractException("Missing:" + key);
    private string[] Owners(string writer, string? group)
    {
        return writer switch
        {
            "Draft" => ["/Meta", "/Phases/Draft", "/Phases/Drafts"],
            "DraftToEntry" => [], // complete absent-destination creation only
            "Enrollment" => [..Content.Core.Selectors.Where(p => p != "/Identity/FullName"), "/Identity/CreationId", "/Identity/Marks", "/Properties", "/Phases/Entry", "/Phases/Entries", "/Phases/Draft", "/Phases/Drafts"],
            "EntryImages" => ["/Phases/Entry", "/Phases/Entries"],
            "PublishImages" => ["/Phases/Publication", "/Phases/Publish"],
            "Curation" => curation.TryGetValue(group ?? "", out var value) ? value : throw new ContractException("UnregisteredCurationGroup"),
            _ => throw new ContractException("UnknownWriter")};
    }

    public string Invoke(string activity, string requestText, Func<string, string, string>? sql = null)
    {
        var request = JsonNode.Parse(requestText)!.AsObject();
        // Recovery is an explicit administrative activity; never driven by a process sidecar.
        bool recovery = activity is "ReconcileArtifactProcess" or "RepairUnpublished";
        using var store = new AtomicStore(config.Root, recovery);
        var publication = new NtfsPublicationStore(store);
        string name = Required(request, "ArtifactName"), container = Required(request, "Container");
        using var coordinator = Open(store, name, container, recovery);
        string Main(string suffix = "") => container + "/" + name + suffix + ".Json";
        JsonObject Query(string? part = null, string? operation = null)
        {
            if (sql is null)
                throw new ContractException("SqlAdapterRequired");
            var query = new JsonObject
            {
                ["SourceCode"] = config.SourceCode,
                ["ArtifactName"] = name,
                ["PartName"] = part,
                ["OperationId"] = operation
            };
            string text = sql("Query", query.ToJsonString());
            resultSchema.Validate(text);
            var result = JsonNode.Parse(text)!.AsObject();
            if ((string? )result["SourceCode"] != config.SourceCode || (string? )result["ArtifactName"] != name || (string? )result["PartName"] != part || operation is not null && !Requests.SameOperationId((string? )result["OperationId"], operation))
                throw new ContractException("QueryScopeMismatch");
            return result;
        }

        JsonObject Mutate(string kind, string envelope)
        {
            if (sql is null)
                throw new ContractException("SqlAdapterRequired");
            return JsonNode.Parse(sql(kind, envelope))!.AsObject();
        }

        JsonObject Report()
        {
            var state = coordinator.State;
            long version = (long)state["Revision"]!;
            string? allocated = (string? )state["Snapshots"]?[version.ToString()]?["Text"];
            var existing = store.Read(Main("_Process"));
            if (existing is not null)
            {
                processSchema.Validate(existing.Text);
                var file = JsonNode.Parse(existing.Text)!;
                long fileVersion = (long)file["Process"]!["DocumentVersion"]!;
                if ((string? )file["Process"]!["Name"] != name)
                    throw new ContractException("IdentityMismatch");
                if (fileVersion > version || fileVersion == version && allocated is not null && Content.TextHash(existing.Text) != Content.TextHash(allocated))
                    throw new ContractException("SnapshotHistoryRepairRequired");
            }

            // Never allocate revision one over an unproven file/history.
            if (allocated is null && existing is not null)
                throw new ContractException("SnapshotHistoryRepairRequired");
            return ProcessReport.Open(allocated ?? template, name, processSchema);
        }

        JsonObject Inspect(bool verifySql = true)
        {
            var report = Report();
            foreach (var part in new[]
            {
                Content.Core,
                Content.Environments
            })
            {
                var file = store.Read(Main(part.Suffix));
                var priorContent = report["Process"]!["Parts"]![part.Name]!["Content"]!;
                if ((string? )priorContent["SourceRevision"] != file?.Revision || (string? )priorContent["Status"] == "Unknown")
                    ProcessReport.Observe(report, part.Name, file?.Text, file?.Revision);
                ProcessReport.PatchGeneration(report, coordinator.State, part.Name);
                ProcessReport.PatchDispatch(report, coordinator.State, part.Name);
            }

            if (verifySql)
            {
                try
                {
                    ProcessReport.ApplyVerifiedQuery(report, Query(), config.SourceCode);
                }
                catch
                {
                    ProcessReport.VerificationFailed(report);
                }
            }

            return report;
        }

        object result;
        switch (activity)
        {
            case "OpenCanonical":
            {
                if (Required(request, "Resource") != Main())
                    throw new ContractException("ResourceIdentityMismatch");
                var existing = store.Read(Main());
                if (existing is not null)
                    return existing.Text;
                string initial = Required(request, "DefaultText");
                Content.ValidateSource(initial, Content.Core.Name, name, Main(), "Utf8", Content.SourceHash(initial));
                Guid operation = coordinator.Capture(Main(), "OpenCanonical", initial, null, [], true);
                if (coordinator.PublishOwned(operation, initial, publication) != "Published")
                    throw new ContractException("CanonicalCreationUnresolved");
                return store.Read(Main())!.Text;
            }

            case "CaptureWriter":
            {
                string writer = Required(request, "Writer"), resource = Required(request, "Resource");
                string[] owners = Owners(writer, (string? )request["Group"]);
                if (writer == "Curation")
                {
                    string group = Required(request, "Group");
                    string suffix = group.StartsWith("Meta.Provenance.", StringComparison.Ordinal) ? "_Provenance" : group.StartsWith("Meta.", StringComparison.Ordinal) ? "" : "_" + group.Split('.')[0];
                    if (resource != Main(suffix))
                        throw new ContractException("CurationResourceMismatch");
                }

                if (resource != Main() && !(writer == "Curation" && resource.StartsWith(container + "/" + name + "_", StringComparison.Ordinal) && resource.EndsWith(".Json", StringComparison.Ordinal)))
                    throw new ContractException("ResourceIdentityMismatch");
                var existing = store.Read(resource);
                string baseline = existing?.Text ?? (string? )request["DefaultText"] ?? "{}";
                if (existing is null && writer is not ("Draft" or "Curation"))
                    throw new ContractException("SourceMissing");
                var operation = coordinator.Capture(resource, writer, baseline, existing?.Revision, owners);
                string? generation = null;
                if (writer == "Curation" && (string? )request["Group"] == "Semantic.Environments")
                    generation = coordinator.StartGeneration(Content.Environments.Name, existing is null ? null : Content.PartHash(existing.Text, Content.Environments.Name)).ToString();
                result = new
                {
                    OperationId = operation,
                    ArtifactName = name,
                    Container = container,
                    Resource = resource,
                    SourceText = baseline,
                    GenerationToken = generation
                };
                break;
            }

            case "ReadCaptured":
                return (string? )coordinator.State["External"]?[Required(request, "OperationId")]?["Baseline"] ?? throw new ContractException("UnknownCapture");
            case "PublishWriter":
            {
                var operation = Guid.Parse(Required(request, "OperationId"));
                string candidate = Required(request, "CandidateText");
                string status;
                var captured = coordinator.State["External"]![operation.ToString()] ?? throw new ContractException("UnknownCapture");
                if (!string.IsNullOrWhiteSpace((string? )request["GenerationToken"]))
                {
                    if ((string? )captured["Writer"] != "Curation" || !captured["Owners"]!.Deserialize<string[]>()!.SequenceEqual(new[] { "/Semantic/Environments" }))
                        throw new ContractException("GenerationScopeMismatch");
                    status = coordinator.Publish(Content.Environments.Name, Guid.Parse(Required(request, "GenerationToken")), (string)captured["Resource"]!, candidate, publication);
                }
                else
                    status = coordinator.PublishOwned(operation, candidate, publication);
                result = new
                {
                    Status = status,
                    IngestionEligible = (string? )captured["Writer"] != "Draft",
                    AuxiliaryRepair = "Replay auxiliary saves only after verifying this canonical operation; they are not in this transaction."
                };
                break;
            }

            case "CreateEntry":
            {
                // The draft capture is opened under its own journal, not copied as entry receipts.
                string draftName = Required(request, "DraftName"), draftContainer = Required(request, "DraftContainer");
                if (draftName == name && draftContainer.Equals(container, StringComparison.OrdinalIgnoreCase))
                    throw new ContractException("DistinctEntryIdentityRequired");
                using var draft = Open(store, draftName, draftContainer, false);
                var original = draft.State["External"]![Required(request, "DraftOperationId")] ?? throw new ContractException("UnknownDraftCapture");
                if ((string? )original["Writer"] != "DraftToEntry")
                    throw new ContractException("InvalidDraftCapture");
                string candidate = Required(request, "CandidateText");
                Guid operation = Guid.Parse(Required(request, "OperationId"));
                coordinator.CaptureWithIdentity(operation, Main(), "DraftToEntry", (string)original["Baseline"]!, [], (string)original["Resource"]!, (string)original["Revision"]!);
                result = new
                {
                    Status = coordinator.PublishOwned(operation, candidate, publication),
                    IngestionEligible = true
                };
                break;
            }

            case "OpenArtifactProcess":
                result = Report();
                break;
            case "InspectArtifactParts":
                result = Inspect();
                break;
            case "StartArtifactGeneration":
            {
                string part = Required(request, "PartName");
                var definition = Content.Part(part);
                var file = store.Read(Main(definition.Suffix));
                result = new
                {
                    OperationId = coordinator.StartGeneration(part, file is null ? null : Content.PartHash(file.Text, part))
                };
                break;
            }

            case "PublishArtifactCandidate":
            {
                string part = Required(request, "PartName");
                result = new
                {
                    Status = coordinator.Publish(part, Guid.Parse(Required(request, "OperationId")), Main(Content.Part(part).Suffix), Required(request, "CandidateText"), publication)
                };
                break;
            }

            case "FailArtifactGeneration":
                coordinator.FailGeneration(Required(request, "PartName"), Guid.Parse(Required(request, "OperationId")), "CandidateFailed");
                result = coordinator.State;
                break;
            case "CompleteArtifactGeneration":
                if ((string? )coordinator.State["Generations"]?[Required(request, "PartName")]?["Status"] != "Published")
                    throw new ContractException("DurablePublicationRequired");
                if ((string? )coordinator.State["Generations"]?[Required(request, "PartName")]?["OperationId"] != Required(request, "OperationId"))
                    throw new ContractException("GenerationScopeMismatch");
                result = coordinator.State;
                break;
            case "RetryRejectedPart":
                coordinator.RetryRejected(Required(request, "PartName"), Required(request, "EventReference"));
                goto case "IngestArtifactPart";
            case "IngestArtifactPart":
            {
                if (container.Split('/').Any(p => p.Equals("Drafts", StringComparison.OrdinalIgnoreCase)))
                    throw new ContractException("DraftIngestionExcluded");
                string part = Required(request, "PartName");
                Content.Part(part);
                if (coordinator.State["Deliveries"]![part] is null)
                {
                    var report = Inspect();
                    var item = report["Process"]!["Parts"]![part]!;
                    string freshness = Content.Freshness(item.AsObject());
                    if (freshness is not ("NotIngested" or "Changed"))
                    {
                        result = new
                        {
                            Status = freshness
                        };
                        break;
                    }

                    var file = store.Read(Main(Content.Part(part).Suffix)) ?? throw new ContractException("SourceMissing");
                    // Query then re-read can observe newer source; use that exact source with the
                    // verified head, which remains subject to SQL CAS.
                    var envelope = Requests.Apply(config.SourceCode, name, part, file.Text, (string? )item["Ingestion"]?["CurrentReceipt"]?["PartHeadVersion"]);
                    envelope["SourcePath"] = Main(Content.Part(part).Suffix);
                    envelope["SourceRevision"] = file.Revision;
                    string fingerprint = ProcessReport.WorkFingerprint(part, "Apply", (string? )envelope["ContentHash"], 1, 1, 4);
                    coordinator.Enqueue(part, envelope.ToJsonString(Content.JsonOptions), fingerprint);
                }

                if (coordinator.State["Deliveries"]![part] is not null)
                {
                    var pending = coordinator.State["Deliveries"]![part]!;
                    var current = store.Read(Main(Content.Part(part).Suffix));
                    if (current is null || Content.SourceHash(current.Text) != (string? )JsonNode.Parse((string)pending["Envelope"]!)!["SourceByteHash"])
                        coordinator.Enqueue(part, (string)pending["Envelope"]!, (string)pending["WorkFingerprint"]!);
                    coordinator.AdoptDelivery(part);
                    coordinator.Submit(part, (long)coordinator.State["WorkerEpoch"]!, envelope => Mutate("Apply", envelope));
                }

                result = coordinator.State;
                break;
            }

            case "ReconcileDelivery":
            {
                string part = Required(request, "PartName");
                bool done = coordinator.Reconcile(part, id => Query(part, id.ToString())["ExactOperationResult"]?.DeepClone().AsObject());
                result = new
                {
                    Resolved = done
                };
                break;
            }

            case "ResumeDelivery":
            {
                string part = Required(request, "PartName");
                coordinator.ResumeDelivery(part, Required(request, "EventReference"), id => Query(part, id.ToString())["ExactOperationResult"]?.DeepClone().AsObject());
                result = coordinator.State;
                break;
            }

            case "RetireDelivery":
                coordinator.RetireVerified(Required(request, "PartName"), Required(request, "EventReference"));
                result = coordinator.State;
                break;
            case "RepairUnpublished":
                coordinator.RepairUnpublished(publication, Required(request, "EventReference"));
                result = coordinator.State;
                break;
            case "SaveArtifactProcess":
            {
                var watermark = Query();
                coordinator.VerifyWatermark((long? )watermark["ProcessDocumentVersion"], (string? )watermark["ProcessSnapshotHash"]);
                // Pending publication is retried with its exact allocated bytes and UUID.
                var state = coordinator.State;
                long version = (long)state["Revision"]!;
                if (state["PendingSnapshot"] is not null)
                    version = (long)state["PendingSnapshot"]!["Version"]!;
                else
                {
                    var next = Inspect(false);
                    var previous = (string? )state["Snapshots"]?[version.ToString()]?["Text"];
                    if (previous is null || !JsonNode.DeepEquals(next, JsonNode.Parse(previous)))
                        version = coordinator.SaveSnapshot(next, processSchema.Validate);
                }

                result = new
                {
                    Version = version,
                    Status = coordinator.PublishSnapshot(version, Main("_Process"), publication)
                };
                break;
            }

            case "SyncArtifactProcess":
            {
                string envelope = coordinator.PrepareSync((long)coordinator.State["Revision"]!, Main("_Process"));
                if (envelope.Length > 0)
                    coordinator.SubmitSync(envelope => Mutate("Sync", envelope));
                result = coordinator.State["SyncCheckpoint"]!;
                break;
            }

            case "ReconcileArtifactProcess":
                if (coordinator.State["UncertainExternal"] is not null)
                    coordinator.ReconcileOwned(publication);
                else if ((bool)coordinator.State["PublicationUnknown"]!)
                    coordinator.ReconcileGenerations(publication);
                var head = Query();
                coordinator.VerifyWatermark((long? )head["ProcessDocumentVersion"], (string? )head["ProcessSnapshotHash"]);
                result = coordinator.State;
                break;
            default:
                throw new ContractException("UnsupportedHostActivity");
        }

        return result is JsonNode node ? node.ToJsonString(Content.JsonOptions) : JsonSerializer.Serialize(result, Content.JsonOptions);
    }
}
