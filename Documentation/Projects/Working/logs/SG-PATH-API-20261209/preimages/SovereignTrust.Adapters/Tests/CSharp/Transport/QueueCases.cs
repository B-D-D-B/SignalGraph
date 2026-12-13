using System;
using System.Linq;
using SignalGraph;
using SovereignTrust.Adapters.Transport;
using V = SignalGraph.ValueData;
using static TransportCaseData;

public static class QueueCases
{
    const string Receipt = "<QueueMessagesList><QueueMessage><MessageId>one</MessageId><PopReceipt>p+/=</PopReceipt><MessageText>YQ==</MessageText></QueueMessage></QueueMessagesList>";
    public static void Run()
    {
        foreach (var activity in new[] { "ReadBatch", "PeekBatch" }) Program.Check(activity + ".ConsumingRequest", () => { var r = new RecordingTransport { Response = Receipt }; var a = new StorageQueueAdapter(r.Mapped); Good(a.Construct(Queue)); var plan = Plan(D("PeekDepth", 2)); string before = V.Json(plan); var op = a.Invoke("Owned", activity, r.Conduction, plan, Item(D())); Good(op); Program.Need(Items(op.GetResult()).Length == 1 && V.String(Items(op.GetResult())[0], "MessageId") == "one"); Program.Need(V.String(r.Calls.Single().Plan, "Config.Querystring") == "?numofmessages=2&visibilitytimeout=10" && before == V.Json(plan)); });
        foreach (var raw in new[] { "<QueueMessagesList />", "bad", "<Wrong />", "<QueueMessagesList><QueueMessage /></QueueMessagesList>" }) Program.Check("Read.Shape." + raw, () => { var r = new RecordingTransport { Response = raw }; var a = new StorageQueueAdapter(r.Mapped); a.Construct(Queue); var op = a.Invoke("Owned", "ReadBatch", r.Conduction, Plan(D()), Item(D())); if (raw == "<QueueMessagesList />") { Good(op); Program.Need(op.HasResult() && Items(op.GetResult()).Length == 0); } else Bad(op); Program.Need(r.Calls.Count == 1); });
        foreach (int depth in new[] { 0, 33 }) Program.Check("Read.RejectDepth." + depth, () => { var r = new RecordingTransport(); var a = new StorageQueueAdapter(r.Mapped); a.Construct(Queue); Bad(a.Invoke("Owned", "ReadBatch", r.Conduction, Plan(D("PeekDepth", depth)), Item(D()))); Program.Need(r.Calls.Count == 0); });
        Program.Check("Write.Utf8AndResponse", () => { var r = new RecordingTransport { Response = Receipt }; var a = new StorageQueueAdapter(r.Mapped); a.Construct(Queue); var op = a.Invoke("Owned", "WriteItem", r.Conduction, Plan(D("MessageText", "a<&😀")), Item(D())); Good(op); Program.Need(V.String(op.GetResult(), "PopReceipt") == "p+/=" && V.String(r.Calls.Single().Plan, "Config.Body").Contains(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("a<&😀")))); });
        Program.Check("Ack.PreciseEscapeAndTrue", () => { var r = new RecordingTransport { Behavior = "NoResult" }; var a = new StorageQueueAdapter(r.Mapped); a.Construct(Queue); var op = a.Invoke("Owned", "AckItem", r.Conduction, Plan(D("MessageId", "one", "PopReceipt", "p+/=")), Item(D())); Good(op); Program.Need(op.GetResult() is true && V.String(r.Calls.Single().Plan, "Config.QueryString") == "?popreceipt=p%2B%2F%3D"); });
        Program.Check("Defer.NoUpdate", () => { var r = new RecordingTransport(); var a = new StorageQueueAdapter(r.Mapped); a.Construct(Queue); var op = a.Invoke("Owned", "DeferItem", r.Conduction, Plan(D()), Item(D("MessageId", "one", "PopReceipt", "p"))); Good(op); Program.Need(!op.HasResult() && r.Calls.Count == 0 && op.Entries.Any(e => e.Level.ToString() == "Warning")); });
        Program.Check("Grammar.EquivalentForms", () => { var a = new StorageQueueAdapter(null); foreach (var path in new[] { "Enroll[Name=\"A B\",Type=Json]", "Enroll(Name='A B',Type=Json)", "Enroll -Name \"A B\" -Type Json" }) { var parsed = a.ParsePathWithOptionalFilter(path); Program.Need(V.String(parsed, "Path") == "Enroll" && V.String(Items(Get(parsed, "Filters"))[0], "Name") == "A B"); } });
        Program.Check("Grammar.InvalidAndDuplicate", () => { var a = new StorageQueueAdapter(null); foreach (var value in new[] { "Name=", "Name='bad", "=x" }) { bool bad = false; try { a.ConvertKvpBlockToObject(value); } catch (ArgumentException) { bad = true; } Program.Need(bad); } Program.Need(V.String(a.ConvertKvpBlockToObject("Name=a,name=b"), "Name") == "b"); });
        Program.Check("Handle.DetailRejectBeforeSession", () => { var r = new RecordingTransport(); var a = new StorageQueueAdapter(r.Mapped); a.Construct(Queue); var op = a.Invoke("Owned", "HandleMessage", r.Conduction, Plan(D("ResultDetail", true, "MessageText", "{}")), Item(D())); Bad(op); Program.Need(r.Calls.Count == 0); });
        Program.Check("Handle.UnknownDetailType", () => { var r = new RecordingTransport(); var a = new StorageQueueAdapter(r.Mapped); a.Construct(Queue); Bad(a.Invoke("Owned", "HandleMessage", r.Conduction, Plan(D("ResultDetail", "false", "MessageText", "{}")), Item(D()))); Program.Need(r.Calls.Count == 0); });
        Program.Check("Handle.PlainAndBase64", () => { foreach (var text in new[] { "{}", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("{}")) }) { var r = new RecordingTransport(); var a = new StorageQueueAdapter(r.Mapped); a.Construct(Queue); var op = a.Invoke("Owned", "HandleMessage", r.Conduction, Plan(D("MessageText", text)), Item(D())); Good(op); Program.Need(op.HasResult() && r.Calls.Count == 0); } });
        Program.Check("Construct.V2AndMixed", () => { var a = new StorageQueueAdapter(null); var c = D("SchemaVersion", 2, "Routes", new object[] { D("Key", "primary", "Address", "https://offline.invalid", "ResourceKey", "queue") }, "Resource", new object[] { D("Key", "queue", "QueuePath", "owned/messages") }); var before = V.Json(c); Good(a.Construct(c)); Program.Need(before == V.Json(c)); c["Addresses"] = "mixed"; Bad(a.Construct(c)); });
    }
    public static void Envelope()
    {
        var fixture = V.Items(V.Parse(System.IO.File.ReadAllText(Program.QueueFixture))).Single(v => V.String(v, "Name") == "STTest-QueueHandle-Fixtures");
        Program.Check("MutationFailure.FilteredSession.PublicFaultAndPropagation", () =>
        {
            var probeValue = new OwnedJournalFaultDictionary("owned");
            var identity = probeValue["Id"]; var observed = V.Members(probeValue).First(p => string.Equals(p.Key, "Id", StringComparison.OrdinalIgnoreCase)).Value; Program.Need(ReferenceEquals(observed, identity) && observed is string text && text == "owned" && probeValue.Reads == 1 && probeValue.Count == 1, "Actual adapter public members precondition preserves Id/value/reference and reads once");
            var probe = Signal.Start("Owned.MutationFailure.Probe"); probe.SetResult(probeValue); probe.CreateGraph();
            var failed = Mutations.AddPathToDictionary(probe, "*.#.Data", D("Name", "Owned"));
            Program.Need(failed.Failure() && failed.Entries.Any(e => ReferenceEquals(e.Exception, probeValue.Fault)), "Actual selected public Mutation must return the owned failure");
            Program.Need(probeValue.Count == 1 && (string)probeValue["Id"] == "owned", "Failed mutation does not alter carrier");
            var input = V.String(fixture, "RunPathDetail.HandleOwnedPathMessage.MessageText").Replace("__RUN_ID__", Program.RunId);
            var payload = V.Parse(input); string channel = V.String(payload, "Result.channel.id"), path = V.String(payload, "Result.data.options.0.value"), resource = path.Split('.')[1];
            Paths.Write(payload, "Result.data.options.0.value", path + "[Name=\"Owned\"]"); input = V.Json(payload);
            var plan = Plan(D("MessageText", input, "ResultDetail", true)); string before = V.Json(plan);
            var r = new RecordingTransport { EnvelopeMode = true, EnvelopeCase = "FilteredMutationFailure", SessionId = channel, EnvelopeResource = resource };
            var adapter = new StorageQueueAdapter(r.Mapped); Good(adapter.Construct(Queue));
            var op = adapter.Invoke("Owned", "HandleMessage", r.Conduction, plan, Item(D()));
            Program.Need(op.Failure() && !op.HasResult(), "Mutation failure cannot manufacture successful detail");
            Program.Need(r.Calls.Count == 1 && r.Calls[0].Adapter == "Session.System" && !r.MemoryEntered && !r.ConductionEntered, "Actual Session reached; no later provider-bound callback");
            Program.Need(r.SessionMutationFault != null && r.SessionMutationFault.Reads == 2 && op.Entries.Any(e => ReferenceEquals(e.Exception, r.SessionMutationFault.Fault)), "Original mutation exception identity must survive returned Signal merge");
            Program.Need(r.SessionMutationFault.Count == 1 && (string)r.SessionMutationFault["Id"] == channel && before == V.Json(plan), "Public carrier and input plan not mutated");
        });
        Program.Check("MutationFailure.NoFilterThird.PublicRootFaultAndPropagation", () =>
        {
            var probeFault = new OwnedJournalFaultDictionary("probe", 0);
            var probeItem = Item(D()); probeItem.SetJacketResult(D("MessageText", "", "Nested", probeFault));
            var probeSent = Signal.Start("Owned.ThirdMutation.Probe", probeItem); probeSent.SetJacketResult(null);
            var probeSession = Signal.Start("Owned.ThirdMutation.Session"); probeSession.SetResult(D("Id", "owned")); probeSession.CreateGraph();
            var failed = Mutations.AddPathToDictionary(probeSent, "*.#.Session", probeSession);
            Program.Need(failed.Failure() && probeFault.Reads == 1 && failed.Entries.Any(e => ReferenceEquals(e.Exception, probeFault.Fault)), "Actual third-call root capture must return the exact public nested fault");
            var input = V.String(fixture, "RunPathDetail.HandleOwnedPathMessage.MessageText").Replace("__RUN_ID__", Program.RunId);
            var payload = V.Parse(input); string channel = V.String(payload, "Result.channel.id"), resource = V.String(payload, "Result.data.options.0.value").Split('.')[1];
            var plan = Plan(D("MessageText", input, "ResultDetail", true)); string before = V.Json(plan);
            var r = new RecordingTransport { EnvelopeMode = true, EnvelopeCase = "NoFilterMutationFailure", SessionId = channel, EnvelopeResource = resource };
            var fault = new OwnedJournalFaultDictionary("owned", 0); var item = Item(D()); item.SetJacketResult(D("MessageText", "", "Nested", fault));
            var adapter = new StorageQueueAdapter(r.Mapped); Good(adapter.Construct(Queue));
            var op = adapter.Invoke("Owned", "HandleMessage", r.Conduction, plan, item);
            Program.Need(op.Failure() && !op.HasResult() && fault.Reads == 1, "Third mutation failure cannot manufacture successful detail");
            Program.Need(r.Calls.Count == 1 && r.Calls[0].Adapter == "Session.System" && !r.MemoryEntered && !r.ConductionEntered, "Session reached before third mutation; later callbacks forbidden");
            Program.Need(op.Entries.Any(e => ReferenceEquals(e.Exception, fault.Fault)), "Original third mutation exception survives Signal merge");
            Program.Need(fault.Count == 1 && (string)fault["Id"] == "owned" && before == V.Json(plan), "Nested public carrier and input plan remain unchanged");
        });
        foreach (var mode in new[] { "Detail", "Filtered", "Default", "False", "WrongSession", "MemoryFailure", "MissingPlan", "ConductionFailure", "InvalidString", "InvalidNull", "Question", "Unwrapped" })
        {
            Program.Check("Envelope." + mode, () =>
            {
                var input = V.String(fixture, mode == "Question" ? "RejectUnsupportedRoute.HandleQuestionDetail.MessageText" : "RunPathDetail.HandleOwnedPathMessage.MessageText").Replace("__RUN_ID__", Program.RunId);
                var payload = V.Parse(input); string channel = V.String(payload, "Result.channel.id"), path = V.String(payload, "Result.data.options.0.value"), resource = path.Split('.')[1];
                if (mode == "Filtered") { Paths.Write(payload, "Result.data.options.0.value", path + "[Name=\"Owned\"]"); input = V.Json(payload); }
                if (mode == "Unwrapped") input = V.Json(Paths.Read(payload, "Result"));
                var config = D("MessageText", input); if (mode != "Default") config["ResultDetail"] = mode == "InvalidString" ? (object)"false" : mode == "InvalidNull" ? null : mode != "False";
                var plan = Plan(config); string before = V.Json(plan);
                var r = new RecordingTransport { EnvelopeMode = true, EnvelopeCase = mode, SessionId = channel, EnvelopeResource = resource, SelectedPlan = D("Name", "Owned.Envelope.Plan", "Phases", new object[] { D("Name", "OwnedPhase", "Steps", new object[] { D("Name", "OwnedCompletion") }) }) };
                var a = new StorageQueueAdapter(r.Mapped); Good(a.Construct(Queue)); var item = Item(D()); var op = new SovereignTrust.Foundation.Classes.Conduction.Conductor().InvokeBusiness(a, "Owned", "HandleMessage", r.Conduction, plan, item);
                Program.EnvelopeDiagnostics.Add(new { Mode = mode, Failure = op.Failure(), HasResult = op.HasResult(), r.MemoryPointerType, r.MemoryEntered, r.ConductionEntered, r.SessionRegistrationSame, r.FilterReferenceSame, r.SelectedPlanReferenceSame, Calls = r.Calls.Select(c => c.Adapter).ToArray(), Entries = op.Entries.Select(e => new { e.Level, e.Message }).ToArray() });
                bool negative = new[] { "WrongSession", "MemoryFailure", "MissingPlan", "ConductionFailure", "InvalidString", "InvalidNull", "Question", "Unwrapped" }.Contains(mode);
                int count = mode == "WrongSession" ? 1 : mode is "MemoryFailure" or "MissingPlan" ? 2 : mode is "InvalidString" or "InvalidNull" or "Question" or "Unwrapped" ? 0 : 3;
                Program.Need(op.Failure() == negative && r.Calls.Count == count, "Envelope source outcome/call boundary");
                if (mode is "MemoryFailure" or "MissingPlan" or "ConductionFailure") Program.Need(r.MemoryEntered && r.SessionRegistrationSame, "Intended memory fault boundary reached after valid caller graph");
                if (mode == "ConductionFailure") Program.Need(r.ConductionEntered, "Intended conduction fault reached");
                if (!negative)
                {
                    Program.Need(op.HasResult() && r.SessionRegistrationSame && r.SelectedPlanReferenceSame);
                    if (mode is "Detail" or "Filtered") Program.Need(V.String(op.GetResult(), "Route") == "path" && Get(op.GetResult(), "SessionResolved") is true && Get(op.GetResult(), "PlanLoaded") is true && Get(op.GetResult(), "ConductionCompleted") is true);
                    else Program.Need(V.String(op.GetResult(), "Result.channel.id") == channel);
                    Program.Need(ReferenceEquals(((Graph)r.Session.GetPointer()).Grid["OwnedCompletion"].GetResult(), r.CompletionMarker));
                    if (mode == "Filtered") Program.Need(r.FilterReferenceSame);
                }
                else Program.Need(!op.HasResult());
                Program.Need(before == V.Json(plan), "Input plan/message must remain unchanged");
            });
        }
    }}
