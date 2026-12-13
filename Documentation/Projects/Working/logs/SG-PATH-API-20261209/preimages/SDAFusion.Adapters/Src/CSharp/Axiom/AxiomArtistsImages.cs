using System;
using System.IO;
using System.Text;
using System.Security.Cryptography;
using SDAFusion.Adapters.Domain;

namespace SDAFusion.Adapters.Axiom;
public sealed partial class AxiomArtistsAdapter
{
    object Tool(params string[] args)
    {
        var processSignal = process.Invoke("Condenser.Process", "Run", null, D.Map("Config", D.Map("Executable", "C:/Program Files/ImageMagick-7.1.1-Q16-HDRI/magick.exe", "Arguments", args, "TimeoutMilliseconds", 30000, "MaximumOutputBytes", 1048576, "MaximumErrorBytes", 65536)), null);
        if (processSignal == null || processSignal.Failure() || !processSignal.HasResult())
            throw new InvalidOperationException("Image process failed.");
        var result = processSignal.GetResult();
        D.Need(D.Integer(D.Get(result, "ExitCode")) == 0, "Image process exit nonzero.");
        return result;
    }

    object ImageInfo(string path)
    {
        D.Need(File.Exists(path), "Image missing.");
        try
        {
            Tool("-regard-warnings", path, "null:");
        }
        catch
        {
            throw new InvalidOperationException("Full image decoder failed.");
        }

        string text;
        try
        {
            text = Encoding.UTF8.GetString((byte[])D.Get(Tool("identify", "-format", "%m %w %h", path), "StandardOutputBytes"));
        }
        catch
        {
            throw new InvalidOperationException("Expected actual JPEG 1024x1024.");
        }

        var parts = text.Split(' ');
        D.Need(parts.Length == 3 && parts[0] == "JPEG" && parts[1] == "1024" && parts[2] == "1024", "Expected actual JPEG 1024x1024.");
        return D.Map("Path", path, "SHA256", Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant(), "Width", 1024, "Height", 1024, "MIME", "image/jpeg");
    }

    object DecodeJpeg(object input, object roots)
    {
        var work = D.Copy(D.Get(input, "Work"));
        var response = D.ReadValue(D.Get(input, "Response")) ?? D.Get(work, "ImageResponse");
        var data = D.Items(D.Get(response, "data"));
        D.Need(data.Length == 1 && D.Get(data[0], "b64_json") is string, "Exactly one inline image required.");
        var bytes = Convert.FromBase64String(D.Str(data[0], "b64_json"));
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        Directory.CreateDirectory(D.Str(roots, "Staging"));
        var source = SafePath(roots, "Staging", "." + D.Str(work, "Context.Stem") + "." + hash.Substring(0, 12) + ".source");
        if (!File.Exists(source))
        {
            using var stream = new FileStream(source, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(bytes);
        }
        else
            D.Need(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source))).ToLowerInvariant() == hash, "Stage source collision.");
        var stage = SafePath(roots, "Staging", "." + D.Str(work, "Context.Stem") + "." + hash.Substring(0, 12) + ".stage.jpg");
        if (!File.Exists(stage))
        {
            var temp = SafePath(roots, "Staging", "." + Guid.NewGuid().ToString("N") + ".jpg");
            try
            {
                Tool(source, "-quality", "90", temp);
            }
            catch
            {
                throw new InvalidOperationException("JPEG conversion failed.");
            }

            ImageInfo(temp);
            File.Move(temp, stage, false);
        }

        D.Set(work, "StageImage", ImageInfo(stage));
        D.Set(work, "ImageResponse", response);
        D.Set(D.Get(work, "State"), "ImageStatus", "ResponseStored");
        D.Set(work, "NeedImage", false);
        D.Set(work, "NeedSave", true);
        return work;
    }

    object InspectSavedImage(object input, object roots)
    {
        var work = D.Copy(D.Get(input, "Work"));
        var info = ImageInfo(SafePath(roots, "Media", D.Str(work, "Context.FileName")));
        if (D.Get(work, "StageImage") != null)
            D.Need(D.Str(info, "SHA256") == D.Str(work, "StageImage.SHA256"), "Native Media copy hash mismatch.");
        D.Set(work, "Image", info);
        D.Set(D.Get(work, "State"), "Image", info);
        D.Set(D.Get(work, "State"), "ImageStatus", "SavedValidated");
        D.Set(work, "Complete", true);
        D.Set(work, "NeedSave", false);
        var record = Array.Find(D.Items(D.Get(work, "Artifacts.Artifacts")), x => D.Str(x, "Name") == D.Str(work, "Context.Category"));
        D.Set(D.Get(record, "Meta.Axiom"), "ImageStatus", "SavedValidated");
        D.Set(D.Get(record, "Meta.Axiom"), "Image", info);
        return work;
    }
}
