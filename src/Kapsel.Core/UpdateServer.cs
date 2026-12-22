using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

namespace Kapsel.Core;

/// <summary>Read-only origin for a local HTTPS reverse proxy. No upload, browsing or executable routes.</summary>
public static class UpdateServer
{
    public static async Task RunAsync(string root, int port, Action<string> started, CancellationToken token)
    {
        var site = new DirectoryInfo(Path.GetFullPath(root));
        if (!site.Exists || site.LinkTarget != null || site.Parent == null) throw new InvalidDataException("请选择独立的更新站点目录。");
        if (port is < 1024 or > 65535) throw new ArgumentException("端口范围为 1024–65535。");
        var prefix = $"http://127.0.0.1:{port}/";
        using var server = new HttpListener();
        server.Prefixes.Add(prefix);
        server.Start();
        started(prefix);
        var workers = new List<Task>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (workers.Count == 16) await Task.WhenAny(workers).WaitAsync(token);
                workers.RemoveAll(job => job.IsCompletedSuccessfully);
                foreach (var failed in workers.Where(job => job.IsFaulted)) await failed;
                var request = await server.GetContextAsync().WaitAsync(token);
                workers.Add(Respond(request, site.FullName, token));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { server.Stop(); await Task.WhenAll(workers); }
    }

    internal static (long Start, long Count)? ByteRange(string? header, long length)
    {
        if (header == null) return (0, length);
        if (!RangeHeaderValue.TryParse(header, out var parsed) || parsed.Unit != "bytes" || parsed.Ranges.Count != 1) return null;
        var item = parsed.Ranges.First();
        var start = item.From ?? Math.Max(0, length - item.To!.Value);
        var end = item.From == null ? length - 1 : Math.Min(item.To ?? length - 1, length - 1);
        return start <= end ? (start, end - start + 1) : null;
    }

    static async Task Respond(HttpListenerContext context, string root, CancellationToken token)
    {
        var req = context.Request;
        var res = context.Response;
        try
        {
            if (req.HttpMethod is not ("GET" or "HEAD")) { res.StatusCode = 405; res.Headers["Allow"] = "GET, HEAD"; return; }
            var path = req.RawUrl ?? "";
            if (!path.StartsWith('/') || path.Contains('?') || path.Contains('#')) { res.StatusCode = 404; return; }
            var name = UpdateChannel.RelativePath(path);
            var feed = name.EndsWith(".appinstaller", StringComparison.OrdinalIgnoreCase);
            if (!feed && !name.EndsWith(".msix", StringComparison.OrdinalIgnoreCase)) { res.StatusCode = 404; return; }
            var file = Planning.Resolve(root, name);
            if (!File.Exists(file)) { res.StatusCode = 404; return; }
            await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536, true);
            var size = input.Length;
            var etag = $"\"{size:x}-{File.GetLastWriteTimeUtc(input.SafeFileHandle).Ticks:x}\"";
            res.ContentType = feed ? UpdateChannel.FeedMime : UpdateChannel.PackageMime;
            res.Headers["Accept-Ranges"] = "bytes";
            res.Headers["Cache-Control"] = feed ? "no-cache, must-revalidate" : "public, max-age=31536000, immutable";
            res.Headers["X-Content-Type-Options"] = "nosniff";
            res.Headers["ETag"] = etag;
            if (req.Headers["If-None-Match"] == etag) { res.StatusCode = 304; return; }
            var range = req.Headers["If-Range"] is { } tag && tag != etag ? null : req.Headers["Range"];
            if (ByteRange(range, size) is not { } span)
            {
                res.StatusCode = 416;
                res.Headers["Content-Range"] = "bytes */" + size.ToString(CultureInfo.InvariantCulture);
                return;
            }
            if (range != null)
            {
                res.StatusCode = 206;
                res.Headers["Content-Range"] = FormattableString.Invariant($"bytes {span.Start}-{span.Start + span.Count - 1}/{size}");
            }
            res.ContentLength64 = span.Count;
            if (req.HttpMethod == "HEAD") return;
            input.Position = span.Start;
            var remaining = span.Count;
            var buffer = new byte[65536];
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(10));
            while (remaining > 0)
            {
                var count = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), deadline.Token);
                if (count == 0) throw new EndOfStreamException();
                await res.OutputStream.WriteAsync(buffer.AsMemory(0, count), deadline.Token);
                remaining -= count;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or UnauthorizedAccessException or FileNotFoundException)
        { res.StatusCode = 404; }
        catch (Exception ex) when (ex is IOException or HttpListenerException or OperationCanceledException or ObjectDisposedException)
        { res.Abort(); }
        finally { res.Close(); }
    }
}
