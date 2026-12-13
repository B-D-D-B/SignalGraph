using System;
using System.IO;
using System.Linq;
using SignalGraph;
using SDAFusion.Adapters.Domain;

namespace SDAFusion.Adapters.Token;
public sealed partial class TokenSdaAdapter
{
    Signal ReadFile(Signal conduction, Signal item, string container, string resource, string key = null, string path = null, object content = null)
    {
        var configuration = D.Truth(content) ? D.Map("Content", content) : D.Map();
        var step = D.Map("Name", "GetFile", "Description", "Read state resource " + resource, "Adapter", "Storage.Meta", "Activity", "Read", "Resource", resource, "Path", path, "Container", container, "Format", "Json", "Config", configuration, "Key", key);
        Condense("Memory", "Generate", conduction, D.Map("Steps", new[] { step }), item);
        var operationSignal = SignalGraph.Signal.Start("Invoke-SDAStatePlanRead", item);
        var value = Read(item, "*.#." + key + ".@");
        if (value != null)
            operationSignal.SetResult(value);
        return operationSignal;
    }

    Signal WriteFile(Signal conduction, Signal item, string container, string resource, object content)
    {
        var plan = D.Map("Name", "WriteFile", "Description", "Write JSON resource " + resource, "Adapter", "Storage.Meta", "Activity", "Write", "Resource", resource, "Container", container, "Format", "Json", "Config", D.Map("Content", content));
        var operationSignal = SignalGraph.Signal.Start("Invoke-WriteFile", item);
        operationSignal.MergeSignal(MapCall("Storage.Meta", "Write", conduction, plan, item));
        return operationSignal;
    }

    static string CustomFile(string type, bool letters, string code, string file)
    {
        var stem = Path.GetFileNameWithoutExtension(file);
        var ext = Path.GetExtension(file);
        var chars = code.ToUpperInvariant();
        var first = chars.Length > 0 ? chars.Substring(0, 1) : "";
        var second = chars.Length > 1 ? chars.Substring(1, 1) : "";
        return letters ? stem + "_" + type + "_" + first + second + ext : stem + "_" + type + ext;
    }

    static string ItemsContent(object[] values) => "{ \"Items\": " + D.Json(values, true) + "}";
    Signal Identifier(Signal conduction, Signal item, string path, object plan)
    {
        var operationSignal = SignalGraph.Signal.Start("Add-SDAID", item);
        var al = Read(item, "*.#.Data.@.Process.AL", "");
        var user = Read(item, "*.#.Data.@." + D.Text(al) + ".Identity.Code") ?? Read(plan, "Config.UserEntry", "");
        if (D.Text(user).Equals("%S", StringComparison.OrdinalIgnoreCase))
            return operationSignal;
        var part = path.Split('.')[2];
        var file = D.Str(plan, "Config.StateFile");
        if (part.Equals("ID", StringComparison.OrdinalIgnoreCase))
        {
            var statePath = D.Str(plan, "Config.StatePath");
            long index = 0;
            var initial = D.Json(D.Map("StartSDAID", 242233, "LastSDAID", 242233), true);
            var readSignal = ReadFile(conduction, item, "Codes", file, statePath, null, initial);
            if (readSignal.HasResult())
                index = Convert.ToInt64(Read(item, "*.#." + statePath + ".@." + statePath) ?? 0);
            index++;
            Mutations.AddPathToDictionary(item, "*.#." + statePath + ".@." + statePath, index);
            var stateDocument = Read(item, "*.#." + statePath + ".@");
            operationSignal.MergeSignal(WriteFile(conduction, item, "Codes", file, stateDocument));
            operationSignal.SetResult(index);
            return operationSignal;
        }

        if (part.Equals("Code", StringComparison.OrdinalIgnoreCase))
        {
            var entity = D.Str(plan, "Config.EntityType", D.Str(plan, "Config.Content.Meta.Type"));
            long index = Convert.ToInt64(Read(item, "*.#." + entity + ".@.Identity.ID") ?? 0);
            const string alphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
            var remainingIndex = index + 1;
            var code = "";
            do
            {
                remainingIndex--;
                code = alphabet[(int)(remainingIndex % 62)] + code;
                remainingIndex = (long)Math.Floor((double)remainingIndex / 62);
            }
            while (remainingIndex > 0);
            operationSignal.SetResult(code);
            var reverseResource = CustomFile("Reverse_Indices", true, code, file);
            var readSignal = ReadFile(conduction, item, "Codes", reverseResource, Path.GetFileNameWithoutExtension(reverseResource), "Items");
            var values = D.Items(readSignal.GetResult()).ToList();
            var record = D.Map("Name", Read(item, "*.#." + entity + ".@.Meta.Name"), "Title", Read(item, "*.#." + entity + ".@.Meta.Title"), "RefTag", Read(item, "*.#." + entity + ".@.Identity.RefTag"), "EntityType", entity, "FullName", Read(item, "*.#." + entity + ".@.Identity.FullName"), "Container", Read(item, "*.#.Data.@.Entity.Container"), "Resource", Read(item, "*.#.Data.@.Entity.Resource"), "Code", code, "ID", index, "VirtualPath", "/~" + code);
            values.Add(record);
            operationSignal.MergeSignal(WriteFile(conduction, item, "Codes", reverseResource, ItemsContent(values.ToArray())));
            reverseResource = CustomFile("Reverse_RefTags", true, D.Str(record, "RefTag"), file);
            readSignal = ReadFile(conduction, item, "RefTags", reverseResource, Path.GetFileNameWithoutExtension(reverseResource), "Items");
            values = D.Items(readSignal.GetResult()).ToList();
            values.Add(record);
            operationSignal.MergeSignal(WriteFile(conduction, item, "RefTags", reverseResource, ItemsContent(values.ToArray())));
        }

        return operationSignal;
    }

    Signal RefTag(Signal conduction, Signal item, string path, object plan)
    {
        var operationSignal = SignalGraph.Signal.Start("Add-SDARefTag", item);
        var part = path.Split('.')[2];
        if (part == "")
            return operationSignal;
        var al = Read(item, "*.#.Data.@.Process.AL", 1);
        var user = Read(plan, "Config.UserEntry", "");
        var entity = D.Str(plan, "Config.EntityType");
        if (D.Text(user).Equals("%G", StringComparison.OrdinalIgnoreCase) || D.Integer(al) > 1)
        {
            var pattern = Read(item, "*.#.Project.@.OCI.RefTags." + entity) ?? Read(item, "*.#.Publisher.@.OCI.RefTags." + entity);
            if (pattern != null)
            {
                var p = SignalGraph.Signal.Start("Pattern");
                p.SetResult(pattern);
                var h = SignalGraph.Signal.Start("Add-SDARefTag.Invoke.DeferredHydrate");
                h.SetJacket(p);
                h.SetPointer(item.GetPointer());
                var hydrated = Condense("Hydration", null, conduction, D.Map("Path", "%.@", "HydrationPlan", "@"), h);
                if (operationSignal.MergeSignalAndVerifyFailure(hydrated))
                    return operationSignal;
                user = hydrated.GetResult();
            }
        }

        if (D.Text(user).Equals("%S", StringComparison.OrdinalIgnoreCase))
            return operationSignal;
        var tag = D.Text(user).ToUpperInvariant();
        var state = D.Str(plan, "Config.StateFile");
        var resource = CustomFile("RefTags", false, tag, state);
        var readSignal = ReadFile(conduction, item, "RefTags", resource, Path.GetFileNameWithoutExtension(resource), "Items");
        var values = D.Items(readSignal.GetResult()).ToList();
        if (values.Any(v => D.Text(v).Equals(tag, StringComparison.OrdinalIgnoreCase)))
            return operationSignal.LogCritical("RefTag '" + tag + "' is already in use. Please choose a different RefTag.");
        values.Add(tag);
        WriteFile(conduction, item, "RefTags", resource, ItemsContent(values.ToArray()));
        resource = CustomFile("RefTagItems", false, tag, state);
        readSignal = ReadFile(conduction, item, "RefTags", resource, Path.GetFileNameWithoutExtension(resource), "Items");
        values = D.Items(readSignal.GetResult()).ToList();
        values.Add(D.Map("RefTag", tag));
        operationSignal.MergeSignal(WriteFile(conduction, item, "RefTags", resource, ItemsContent(values.ToArray())));
        operationSignal.SetResult(tag);
        return operationSignal;
    }
}
