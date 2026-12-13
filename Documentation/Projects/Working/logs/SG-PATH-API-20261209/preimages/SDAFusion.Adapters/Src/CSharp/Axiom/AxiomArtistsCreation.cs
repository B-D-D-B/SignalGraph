using System;
using System.Linq;
using System.Text.RegularExpressions;
using SDAFusion.Adapters.Domain;

namespace SDAFusion.Adapters.Axiom;
public sealed partial class AxiomArtistsAdapter
{
    static object SelectFrame(object input)
    {
        var work = D.Copy(D.Get(input, "Work"));
        var frames = D.Get(work, "Context.Frames");
        var hash = D.Digest(frames);
        var persisted = D.Get(work, "State.Frame");
        if (persisted != null)
        {
            var groups = D.Items(D.Get(frames, "Groups")).Where(g => D.Str(g, "Name") == D.Str(persisted, "GroupId")).ToArray();
            D.Need(groups.Length == 1 && D.Items(D.Get(groups[0], "Subs")).Count(s => D.Str(s, "Name") == D.Str(persisted, "SubId")) == 1 && D.Str(persisted, "CatalogHash") == hash, "Persisted frame/corpus mismatch.");
            return work;
        }

        var seedHash = D.Digest(new[] { D.Get(work, "Context.Settings.FrameSeed"), D.Get(work, "Context.Key"), hash });
        var seed = (int)(Convert.ToUInt32(seedHash.Substring(0, 8), 16) & 0x7fffffff);
        var random = new Random(seed);
        var availableGroups = D.Items(D.Get(frames, "Groups")).OrderBy(g => D.Str(g, "Name"), StringComparer.CurrentCultureIgnoreCase).ToArray();
        var groupIndex = random.Next(availableGroups.Length);
        var group = availableGroups[groupIndex];
        var subs = D.Items(D.Get(group, "Subs")).OrderBy(s => D.Str(s, "Name"), StringComparer.CurrentCultureIgnoreCase).ToArray();
        D.Need(subs.Length > 0, "Empty frame group.");
        var subIndex = random.Next(subs.Length);
        var sub = subs[subIndex];
        D.Set(D.Get(work, "State"), "Frame", D.Map("GroupId", D.Get(group, "Name"), "GroupTitle", D.Get(group, "Title"), "SubId", D.Get(sub, "Name"), "SubTitle", D.Get(sub, "Title"), "Description", D.Get(sub, "Description"), "CatalogHash", hash, "Seed", seed, "Algorithm", "System.Random seeded; persisted choices authoritative", "Runtime", Environment.Version.ToString(), "GroupIndex", groupIndex, "SubIndex", subIndex));
        D.Set(work, "NeedFrame", false);
        return work;
    }

    static object BuildCreationRequest(object input)
    {
        var work = D.Copy(D.Get(input, "Work"));
        if (!D.Truth(D.Get(work, "NeedText")))
            return work;
        D.Need(D.Get(work, "State.Frame") != null && D.Str(work, "State.TextStatus") != "Reserved", "Text request cannot be reserved.");
        var prompt = D.Str(work, "Context.Template");
        var values = D.Map("ArtistProfile", D.Json(D.Items(D.Get(work, "Context.Artist.Profiles")).FirstOrDefault(), true), "ArtistTitle", D.Get(work, "Context.Artist.Title"), "Category", D.Get(work, "Context.Category"), "FrameGroup", D.Get(work, "State.Frame.GroupTitle"), "FrameSub", D.Json(D.Get(work, "State.Frame"), true));
        foreach (var pair in values)
            prompt = prompt.Replace("{{" + pair.Key + "}}", D.Text(pair.Value));
        D.Need(!Regex.IsMatch(prompt, @"USER_EDIT_REQUIRED|\{\{", RegexOptions.IgnoreCase), "Unapproved/unresolved creation template.");
        D.Set(work, "TextConfig", D.Map("ModelKey", "Text", "Prompt", D.Map("Texts", new[] { prompt })));
        D.Set(D.Get(work, "State"), "TextStatus", "Reserved");
        return work;
    }

    static object ParseCreationResponse(object input)
    {
        var work = D.Copy(D.Get(input, "Work"));
        var raw = D.ReadValue(D.Get(input, "Response")) ?? D.Get(work, "RawText");
        D.Need(raw != null, "Raw text response absent.");
        var choice = D.Items(D.Get(raw, "choices")).FirstOrDefault();
        var json = D.Str(choice, "message.content").Trim();
        if (json.StartsWith("```", StringComparison.Ordinal))
        {
            var responseMatch = Regex.Match(json, @"\A```(?:json)?\s*\r?\n(?<json>[\s\S]*?)\r?\n```\z", RegexOptions.IgnoreCase);
            D.Need(responseMatch.Success && !responseMatch.Groups["json"].Value.Contains("```"), "Invalid response fence/prose.");
            json = responseMatch.Groups["json"].Value;
        }

        using var responseReader = new Newtonsoft.Json.JsonTextReader(new System.IO.StringReader(json))
        {
            MaxDepth = 40
        };
        var responseToken = Newtonsoft.Json.Linq.JToken.Load(responseReader, new Newtonsoft.Json.Linq.JsonLoadSettings { DuplicatePropertyNameHandling = Newtonsoft.Json.Linq.DuplicatePropertyNameHandling.Replace });
        while (responseReader.Read())
        {
        }

        var value = D.Plain(responseToken);
        D.Need(value is System.Collections.IDictionary && D.Get(value, "Item")is string item && D.Get(value, "Prompt")is string prompt && !string.IsNullOrWhiteSpace(item) && !string.IsNullOrWhiteSpace(prompt), "Response requires nonempty string Item/Prompt.");
        D.Set(work, "RawText", raw);
        D.Set(work, "Parsed", D.Map("Item", D.Get(value, "Item"), "Prompt", D.Get(value, "Prompt")));
        D.Set(D.Get(work, "State"), "TextStatus", "ResponseStored");
        D.Set(work, "NeedText", false);
        return work;
    }

    static object ApplyCreation(object input)
    {
        var work = D.Copy(D.Get(input, "Work"));
        D.Need(D.Get(work, "Parsed") != null, "Parsed Item/Prompt must be persisted first.");
        var context = D.Get(work, "Context");
        D.Set(D.Get(work, "Profile.Favorites"), D.Str(context, "Category"), D.Map("Item", D.Get(work, "Parsed.Item"), "ResponseReference", D.Get(context, "ParsedFile"), "ResponseSHA256", D.Digest(D.Get(work, "Parsed")), "Status", "DeclaredPilotPreference"));
        var record = D.Items(D.Get(work, "Artifacts.Artifacts")).First(x => D.Str(x, "Name") == D.Str(context, "Category"));
        D.Set(D.Get(record, "Meta"), "Prompt", D.Get(work, "Parsed.Prompt"));
        D.Set(record, "CurrentFileName", D.Get(context, "FileName"));
        D.Set(D.Get(record, "Meta"), "Axiom", D.Map("ArtistNumber", D.Get(context, "Artist.ArtistNumber"), "IdentityVersion", D.Get(context, "Artist.IdentityVersion"), "ProfileVersion", D.Get(D.Items(D.Get(context, "Artist.Profiles")).FirstOrDefault(), "ProfileVersion"), "Frame", D.Get(work, "State.Frame"), "Favorite", D.Get(work, "Parsed.Item"), "ArtifactDisplayName", D.Str(work, "State.Frame.SubTitle") + "_" + D.Str(context, "Category"), "ImageStatus", D.Get(work, "State.ImageStatus"), "Image", D.Get(work, "Image")));
        return work;
    }

    static object BuildImageRequest(object input)
    {
        var work = D.Copy(D.Get(input, "Work"));
        if (!D.Truth(D.Get(work, "NeedImage")))
            return work;
        D.Need(D.Get(work, "Parsed") != null && D.Str(work, "State.ImageStatus") != "Reserved", "Image request cannot be reserved.");
        D.Set(work, "ImageConfig", D.Map("Profile", D.Map("Key", "generate-flare"), "Prompt", D.Map("model", "gpt-image-2.5-flare", "prompt", D.Get(work, "Parsed.Prompt"), "n", 1, "size", "1024x1024", "output_format", "jpeg", "stream", false)));
        D.Set(D.Get(work, "State"), "ImageStatus", "Reserved");
        return work;
    }
}
