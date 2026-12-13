using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using static SDAFusion.Adapters.Media.MediaValues;

namespace SDAFusion.Adapters.Media;
public sealed class MediaOwnershipContext
{
    public string ContentRoot { get; }
    public Action<string, object> Checkpoint { get; }

    public const string OwnershipHash = "4AFB4B03E5A508C213B110E7EC4B0FDAD21ADF92C029D073EBF631EA21889FA3";
    MediaOwnershipContext(string contentRoot, Action<string, object> checkpoint = null)
    {
        ContentRoot = Path.GetFullPath(contentRoot);
        Checkpoint = checkpoint;
    }

    public static MediaOwnershipContext FromMediaModuleDirectory(string directory) => new(Path.Combine(directory, "../../../../../BDDB.Infrastructure/integration/sovereign-trust/content/test"));
    public static MediaOwnershipContext FromMediaModuleDirectory(string directory, Action<string, object> checkpoint) => new(Path.Combine(directory, "../../../../../BDDB.Infrastructure/integration/sovereign-trust/content/test"), checkpoint);
    internal void ValidateSourceTrust(bool requireContract = true)
    {
        var content = Environment.GetEnvironmentVariable("STTestContentRoot", EnvironmentVariableTarget.Process);
        if (string.IsNullOrWhiteSpace(content) || !string.Equals(Path.GetFullPath(content), ContentRoot, StringComparison.Ordinal))
            throw new ArgumentException("Untrusted ST test content root.");
        var ownership = Path.Combine(ContentRoot, "ST-ImageGeneration-Ownership.psm1");
        var contract = Path.Combine(ContentRoot, "ST-ImageGeneration-Contract.psm1");
        if (!File.Exists(ownership) || (requireContract && !File.Exists(contract)))
            throw new FileNotFoundException("Approved image modules are absent.");
        if (MediaImageStage.Hash(ownership) != OwnershipHash)
            throw new ArgumentException("Image ownership module identity changed.");
    }

    internal MediaOwnedRoots Bind()
    {
        return new MediaOwnedRoots(AssertLocal(ContentRoot), AssertLocal(Environment.GetEnvironmentVariable("STTestMediaRoot", EnvironmentVariableTarget.Process)), AssertLocal(Environment.GetEnvironmentVariable("STTestMetaRoot", EnvironmentVariableTarget.Process)));
    }

    internal static string AssertLocal(string path, bool mustExist = true)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("Image path must be absolute.");
        var full = Path.GetFullPath(path);
        if (full.StartsWith("\\\\", StringComparison.Ordinal) || new DriveInfo(Path.GetPathRoot(full)).DriveType == DriveType.Network)
            throw new ArgumentException("Image path must be local.");
        var current = Path.GetPathRoot(full);
        foreach (var part in full[current.Length..].Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (File.Exists(current) || Directory.Exists(current))
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new ArgumentException("Image path crosses a reparse point.");
            }
            else if (mustExist)
                throw new DirectoryNotFoundException("Image directory is absent.");
        }

        return full;
    }
}

internal sealed class MediaOwnedRoots
{
    public readonly string Content, Media, Meta, Test;
    public MediaOwnedRoots(string content, string media, string meta)
    {
        Content = content;
        Media = media;
        Meta = meta;
        Test = MediaOwnershipContext.AssertLocal(Path.Combine(media, "test"));
    }

    public string Manifest(string run, string producer) => Path.Combine(Meta, $"st-image-gen-{run}-{producer}.json");
    public Mutex Mutex(string run, string producer) => new(false, "Local\\STImageGen-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Content + '\x1f' + run + '\x1f' + producer))));
}

internal sealed class MediaOwnedCase
{
    public string Path, Directory, Stage, Source, RunId, Producer, Nonce, ExpectedSha256, MediaRoot;
    public long ExpectedByteLength;
    public object Result() => D("Producer", Producer, "RunId", RunId, "SourcePath", Source, "ByteLength", ExpectedByteLength, "Sha256", ExpectedSha256, "ManifestPath", Path, "Nonce", Nonce);
}

internal static class MediaImageOwnership
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CreateDirectoryW(string path, IntPtr securityAttributes);
    static void ReserveDirectory(string path, bool allowExisting)
    {
        if (CreateDirectoryW(path, IntPtr.Zero))
            return;
        var code = Marshal.GetLastWin32Error();
        if (allowExisting && code == 183 && Directory.Exists(path))
        {
            MediaOwnershipContext.AssertLocal(path);
            return;
        }

        throw new IOException("Image directory reservation failed (" + code + ").");
    }

    internal static void Identity(string producer, string run)
    {
        if ((producer != "OpenAI" && producer != "FoundryOpenAI") || !Regex.IsMatch(run ?? "", @"^[A-Za-z0-9_-]+$"))
            throw new ArgumentException("Invalid image generation case identity.");
    }

    static bool Enter(Mutex mutex)
    {
        try
        {
            return mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
    }

    static object Finished(MediaOwnedCase ownedCase) => D("TestResult", true, "Exists", false, "ManifestPath", ownedCase.Path, "Producer", ownedCase.Producer, "RunId", ownedCase.RunId);
    internal static MediaOwnedCase Read(MediaOwnedRoots roots, string producer, string run)
    {
        Identity(producer, run);
        var path = roots.Manifest(run, producer);
        if (!File.Exists(path))
            throw new IOException("No complete manifest grants cleanup authority.");
        MediaOwnershipContext.AssertLocal(path);
        using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Manifest is not an object.");
        var props = root.EnumerateObject().ToArray();
        var names = new[]
        {
            "SchemaVersion",
            "RunId",
            "Producer",
            "Nonce",
            "MediaRoot",
            "ExpectedByteLength",
            "ExpectedSha256",
            "StagePath",
            "SourcePath",
            "State"
        };
        if (props.Length != 10 || props.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != 10 || props.Any(p => !names.Contains(p.Name, StringComparer.Ordinal)))
            throw new ArgumentException("Manifest fields are invalid.");
        string S(string name) => root.GetProperty(name).GetString();
        if (!root.GetProperty("SchemaVersion").TryGetInt64(out long version) || version != 1 || S("RunId") != run || S("Producer") != producer || !Regex.IsMatch(S("Nonce") ?? "", @"^[0-9A-F]{64}$") || S("State") != "Reserved" || !root.GetProperty("ExpectedByteLength").TryGetInt64(out long length) || length < 1 || length > 6 * 1024 * 1024 || !Regex.IsMatch(S("ExpectedSha256") ?? "", @"^[0-9A-F]{64}$") || S("MediaRoot") != roots.Media)
            throw new ArgumentException("Manifest identity is invalid.");
        var directory = System.IO.Path.Combine(roots.Test, "image-gen", run + "-" + S("Nonce"));
        var stage = System.IO.Path.Combine(directory, producer + ".stage.png");
        var source = System.IO.Path.Combine(directory, producer + ".png");
        if (S("StagePath") != stage || S("SourcePath") != source)
            throw new ArgumentException("Manifest paths are invalid.");
        return new MediaOwnedCase
        {
            Path = path,
            Directory = directory,
            Stage = stage,
            Source = source,
            RunId = run,
            Producer = producer,
            Nonce = S("Nonce"),
            ExpectedByteLength = length,
            ExpectedSha256 = S("ExpectedSha256"),
            MediaRoot = roots.Media
        };
    }

    internal static object Materialize(MediaOwnedRoots roots, string producer, string run, byte[] bytes, Func<string, object> inspect, Action<string, object> checkpoint = null)
    {
        Identity(producer, run);
        if (bytes == null || bytes.Length < 1 || bytes.Length > 6 * 1024 * 1024)
            throw new ArgumentException("Invalid generated byte count.");
        string sha = Convert.ToHexString(SHA256.HashData(bytes));
        using var mutex = roots.Mutex(run, producer);
        bool acquired = false;
        try
        {
            acquired = Enter(mutex);
            if (!acquired)
                throw new InvalidOperationException("Image case is owned by a live worker.");
            var manifest = roots.Manifest(run, producer);
            if (File.Exists(manifest) || Directory.Exists(manifest))
                throw new IOException("Case manifest already exists.");
            var parent = System.IO.Path.Combine(roots.Test, "image-gen");
            ReserveDirectory(parent, true);
            MediaOwnershipContext.AssertLocal(parent);
            checkpoint?.Invoke("AfterParent", null);
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var directory = System.IO.Path.Combine(parent, run + "-" + nonce);
            ReserveDirectory(directory, false);
            MediaOwnershipContext.AssertLocal(directory);
            if (Directory.EnumerateFileSystemEntries(directory).Any())
                throw new IOException("New nonce directory was not empty.");
            var ownedCase = new MediaOwnedCase
            {
                Path = manifest,
                Directory = directory,
                Stage = System.IO.Path.Combine(directory, producer + ".stage.png"),
                Source = System.IO.Path.Combine(directory, producer + ".png"),
                RunId = run,
                Producer = producer,
                Nonce = nonce,
                ExpectedByteLength = bytes.LongLength,
                ExpectedSha256 = sha,
                MediaRoot = roots.Media
            };
            if (File.Exists(ownedCase.Stage) || File.Exists(ownedCase.Source))
                throw new IOException("Media path collision.");
            checkpoint?.Invoke("AfterDirectory", ownedCase);
            var body = D("SchemaVersion", 1, "RunId", run, "Producer", producer, "Nonce", nonce, "MediaRoot", roots.Media, "ExpectedByteLength", bytes.LongLength, "ExpectedSha256", sha, "StagePath", ownedCase.Stage, "SourcePath", ownedCase.Source, "State", "Reserved");
            var payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body));
            using (var stream = new FileStream(manifest, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(payload);
                stream.Flush(true);
            }

            var verified = Read(roots, producer, run);
            if (verified.Nonce != nonce || verified.ExpectedByteLength != bytes.LongLength || verified.ExpectedSha256 != sha)
                throw new IOException("Manifest readback differs.");
            checkpoint?.Invoke("AfterManifest", ownedCase);
            using (var stream = new FileStream(ownedCase.Stage, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                checkpoint?.Invoke("AfterStageCreate", ownedCase);
                int first = Math.Min(bytes.Length, Math.Max(1, Convert.ToInt32(bytes.Length / 2.0)));
                stream.Write(bytes, 0, first);
                stream.Flush(true);
                checkpoint?.Invoke("AfterPartialStage", ownedCase);
                if (first < bytes.Length)
                    stream.Write(bytes, first, bytes.Length - first);
                stream.Flush(true);
            }

            VerifyInspection(inspect(ownedCase.Stage), bytes.LongLength, sha, "Stage");
            if (File.Exists(ownedCase.Source))
                throw new IOException("Source collision after reservation.");
            File.Move(ownedCase.Stage, ownedCase.Source, false);
            checkpoint?.Invoke("AfterSourceMove", ownedCase);
            VerifyInspection(inspect(ownedCase.Source), bytes.LongLength, sha, "Source");
            return ownedCase.Result();
        }
        finally
        {
            if (acquired)
                mutex.ReleaseMutex();
        }
    }

    static void VerifyInspection(object actual, long length, string sha, string label)
    {
        if (actual == null || Convert.ToInt64(Get(actual, "ByteLength")) != length || Text(Get(actual, "Sha256")) != sha)
            throw new IOException(label + " full-decode inspection differs from manifest.");
    }

    internal static object Finalize(MediaOwnedRoots roots, string producer, string run, Func<string, string, bool> localMedia)
    {
        Identity(producer, run);
        using var mutex = roots.Mutex(run, producer);
        bool acquired = false;
        try
        {
            acquired = Enter(mutex);
            if (!acquired)
                throw new InvalidOperationException("Image case is owned by a live worker.");
            var ownedCase = Read(roots, producer, run);
            if (!Directory.Exists(ownedCase.Directory))
            {
                if (File.Exists(ownedCase.Directory))
                    throw new IOException("Nonce directory was replaced by a file.");
                return Finished(ownedCase);
            }

            MediaOwnershipContext.AssertLocal(ownedCase.Directory);
            foreach (var entry in Directory.EnumerateFileSystemEntries(ownedCase.Directory))
            {
                MediaOwnershipContext.AssertLocal(entry);
                if (entry != ownedCase.Stage && entry != ownedCase.Source)
                    throw new IOException("Unexpected nonce-directory child.");
            }

            bool stage = File.Exists(ownedCase.Stage), source = File.Exists(ownedCase.Source);
            if (stage && source)
                throw new IOException("Both stage and source exist.");
            if (source)
            {
                var bytes = File.ReadAllBytes(ownedCase.Source);
                if (bytes.LongLength != ownedCase.ExpectedByteLength || Convert.ToHexString(SHA256.HashData(bytes)) != ownedCase.ExpectedSha256)
                    throw new IOException("Source bytes differ from immutable manifest.");
            }

            var target = stage ? ownedCase.Stage : source ? ownedCase.Source : null;
            if (target != null)
            {
                var resource = $"image-gen/{run}-{ownedCase.Nonce}/{System.IO.Path.GetFileName(target)}";
                if (System.IO.Path.GetFullPath(System.IO.Path.Combine(roots.Test, resource.Replace('/', System.IO.Path.DirectorySeparatorChar))) != target)
                    throw new IOException("LocalMedia resource is not the manifest path.");
                bool deleted = localMedia("Delete", resource), exists = localMedia("Exists", resource);
                if (!deleted || exists || File.Exists(target))
                    throw new IOException("LocalMedia cleanup did not prove absence.");
            }

            if (Directory.EnumerateFileSystemEntries(ownedCase.Directory).Any())
                throw new IOException("Nonce directory is not empty.");
            Directory.Delete(ownedCase.Directory);
            return Finished(ownedCase);
        }
        finally
        {
            if (acquired)
                mutex.ReleaseMutex();
        }
    }
}
