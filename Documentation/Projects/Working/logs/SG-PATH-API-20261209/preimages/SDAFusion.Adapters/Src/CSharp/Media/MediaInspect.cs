using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using SignalGraph;
using V = SignalGraph.ValueData;
using static SDAFusion.Adapters.Media.MediaValues;

namespace SDAFusion.Adapters.Media;
public sealed partial class MediaOperations
{
    static int Limit(object trusted, string name, int max)
    {
        var value = Get(trusted, name);
        if (value is not int && value is not long)
            throw new ArgumentException("Trusted adapter " + name + " must be a bounded positive integer.");
        long n = Convert.ToInt64(value);
        if (n < 1 || n > max)
            throw new ArgumentException("Trusted adapter " + name + " must be a bounded positive integer.");
        return (int)n;
    }

    public Signal Inspect(Signal conduction, Signal item, object plan, object trusted)
    {
        var operationSignal = SignalGraph.Signal.Start("Invoke-InspectImage", conduction);
        try
        {
            int maxBytes = Limit(trusted, "InspectMaxInputBytes", 8388608), maxPixels = Limit(trusted, "InspectMaxDecodedPixels", 4194304), maxSamples = Limit(trusted, "InspectMaxSamples", 64), timeout = Limit(trusted, "InspectTimeoutMilliseconds", 5000);
            if (!Paths.TryMember(plan, "Config", out var configuration))
                throw new ArgumentException("Inspect Config is required.");
            var input = Get(configuration, "InputFullPath");
            if (input is not string path || string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("Inspect Config.InputFullPath must be a nonempty String.");
            bool decode = false;
            if (Paths.TryMember(configuration, "DecodePixels", out var flag))
            {
                if (flag is not bool)
                    throw new ArgumentException("Inspect Config.DecodePixels must be a native Boolean.");
                decode = (bool)flag;
            }

            var points = Array.Empty<object>();
            if (Paths.TryMember(configuration, "SamplePoints", out var pointValue))
            {
                if (pointValue is not Array samplePointArray)
                    throw new ArgumentException("Inspect Config.SamplePoints must be an array.");
                points = samplePointArray.Cast<object>().ToArray();
            }

            if (points.Length > maxSamples)
                throw new ArgumentException("Inspect sample count exceeds the trusted limit.");
            if (!decode && points.Length > 0)
                throw new ArgumentException("Inspect SamplePoints requires DecodePixels=true.");
            MediaImageStage.Local(path);
            path = Path.GetFullPath(path);
            if (!File.Exists(path))
                throw new FileNotFoundException("Inspect input file does not exist.");
            var first = new FileInfo(path);
            long length = first.Length;
            var write = first.LastWriteTimeUtc;
            if (length > maxBytes)
                throw new ArgumentException("Inspect input exceeds the trusted byte limit.");
            byte[] bytes;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length != length)
                    throw new IOException("Inspect input changed before read.");
                bytes = new byte[checked((int)length)];
                stream.ReadExactly(bytes);
            }

            var digest = Convert.ToHexString(SHA256.HashData(bytes));
            var result = D("Path", path, "ByteLength", bytes.LongLength, "Sha256", digest);
            if (decode)
            {
                string ext = Path.GetExtension(path).ToLowerInvariant(), codec = ext == ".png" && bytes.Length >= 8 && Convert.ToHexString(bytes.AsSpan(0, 8)) == "89504E470D0A1A0A" ? "PNG:-" : ext == ".gif" && bytes.Length >= 6 && new[]
                {
                    "GIF87a",
                    "GIF89a"
                }.Contains(Encoding.ASCII.GetString(bytes, 0, 6)) ? "GIF:-" : throw new ArgumentException("Inspect decode supports only signature-verified PNG/GIF raster files.");
                var common = new[]
                {
                    "-limit",
                    "width",
                    "4096",
                    "-limit",
                    "height",
                    "4096",
                    "-limit",
                    "memory",
                    "64MiB",
                    "-limit",
                    "map",
                    "64MiB",
                    "-limit",
                    "disk",
                    "0",
                    "-limit",
                    "time",
                    "5"
                };
                var timer = Stopwatch.StartNew();
                var identified = Run(conduction, item, new[] { "identify" }.Concat(common).Concat(new[] { "-ping", "-format", "%w,%h,%n\n", codec }).ToArray(), timeout, 4096, bytes);
                if (Int(Get(identified, "ExitCode")) != 0)
                    throw new IOException("ImageMagick identify exited " + Get(identified, "ExitCode"));
                var lines = Regex.Split(Encoding.UTF8.GetString(Bytes(identified, "StandardOutputBytes")), "\\r?\\n").Where(s => s != "").ToArray();
                if (lines.Length != 1)
                    throw new ArgumentException("Inspect requires exactly one valid image frame.");
                var dimensions = Regex.Match(lines[0], @"^(\d+),(\d+),(\d+)$");
                if (!dimensions.Success)
                    throw new ArgumentException("Inspect requires valid image dimensions.");
                int width = int.Parse(dimensions.Groups[1].Value), height = int.Parse(dimensions.Groups[2].Value), frames = int.Parse(dimensions.Groups[3].Value);
                if (frames != 1 || width < 1 || height < 1 || (long)width * height > maxPixels)
                    throw new ArgumentException("Inspect image frame or dimensions exceed the supported bound.");
                int expected = checked(width * height * 4);
                foreach (var point in points)
                {
                    var xValue = Get(point, "X");
                    var yValue = Get(point, "Y");
                    if ((xValue is not int && xValue is not long) || (yValue is not int && yValue is not long) || Convert.ToInt64(xValue) < 0 || Convert.ToInt64(yValue) < 0 || Convert.ToInt64(xValue) >= width || Convert.ToInt64(yValue) >= height)
                        throw new ArgumentException("Inspect sample coordinates must be native in-bounds integers.");
                }

                int remaining = timeout - checked((int)timer.ElapsedMilliseconds);
                if (remaining <= 0)
                    throw new TimeoutException("Inspect decode deadline elapsed.");
                var decoded = Run(conduction, item, common.Concat(new[] { codec, "-colorspace", "sRGB", "-alpha", "on", "-depth", "8", "RGBA:-" }).ToArray(), remaining, expected, bytes);
                if (Int(Get(decoded, "ExitCode")) != 0)
                    throw new IOException("ImageMagick decode exited " + Get(decoded, "ExitCode"));
                var rgba = Bytes(decoded, "StandardOutputBytes");
                timer.Stop();
                if (rgba.Length != expected)
                    throw new ArgumentException("Inspect decoded RGBA byte count did not match dimensions.");
                var samples = points.Select(point =>
                {
                    int x = Int(Get(point, "X")), y = Int(Get(point, "Y")), offset = (y * width + x) * 4;
                    return D("X", x, "Y", y, "R", (int)rgba[offset], "G", (int)rgba[offset + 1], "B", (int)rgba[offset + 2], "A", (int)rgba[offset + 3]);
                }).ToArray();
                var after = new FileInfo(path);
                if (after.Length != length || after.LastWriteTimeUtc != write)
                    throw new IOException("Inspect input changed during decode.");
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (stream.Length != length || stream.Length > maxBytes)
                        throw new IOException("Inspect input length changed before verification hash.");
                    if (Convert.ToHexString(SHA256.HashData(stream)) != digest)
                        throw new IOException("Inspect input bytes changed during decode.");
                }

                result.Add("Width", width);
                result.Add("Height", height);
                result.Add("PixelFormat", "sRGBA8");
                result.Add("Samples", samples);
            }

            operationSignal.SetResult(result);
        }
        catch (Exception error)
        {
            Failed(operationSignal, "Inspect failed", error);
        }

        return operationSignal;
    }
}
