using System;
using System.IO;
using System.Linq;
using System.Xml;
using SignalGraph;
using V = SignalGraph.ValueData;

namespace SovereignTrust.Adapters.Storage;
public sealed class LocalFileSystemAdapter
{
    public object Jacket { get; private set; }

    public Signal Construct(object configuration)
    {
        var signal = Signal.Start("Construct-LocalFileSystem");
        try
        {
            Jacket = StorageResourceRoutes.Normalize(configuration, "LocalFileSystem");
        }
        catch (Exception error)
        {
            signal.LogMessage("Critical", "Error constructing LocalFileSystem: " + error.Message);
        }

        return signal;
    }

    public static string GetVirtualFilePath(string folder, string fileName)
    {
        var path = folder.Replace('\\', '/');
        if (!string.IsNullOrWhiteSpace(path))
        {
            path = path.Trim('/') + '/';
        }

        return path + fileName;
    }

    public Signal ReadObjectAsJson(string folder, string fileName) => Read(folder, fileName, false);
    public Signal ReadObjectAsXml(string folder, string fileName) => Read(folder, fileName, true);

    Signal Read(string folder, string name, bool xml)
    {
        var path = GetVirtualFilePath(folder, name);
        var signal = Signal.Start((xml ? "Get-XmlFromFile:" : "Get-JsonFromFile:") + path);
        try
        {
            if (!File.Exists(path))
            {
                return signal.LogMessage("Critical", "File not found: " + path);
            }

            var text = File.ReadAllText(path);
            if (xml)
            {
                var document = new XmlDocument();
                document.LoadXml(text);
                signal.SetResult(document);
            }
            else
            {
                // ConvertFrom-Json writes the outer array to the pipeline; assignment
                // collects zero/one/multiple outputs without flattening nested arrays.
                var value = V.Parse(text);
                if (value is object[] array)
                {
                    if (array.Length == 0)
                    {
                        value = null;
                    }
                    else if (array.Length == 1)
                    {
                        value = array[0];
                    }
                    else
                    {
                        value = array;
                    }
                }

                signal.SetResult(value);
            }
        }
        catch (Exception error)
        {
            signal.LogMessage("Critical", "Error loading file: " + error.Message);
        }

        return signal;
    }

    public Signal DeleteFile(string folder, string name)
    {
        var path = GetVirtualFilePath(folder, name);
        var signal = Signal.Start("Remove-FileFromFileSystem:" + path);
        try
        {
            if (File.Exists(path))
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                }

                File.Delete(path);
                signal.LogMessage("Information", "File deleted: " + path);
            }
            else if (Directory.Exists(path))
            {
                // Source Remove-Item -Force admits an empty directory. Never recurse.
                Directory.Delete(path, false);
                signal.LogMessage("Information", "File deleted: " + path);
            }
            else
            {
                signal.LogMessage("Warning", "File to delete not found: " + path);
            }
        }
        catch (Exception error)
        {
            signal.LogMessage("Critical", "Error deleting file: " + error.Message);
        }

        return signal;
    }

    public Signal ListDirectoryObjects(string folder)
    {
        var signal = Signal.Start("Get-FileListFromDirectory:" + folder);
        try
        {
            var paths = ResolvePaths(folder);
            if (paths.Length == 0)
            {
                return signal.LogMessage("Critical", "Folder not found: " + folder);
            }

            var entries = paths.SelectMany(path => Directory.Exists(path) ? Directory.GetFileSystemEntries(path) : new[] { path });
            var names = entries.Where(path => (File.GetAttributes(path) & FileAttributes.Hidden) == 0)
                .OrderBy(path => Directory.Exists(path) ? 0 : 1)
                .ThenBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .Select(Path.GetFileName).ToArray();
            // Original pipeline is null for zero, scalar for one, array for multiple entries.
            signal.SetResult(names.Length == 0 ? null : names.Length == 1 ? names[0] : names.Cast<object>().ToArray());
        }
        catch (Exception error)
        {
            signal.LogMessage("Critical", "Error listing directory contents: " + error.Message);
        }

        return signal;
    }

    static string[] ResolvePaths(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var root = Path.GetPathRoot(fullPath);
        var currentPaths = new[] { root };
        foreach (var segment in fullPath[root.Length..].Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
        {
            var hasWildcard = segment.IndexOfAny(new[] { '*', '?', '[', '`' }) >= 0;
            currentPaths = currentPaths.Where(Directory.Exists).SelectMany(parent => hasWildcard
                ? Directory.GetFileSystemEntries(parent).Where(entry => StorageValues.MatchesWildcard(Path.GetFileName(entry), segment))
                : new[] { Path.Combine(parent, segment) }.Where(entry => Directory.Exists(entry) || File.Exists(entry))).ToArray();
        }

        return currentPaths;
    }
}
