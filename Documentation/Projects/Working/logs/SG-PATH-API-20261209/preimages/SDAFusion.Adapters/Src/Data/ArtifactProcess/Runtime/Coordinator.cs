using System.Buffers.Binary;
using System.Text.Json.Nodes;

namespace ArtifactProcess;
public sealed record StoredSource(string Text, string Revision);
public sealed record Publication(string Revision, string SourceByteHash, DateTime VerifiedUtc, Guid OperationId, string Binding);
// The host must enforce exclusive participation by EVERY canonical writer.
// Read-back or a caller-supplied ETag is not a substitute for that boundary.
public interface IPublicationStore
{
    StoredSource? Read(string resource);
    Publication CompareExchange(string resource, string? expectedRevision, string text, Guid operationId);
}

public interface IRecoveryProof
{
    // Must be backed by stopped/drained old workers and resolved remote writes.
    // This interface is deliberately not exposed as a boolean ST configuration flag.
    void VerifyQuiescence(string artifact, string previousOwner, JsonObject journalState);
}

/// <summary>Append-only, checksummed, flushed local journal. The host must prove disk durability.
/// An incomplete record is a repair gate, never a silently discarded allocation.</summary>
public sealed class DurableJournal : IDisposable
{
    private readonly FileStream stream;
    private long sequence;
    private bool faulted;
    public JsonObject State { get; private set; } = new();

    public DurableJournal(string filename)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filename))!);
        stream = new FileStream(filename, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.WriteThrough);
        try
        {
            while (stream.Position < stream.Length)
            {
                byte[] header = new byte[4];
                stream.ReadExactly(header);
                int length = BinaryPrimitives.ReadInt32LittleEndian(header);
                if (length <= 0 || length > 8 * 1024 * 1024)
                    throw new ContractException("JournalRepairRequired");
                byte[] payload = new byte[length], digest = new byte[32];
                stream.ReadExactly(payload);
                stream.ReadExactly(digest);
                if (Content.Hash(payload) != Convert.ToHexString(digest))
                    throw new ContractException("JournalRepairRequired");
                var record = JsonNode.Parse(payload)!.AsObject();
                if ((long)record["Sequence"]! != ++sequence)
                    throw new ContractException("JournalRepairRequired");
                State = record["State"]!.AsObject();
            }
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public void Save(string eventName, JsonObject next)
    {
        if (faulted)
            throw new ContractException("JournalRepairRequired");
        var record = new JsonObject
        {
            ["Sequence"] = sequence + 1,
            ["Event"] = eventName,
            ["Utc"] = DateTime.UtcNow.ToString("O"),
            ["State"] = next.DeepClone()
        };
        byte[] payload = Content.Utf8.GetBytes(record.ToJsonString(Content.JsonOptions));
        bool admission = eventName is "StartGeneration" or "EnqueueDelivery" or "AllocateCompleteSnapshot" or "PrepareExternal" or "PrepareOwnedPublication" or "PreparePublication" or "PrepareSidecarPublication" or "PrepareImmutableSync" or "ResumeDelivery";
        if (payload.Length > (admission ? 7 : 8) * 1024 * 1024)
            throw new ContractException("JournalCapacityExceeded");
        long limit = admission ? 192L * 1024 * 1024 : 256L * 1024 * 1024;
        if (stream.Length + payload.Length + 36 > limit)
            throw new ContractException("JournalCapacityExceeded");
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        try
        {
            stream.Write(header);
            stream.Write(payload);
            stream.Write(Convert.FromHexString(Content.Hash(payload)));
            stream.Flush(true);
        }
        catch
        {
            faulted = true;
            throw;
        }

        sequence++;
        State = next;
    }

    public void Dispose() => stream.Dispose();
}

public sealed partial class Coordinator : IDisposable
{
    private readonly object gate = new();
    private readonly DurableJournal journal;
    private bool disposed;
    private readonly string owner = Guid.NewGuid().ToString();
    public string Artifact { get; }

    public JsonObject State
    {
        get
        {
            lock (gate)
                return (JsonObject)journal.State.DeepClone();
        }
    }

    public Coordinator(string journalPath, string artifact, IRecoveryProof? recovery = null, CoordinatorScope? scope = null)
    {
        Artifact = artifact;
        journal = new DurableJournal(journalPath);
        try
        {
            var state = State;
            if (state.Count == 0)
                state = new JsonObject
                {
                    ["Artifact"] = artifact,
                    ["Owner"] = null,
                    ["Generations"] = new JsonObject(),
                    ["Deliveries"] = new JsonObject(),
                    ["Completed"] = new JsonObject(),
                    ["Rejections"] = new JsonObject(),
                    ["Snapshots"] = new JsonObject(),
                    ["Revision"] = 0L,
                    ["WorkerEpoch"] = 0L,
                    ["PublicationUnknown"] = false,
                    ["SyncCheckpoint"] = null
                };
            if (scope is null)
                throw new ContractException("TrustedScopeRequired");
            BindScope(state, scope);
            if ((string? )state["Artifact"] != artifact)
                throw new ContractException("IdentityMismatch");
            if (state["Owner"] is not null)
            {
                if (recovery is null)
                    throw new ContractException("OwnerRecoveryRequired");
                recovery.VerifyQuiescence(artifact, (string)state["Owner"]!, state);
            }

            using var process = System.Diagnostics.Process.GetCurrentProcess();
            state["OwnerPid"] = process.Id;
            state["OwnerStartedTicks"] = process.StartTime.ToUniversalTime().Ticks;
            state["Owner"] = owner;
            state["WorkerEpoch"] = (long)state["WorkerEpoch"]! + 1;
            journal.Save("AcquireOwner", state);
        }
        catch
        {
            journal.Dispose();
            throw;
        }
    }

    private void Save(string name, JsonObject state)
    {
        if (disposed)
            throw new ObjectDisposedException(nameof(Coordinator));
        journal.Save(name, state);
    }

    private void PublicationReady(JsonObject state)
    {
        if ((bool)state["PublicationUnknown"]!)
            throw new ContractException("PublicationUnknown");
    }

    public Guid StartGeneration(string part, string? expectedHash)
    {
        lock (gate)
        {
            Content.Part(part);
            var state = State;
            PublicationReady(state);
            Guid token = Guid.NewGuid();
            var prior = state["Generations"]![part];
            state["Generations"]![part] = new JsonObject
            {
                ["OperationId"] = token.ToString(),
                ["Status"] = "Running",
                ["ExpectedHash"] = expectedHash,
                ["PartVersion"] = 1,
                ["HashVersion"] = 1,
                ["StartedUtc"] = DateTime.UtcNow.ToString("O"),
                ["LastSuccess"] = prior?["LastSuccess"]?.DeepClone()
            };
            Save("StartGeneration", state);
            return token;
        }
    }

    public string Publish(string part, Guid token, string resource, string candidate, IPublicationStore store)
    {
        lock (gate)
        {
            var state = State;
            PublicationReady(state);
            var generation = state["Generations"]![part];
            if ((string? )generation?["OperationId"] != token.ToString())
            {
                Save("Superseded:" + token, state);
                return "Superseded";
            }

            if ((string? )generation!["Status"] != "Running")
                throw new ContractException("InvalidTransition");
            Content.Scan(candidate);
            var current = store.Read(resource);
            if ((current is null ? null : Content.PartHash(current.Text, part)) != (string? )generation["ExpectedHash"])
            {
                generation["Status"] = "Conflict";
                generation["CompletedUtc"] = DateTime.UtcNow.ToString("O");
                Save("PublicationConflict", state);
                return "Conflict";
            }

            string merged = current is null ? candidate : Content.Merge(current.Text, candidate, part);
            Content.ValidateSource(merged, part, Artifact, resource, "Utf8", Content.SourceHash(merged));
            generation["Candidate"] = merged;
            generation["CandidateHash"] = Content.PartHash(merged, part);
            generation["Resource"] = resource;
            generation["ExpectedRevision"] = current?.Revision;
            generation["Status"] = "Prepared";
            // Persist possible execution BEFORE entering an external write. A crash here requires reconciliation.
            state["PublicationUnknown"] = true;
            Save("PreparePublication", state);
            Publication proof;
            try
            {
                proof = store.CompareExchange(resource, current?.Revision, merged, token);
            }
            catch (SovereignTrust.AtomicFiles.StorageException failure)when (failure.Message is "RevisionConflict" or "PublicationCapacityExceeded")
            {
                state = State;
                state["PublicationUnknown"] = false;
                state["Generations"]![part]!["Status"] = "Conflict";
                Save("DefinitePublicationRejection", state);
                return "Conflict";
            }
            catch
            {
                state = State;
                state["Generations"]![part]!["Status"] = "Unknown";
                Save("PublicationUnknown", state);
                return "Unknown";
            }

            if (proof.OperationId != token || proof.SourceByteHash != Content.SourceHash(merged))
            {
                Save("PublicationProofMismatch", State);
                return "Unknown";
            }

            state = State;
            generation = state["Generations"]![part]!;
            generation["Status"] = "Published";
            generation["Publication"] = System.Text.Json.JsonSerializer.SerializeToNode(proof);
            generation["LastSuccess"] = new JsonObject
            {
                ["OperationId"] = token.ToString(),
                ["DateStamp"] = proof.VerifiedUtc.ToString("O"),
                ["ContentHash"] = generation["CandidateHash"]!.DeepClone(),
                ["PartVersion"] = 1,
                ["HashVersion"] = 1,
                ["SourceByteHash"] = proof.SourceByteHash
            };
            generation["PatchPending"] = true;
            AddRepair(state, token.ToString(), generation.DeepClone());
            state["PublicationUnknown"] = false;
            Save("VerifiedPublication", state);
            return "Published";
        }
    }

    public void ResolvePublication(string part, Publication? verifiedProof, IRecoveryProof proof)
    {
        lock (gate)
        {
            var state = State;
            proof.VerifyQuiescence(Artifact, owner, state);
            if (!(bool)state["PublicationUnknown"]!)
                throw new ContractException("NoUncertainPublication");
            var generation = state["Generations"]![part]!;
            if (verifiedProof is not null)
            {
                if (verifiedProof.OperationId != Guid.Parse((string)generation["OperationId"]!) || Content.SourceHash((string)generation["Candidate"]!) != verifiedProof.SourceByteHash)
                    throw new ContractException("PublicationProofMismatch");
                generation["Status"] = "Published";
                generation["PatchPending"] = true;
                generation["LastSuccess"] = new JsonObject
                {
                    ["OperationId"] = generation["OperationId"]!.DeepClone(),
                    ["DateStamp"] = verifiedProof.VerifiedUtc.ToString("O"),
                    ["ContentHash"] = generation["CandidateHash"]!.DeepClone(),
                    ["PartVersion"] = 1,
                    ["HashVersion"] = 1,
                    ["SourceByteHash"] = verifiedProof.SourceByteHash
                };
                generation["Publication"] = System.Text.Json.JsonSerializer.SerializeToNode(verifiedProof);
                AddRepair(state, (string)generation["OperationId"]!, generation);
            }
            else
                throw new ContractException("PublicationAttributionRequired");
            state["PublicationUnknown"] = false;
            Save("ResolvePublication", state);
        }
    }

    public void FailGeneration(string part, Guid token, string sanitizedCode)
    {
        lock (gate)
        {
            var state = State;
            PublicationReady(state);
            if ((string? )state["Generations"]![part]?["OperationId"] != token.ToString())
            {
                Save("SupersededFailure:" + token, state);
                return;
            }

            state["Generations"]![part]!["Status"] = "Failed";
            state["Generations"]![part]!["CompletedUtc"] = DateTime.UtcNow.ToString("O");
            state["Generations"]![part]!["ErrorCode"] = sanitizedCode;
            Save("FailGeneration", state);
        }
    }

    public bool Enqueue(string part, string exactEnvelope, string fingerprint, bool explicitRetry = false)
    {
        lock (gate)
        {
            Content.Part(part);
            var state = State;
            if (state["Deliveries"]![part] is not null)
            {
                state["Deliveries"]![part]!["Dirty"] = true;
                Save("SourceDirty", state);
                return false;
            }

            if (!explicitRetry && (string? )state["Rejections"]![part] == fingerprint)
                return false;
            var envelope = JsonNode.Parse(exactEnvelope)!.AsObject();
            Guid operationId = Guid.Parse((string)envelope["OperationId"]!);
            Requests.ValidateIdentity(envelope);
            if ((string? )envelope["SourceCode"] != (string? )state["Scope"]?["SourceCode"] || (string? )envelope["PartName"] != part || (string? )envelope["ArtifactName"] != Artifact)
                throw new ContractException("IdentityMismatch");
            if (state["Completed"]![operationId.ToString()] is not null)
                throw new ContractException("OperationIdReuse");
            state["Deliveries"]![part] = new JsonObject
            {
                ["OperationId"] = operationId.ToString(),
                ["Envelope"] = exactEnvelope,
                ["EnqueuedUtc"] = DateTime.UtcNow.ToString("O"),
                ["EnvelopeHash"] = Content.TextHash(exactEnvelope),
                ["WorkFingerprint"] = fingerprint,
                ["State"] = "Queued",
                ["Dirty"] = false,
                ["CommitOutcome"] = "NotCommitted",
                ["RetryCycle"] = 1,
                ["CycleAttempts"] = 0,
                ["TotalAttempts"] = 0,
                ["WorkerEpoch"] = state["WorkerEpoch"]!.DeepClone()
            };
            Save("EnqueueDelivery", state);
            return true;
        }
    }

    public void Submit(string part, long workerEpoch, Func<string, JsonObject> adapter)
    {
        lock (gate)
        {
            var state = State;
            var delivery = state["Deliveries"]![part] ?? throw new ContractException("NoDelivery");
            if (workerEpoch != (long)state["WorkerEpoch"]! || workerEpoch != (long)delivery["WorkerEpoch"]!)
                throw new ContractException("WorkerFenced");
            if ((int)delivery["CycleAttempts"]! >= 5)
                throw new ContractException("RetryExhausted");
            bool noEarlierUncertainty = (string? )delivery["CommitOutcome"] == "NotCommitted";
            delivery["CycleAttempts"] = (int)delivery["CycleAttempts"]! + 1;
            delivery["TotalAttempts"] = (int)delivery["TotalAttempts"]! + 1;
            delivery["State"] = "Running";
            delivery["CommitOutcome"] = "Unknown";
            Save("BeforeSubmission", state);
            JsonObject result;
            try
            {
                result = adapter((string)delivery["Envelope"]!);
            }
            catch (Exception failure)
            {
                state = State;
                delivery = state["Deliveries"]![part]!;
                if (failure.GetBaseException()is RollbackConfirmedException proof && noEarlierUncertainty && proof.OperationId == Guid.Parse((string)delivery["OperationId"]!) && proof.EnvelopeHash == (string? )delivery["EnvelopeHash"])
                {
                    delivery["CommitOutcome"] = "NotCommitted";
                    delivery["RollbackEvidence"] = proof.Evidence;
                }

                delivery["State"] = (int)delivery["CycleAttempts"]! >= 5 ? "RetryExhausted" : "Reconcile";
                Save("SubmissionFailureEvidence", state);
                return;
            }

            Resolve(part, result);
        }
    }

    public void AdoptDelivery(string part)
    {
        lock (gate)
        {
            var state = State;
            var delivery = state["Deliveries"]![part] ?? throw new ContractException("NoDelivery");
            delivery["WorkerEpoch"] = state["WorkerEpoch"]!.DeepClone();
            Save("AdoptSameDelivery", state);
        }
    }

    private void Resolve(string part, JsonObject result)
    {
        var state = State;
        var delivery = state["Deliveries"]![part] ?? throw new ContractException("NoDelivery");
        string operationId = (string)delivery["OperationId"]!;
        ValidateResult(result, JsonNode.Parse((string)delivery["Envelope"]!)!.AsObject());
        if (!Requests.SameOperationId((string? )result["OperationId"], operationId) || (string? )result["Status"] is not ("Applied" or "NoChange" or "Removed" or "Restored" or "Rejected" or "Conflict"))
            throw new ContractException("InvalidOperationResult");
        state["Completed"]![operationId] = new JsonObject
        {
            ["Result"] = result.DeepClone(),
            ["Delivery"] = delivery.DeepClone(),
            ["NeedsSourceInspection"] = true
        };
        if ((string? )result["Status"] == "Rejected")
            state["Rejections"]![part] = delivery["WorkFingerprint"]!.DeepClone();
        Save("PersistTerminalResult", state); // crash recovery may safely repeat release
        state = State;
        state["Deliveries"]!.AsObject().Remove(part);
        Save("ReleaseDelivery", state);
    }

    public bool Reconcile(string part, Func<Guid, JsonObject?> exactLookup)
    {
        lock (gate)
        {
            var state = State;
            var delivery = state["Deliveries"]![part];
            if (delivery is null)
                return true;
            Guid operationId = Guid.Parse((string)delivery["OperationId"]!);
            var persisted = state["Completed"]![operationId.ToString()]?["Result"];
            var result = persisted?.DeepClone().AsObject() ?? exactLookup(operationId);
            if (result is null)
                return false; // NotFound is NOT proof of rollback.
            Resolve(part, result);
            return true;
        }
    }

    public void ResumeDelivery(string part, string eventReference, Func<Guid, JsonObject?> exactLookup)
    {
        lock (gate)
        {
            if (string.IsNullOrWhiteSpace(eventReference))
                throw new ContractException("ExplicitEventRequired");
            if (Reconcile(part, exactLookup))
                return;
            var state = State;
            var delivery = state["Deliveries"]![part]!;
            if ((string? )delivery["State"] != "RetryExhausted")
                throw new ContractException("InvalidTransition");
            delivery["RetryCycle"] = (int)delivery["RetryCycle"]! + 1;
            delivery["CycleAttempts"] = 0;
            delivery["State"] = "Queued";
            delivery["ResumeEvent"] = eventReference;
            Save("ResumeDelivery", state);
        }
    }

    public void Retire(string part, string eventReference, IRecoveryProof proof)
    {
        lock (gate)
        {
            var state = State;
            var delivery = state["Deliveries"]![part] ?? throw new ContractException("NoDelivery");
            if (string.IsNullOrWhiteSpace(eventReference))
                throw new ContractException("ExplicitEventRequired");
            proof.VerifyQuiescence(Artifact, owner, state);
            if ((string? )delivery["CommitOutcome"] != "NotCommitted")
                throw new ContractException("UncertainDelivery");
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

    public long SaveSnapshot(JsonObject snapshot, Action<string> validate)
    {
        lock (gate)
        {
            var state = State;
            PublicationReady(state);
            if (state["PendingSnapshot"] is not null)
                throw new ContractException("SnapshotPublicationPending");
            var next = (JsonObject)snapshot.DeepClone();
            if ((long)state["Revision"]! > 0 && next["Process"]?["DocumentVersion"]?.ToJsonString() != state["Revision"]!.ToJsonString())
                throw new ContractException("StaleSnapshot");
            foreach (string part in new[]
            {
                Content.Core.Name,
                Content.Environments.Name
            })
                if (next["Process"]?["Parts"]?[part] is not null)
                    ProcessReport.PatchGeneration(next, state, part);
            long revision = checked((long)state["Revision"]! + 1);
            if (revision > 9007199254740991)
                throw new ContractException("RevisionLimit");
            next["Process"]!["DocumentVersion"] = revision;
            next["Process"]!["Name"] = Artifact;
            next["Process"]!["DateStamp"] = DateTime.UtcNow.ToString("O");
            string text = next.ToJsonString(Content.JsonOptions);
            validate(text);
            ValidateCumulative(state, next);
            state["Revision"] = revision;
            state["Snapshots"]![revision.ToString()] = new JsonObject
            {
                ["Text"] = text,
                ["Hash"] = Content.TextHash(text),
                ["CoveredRepairs"] = state["Repairs"]!.DeepClone()
            };
            Save("AllocateCompleteSnapshot", state);
            return revision;
        }
    }

    private static void ValidateCumulative(JsonObject state, JsonObject next)
    {
        var parts = next["Process"]?["Parts"]?.AsObject();
        if (parts is null || parts.Count != 2 || !parts.ContainsKey(Content.Core.Name) || !parts.ContainsKey(Content.Environments.Name))
            throw new ContractException("IncompleteSnapshot");
        long prior = (long)state["Revision"]!;
        var previous = state["Snapshots"]![prior.ToString()]?["Text"];
        if (previous is not null)
        {
            var previousSnapshot = JsonNode.Parse(previous.GetValue<string>())!;
            foreach (string partName in new[]
            {
                Content.Core.Name,
                Content.Environments.Name
            })
            {
                var before = previousSnapshot["Process"]!["Parts"]![partName]!["Generation"]!["LastSuccess"];
                var after = parts[partName]!["Generation"]!["LastSuccess"];
                if (before is not null && (after is null || DateTimeOffset.Parse((string)after["DateStamp"]!) < DateTimeOffset.Parse((string)before["DateStamp"]!) || Requests.SameOperationId((string? )before["OperationId"], (string? )after["OperationId"]) && !JsonNode.DeepEquals(before, after)))
                    throw new ContractException("GenerationDowngrade");
            }
        }
    }

    public void RecoverSnapshots(IEnumerable<(long Version, string Text)> proven, Action<string> validate)
    {
        lock (gate)
        {
            var state = State;
            PublicationReady(state);
            foreach (var(version, text)in proven.OrderBy(x => x.Version))
            {
                validate(text);
                var snapshot = JsonNode.Parse(text)!.AsObject();
                if ((string? )snapshot["Process"]!["Name"] != Artifact || (long? )snapshot["Process"]!["DocumentVersion"] != version)
                    throw new ContractException("IdentityMismatch");
                string hash = Content.TextHash(text);
                var existing = state["Snapshots"]![version.ToString()];
                if (existing is not null && (string? )existing["Hash"] != hash)
                    throw new ContractException("RevisionConflict");
                if (version > (long)state["Revision"]!)
                    ValidateCumulative(state, snapshot);
                state["Snapshots"]![version.ToString()] = new JsonObject
                {
                    ["Text"] = text,
                    ["Hash"] = hash
                };
                state["Revision"] = Math.Max(version, (long)state["Revision"]!);
            }

            Save("RecoverProvenSnapshots", state);
        }
    }

    public void CheckpointSync(Guid operation, long version, string hash)
    {
        lock (gate)
        {
            var state = State;
            if ((string? )state["Snapshots"]![version.ToString()]?["Hash"] != hash)
                throw new ContractException("UnknownSnapshot");
            state["SyncCheckpoint"] = new JsonObject
            {
                ["OperationId"] = operation.ToString(),
                ["Version"] = version,
                ["Hash"] = hash
            };
            Save("SyncCheckpoint", state);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            var state = State;
            // All calls are synchronous under gate; no task survives disposal. The uncertain
            // publication flag independently blocks admission, even after clean owner release.
            state["Owner"] = null;
            Save("DrainAndReleaseOwner", state);
            disposed = true;
            journal.Dispose();
        }
    }
}
