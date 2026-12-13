using System.Text.Json;

namespace ArtifactProcess;
public sealed record Patch(string Pointer, bool ExpectedPresent, string? ExpectedToken, bool Delete, string? ValueToken);
/// <summary>Explicit owned leaf operations. Omission means no operation; null is a value;
/// deletion is explicit. Arrays are atomic values. Overlapping operations are rejected.</summary>
public static class OwnedPatch
{
    public static Patch[] Difference(string baseline, string candidate, string[] owners)
    {
        var old = Content.Scan(baseline);
        var candidateNodes = Content.Scan(candidate);
        var changes = new List<Patch>();
        void Walk(string pointer)
        {
            bool beforePresent = old.TryGetValue(pointer, out var before), afterPresent = candidateNodes.TryGetValue(pointer, out var after);
            if (beforePresent && afterPresent && before.GetRawText() == after.GetRawText())
                return;
            if (afterPresent && (!beforePresent || before.ValueKind == JsonValueKind.Object) && after.ValueKind == JsonValueKind.Object && (beforePresent || after.EnumerateObject().Any()))
            {
                // Diff at leaves; never obtain authority over a parent from a stale object.
                var names = (beforePresent ? before.EnumerateObject().Select(x => x.Name) : []).Concat(afterPresent ? after.EnumerateObject().Select(x => x.Name) : []).Distinct(StringComparer.Ordinal);
                foreach (var name in names)
                    Walk(pointer + "/" + name.Replace("~", "~0").Replace("/", "~1"));
                return;
            }

            if (!owners.Any(p => pointer == p || pointer.StartsWith(p + "/", StringComparison.Ordinal)))
                throw new ContractException("UnownedChange:" + pointer);
            changes.Add(new(pointer, beforePresent, beforePresent ? before.GetRawText() : null, !afterPresent, afterPresent ? after.GetRawText() : null));
        }

        Walk("");
        return changes.ToArray();
    }

    public static string Apply(string fresh, IReadOnlyList<Patch> changes, string[] owners)
    {
        var nodes = Content.Scan(fresh);
        foreach (var patch in changes)
        {
            if (!patch.Pointer.StartsWith('/') || patch.Pointer == "/" || !owners.Any(p => patch.Pointer == p || patch.Pointer.StartsWith(p + "/", StringComparison.Ordinal)))
                throw new ContractException("UnownedChange");
            if (changes.Any(other => !ReferenceEquals(other, patch) && (other.Pointer == patch.Pointer || other.Pointer.StartsWith(patch.Pointer + "/", StringComparison.Ordinal))))
                throw new ContractException("OverlappingPatch");
            bool present = nodes.TryGetValue(patch.Pointer, out var old);
            if (present != patch.ExpectedPresent || present && old.GetRawText() != patch.ExpectedToken)
                throw new ContractException("PatchConflict");
            if (!patch.Delete)
            {
                if (patch.ValueToken is null)
                    throw new ContractException("ValueTokenRequired");
                Content.Scan(patch.ValueToken, false);
            }

            // Arrays are replaced at their own pointer, never addressed by index.
            string ancestor = patch.Pointer;
            while (ancestor.LastIndexOf('/') > 0)
            {
                ancestor = ancestor[..ancestor.LastIndexOf('/')];
                if (nodes.TryGetValue(ancestor, out var parent) && parent.ValueKind != JsonValueKind.Object)
                    throw new ContractException("PatchParentConflict");
            }
        }

        string Rewrite(string pointer)
        {
            var exact = changes.SingleOrDefault(x => x.Pointer == pointer);
            if (exact is not null)
                return exact.ValueToken!;
            if (!changes.Any(x => x.Pointer.StartsWith(pointer + "/", StringComparison.Ordinal)))
                return nodes[pointer].GetRawText();
            nodes.TryGetValue(pointer, out var source);
            if (source.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object))
                throw new ContractException("PatchParentConflict");
            var names = (source.ValueKind == JsonValueKind.Object ? source.EnumerateObject().Select(x => x.Name) : []).Concat(changes.Where(x => x.Pointer.StartsWith(pointer + "/", StringComparison.Ordinal)).Select(x => x.Pointer[(pointer.Length + 1)..].Split('/')[0].Replace("~1", "/").Replace("~0", "~"))).Distinct(StringComparer.Ordinal);
            var fields = new List<string>();
            foreach (string name in names)
            {
                string child = pointer + "/" + name.Replace("~", "~0").Replace("/", "~1");
                if (changes.Any(x => x.Pointer == child && x.Delete))
                    continue;
                fields.Add(JsonSerializer.Serialize(name) + ":" + Rewrite(child));
            }

            return "{" + string.Join(',', fields) + "}";
        }

        return changes.Count == 0 ? fresh : Rewrite("");
    }
}
