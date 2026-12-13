using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using SovereignTrust.AtomicFiles;

namespace ArtifactProcess;
public sealed record CoordinatorScope(string SourceCode, string StorageIdentity, string Container, string ArtifactName, string Destination, string RecoveryEpoch);
public sealed class RollbackConfirmedException(Guid operationId, string envelopeHash, string evidence) : Exception("VerifiedAdapterRollback")
{
    public Guid OperationId { get; } = operationId;
    public string EnvelopeHash { get; } = envelopeHash;
    public string Evidence { get; } = evidence;
}

public sealed class DeadProcessProof : IRecoveryProof
{
    public void VerifyQuiescence(string artifact, string previousOwner, JsonObject state)
    {
        int processId = (int? )state["OwnerPid"] ?? throw new ContractException("MissingWorkerIdentity");
        long ownerStartedTicks = (long? )state["OwnerStartedTicks"] ?? throw new ContractException("MissingWorkerIdentity");
        try
        {
            using var process = Process.GetProcessById(processId);
            if (!process.HasExited && process.StartTime.ToUniversalTime().Ticks == ownerStartedTicks)
                throw new ContractException("PreviousWorkerStillAlive");
        }
        catch (ArgumentException)
        {
        } // PID does not exist. Other failures are not proof.
    }
}

public sealed class NtfsPublicationStore(AtomicStore store) : IPublicationStore
{
    public StoredSource? Read(string resource)
    {
        var value = store.Read(resource);
        return value is null ? null : new(value.Text, value.Revision);
    }

    public Publication CompareExchange(string resource, string? expectedRevision, string text, Guid operationId) => Convert(store.Publish(operationId, resource, expectedRevision, text));
    public Publication? Recover(Guid operationId)
    {
        var receipt = store.Recover(operationId);
        return receipt is null ? null : Convert(receipt);
    }

    public NoWriteProof Abandon(Guid id, string resource, string? revision, string text, string eventReference) => store.AbandonUnpublished(id, resource, revision, text, eventReference);
    private static Publication Convert(Receipt receipt) => new(receipt.Revision, receipt.ByteHash, receipt.VerifiedUtc, receipt.OperationId, receipt.Binding);
}

public sealed partial class Coordinator
{
    public Action<string>? Boundary { get; set; }
    public Schema? ResultSchema { get; set; }

    private static void BindScope(JsonObject state, CoordinatorScope scope)
    {
        if (string.IsNullOrWhiteSpace(scope.SourceCode) || string.IsNullOrWhiteSpace(scope.Destination) || string.IsNullOrWhiteSpace(scope.RecoveryEpoch) || scope.ArtifactName != (string? )state["Artifact"])
            throw new ContractException("InvalidScope");
        var binding = JsonSerializer.SerializeToNode(scope)!.AsObject();
        if (state["Scope"] is not null && !JsonNode.DeepEquals(binding, state["Scope"]))
            throw new ContractException("ScopeMismatch");
        state["Scope"] = binding;
        state["Repairs"] ??= new JsonObject();
        state["External"] ??= new JsonObject();
    }

    private static void AddRepair(JsonObject state, string operation, JsonNode value) => state["Repairs"]![operation] = new JsonObject
    {
        ["OperationId"] = operation,
        ["Receipt"] = (value["Receipt"] ?? value["Publication"])?.DeepClone(),
        ["LastSuccess"] = value["LastSuccess"]?.DeepClone()
    };
    private void ValidateResult(JsonObject result, JsonObject request)
    {
        if (ResultSchema is null)
            throw new ContractException("ResultSchemaRequired");
        ResultSchema.Validate(result.ToJsonString(Content.JsonOptions));
        foreach (string field in new[]
        {
            "SourceCode",
            "ArtifactName",
            "PartName"
        })
            if (result[field] is not null && (string? )result[field] != (string? )request[field])
                throw new ContractException("ResultScopeMismatch");
    // SQL mutation results may contain only operation identity: the immutable UUID and
    // a scoped query/registered destination supply the binding, not mirrored file fields.
    }

    public void VerifyWatermark(long? version, string? hash)
    {
        lock (gate)
        {
            var state = State;
            long known = (long? )state["SqlWatermark"]?["Version"] ?? (long? )state["SyncCheckpoint"]?["Version"] ?? 0;
            if ((version ?? 0) < known)
                throw new ContractException("DatabaseContinuityRepairRequired");
            if (version is not null)
            {
                if (version > (long)state["Revision"]!)
                    throw new ContractException("SnapshotHistoryRepairRequired");
                if ((string? )state["Snapshots"]![version.Value.ToString()]?["Hash"] != hash)
                    throw new ContractException("RevisionConflict");
                if (version > known)
                {
                    state["SqlWatermark"] = new JsonObject
                    {
                        ["Version"] = version,
                        ["Hash"] = hash
                    };
                    Save("ObserveVerifiedWatermark", state);
                }
            }
        }
    }

    public Guid Capture(string resource, string writer, string baseline, string? revision, string[] owners, bool createOnly = false, string? lineageResource = null, string? lineageRevision = null)
    {
        lock (gate)
        {
            var state = State;
            PublicationReady(state);
            Content.Scan(baseline);
            Guid id = Guid.NewGuid();
            state["External"]![id.ToString()] = new JsonObject
            {
                ["Resource"] = resource,
                ["Writer"] = writer,
                ["Baseline"] = baseline,
                ["Revision"] = revision,
                ["Owners"] = JsonSerializer.SerializeToNode(owners),
                ["CreateOnly"] = createOnly,
                ["LineageResource"] = lineageResource,
                ["LineageRevision"] = lineageRevision,
                ["Status"] = "Captured"
            };
            Save("PrepareExternal", state);
            return id;
        }
    }

    public string PublishOwned(Guid operation, string candidate, IPublicationStore store)
    {
        lock (gate)
        {
            var state = State;
            var work = state["External"]![operation.ToString()] ?? throw new ContractException("UnknownCapture");
            string requestHash = Content.SourceHash(candidate);
            if (work["RequestHash"] is not null && (string? )work["RequestHash"] != requestHash)
                throw new ContractException("OperationIdReuse");
            if ((string? )work["Status"] == "Published")
                return "Published";
            if ((string? )work["Status"] is "Failed" or "Conflict")
                throw new ContractException("NewPublicationOperationRequired");
            PublicationReady(state);
            string resource = (string)work["Resource"]!;
            var current = store.Read(resource);
            bool create = (bool)work["CreateOnly"]! || work["Revision"] is null;
            if (work["LineageResource"] is not null && store.Read((string)work["LineageResource"]!)?.Revision != (string? )work["LineageRevision"])
                throw new ContractException("DraftRevisionConflict");
            string merged;
            if (create)
            {
                if (current is not null)
                    throw new ContractException("DestinationExists");
                merged = candidate; // Complete raw candidate; ingestion selectors do not define creation.
            }
            else
            {
                if (current is null)
                    throw new ContractException("SourceMissing");
                string[] owners = work["Owners"]!.Deserialize<string[]>()!;
                var patches = OwnedPatch.Difference((string)work["Baseline"]!, candidate, owners);
                merged = OwnedPatch.Apply(current.Text, patches, owners);
            }

            Content.Scan(merged);
            // Main identity must exactly match. Raw sidecars remain raw; only registered
            // Environments publication invokes its selected-part validation separately.
            if (resource.Split('/')[^1] == Artifact + ".Json")
                Content.ValidateSource(merged, Content.Core.Name, Artifact, resource, "Utf8", Content.SourceHash(merged));
            work["RequestHash"] = requestHash;
            work["Candidate"] = merged;
            work["ExpectedRevision"] = current?.Revision;
            work["Status"] = "Prepared";
            state["PublicationUnknown"] = true;
            state["UncertainExternal"] = operation.ToString();
            Save("PrepareOwnedPublication", state);
            Boundary?.Invoke("OwnedIntentFlushed");
            Publication receipt;
            try
            {
                receipt = store.CompareExchange(resource, current?.Revision, merged, operation);
            }
            catch (StorageException failure)when (failure.Message is "RevisionConflict" or "PublicationCapacityExceeded")
            {
                state = State;
                state["PublicationUnknown"] = false;
                state["UncertainExternal"] = null;
                state["External"]![operation.ToString()]!["Status"] = "Conflict";
                Save("DefiniteOwnedRejection", state);
                return "Conflict";
            }
            catch
            {
                return "Unknown";
            }

            CompleteOwned(operation, receipt);
            return "Published";
        }
    }

    private void CompleteOwned(Guid operation, Publication receipt)
    {
        var state = State;
        var work = state["External"]![operation.ToString()]!;
        if (receipt.OperationId != operation || receipt.SourceByteHash != Content.SourceHash((string)work["Candidate"]!))
            throw new ContractException("PublicationProofMismatch");
        work["Receipt"] = JsonSerializer.SerializeToNode(receipt);
        work["Status"] = "Published";
        AddRepair(state, operation.ToString(), work.DeepClone());
        state["PublicationUnknown"] = false;
        state["UncertainExternal"] = null;
        Save("OwnedPublicationProven", state);
        Boundary?.Invoke("OwnedReceiptFlushed");
    }

    public void CaptureWithIdentity(Guid operation, string resource, string writer, string baseline, string[] owners, string lineageResource, string lineageRevision)
    {
        lock (gate)
        {
            var state = State;
            var existing = state["External"]![operation.ToString()];
            if (existing is not null)
            {
                if ((string? )existing["Resource"] != resource || (string? )existing["Baseline"] != baseline || (string? )existing["LineageResource"] != lineageResource || (string? )existing["LineageRevision"] != lineageRevision)
                    throw new ContractException("OperationIdReuse");
                return;
            }

            PublicationReady(state);
            state["External"]![operation.ToString()] = new JsonObject
            {
                ["Resource"] = resource,
                ["Writer"] = writer,
                ["Baseline"] = baseline,
                ["Revision"] = null,
                ["Owners"] = JsonSerializer.SerializeToNode(owners),
                ["CreateOnly"] = true,
                ["LineageResource"] = lineageResource,
                ["LineageRevision"] = lineageRevision,
                ["Status"] = "Captured"
            };
            Save("PrepareExternal", state);
        }
    }

    public void ReconcileOwned(NtfsPublicationStore store)
    {
        lock (gate)
        {
            var state = State;
            Guid operation = Guid.Parse((string? )state["UncertainExternal"] ?? throw new ContractException("NoUncertainExternal"));
            var receipt = store.Recover(operation) ?? throw new ContractException("PublicationAttributionRequired");
            CompleteOwned(operation, receipt);
        }
    }

    public void ReconcileGenerations(NtfsPublicationStore store)
    {
        lock (gate)
        {
            var state = State;
            foreach (var entry in state["Generations"]!.AsObject())
            {
                var generation = entry.Value!;
                if ((string? )generation["Status"] is not ("Prepared" or "Unknown"))
                    continue;
                Guid operation = Guid.Parse((string)generation["OperationId"]!);
                var receipt = store.Recover(operation) ?? throw new ContractException("PublicationAttributionRequired");
                if (receipt.SourceByteHash != Content.SourceHash((string)generation["Candidate"]!) || receipt.OperationId != operation)
                    throw new ContractException("PublicationProofMismatch");
                generation["Status"] = "Published";
                generation["Publication"] = JsonSerializer.SerializeToNode(receipt);
                generation["LastSuccess"] = new JsonObject
                {
                    ["OperationId"] = operation.ToString(),
                    ["DateStamp"] = receipt.VerifiedUtc.ToString("O"),
                    ["ContentHash"] = generation["CandidateHash"]!.DeepClone(),
                    ["PartVersion"] = 1,
                    ["HashVersion"] = 1,
                    ["SourceByteHash"] = receipt.SourceByteHash
                };
                generation["PatchPending"] = true;
                AddRepair(state, operation.ToString(), generation.DeepClone());
            }

            state["PublicationUnknown"] = false;
            Save("RecoverGenerationProofs", state);
        }
    }

    public void RepairUnpublished(NtfsPublicationStore store, string eventReference)
    {
        lock (gate)
        {
            var state = State;
            if (state["UncertainExternal"] is not null)
            {
                string id = (string)state["UncertainExternal"]!;
                var work = state["External"]![id]!;
                var proof = store.Abandon(Guid.Parse(id), (string)work["Resource"]!, (string? )work["ExpectedRevision"], (string)work["Candidate"]!, eventReference);
                work["NoWriteProof"] = JsonSerializer.SerializeToNode(proof);
                work["Status"] = "Failed";
                state["UncertainExternal"] = null;
            }
            else if ((bool)state["PublicationUnknown"]!)
            {
                foreach (var entry in state["Generations"]!.AsObject())
                {
                    var generation = entry.Value!;
                    if ((string? )generation["Status"] is not ("Prepared" or "Unknown"))
                        continue;
                    var proof = store.Abandon(Guid.Parse((string)generation["OperationId"]!), (string)generation["Resource"]!, (string? )generation["ExpectedRevision"], (string)generation["Candidate"]!, eventReference);
                    generation["NoWriteProof"] = JsonSerializer.SerializeToNode(proof);
                    generation["Status"] = "Failed";
                    generation["CompletedUtc"] = proof.VerifiedUtc.ToString("O");
                }
            }
            else if (state["PendingSnapshot"] is not null)
            {
                var pending = state["PendingSnapshot"]!;
                var snapshot = state["Snapshots"]![((long)pending["Version"]!).ToString()]!;
                var proof = store.Abandon(Guid.Parse((string)pending["OperationId"]!), (string)pending["Resource"]!, (string? )pending["ExpectedRevision"], (string)snapshot["Text"]!, eventReference);
                snapshot["AbandonedPublication"] = JsonSerializer.SerializeToNode(proof);
                // Keep the allocated snapshot exact; only a definitively unexecuted store ID changes.
                pending["OperationId"] = Guid.NewGuid().ToString();
            }
            else
                throw new ContractException("NoUncertainPublication");
            state["PublicationUnknown"] = false;
            Save("VerifiedNoWriteRepair", state);
        }
    }

    public void RetireVerified(string part, string eventReference)
    {
        lock (gate)
        {
            if (string.IsNullOrWhiteSpace(eventReference))
                throw new ContractException("ExplicitEventRequired");
            var state = State;
            var delivery = state["Deliveries"]![part] ?? throw new ContractException("NoDelivery");
            if ((string? )delivery["CommitOutcome"] != "NotCommitted" || (string? )delivery["State"] == "Running")
                throw new ContractException("UncertainDelivery");
            // Exclusive journal and synchronous gate mean no previous invocation is alive.
            // Acquisition after a crash additionally required DeadProcessProof.
            state["WorkerEpoch"] = (long)state["WorkerEpoch"]! + 1;
            delivery["Retired"] = true;
            delivery["RetirementEvent"] = eventReference;
            Save("FenceAndRetireDelivery", state);
            state = State;
            state["Completed"]![(string)delivery["OperationId"]!] = delivery.DeepClone();
            state["Deliveries"]!.AsObject().Remove(part);
            Save("ReleaseRetiredDelivery", state);
        }
    }

    public void RetryRejected(string part, string eventReference)
    {
        lock (gate)
        {
            Content.Part(part);
            if (string.IsNullOrWhiteSpace(eventReference))
                throw new ContractException("ExplicitEventRequired");
            var state = State;
            if (state["Deliveries"]![part] is not null)
                throw new ContractException("UnresolvedDelivery");
            if (state["Rejections"]![part] is null)
                throw new ContractException("NoRejectedWork");
            state["RejectionRetryEvent"] = new JsonObject
            {
                ["PartName"] = part,
                ["EventReference"] = eventReference,
                ["Fingerprint"] = state["Rejections"]![part]!.DeepClone()
            };
            state["Rejections"]!.AsObject().Remove(part);
            Save("AuthorizeRejectedRetry", state);
        }
    }

    public string PublishSnapshot(long version, string resource, IPublicationStore store)
    {
        lock (gate)
        {
            var state = State;
            PublicationReady(state);
            var snapshot = state["Snapshots"]![version.ToString()] ?? throw new ContractException("UnknownSnapshot");
            if (version != (long)state["Revision"]!)
                throw new ContractException("StaleSnapshot");
            var current = store.Read(resource);
            if (snapshot["Publication"] is not null && state["PendingSnapshot"] is null)
            {
                if (current is not null && Content.TextHash(current.Text) == (string? )snapshot["Hash"])
                    return "Published";
                // Restore only the latest allocated immutable snapshot. Equal-version
                // divergence and unknown/newer history require explicit investigation.
                if (current is not null)
                {
                    var file = JsonNode.Parse(current.Text)!;
                    long fileVersion = (long? )file["Process"]?["DocumentVersion"] ?? throw new ContractException("SnapshotHistoryRepairRequired");
                    if ((string? )file["Process"]?["Name"] != Artifact || fileVersion >= version || (string? )state["Snapshots"]![fileVersion.ToString()]?["Hash"] != Content.TextHash(current.Text))
                        throw new ContractException("SnapshotHistoryRepairRequired");
                }

                snapshot["PriorPublications"] ??= new JsonArray();
                snapshot["PriorPublications"]!.AsArray().Add(snapshot["Publication"]!.DeepClone());
                snapshot["Publication"] = null;
            }

            if (state["PendingSnapshot"] is null)
            {
                state["PendingSnapshot"] = new JsonObject
                {
                    ["Version"] = version,
                    ["Resource"] = resource,
                    ["OperationId"] = Guid.NewGuid().ToString(),
                    ["ExpectedRevision"] = current?.Revision
                };
                Save("PrepareSidecarPublication", state);
                Boundary?.Invoke("SidecarIntentFlushed");
            }

            var pending = state["PendingSnapshot"]!;
            if ((long)pending["Version"]! != version || (string? )pending["Resource"] != resource)
                throw new ContractException("SnapshotPublicationPending");
            var receipt = store.CompareExchange(resource, (string? )pending["ExpectedRevision"], (string)snapshot["Text"]!, Guid.Parse((string)pending["OperationId"]!));
            if (receipt.SourceByteHash != Content.SourceHash((string)snapshot["Text"]!) || receipt.OperationId.ToString() != (string? )pending["OperationId"])
                throw new ContractException("PublicationProofMismatch");
            state = State;
            state["Snapshots"]![version.ToString()]!["Publication"] = JsonSerializer.SerializeToNode(receipt);
            state["PendingSnapshot"] = null;
            foreach (var repair in snapshot["CoveredRepairs"]!.AsObject())
                if (JsonNode.DeepEquals(state["Repairs"]![repair.Key], repair.Value))
                    state["Repairs"]!.AsObject().Remove(repair.Key);
            Save("SidecarPublicationProven", state);
            Boundary?.Invoke("SidecarReceiptFlushed");
            return "Published";
        }
    }

    public string PrepareSync(long version, string resource)
    {
        lock (gate)
        {
            var state = State;
            if (state["PendingSync"] is not null)
                return (string)state["PendingSync"]!["Envelope"]!;
            var snapshot = state["Snapshots"]![version.ToString()] ?? throw new ContractException("UnknownSnapshot");
            if (snapshot["Publication"] is null)
                throw new ContractException("SnapshotNotPublished");
            if ((long? )state["SyncCheckpoint"]?["Version"] == version && (string? )state["SyncCheckpoint"]?["Hash"] == (string? )snapshot["Hash"])
                return "";
            var envelope = new JsonObject
            {
                ["ContractVersion"] = 4,
                ["OperationId"] = Guid.NewGuid().ToString(),
                ["SourceCode"] = state["Scope"]!["SourceCode"]!.DeepClone(),
                ["ArtifactName"] = Artifact,
                ["SourcePath"] = resource,
                ["JsonText"] = snapshot["Text"]!.DeepClone(),
                ["SourceByteHash"] = Content.SourceHash((string)snapshot["Text"]!),
                ["SourceEncoding"] = "Utf8"
            };
            state["PendingSync"] = new JsonObject
            {
                ["Envelope"] = envelope.ToJsonString(Content.JsonOptions),
                ["Version"] = version,
                ["Hash"] = snapshot["Hash"]!.DeepClone(),
                ["Destination"] = state["Scope"]!["Destination"]!.DeepClone(),
                ["RecoveryEpoch"] = state["Scope"]!["RecoveryEpoch"]!.DeepClone()
            };
            Save("PrepareImmutableSync", state);
            Boundary?.Invoke("SyncIntentFlushed");
            return envelope.ToJsonString(Content.JsonOptions);
        }
    }

    public void SubmitSync(Func<string, JsonObject> adapter)
    {
        lock (gate)
        {
            var state = State;
            var pending = state["PendingSync"] ?? throw new ContractException("NoPendingSync");
            string exact = (string)pending["Envelope"]!;
            var envelope = JsonNode.Parse(exact)!.AsObject();
            var result = adapter(exact);
            ValidateResult(result, envelope);
            if (!Requests.SameOperationId((string? )result["OperationId"], (string? )envelope["OperationId"]) || (string? )result["Status"] is not ("ProcessSynced" or "NoChange"))
                throw new ContractException("SyncNotAcknowledged");
            Boundary?.Invoke("SyncAcknowledgementReceived");
            CheckpointSync(Guid.Parse((string)envelope["OperationId"]!), (long)pending["Version"]!, (string)pending["Hash"]!);
            state = State;
            state["PendingSync"] = null;
            Save("ReleaseAcknowledgedSync", state);
        }
    }
}
