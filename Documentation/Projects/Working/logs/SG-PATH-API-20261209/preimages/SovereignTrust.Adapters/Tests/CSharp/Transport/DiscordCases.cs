using System;
using System.Linq;
using SignalGraph;
using SovereignTrust.Adapters.Transport;
using SovereignTrust.Foundation.Classes.Conduction;
using V = SignalGraph.ValueData;
using static TransportCaseData;

public static class DiscordCases
{
    public static void Run()
    {
        foreach (int width in new[] { 0, 1, 2000, 2001, 4000 }) Program.Check("Send." + width, () => { var r = new RecordingTransport(); var a = new DiscordBotAdapter(r.Mapped); Good(a.Construct(Discord)); var item = Item(D("Id", "channel")); var op = new Conductor().InvokeBusiness(a, "Owned", "SendMessage", r.Conduction, Plan(D("Content", new string('a', width))), item); Good(op); Program.Need(op.HasResult() && Items(op.GetResult()).Length == Math.Max(1, (width + 1999) / 2000)); Program.Need(r.Calls.Count == Math.Max(1, (width + 1999) / 2000)); Program.Need(r.Calls.All(c => ReferenceEquals(c.Conduction, r.Conduction) && ReferenceEquals(c.Item, item) && c.Activity == "Post")); var combined = string.Concat(r.Calls.Select(c => V.Text(Paths.Read(V.Parse(V.String(c.Plan, "Config.Body")), "content")))); Program.Need(combined == new string('a', width)); });
        Program.Check("Split.EmptyBeforeBadWidth", () => { var a = new DiscordBotAdapter(null); Program.Need(a.SplitContent(null, 0).SequenceEqual(new[] { "" })); Program.Need(a.SplitContent("abcde", 2).SequenceEqual(new[] { "ab", "cd", "e" })); bool thrown = false; try { a.SplitContent("x", 0); } catch (ArgumentException) { thrown = true; } Program.Need(thrown); });
        Program.Check("Split.Utf16", () => { var a = new DiscordBotAdapter(null); string text = "a\ud83d\ude00b"; var chunks = a.SplitContent(text, 2); Program.Need(chunks.Length == 2 && string.Concat(chunks) == text && chunks[0][1] == '\ud83d'); });
        foreach (string behavior in new[] { "Failure", "Throw" }) Program.Check("FailureNoSecondSend." + behavior, () => { var r = new RecordingTransport { Behavior = behavior }; var a = new DiscordBotAdapter(r.Mapped); a.Construct(Discord); var op = a.Invoke("Owned", "SendMessage", r.Conduction, Plan(D("Content", new string('a', 2001))), Item(D("Id", "channel"))); Bad(op); Program.Need(!op.HasResult() && r.Calls.Count == 1); });
        Program.Check("SendFile.CaseAndReference", () => { var r = new RecordingTransport(); var a = new DiscordBotAdapter(r.Mapped); a.Construct(Discord); string path = "owned-attachment-not-opened"; Good(a.Invoke("Owned", "SendFile", r.Conduction, Plan(D("Content", "caption", "FullPath", path)), Item(D("Id", "channel")))); var config = Get(r.Calls.Single().Plan, "Config"); Program.Need(ReferenceEquals(Get(config, "AttachmentPath"), path) && V.Text(Get(Get(config, "Form"), "files[0]")) == path); Program.Need(V.Members(V.Parse(V.Text(Get(Get(config, "Form"), "payload_json")))).Single().Key == "Content"); });
        Program.Check("Read.LiteralPostGet", () => { var r = new RecordingTransport { Response = new[] { D("id", "a"), D("id", "b") } }; var a = new DiscordBotAdapter(r.Mapped); a.Construct(Discord); var item = Item(D("Id", "channel")); var op = a.Invoke("Owned", "ReadBatch", r.Conduction, Plan(D("PollUntilResponse", false, "MessageLimit", 2, "PollingDelayMS", 1)), item); Good(op); Program.Need(ReferenceEquals(op.GetResult(), r.Response) && r.Calls.Single().Activity == "Post" && V.String(r.Calls[0].Plan, "Config.Method") == "Get"); });
        Program.Check("Handle.LiveValue", () => { var r = new RecordingTransport(); var a = new DiscordBotAdapter(r.Mapped); a.Construct(Discord); var value = D("Name", "owned"); var item = Item(D("Body", value)); var configuredPlan = D("Config", D(), "Path", "@.Body"); var op = a.Invoke("Owned", "HandleMessage", r.Conduction, configuredPlan, item); Good(op); Program.Need(ReferenceEquals(op.GetResult(), value) && r.Calls.Count == 0); });
        Program.Check("NullConstructAndConduction", () => { var a = new DiscordBotAdapter(null); Bad(a.Construct(null)); Bad(a.Invoke("x", "SendMessage", null, null, null)); });
        Program.Check("UnknownNoEffects", () => { var r = new RecordingTransport(); var a = new DiscordBotAdapter(r.Mapped); a.Construct(Discord); var op = a.Invoke("Owned", "Unknown", r.Conduction, Plan(D()), Item(D())); Good(op); Program.Need(!op.HasResult() && r.Calls.Count == 0); });
    }
    public static void CorrectedHandleOnly()
    {
        Program.Check("Handle.LiveValue.Corrected", () => { var r = new RecordingTransport(); var a = new DiscordBotAdapter(r.Mapped); a.Construct(Discord); var value = D("Name", "owned"); var item = Item(D("Body", value)); var op = a.Invoke("Owned", "HandleMessage", r.Conduction, D("Config", D(), "Path", "@.Body"), item); Good(op); Program.Need(ReferenceEquals(op.GetResult(), value) && r.Calls.Count == 0); });
        Program.Check("Handle.BarePath.Counterfactual", () => { var r = new RecordingTransport(); var a = new DiscordBotAdapter(r.Mapped); a.Construct(Discord); var item = Item(D("Body", D("Name", "owned"))); var op = a.Invoke("Owned", "HandleMessage", r.Conduction, Plan(D()), item); Good(op); Program.Need(!op.HasResult() && r.Calls.Count == 0); });
    }}
