using System;
using System.Collections.Generic;
using SignalGraph;
using SDAFusion.Adapters.Domain;

namespace SDAFusion.Adapters.Token;
public sealed partial class TokenSdaAdapter
{
    static Signal Lineage(Signal item, string path, object plan)
    {
        var operationSignal = SignalGraph.Signal.Start("Add-SDALineage", item);
        var entity = D.Str(plan, "Config.EntityType");
        var ancestors = new List<string>();
        while (entity != "")
        {
            var next = entity.ToLowerInvariant() switch
            {
                "publisher" => "",
                "agency" => "Publisher",
                "project" => "Agency",
                "collection" => "Project",
                "series" => "Collection",
                "set" => "Series",
                "run" => "Set",
                "artist" => "Run",
                "artifact" => "Artist",
                _ => throw new InvalidOperationException("Source lineage entity has no progress.")};
            entity = next;
            if (entity != "")
                ancestors.Add(entity);
        }

        ancestors.Reverse();
        var part = path.Split('.')[2];
        if (part.Equals("Lineage", StringComparison.OrdinalIgnoreCase))
        {
            var output = D.Map();
            foreach (var name in ancestors)
            {
                var entry = D.Map("Level", name);
                foreach (var field in new[]
                {
                    "Identity.Code",
                    "Identity.ID",
                    "Identity.FullName",
                    "Meta.Name",
                    "Identity.RefTag",
                    "Identity.ECodeSet",
                    "Identity.ECode",
                    "Identity.EID"
                })
                    D.Set(entry, field.Split('.')[1], Read(item, "*.#." + name + ".@." + field));
                D.Set(output, name, entry);
            }

            operationSignal.SetResult(output);
        }
        else
        {
            var values = new List<object>();
            foreach (var name in ancestors)
            {
                var value = Read(item, "*.#." + name + ".@.Identity.ECodeSet");
                values.Add(D.Items(value));
            }

            operationSignal.SetResult(values.Count == 1 ? new object[] { values.ToArray() } : values.ToArray());
        }

        return operationSignal;
    }
}
