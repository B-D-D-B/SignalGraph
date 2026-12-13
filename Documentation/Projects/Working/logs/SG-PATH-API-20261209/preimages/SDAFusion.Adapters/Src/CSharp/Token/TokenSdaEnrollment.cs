using System;
using System.Collections.Generic;
using SignalGraph;
using SDAFusion.Adapters.Domain;

namespace SDAFusion.Adapters.Token;
public sealed partial class TokenSdaAdapter
{
    static readonly string[] EntityNames =
    {
        "Platform",
        "Publisher",
        "Agency",
        "Project",
        "Collection",
        "Series",
        "Set",
        "Run",
        "Artifact"
    };
    static Signal EntityLevel(string path)
    {
        var name = path.Split('.')[2];
        int entityIndex = Array.FindIndex(EntityNames, s => s.Equals(name, StringComparison.OrdinalIgnoreCase));
        return Result("Invoke-SDAEntityLevel", entityIndex < 0 ? null : (object)(entityIndex - 1));
    }

    static Signal Enrollment(string path, object plan)
    {
        var suffix = path.Split('.')[2];
        var current = D.Str(plan, "Config.EntityType");
        var result = D.Map();
        while (current != "")
        {
            var index = Array.FindIndex(EntityNames, s => s.Equals(current, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
                throw new InvalidOperationException("Source enrollment entity has no progress.");
            if (index == EntityNames.Length - 1)
                break;
            current = EntityNames[index + 1];
            D.Set(result, current + suffix, 0);
        }

        return Result("Invoke-SDAEnrollment", D.Json(result, true));
    }
}
