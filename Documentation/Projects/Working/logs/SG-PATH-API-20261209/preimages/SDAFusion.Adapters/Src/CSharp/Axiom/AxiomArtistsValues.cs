using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using SDAFusion.Adapters.Domain;

namespace SDAFusion.Adapters.Axiom;
public sealed partial class AxiomArtistsAdapter
{
    static string SafePath(object roots, string rootName, string resource)
    {
        D.Need(!Path.IsPathFullyQualified(resource) && !Regex.IsMatch(resource, @"(^|[\\/])\.\.([\\/]|$)|^[\\/]|::"), "Invalid relative resource.");
        var root = D.Str(roots, rootName);
        var full = Path.GetFullPath(Path.Combine(root, resource));
        var prefix = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        D.Need(full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase), "Resource escapes registration root.");
        return full;
    }

    static object PrepareContext(object input)
    {
        var artist = D.ReadValue(D.Get(input, "Artist"));
        var settings = D.ReadValue(D.Get(input, "Settings"));
        var category = D.Str(input, "Category");
        D.Need(Regex.IsMatch(D.Str(artist, "Name"), @"^AXA\d{6}$", RegexOptions.IgnoreCase) && Regex.IsMatch(D.Str(artist, "ArtistNumber"), @"^\d{6}$"), "Artist identity missing.");
        D.Need(new[] { "Object", "Place", "Animal" }.Contains(category, StringComparer.Ordinal), "Invalid category.");
        var suffix = Regex.Replace(D.Str(artist, "Shard"), @"^Axiom_Artists_|\.json$", "", RegexOptions.IgnoreCase);
        var shard = D.ReadValue(D.Get(input, "Shards." + suffix));
        var records = D.Items(D.Get(D.Items(D.Get(shard, "Groups")).FirstOrDefault(), "Subs")).Where(x => D.Str(x, "Name") == D.Str(artist, "Name")).ToArray();
        D.Need(records.Length == 1 && D.Text(D.Get(records[0], "IdentityVersion")) == D.Text(D.Get(artist, "IdentityVersion")), "Exact shard/profile version missing.");
        var record = records[0];
        var name = Regex.Replace(D.Str(artist, "Title"), @"\s", "");
        D.Need(Regex.IsMatch(name, @"^[A-Za-z][A-Za-z0-9_-]*$", RegexOptions.IgnoreCase), "Unsafe artist filing name.");
        var hierarchyNames = D.Get(settings, "Names");
        var container = "AA/" + name + "/" + D.Str(hierarchyNames, "Collection.Name") + "/" + D.Str(hierarchyNames, "Series.Name") + "/" + D.Str(hierarchyNames, "Set.Name");
        var stem = name + "." + category;
        var file = "SDA.AA." + name + "." + D.Str(hierarchyNames, "Collection.ShortName") + "." + D.Str(hierarchyNames, "Series.ShortName") + "." + D.Str(hierarchyNames, "Set.ShortName") + "." + category + "_" + name + ".jpg";
        var xml = new XmlDocument();
        xml.LoadXml(D.Str(input, "Template"));
        var template = xml.SelectSingleNode("/AxiomArtistCreationPrompt/Template")?.InnerText ?? "";
        var segments = new[]
        {
            "AA",
            name,
            D.Str(hierarchyNames, "Collection.Name"),
            D.Str(hierarchyNames, "Series.Name"),
            D.Str(hierarchyNames, "Set.Name")
        };
        var types = new[]
        {
            "Agency",
            "Project",
            "Collection",
            "Series",
            "Set"
        };
        var nodes = segments.Select((x, i) =>
        {
            var parts = segments.Take(i + 1);
            var full = "SDA." + string.Join(".", parts);
            return (object)D.Map("Level", types[i], "Name", x, "Container", string.Join("/", parts), "Resource", full + ".json", "FullName", full);
        }).ToArray();
        return D.Map("Key", D.Str(artist, "ArtistNumber") + "_" + category, "Artist", record, "Category", category, "ArtistName", name, "ProfileContainer", "AA/" + name, "ArtifactContainer", container, "FileName", file, "Stem", stem, "StateFile", stem + ".state.json", "RawTextFile", stem + ".text.raw.json", "ParsedFile", stem + ".text.parsed.json", "ImageResponseFile", stem + ".image.response.json", "TextRequestFile", stem + ".text.request.json", "ImageRequestFile", stem + ".image.request.json", "Settings", settings, "Frames", D.ReadValue(D.Get(input, "Frames")), "Template", template, "SourceHash", D.Get(record, "SourceRecordRef.SHA256"), "Nodes", nodes);
    }

    static object PrepareHierarchyNode(object input)
    {
        var node = D.ReadValue(D.Get(input, "Node"));
        var existing = D.ReadValue(D.Get(input, "Existing"));
        if (existing != null)
        {
            D.Need(D.Str(existing, "Identity.FullName") == D.Str(node, "FullName") && D.Str(existing, "Meta.Type") == D.Str(node, "Level"), "Existing native node identity conflict.");
            return D.Map("NeedsWrite", false, "Value", existing);
        }

        return D.Map("NeedsWrite", true, "Value", D.Map("Meta", D.Map("Type", D.Get(node, "Level"), "Name", D.Get(node, "Name"), "Title", D.Get(node, "Name"), "SchemaVersion", 1, "DocumentVersion", 1, "CreatedDateStamp", DateTime.UtcNow.ToString("o")), "Identity", D.Map("FullName", D.Get(node, "FullName"), "Name", D.Get(node, "Name"))));
    }

    object PrepareArtifactState(object input, object roots)
    {
        var context = D.ReadValue(D.Get(input, "Context"));
        var profile = D.ReadValue(D.Get(input, "Profile"));
        var artifacts = D.ReadValue(D.Get(input, "Artifacts"));
        var state = D.ReadValue(D.Get(input, "State"));
        var artist = D.Get(context, "Artist");
        var artistProfile = D.Items(D.Get(artist, "Profiles")).FirstOrDefault();
        var source = D.Map("ArtistId", D.Get(artist, "Name"), "ArtistNumber", D.Get(artist, "ArtistNumber"), "IdentityVersion", D.Get(artist, "IdentityVersion"), "ProfileId", D.Get(artistProfile, "Name"), "ProfileVersion", D.Get(artistProfile, "ProfileVersion"), "SourceSHA256", D.Get(context, "SourceHash"));
        if (profile == null)
            profile = D.Map("SchemaVersion", 1, "SourceIdentity", source, "Favorites", D.Map());
        else
            D.Need(D.Digest(D.Get(profile, "SourceIdentity")) == D.Digest(source), "Mutable profile belongs to a different immutable source.");
        if (artifacts == null)
            artifacts = D.Map("Artifacts", Array.Empty<object>(), "Process", D.Map("Indices", D.Map("Item", 0, "Draft", 0)));
        var list = D.Items(D.Get(artifacts, "Artifacts")).ToList();
        foreach (var category in new[]
        {
            "Object",
            "Place",
            "Animal"
        })
        {
            var found = list.Where(x => D.Str(x, "Name") == category).ToArray();
            D.Need(found.Length <= 1, "Duplicate artifact restart key.");
            if (found.Length == 0)
                list.Add(D.Map("Name", category, "OriginalFileName", "", "CurrentFileName", "", "CurrentPhase", "Drafts", "Run", category, "Meta", D.Map("Classification", "Main", "MediaType", "Image", "Artist", D.Get(artist, "Title"), "Prompt", "", "Tags", new[] { "Axiom", "Pilot" })));
        }

        D.Set(artifacts, "Artifacts", list.ToArray());
        if (state == null)
            state = D.Map("ArtistNumber", D.Get(artist, "ArtistNumber"), "Name", D.Get(context, "Category"), "SourceHash", D.Get(context, "SourceHash"), "Frame", null, "TextStatus", "NotStarted", "ImageStatus", "NotStarted", "Image", null);
        D.Need(D.Str(state, "ArtistNumber") == D.Str(artist, "ArtistNumber") && D.Str(state, "Name") == D.Str(context, "Category") && D.Str(state, "SourceHash") == D.Str(context, "SourceHash"), "Existing state/source conflict.");
        var raw = D.ReadValue(D.Get(input, "RawText"));
        var parsed = D.ReadValue(D.Get(input, "Parsed"));
        var response = D.ReadValue(D.Get(input, "ImageResponse"));
        D.Need(!(D.Str(state, "TextStatus") == "Reserved" && raw == null), "Unknown text outcome; automatic resubmission blocked.");
        D.Need(!(D.Str(state, "ImageStatus") == "Reserved" && response == null), "Unknown image outcome; automatic resubmission blocked.");
        object saved = null;
        if (D.Truth(D.Get(input, "ImageExists")))
        {
            saved = ImageInfo(SafePath(roots, "Media", D.Str(context, "FileName")));
            D.Need(D.Get(state, "Image") != null && D.Str(state, "Image.SHA256") == D.Str(saved, "SHA256"), "Existing image has no matching validated receipt.");
        }

        return D.Map("Context", context, "Profile", profile, "Artifacts", artifacts, "State", state, "RawText", raw, "Parsed", parsed, "ImageResponse", response, "Image", saved, "NeedFrame", D.Get(state, "Frame") == null, "NeedText", raw == null, "NeedImage", response == null && saved == null, "NeedSave", response != null && saved == null, "NeedDecode", saved == null, "Complete", saved != null, "TextConfig", null, "ImageConfig", null, "StageImage", null);
    }
}
