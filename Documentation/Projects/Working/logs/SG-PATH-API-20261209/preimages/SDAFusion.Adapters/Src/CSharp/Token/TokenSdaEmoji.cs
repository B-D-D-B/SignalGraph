using System;
using System.Linq;
using System.Text.RegularExpressions;
using SignalGraph;
using SDAFusion.Adapters.Domain;

namespace SDAFusion.Adapters.Token;
public sealed partial class TokenSdaAdapter
{
    object LoadEmoji(Signal conduction, Signal item, object plan, string sheet)
    {
        var existing = Read(plan, "Config.EmojiSets." + sheet);
        if (existing != null)
            return existing;
        var step = D.Map("Name", "GetFile", "Description", "Get the json file with the last id and then pull the " + sheet + ".", "Adapter", "Storage.Content", "Activity", "Read", "Resource", sheet + ".json", "Container", "Templates/Json/EmojiLists", "Format", "Json", "Config", D.Map("SignalLevel", "Warning"), "Key", "Emoji_" + sheet);
        Condense("Memory", "Generate", conduction, D.Map("Steps", new[] { step }), item);
        var value = Read(item, "*.#.Emoji_" + sheet + ".@");
        if (value != null)
            Mutations.AddPathToDictionary(plan, "Config.EmojiSets." + sheet, value);
        return value;
    }

    static string ParentEntity(string value) => value.ToLowerInvariant() switch
    {
        "artifact" => "Run",
        "run" => "Set",
        "set" => "Series",
        "series" => "Collection",
        "collection" => "Project",
        "project" => "Agency",
        "agency" => "Publisher",
        _ => value
    };
    Signal Ociid(Signal conduction, Signal item, string path, object plan)
    {
        var operationSignal = SignalGraph.Signal.Start("Add-SDAOCIID", item);
        var user = Read(plan, "Config.UserEntry", "");
        if (D.Text(user).Equals("%S", StringComparison.OrdinalIgnoreCase))
            return operationSignal;
        var part = path.Split('.')[2];
        if (!part.Equals("EID", StringComparison.OrdinalIgnoreCase) && !part.Equals("ECodeSet", StringComparison.OrdinalIgnoreCase))
            return operationSignal;
        // Source Add-SDAOCIID deliberately copies the returned result without merging severity.
        var child = EnrollEmoji(conduction, item, part, plan);
        operationSignal.SetResult(child.GetResult());
        return operationSignal;
    }

    Signal EnrollEmoji(Signal conduction, Signal item, string tokenPart, object plan)
    {
        var operationSignal = SignalGraph.Signal.Start("Invoke-EnrollItemIcondentity", item);
        var entity = D.Str(plan, "Config.EntityType");
        if (entity == "")
            return operationSignal;
        bool artifact = entity.Equals("Artifact", StringComparison.OrdinalIgnoreCase);
        var masterName = artifact ? "MasterEmojiList_Artifact" : "MasterEmojiList";
        var master = LoadEmoji(conduction, item, plan, masterName);
        object user;
        string parentName, container;
        if (artifact)
        {
            user = "%G";
            parentName = "SDA-Artifacts";
            container = "/UsedEmoji";
        }
        else
        {
            var al = Read(item, "*.#.Data.@.Process.AL", "");
            var existing = Read(item, "*.#.Data.@." + D.Text(al) + ".Identity.ECodeSet");
            user = existing != null ? string.Join(",", D.Items(existing).Select(D.Text)) : Read(plan, "Config.UserEntry", "");
            var parts = D.Str(item, "*.#.Data.@.Entity.Container").Split('/');
            if (parts.Length > 1)
            {
                parts[^1] = "UsedEmoji";
                container = string.Join("/", parts);
            }
            else
                container = "UsedEmoji";
            parentName = Regex.Replace(D.Text(Read(item, "*.#." + ParentEntity(entity) + ".@.Identity.FullName")), "\\.", "-");
        }

        var usedSeedName = "Used_Emoji_Seeds_" + parentName;
        var usedName = "Used_Emoji_" + parentName;
        var name = Read(item, "*.#." + entity + ".@.Meta.Name");
        var fullName = Read(item, "*.#." + entity + ".@.Identity.FullName");
        string sheet = entity.Equals("Publisher", StringComparison.OrdinalIgnoreCase) ? masterName : null;
        object cluster = null, pattern = null;
        var parent = entity;
        while (sheet == null && pattern == null)
        {
            var next = ParentEntity(parent);
            if (next == parent && !parent.Equals("Publisher", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Source emoji entity has no progress.");
            parent = next;
            pattern = Read(item, "*.#." + parent + ".@.OCI.ECodes." + entity + ".Pattern");
            sheet = D.Text(Read(item, "*.#." + parent + ".@.Enrollment.OIC." + entity + ".EmojiSheetName"));
            if (sheet == "")
                sheet = null;
            if (sheet == null && !artifact)
            {
                sheet = D.Text(Read(item, "*.#." + parent + ".@.Enrollment.OIC.Shared.EmojiSheetName"));
                if (sheet == "")
                    sheet = null;
            }

            if (!artifact && cluster == null)
                cluster = Read(item, "*.#." + parent + ".@.Enrollment.OIC." + entity + ".Cluster") ?? Read(item, "*.#." + parent + ".@.Enrollment.OIC.Shared.Cluster");
            if (parent.Equals("Publisher", StringComparison.OrdinalIgnoreCase))
                break;
        }

        int size = artifact ? 3 : D.Integer(Read(cluster, "Size"));
        bool ordered = !artifact && D.Truth(Read(cluster, "Ordered", true));
        bool random = artifact || D.Truth(Read(cluster, "Random", true));
        long seed = Convert.ToInt64(Read(cluster, "Seed") ?? 0);
        var masterList = D.Items(Read(master, "Items", master));
        if (tokenPart.Equals("EID", StringComparison.OrdinalIgnoreCase))
        {
            var code = D.Items(Read(item, "*.#." + entity + ".@.Identity.ECodeSet"));
            long id = EmojiCombinatorics.Seed(code, masterList, null, ordered);
            Mutations.AddPathToDictionary(item, "*.#." + entity + ".@.Identity.ECode", string.Join("", code.Select(D.Text)));
            operationSignal.SetResult(id);
            return operationSignal;
        }

        sheet ??= masterName;
        var selected = LoadEmoji(conduction, item, plan, sheet);
        var selectedList = D.Items(Read(selected, "Items", selected));
        var usedRead = ReadFile(conduction, item, container, usedSeedName + ".json", "Emoji_" + usedSeedName, "Items", "{\"Items\":[]}");
        var usedSeeds = D.Items(usedRead.GetResult()).ToList();
        var existingRead = ReadFile(conduction, item, container, usedName + ".json", "Emoji_" + usedName, "Items", "{\"Items\":[]}");
        var storedEntries = D.Items(existingRead.GetResult()).ToList();
        if (pattern != null)
        {
            var format = Read(pattern, "Format");
            object formatted = null;
            if (D.Truth(format))
            {
                var held = SignalGraph.Signal.Start("Pattern");
                held.SetResult(format);
                var hydrationSignal = SignalGraph.Signal.Start("Add-SDARefTag.Invoke.DeferredHydrate");
                hydrationSignal.SetJacket(held);
                hydrationSignal.SetPointer(item.GetPointer());
                var hydrationResult = Condense("Hydration", null, conduction, D.Map("Path", "%.@", "HydrationPlan", "@"), hydrationSignal);
                if (operationSignal.MergeSignalAndVerifyFailure(hydrationResult))
                    return operationSignal;
                formatted = hydrationResult.GetResult();
            }

            var patternType = D.Str(pattern, "Type");
            if (patternType.Equals("EmojiName", StringComparison.OrdinalIgnoreCase))
            {
                var values = D.Text(formatted).Split(',').SelectMany(label => masterList.Where(e => D.Str(e, "Name").Equals(label, StringComparison.OrdinalIgnoreCase)).Select(e => Read(e, "Emoji", e)));
                user = string.Join(",", values.Select(D.Text));
            }
            else if (patternType.Equals("EmojiMap", StringComparison.OrdinalIgnoreCase))
                user = string.Join(",", D.Text(formatted).Split(',').Select(v => Read(pattern, "Map." + v)).Where(v => v != null).Select(D.Text));
        }

        object result;
        object[] returned;
        if (!D.Text(user).Equals("%G", StringComparison.OrdinalIgnoreCase))
        {
            var code = D.Text(user).Split(',').Cast<object>().ToArray();
            long id = EmojiCombinatorics.Seed(code, masterList, null, ordered);
            result = EmojiCombinatorics.FromSeed(id, 1, masterList, usedSeeds.ToArray(), ordered);
            if (!D.Truth(Read(result, "IsNew")))
                return operationSignal;
            usedSeeds.Add(Read(result, "CanonicalKey"));
            operationSignal.MergeSignal(WriteFile(conduction, item, container, usedSeedName + ".json", ItemsContent(usedSeeds.ToArray())));
            storedEntries.Add(D.Map("Name", name, "FullName", fullName, "ECodeSet", D.Text(user), "ECode", D.Text(user), "EID", Read(result, "Id"), "Key", Read(result, "CanonicalKey"), "Indexes", Read(result, "Indexes")));
            operationSignal.MergeSignal(WriteFile(conduction, item, container, usedName + ".json", ItemsContent(storedEntries.ToArray())));
            returned = code;
        }
        else
        {
            if (random)
                result = EmojiCombinatorics.RandomSet(size, selectedList, usedSeeds.ToArray(), ordered);
            else
            {
                var current = seed;
                do
                {
                    result = EmojiCombinatorics.FromSeed(current++, size, selectedList, usedSeeds.ToArray(), ordered, true);
                }
                while (!D.Truth(Read(result, "IsNew")));
            }

            usedSeeds.Add(Read(result, "CanonicalKey"));
            var writePlan = D.Map("Name", "WriteFile", "Description", "Write the json file with the last id " + D.Str(plan, "Config.StateFile") + ".", "Adapter", "Storage.Meta", "Activity", "Write", "Resource", usedSeedName + ".json", "Container", container, "Format", "Json", "Config", D.Map("Content", ItemsContent(usedSeeds.ToArray())));
            MapCall("Storage.Meta", "Write", conduction, writePlan, item);
            Mutations.AddPathToDictionary(item, "*.#." + D.Str(plan, "Config.PrimaryAttributeName") + ".@." + D.Str(plan, "Config.PrimaryAttributeName"), result);
            returned = D.Items(Read(result, "Code"));
            storedEntries.Add(D.Map("Name", name, "FullName", fullName, "ECode", string.Join("", returned.Select(D.Text)), "ECodeSet", returned, "EID", Read(result, "Id"), "Key", Read(result, "CanonicalKey"), "Indexes", Read(result, "Indexes")));
            operationSignal.MergeSignal(WriteFile(conduction, item, container, usedName + ".json", ItemsContent(storedEntries.ToArray())));
        }

        operationSignal.SetResult(returned);
        return operationSignal;
    }
}
