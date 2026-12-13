using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace SDAFusion.Adapters.Media;
internal sealed class MediaImageStage
{
    public string Final, Directory, Stage, Backup, OriginalHash;
    public bool OriginalExists;
    internal static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    internal static void Local(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith("\\\\", StringComparison.Ordinal) || new DriveInfo(Path.GetPathRoot(path)).DriveType == DriveType.Network)
            throw new ArgumentException("An absolute local file path is required.");
    }

    public MediaImageStage(string output)
    {
        Local(output);
        if (string.IsNullOrWhiteSpace(Path.GetExtension(output)))
            throw new ArgumentException("Output requires a filename with an extension.");
        Final = Path.GetFullPath(output);
        OriginalExists = File.Exists(Final);
        OriginalHash = OriginalExists ? Hash(Final) : null;
        var name = Path.GetFileName(Final);
        Directory = Path.Combine(Path.GetDirectoryName(Final), "." + name + "." + Guid.NewGuid().ToString("N") + ".stage");
        if (System.IO.Directory.Exists(Directory) || File.Exists(Directory))
            throw new IOException("Stage collision");
        System.IO.Directory.CreateDirectory(Directory);
        Stage = Path.Combine(Directory, name);
        Backup = Path.Combine(Directory, name + ".backup");
        if (OriginalExists)
        {
            var a = Path.Combine(Directory, "replace-probe-a");
            var b = Path.Combine(Directory, "replace-probe-b");
            var backup = Path.Combine(Directory, "replace-probe-backup");
            try
            {
                File.WriteAllBytes(a, new byte[] { 1 });
                File.WriteAllBytes(b, new byte[] { 2 });
                File.Replace(b, a, backup);
                if (File.ReadAllBytes(a)[0] != 2 || File.ReadAllBytes(backup)[0] != 1)
                    throw new IOException("File.Replace probe failed");
            }
            catch
            {
                foreach (var p in new[]
                {
                    a,
                    b,
                    backup
                })
                    if (File.Exists(p))
                        File.Delete(p);
                if (!System.IO.Directory.EnumerateFileSystemEntries(Directory).Any())
                    System.IO.Directory.Delete(Directory);
                throw;
            }
            finally
            {
                foreach (var p in new[]
                {
                    a,
                    b,
                    backup
                })
                    if (File.Exists(p))
                        File.Delete(p);
            }
        }
    }

    public void Complete(bool promote)
    {
        if (promote)
        {
            if (!File.Exists(Stage))
                throw new IOException("Child did not create a regular stage output.");
            var staged = Hash(Stage);
            if (OriginalExists)
            {
                if (!File.Exists(Final) || Hash(Final) != OriginalHash)
                    throw new IOException("Final target changed before replacement; stage retained.");
                try
                {
                    File.Replace(Stage, Final, Backup);
                }
                catch
                {
                    if (!File.Exists(Final) || Hash(Final) != OriginalHash)
                        throw new IOException("Replacement state uncertain; stage retained.");
                    if (File.Exists(Backup))
                        throw new IOException("Replacement backup state uncertain; stage retained.");
                    Complete(false);
                    throw;
                }

                if (!File.Exists(Backup) || Hash(Backup) != OriginalHash)
                    throw new IOException("Replacement backup differs; stage retained.");
            }
            else
            {
                try
                {
                    File.Move(Stage, Final);
                }
                catch
                {
                    if (File.Exists(Final) && File.Exists(Stage))
                    {
                        var competing = Hash(Final);
                        Complete(false);
                        throw new IOException("Final target collision; final SHA256 " + competing + ", staged SHA256 " + staged);
                    }

                    throw;
                }
            }

            if (!File.Exists(Final) || Hash(Final) != staged)
                throw new IOException("Promoted output verification failed; stage retained.");
        }

        foreach (var p in new[]
        {
            Stage,
            Backup
        })
            if (File.Exists(p))
                File.Delete(p);
        if (System.IO.Directory.EnumerateFileSystemEntries(Directory).Any())
            throw new IOException("Stage directory contains unexpected children.");
        System.IO.Directory.Delete(Directory);
    }

    public string Evidence() => string.Join("; ", new[] { ("Final", Final), ("Stage", Stage), ("Backup", Backup), ("Directory", Directory) }.Select(p => p.Item1 + "=" + (p.Item2.Length <= 4096 ? p.Item2 : p.Item2[..2048] + "..." + p.Item2[^2048..]) + " [" + (File.Exists(p.Item2) ? "file:length=" + new FileInfo(p.Item2).Length + ":sha256=" + Hash(p.Item2) : System.IO.Directory.Exists(p.Item2) ? "directory:present" : "missing") + "]"));
}
