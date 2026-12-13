using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using SignalGraph;
using SovereignTrust.Foundation.Wrappers.Adapters;
using V = SignalGraph.ValueData;

namespace SovereignTrust.Foundation.Classes.Adapters.Storage;
public sealed class Storage_EmbeddedFileSystem : IAdapterInvoker
{
    public Signal Signal { get; private set; }
    object jacket;
    public Signal Construct(object configuration)
    {
        var op = SignalGraph.Signal.Start("Construct-EmbeddedFileSystem");
        try
        {
            jacket = Normalize(configuration);
            Signal = SignalGraph.Signal.Start("Construct-EmbeddedFileSystem");
            Signal.SetJacketResult(jacket);
        }
        catch (Exception error) { op.LogMessage("Critical", error.Message, null, error); }
        return op;
    }
    public static object Normalize(object configuration)
    {
        if (configuration == null) throw new ArgumentException("Storage jacket is absent.");
        bool Has(string name) => V.Members(configuration).Any(p => p.Key == name);
        var version = Has("SchemaVersion") ? Paths.Read(configuration, "SchemaVersion") : null;
        if (version == null && !Has("Routes") && Paths.Read(configuration, "Resource") is not Array) return configuration;
        if ((version is not int && version is not long) || Convert.ToInt64(version) != 2 || !Has("Routes") || Has("Addresses") || Has("Address") || Has("Resource")) throw new ArgumentException("Storage v2 jacket has an invalid or mixed envelope.");
        var routes = Paths.Read(configuration, "Routes");
        if (routes is not Array array || array.Length == 0) throw new ArgumentException("Storage v2 Routes are invalid.");
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var addresses = new List<object>();
        foreach (var route in array)
        {
            var names = V.Members(route).Select(p => p.Key).ToArray();
            if (names.Length != 2 || !names.Contains("Key", StringComparer.Ordinal) || !names.Contains("Address", StringComparer.Ordinal)) throw new ArgumentException("Storage v2 Route fields are invalid.");
            var key = Paths.Read(route, "Key"); var address = Paths.Read(route, "Address");
            if (key is not string k || string.IsNullOrWhiteSpace(k) || addresses.Count == 0 && k != "primary" || !keys.Add(k) || address is not string a || string.IsNullOrWhiteSpace(a) || Regex.IsMatch(a, @"\[[A-Za-z][A-Za-z0-9_.]*\.")) throw new ArgumentException("Storage v2 Route is invalid.");
            addresses.Add(address);
        }
        var normalized = Paths.NewDictionary();
        foreach (var member in V.Members(configuration)) if (member.Key is not "SchemaVersion" and not "Routes") normalized[member.Key] = V.Clone(member.Value);
        normalized["Addresses"] = addresses.ToArray(); return normalized;
    }
    static string Combine(string address, string path) => Path.Combine(address, path.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar));
    static void Parent(string path) { var parent = Path.GetDirectoryName(Path.GetFullPath(path)); if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent); }
    string[] Addresses() => V.Items(Paths.Read(jacket, "Addresses")).Select(V.Text).ToArray();
    static string JsonContent(object value)
    {
        if (value is IDictionary) return V.Json(value, true);
        if (value is object[] array) return array.Length == 0 ? "" : V.Json(value, true);
        if (value is byte[] bytes) return string.Join(" ", bytes);
        return V.Text(value);
    }
    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var path = V.String(plan, "VirtualPath");
        var op = SignalGraph.Signal.Start("EmbeddedFileSystem." + slot + "." + activity + "." + path);
        try
        {
            var addresses = Addresses();
            var method = (activity ?? "").ToLowerInvariant();
            if (method is not "read" and not "write" and not "delete" and not "exists") throw new ArgumentException("Unsupported Storage_EmbeddedFileSystem activity: '" + activity + "'.");
            if (method == "exists")
            {
                var suffix = V.String(plan, "Config.PathSuffix");
                if (!path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) path += suffix;
                var selected = addresses.Where(a => !string.IsNullOrWhiteSpace(a)).ToArray();
                if (selected.Length == 0) throw new ArgumentException("No addresses provided to check file.");
                op.SetResult(selected.Any(a => File.Exists(Combine(a, path)))); return op;
            }
            if (addresses.Length == 0) throw new ArgumentException("No addresses provided for file.");
            if (method == "write")
            {
                var target = Combine(addresses[0], path); var content = Paths.Read(plan, "Config.Content");
                if (content != null) { Parent(target); File.WriteAllText(target, JsonContent(content), new UTF8Encoding(false)); }
                else
                {
                    var source = V.String(plan, "Config.SourcePath");
                    if (string.IsNullOrWhiteSpace(source)) throw new ArgumentException("Embedded file write requires Config.Content or Config.SourcePath.");
                    source = Path.GetFullPath(source);
                    if (!File.Exists(source)) throw new FileNotFoundException("Source file does not exist.", source);
                    if (source.Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Source and destination paths must differ.");
                    var bytes = File.ReadAllBytes(source); Parent(target); File.WriteAllBytes(target, bytes);
                }
                op.SetResult(target); return op;
            }
            if (method == "delete")
            {
                var target = Combine(addresses[0], path); bool existed = File.Exists(target); if (existed) File.Delete(target); op.SetResult(existed); return op;
            }
            bool targetProvided = Paths.TryRead(plan, "Config.TargetPath", out var targetValue);
            bool detailProvided = Paths.TryRead(plan, "Config.ResultDetail", out var detailValue);
            if (detailProvided && detailValue is not bool) throw new ArgumentException("Config.ResultDetail must be a native Boolean.");
            bool detail = detailValue is true;
            if (detail && !targetProvided) throw new ArgumentException("Config.ResultDetail requires Config.TargetPath for Read.");
            var destination = V.Text(targetValue);
            if (targetProvided && (string.IsNullOrWhiteSpace(destination) || !Path.IsPathFullyQualified(destination) || destination.Contains("::"))) throw new ArgumentException("Config.TargetPath must be a nonempty absolute filesystem path.");
            if (targetProvided) destination = Path.GetFullPath(destination);
            foreach (var address in addresses)
            {
                var source = Combine(address, path); if (!File.Exists(source)) continue;
                if (!targetProvided) { op.SetResult(File.ReadAllText(source)); return op; }
                source = Path.GetFullPath(source);
                if (source.Equals(destination, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Source and Config.TargetPath must differ.");
                Parent(destination);
                var temporary = Path.Combine(Path.GetDirectoryName(destination), ".st-read-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.Copy(source, temporary, false); File.Move(temporary, destination, true);
                    if (!detail) op.SetResult(destination);
                    else
                    {
                        using var stream = File.Open(destination, FileMode.Open, FileAccess.Read, FileShare.Read);
                        var before = new FileInfo(destination); long length = stream.Length; var written = before.LastWriteTimeUtc; var created = before.CreationTimeUtc;
                        var hash = Convert.ToHexString(SHA256.HashData(stream)); var after = new FileInfo(destination);
                        if (before.Length != length || after.Length != length || after.LastWriteTimeUtc != written || after.CreationTimeUtc != created) throw new IOException("Config.TargetPath changed while computing result detail.");
                        op.SetResult(V.Dictionary("TargetPath", destination, "ByteLength", length, "Sha256", hash));
                    }
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
                return op;
            }
            var missingLevel = targetProvided ? "Critical" : V.String(plan, "Config.SignalLevel", "Critical");
            op.LogMessage(missingLevel, "File '" + path + "' not found in any address.");
            if (op.Failure() && !targetProvided && Paths.Read(plan, "Config.Content") is object fallback)
            {
                if (V.Truth(Paths.Read(plan, "Config.SaveIfNew")))
                {
                    var written = Invoke(slot, "Write", conduction, plan, item); op.MergeSignal(written); if (written.Failure()) return op;
                }
                op.LogRecovery("Default Content Override");
                op.SetResult(fallback is IDictionary ? V.Json(fallback, true) : fallback); return op;
            }
        }
        catch (Exception error) { op.LogMessage("Critical", error.Message, null, error); }
        return op;
    }
}
