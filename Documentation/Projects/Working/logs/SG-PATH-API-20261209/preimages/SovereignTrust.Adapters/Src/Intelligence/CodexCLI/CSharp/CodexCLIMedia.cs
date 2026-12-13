using System.Linq;
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
namespace SovereignTrust.Adapters.Intelligence;

public static class CodexCLIPinnedImageDownload
{
    public static string LastTestSelectedAddress;
    public static string LastTestForwardedAddress;
    public static bool IsAllowedAddress(IPAddress ip)
    {
        var addressBytes = ip.GetAddressBytes();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.IPv6None) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast)
        {
            return false;
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return !ip.IsIPv4MappedToIPv6 && (addressBytes[0] & 0xfe) != 0xfc;
        }
        if (ip.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }
        return !(addressBytes[0] == 0 || addressBytes[0] == 10 || addressBytes[0] == 127 || addressBytes[0] >= 224 ||
          (addressBytes[0] == 169 && addressBytes[1] == 254) || (addressBytes[0] == 172 && addressBytes[1] >= 16 && addressBytes[1] <= 31) ||
          (addressBytes[0] == 192 && addressBytes[1] == 168) || (addressBytes[0] == 100 && addressBytes[1] >= 64 && addressBytes[1] <= 127) ||
          (addressBytes[0] == 192 && addressBytes[1] == 0) || (addressBytes[0] == 198 && (addressBytes[1] == 18 || addressBytes[1] == 19)));
    }
    public static byte[] Get(string url, string[] hosts, int maxBytes, int seconds, out string mime)
    {
        string localMime = null;
        var bytes = Download(url, hosts, maxBytes, seconds,
          (host, token) => Dns.GetHostAddressesAsync(host, token), ConnectSocket, null,
          value => localMime = value).GetAwaiter().GetResult();
        mime = localMime;
        return bytes;
    }
    // Private module fixture entry point. It does not change jacket or plan policy.
    public static byte[] GetForTest(string url, string[] hosts, int maxBytes, int seconds,
        IPAddress[] addresses, int localPort, string fixtureThumbprint, int dnsDelayMs, out string mime)
    {
        string localMime = null;
        LastTestSelectedAddress = null;
        LastTestForwardedAddress = null;
        var bytes = Download(url, hosts, maxBytes, seconds,
          async (host, token) => { await Task.Delay(dnsDelayMs, token); return addresses; },
          async (selected, token) =>
          {
              LastTestSelectedAddress = selected.ToString();
              var forwarded = new IPEndPoint(IPAddress.Loopback, localPort);
              var stream = await ConnectSocket(forwarded, token);
              LastTestForwardedAddress = forwarded.ToString();
              return stream;
          }, fixtureThumbprint, value => localMime = value).GetAwaiter().GetResult();
        mime = localMime;
        return bytes;
    }
    static async Task<Stream> ConnectSocket(IPEndPoint endpoint, CancellationToken token)
    {
        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(endpoint, token);
            return new NetworkStream(socket, true);
        }
        catch { socket.Dispose(); throw; }
    }
    static async Task<byte[]> Download(string url, string[] hosts, int maxBytes, int seconds,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        Func<IPEndPoint, CancellationToken, Task<Stream>> connect,
        string fixtureThumbprint, Action<string> setMime)
    {
        var uri = new Uri(url, UriKind.Absolute);
        if (uri.Scheme != "https" || uri.UserInfo.Length != 0 || uri.Port != 443 || (Array.IndexOf(hosts, "*") < 0 && Array.IndexOf(hosts, uri.Host) < 0))
        {
            throw new InvalidOperationException("Image URL is not allowed.");
        }
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        var token = deadline.Token;
        var addresses = await resolve(uri.DnsSafeHost, token).WaitAsync(token);
        if (addresses.Length == 0)
        {
            throw new InvalidOperationException("Image host has no address.");
        }
        foreach (var ip in addresses)
        {
            if (!IsAllowedAddress(ip))
            {
                throw new InvalidOperationException("Image host resolves to a disallowed address.");
            }
        }
        var selected = addresses[0];
        var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
        if (fixtureThumbprint != null)
        {
            handler.SslOptions.RemoteCertificateValidationCallback = (sender, cert, chain, errors) =>
              cert != null && (errors & SslPolicyErrors.RemoteCertificateNameMismatch) == 0 &&
              String.Equals(cert.GetCertHashString(), fixtureThumbprint, StringComparison.OrdinalIgnoreCase);
        }
        handler.ConnectCallback = async (context, cancellation) =>
        {
            return await connect(new IPEndPoint(selected, 443), cancellation);
        };
        using (handler)
        {
            using (var client = new HttpClient(handler))
            {
                client.Timeout = Timeout.InfiniteTimeSpan;
                using (var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token))
                {
                    if (response.StatusCode != HttpStatusCode.OK || (int)response.StatusCode >= 300)
                    {
                        throw new InvalidOperationException("Image download failed or redirected.");
                    }
                    var mime = response.Content.Headers.ContentType?.MediaType;
                    if (String.IsNullOrWhiteSpace(mime))
                    {
                        throw new InvalidOperationException("Image MIME is required.");
                    }
                    setMime(mime);
                    if (response.Content.Headers.ContentLength > maxBytes)
                    {
                        throw new InvalidOperationException("Image is too large.");
                    }
                    using (var source = await response.Content.ReadAsStreamAsync(token))
                    {
                        using (var target = new MemoryStream())
                        {
                            var buffer = new byte[8192];
                            int count;
                            while ((count = await source.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, maxBytes + 1 - (int)target.Length)), token)) > 0)
                            {
                                target.Write(buffer, 0, count);
                                if (target.Length > maxBytes)
                                {
                                    throw new InvalidOperationException("Image is too large.");
                                }
                            }
                            return target.ToArray();
                        }
                    }
                }
            }
        }
    }
}
public delegate byte[] CodexImageDownload(string url, string[] allowedHosts, int maxBytes, int seconds, out string mime);
internal static class CodexMedia
{
    internal static string Kind(byte[] bytes)
    {
        if (bytes.Length >= 8 && System.Convert.ToHexString(bytes.AsSpan(0, 8)) == "89504E470D0A1A0A")
        {
            return "png";
        }
        if (bytes.Length >= 3 && System.Convert.ToHexString(bytes.AsSpan(0, 3)) == "FFD8FF")
        {
            return "jpeg";
        }
        if (bytes.Length >= 6 && new[] { "GIF87a", "GIF89a" }.Contains(System.Text.Encoding.ASCII.GetString(bytes, 0, 6)))
        {
            return "gif";
        }
        if (bytes.Length >= 12 && System.Text.Encoding.ASCII.GetString(bytes, 0, 4) == "RIFF" && System.Text.Encoding.ASCII.GetString(bytes, 8, 4) == "WEBP")
        {
            return "webp";
        }
        throw new System.ArgumentException("Unsupported image signature.");
    }
    internal static string[] Resolve(object[] items, CodexRuntime runtime, string directory, CodexImageDownload download)
    {
        var files = new System.Collections.Generic.List<string>();
        foreach (var row in items)
        {
            if (!Iv.Object(row))
            {
                throw new System.ArgumentException("Prompt.Media entry is invalid.");
            }
            if (Iv.Keys(row).Any(n => !new[] { "MediaPath", "MediaUrl", "MediaType", "Detail" }.Contains(n, StringComparer.Ordinal)))
            {
                throw new System.ArgumentException("Unsupported Media member.");
            }
            var path = Iv.G(row, "MediaPath");
            var url = Iv.G(row, "MediaUrl");
            var type = Iv.G(row, "MediaType");
            var detail = Iv.G(row, "Detail");
            foreach (var value in new[] { path, url, type, detail })
            {
                if (value != null && value is not string)
                {
                    throw new System.ArgumentException("Prompt.Media values must be text.");
                }
            }
            if (type != null && Iv.T(type) != "" && Iv.T(type) != "image" || !string.IsNullOrWhiteSpace(Iv.T(detail)))
            {
                throw new System.ArgumentException("Unsupported media type or detail.");
            }
            if (string.IsNullOrWhiteSpace(Iv.T(path)) && string.IsNullOrWhiteSpace(Iv.T(url)))
            {
                continue;
            }
            if (!string.IsNullOrWhiteSpace(Iv.T(path)) && !string.IsNullOrWhiteSpace(Iv.T(url)))
            {
                throw new System.ArgumentException("Media requires one path or URL.");
            }
            if (files.Count >= runtime.Limits["MaxImages"])
            {
                throw new System.ArgumentException("Too many CodexCLI images.");
            }
            byte[] bytes;
            string mime = null;
            if (!string.IsNullOrWhiteSpace(Iv.T(path)))
            {
                string file = Iv.T(path);
                if (!System.IO.Path.IsPathFullyQualified(file) || !System.IO.File.Exists(file))
                {
                    throw new System.ArgumentException("Local media path is invalid.");
                }
                var canonical = System.IO.Path.GetFullPath(file);
                if (!runtime.Roots.Contains("*", StringComparer.Ordinal) && !runtime.Roots.Any(root => canonical.StartsWith(root.TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new System.ArgumentException("Local media path is outside allowed roots.");
                }
                var info = new System.IO.FileInfo(canonical);
                if ((info.Attributes & System.IO.FileAttributes.ReparsePoint) != 0)
                {
                    throw new System.ArgumentException("Local media links are unsupported.");
                }
                for (var cursor = info.Directory; cursor != null; cursor = cursor.Parent)
                {
                    if ((cursor.Attributes & System.IO.FileAttributes.ReparsePoint) != 0)
                    {
                        throw new System.ArgumentException("Local media links are unsupported.");
                    }
                }
                if (info.Length > runtime.Limits["MaxImageBytes"])
                {
                    throw new System.ArgumentException("Image is too large.");
                }
                bytes = System.IO.File.ReadAllBytes(canonical);
            }
            else
            {
                bytes = download(Iv.T(url), runtime.Hosts, runtime.Limits["MaxImageBytes"], runtime.Limits["MaxDownloadSeconds"], out mime);
            }
            if (bytes.Length > runtime.Limits["MaxImageBytes"])
            {
                throw new System.ArgumentException("Image is too large.");
            }
            var kind = Kind(bytes);
            if (!string.IsNullOrWhiteSpace(Iv.T(url)) && mime != "image/" + kind)
            {
                throw new System.ArgumentException("Image MIME and signature differ.");
            }
            var destination = System.IO.Path.Combine(directory, "image-" + files.Count + "." + kind);
            System.IO.File.WriteAllBytes(destination, bytes);
            files.Add(destination);
        }
        return files.ToArray();
    }
}