using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using SignalGraph;
using V = SignalGraph.ValueData;
using static SDAFusion.Adapters.Media.MediaValues;

namespace SDAFusion.Adapters.Media;
public sealed partial class MediaOperations
{
    readonly MediaOwnershipContext ownership;
    // Receipt dictionaries retain their own source comparer and indexer semantics.
    static bool ReceiptMember(object host, string name, out object value)
    {
        if (host is System.Collections.IDictionary dictionary)
        {
            if (!dictionary.Contains(name))
            {
                value = null;
                return false;
            }

            value = dictionary[name];
            return true;
        }

        return Paths.TryMember(host, name, out value);
    }

    static object ReceiptGet(object host, string name) => ReceiptMember(host, name, out var value) ? value : null;
    object ParsedReceipt(string producer, object response)
    {
        if (producer != "OpenAI" && producer != "FoundryOpenAI")
            throw new ArgumentException("Unsupported producer.");
        if (response == null || response is Array || response is string)
            throw new ArgumentException("Result must be a parsed object.");
        var data = ReceiptGet(response, "data");
        if (data is not Array array || array.Length != 1)
            throw new ArgumentException("Expected exactly one data item.");
        var entry = array.GetValue(0);
        if (entry == null || entry is Array || entry is string)
            throw new ArgumentException("Image entry must be an object.");
        if (ReceiptMember(entry, "url", out _))
            throw new ArgumentException("Ambiguous image source.");
        var raw = ReceiptGet(entry, "b64_json");
        if (raw is not string encoded || string.IsNullOrWhiteSpace(encoded) || encoded.Length > 8 * 1024 * 1024 || encoded.Length % 4 != 0 || !Regex.IsMatch(encoded, @"^(?:[A-Za-z0-9+/]{4})*(?:[A-Za-z0-9+/]{2}==|[A-Za-z0-9+/]{3}=)?$"))
            throw new ArgumentException("Invalid or oversized base64.");
        byte[] bytes = null;
        try
        {
            bytes = Convert.FromBase64String(encoded);
            if (bytes.Length < 1 || bytes.Length > 6 * 1024 * 1024)
                throw new ArgumentException("Invalid decoded byte count.");
            return D("Producer", producer, "ByteCount", bytes.Length, "Sha256", Convert.ToHexString(SHA256.HashData(bytes)));
        }
        finally
        {
            if (bytes != null)
                Array.Clear(bytes);
        }
    }

    public Signal MaterializeGeneratedImage(Signal conduction, Signal item, object plan, object trusted)
    {
        var operationSignal = SignalGraph.Signal.Start("Invoke-MaterializeGeneratedImage", conduction);
        byte[] bytes = null;
        try
        {
            var configuration = Get(plan, "Config");
            var producer = Text(Get(configuration, "Producer"));
            var run = Text(Get(configuration, "RunId"));
            var key = Text(Get(configuration, "ResultKey"));
            MediaImageOwnership.Identity(producer, run);
            if (key != "GeneratedResponse_" + producer || PropertyCount(configuration) != 3)
                throw new ArgumentException("Invalid materializer Config.");
            var rest = MediaPath(item, "*.#." + key + ".@");
            if (rest.Failure() || !rest.HasResult())
                throw new ArgumentException("Generated REST Result Key is absent.");
            if (ownership == null)
                throw new ArgumentException("Trusted Media ownership context is required.");
            ownership.ValidateSourceTrust();
            var receipt = ParsedReceipt(producer, rest.GetResult());
            var encoded = ReceiptGet(((Array)ReceiptGet(rest.GetResult(), "data")).GetValue(0), "b64_json") as string;
            bytes = Convert.FromBase64String(encoded);
            if (bytes.Length != Convert.ToInt32(Get(receipt, "ByteCount")) || Convert.ToHexString(SHA256.HashData(bytes)) != Text(Get(receipt, "Sha256")))
                throw new ArgumentException("Decoded image differs from bounded parsed receipt.");
            var roots = ownership.Bind();
            operationSignal.SetResult(MediaImageOwnership.Materialize(roots, producer, run, bytes, path =>
            {
                var inspected = Inspect(conduction, item, D("Config", D("InputFullPath", path, "DecodePixels", true)), trusted);
                if (inspected.Failure() || !inspected.HasResult())
                    throw new InvalidOperationException("Full PNG inspection failed.");
                return inspected.GetResult();
            }, ownership.Checkpoint));
        }
        catch (Exception error)
        {
            Failed(operationSignal, "Image materialization failed", error);
        }
        finally
        {
            if (bytes != null)
                Array.Clear(bytes);
        }

        return operationSignal;
    }

    public Signal FinalizeGeneratedImage(Signal conduction, Signal item, object plan)
    {
        var operationSignal = SignalGraph.Signal.Start("Invoke-FinalizeGeneratedImage", conduction);
        try
        {
            var configuration = Get(plan, "Config");
            var producer = Text(Get(configuration, "Producer"));
            var run = Text(Get(configuration, "RunId"));
            MediaImageOwnership.Identity(producer, run);
            if (PropertyCount(configuration) != 2)
                throw new ArgumentException("Invalid finalizer Config.");
            if (ownership == null)
                throw new ArgumentException("Trusted Media ownership context is required.");
            ownership.ValidateSourceTrust(false);
            operationSignal.SetResult(MediaImageOwnership.Finalize(ownership.Bind(), producer, run, (activity, resource) =>
            {
                var result = process.Invoke("Storage.LocalMedia", activity, conduction, D("Container", "test", "Resource", resource, "Config", D()), item);
                if (result == null || result.Failure() || !result.HasResult() || result.GetResult()is not bool b)
                    throw new InvalidOperationException("Mapped LocalMedia operation failed or returned non-Boolean.");
                return b;
            }));
        }
        catch (Exception error)
        {
            Failed(operationSignal, "Image finalization failed", error);
        }

        return operationSignal;
    }
}
