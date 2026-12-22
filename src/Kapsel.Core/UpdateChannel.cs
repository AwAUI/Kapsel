using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;

namespace Kapsel.Core;

public sealed record UpdateResult(string Target, string Status, string PackageVersion, string FeedVersion,
    string? PreviousVersion = null, long? Bytes = null, string? Sha256 = null, bool SignatureVerified = false, string? Directory = null);

/// <summary>A stable App Installer descriptor points at immutable versioned MSIX files.</summary>
public static class UpdateChannel
{
    internal const string FeedMime = "application/appinstaller", PackageMime = "application/msix";
    const long MaxPackageSize = 8L * 1024 * 1024 * 1024;
    const int MaxDescriptorSize = 1024 * 1024;
    static readonly XNamespace Ns = "http://schemas.microsoft.com/appx/appinstaller/2018";
    internal sealed record Descriptor(string Version, string PackageVersion, Uri Package, int Hours);

    static (UpdateFeed Feed, Identity Id) Settings(Target target)
    {
        if (target.Format != "msix" || target.AppInstaller is not { } feed || target.Identity is not { } id ||
            !Planning.ValidMsixName(id.Name) || !Planning.ValidMsixPublisher(id.Publisher) || !Planning.ValidMsixVersion(id.Version) ||
            !Planning.Https(feed.Uri) || !Planning.Https(feed.PackageUri) || new Uri(feed.Uri) == new Uri(feed.PackageUri) ||
            !Planning.Version4(feed.Version) || feed.OnLaunchHours is < 0 or > 255)
            throw new InvalidDataException("请为此 MSIX 目标配置有效的包身份和 App Installer HTTPS 更新地址。");
        return (feed, id);
    }

    internal static Descriptor Parse(Target t, Stream input)
    {
        var (feed, id) = Settings(t);
        var root = Builder.ReadPackageXml(input);
        var packages = root.Elements(Ns + "MainPackage").ToArray();
        if (root.Name != Ns + "AppInstaller" || (string?)root.Attribute("Uri") != feed.Uri || packages.Length != 1 ||
            root.Elements().Any(e => e.Name != Ns + "MainPackage" && e.Name != Ns + "UpdateSettings"))
            throw new InvalidDataException("更新描述文件的地址、类型或主包数量不正确。");
        var main = packages[0];
        if ((string?)main.Attribute("Name") != id.Name || (string?)main.Attribute("Publisher") != id.Publisher ||
            (string?)main.Attribute("ProcessorArchitecture") != t.Architecture)
            throw new InvalidDataException("更新源的包名称、证书主题或架构不匹配，不能覆盖该渠道。");
        var url = (string?)main.Attribute("Uri");
        var version = (string?)main.Attribute("Version");
        var descriptor = (string?)root.Attribute("Version");
        var checks = root.Elements(Ns + "UpdateSettings").SelectMany(e => e.Elements(Ns + "OnLaunch")).ToArray();
        if (!Planning.ValidMsixVersion(version) || !Planning.Version4(descriptor) || !Planning.Https(url) || checks.Length != 1 ||
            !int.TryParse((string?)checks[0].Attribute("HoursBetweenUpdateChecks"), out var hours) || hours is < 0 or > 255)
            throw new InvalidDataException("更新源中的版本、主包地址或检查间隔无效。");
        return new(descriptor!, version!, new Uri(url!), hours);
    }

    internal static string RelativePath(string path)
    {
        var segments = path.TrimStart('/').Split('/').Select(Uri.UnescapeDataString).ToArray();
        if (segments.Any(s => s.Length is 0 or > 180 || s.StartsWith('.') || s.EndsWith('.') || s != s.Trim() || Planning.IsReservedDevice(s) ||
            s.Any(c => !char.IsLetterOrDigit(c) && !"-_. ()".Contains(c))))
            throw new InvalidDataException("更新路径仅支持普通文件名和子目录，不支持路径跳转或保留字符。");
        return string.Join('/', segments);
    }
    static (string Package, string Feed) Paths(Target t, string root)
    {
        var (feed, _) = Settings(t);
        var app = new Uri(feed.Uri); var package = new Uri(feed.PackageUri);
        if (app.Authority != package.Authority || app.Query != "" || package.Query != "" ||
            !app.AbsolutePath.EndsWith(".appinstaller", StringComparison.OrdinalIgnoreCase) ||
            !package.AbsolutePath.EndsWith(".msix", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("发布到站点目录需要同源、无查询串且后缀为 .appinstaller 和 .msix 的两个 HTTPS 地址。");
        return (Planning.Resolve(root, RelativePath(package.AbsolutePath)), Planning.Resolve(root, RelativePath(app.AbsolutePath)));
    }

    static async Task<string> Hash(string path, CancellationToken token)
    {
        await using var input = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(input, token));
    }

    // Accept the exact delivery directory, or one unambiguous CI job output directory.
    static async Task<Artifact> CopyDelivery(Recipe r, Target t, string input, string stage, CancellationToken token)
    {
        if (!Planning.ValidName(r.Product.Name) || !Planning.IsId(r.Product.Version) || !Planning.IsId(t.SigningProfile ?? ""))
            throw new InvalidDataException("请检查产品名称、版本与签名别名。");
        var paths = Directory.EnumerateFiles(input, "manifest.json", new EnumerationOptions
        {
            RecurseSubdirectories = true, MaxRecursionDepth = 5, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
        }).Take(2).ToArray();
        if (paths.Length != 1 || new FileInfo(paths[0]).Length > MaxDescriptorSize) throw new InvalidDataException("请指定只包含一个交付清单的 MSIX 产物目录。");
        var manifest = JsonSerializer.Deserialize(await File.ReadAllBytesAsync(paths[0], token), CoreJson.Wire.PackageManifest);
        if (manifest == null || manifest.Target != t.Key || manifest.Product != r.Product.Name || manifest.Version != r.Product.Version ||
            manifest.SigningProfile != t.SigningProfile || manifest.Files is not { Count: 2 } || manifest.Links is { Count: > 0 })
            throw new InvalidDataException("MSIX 清单与当前方案不匹配。");
        var source = Path.GetDirectoryName(paths[0])!;
        var packageName = t.Filename(r);
        foreach (var name in new[] { packageName, t.AppInstallerName(r) })
        {
            var item = manifest.Files.FirstOrDefault(f => f?.Name == name);
            var from = Planning.Resolve(source, name); var to = Path.Combine(stage, name);
            if (item == null || item.Bytes < 1 || item.Bytes > (name == packageName ? MaxPackageSize : MaxDescriptorSize) || new FileInfo(from).Length != item.Bytes)
                throw new InvalidDataException("交付文件缺失或长度不符：" + name);
            await using (var src = File.OpenRead(from))
            await using (var dst = File.Open(to, FileMode.CreateNew, FileAccess.Write)) await src.CopyToAsync(dst, token);
            if (await Hash(to, token) != item.Sha256) throw new InvalidDataException("交付文件 SHA-256 不符：" + name);
        }
        Builder.CompleteMsix(t, r, Path.Combine(stage, packageName), received: true);
        return manifest.Files.Single(f => f.Name == packageName);
    }

    public static async Task<UpdateResult> PublishAsync(Recipe recipe, Target target, string input, string root, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("正式发布需要在 Windows 上使用 SignTool 验证签名。其他平台可执行 updates check 和 verify。");
        var destination = Path.GetFullPath(root);
        _ = Paths(target, destination);
        var site = new DirectoryInfo(destination);
        if (site.Parent == null || site.LinkTarget != null || Path.GetFullPath(input).Equals(site.FullName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请单独选择更新站点目录，不要使用驱动器根目录、链接或产物目录。");
        var stage = Directory.CreateTempSubdirectory("kapsel-release-");
        try
        {
            var item = await CopyDelivery(recipe, target, input, stage.FullName, token);
            await Builder.RunProcess(stage.FullName, "signtool", ["verify", "/pa", Path.Combine(stage.FullName, item.Name)], token, true);
            Directory.CreateDirectory(destination);
            var result = await CommitAsync(recipe, target, stage.FullName, destination, token);
            return result with { SignatureVerified = true };
        }
        finally { stage.Delete(true); }
    }

    // Commit only the validated snapshot. Once the descriptor changes, the new
    // package is already complete; existing clients can still fetch old URLs.
    internal static async Task<UpdateResult> CommitAsync(Recipe r, Target t, string stage, string root, CancellationToken token)
    {
        var (feed, id) = Settings(t);
        var (packagePath, feedPath) = Paths(t, root);
        var package = Path.Combine(stage, t.Filename(r));
        var descriptor = Path.Combine(stage, t.AppInstallerName(r));
        Builder.CompleteMsix(t, r, package, received: true);
        var hash = await Hash(package, token);
        using var gate = new FileStream(Planning.Resolve(root, ".kapsel-publish.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        string? previous = null;
        if (File.Exists(feedPath))
        {
            using var prior = File.OpenRead(feedPath);
            var old = Parse(t, prior);
            previous = old.PackageVersion;
            if (Version.Parse(id.Version) <= Version.Parse(previous) || Version.Parse(feed.Version) <= Version.Parse(old.Version))
            {
                if (old.Version == feed.Version && old.PackageVersion == id.Version && old.Package == new Uri(feed.PackageUri) &&
                    File.Exists(packagePath) && await Hash(packagePath, token) == hash && await Hash(feedPath, token) == await Hash(descriptor, token))
                    return new(t.Key, "unchanged", id.Version, feed.Version, previous, new FileInfo(package).Length, hash, Directory: root);
                throw new InvalidDataException("更新需要同时递增 MSIX 版本和描述文件版本，不能覆盖已发布版本或降级。");
            }
            if (old.Package == new Uri(feed.PackageUri)) throw new InvalidDataException("新版本需要独立的 MSIX 下载地址。");
        }
        async Task Place(string source, string path, bool replace)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await using (var src = File.OpenRead(source))
                await using (var dest = File.Open(temp, FileMode.CreateNew, FileAccess.Write)) await src.CopyToAsync(dest, token);
                token.ThrowIfCancellationRequested();
                File.Move(temp, path, replace);
            }
            finally { File.Delete(temp); }
        }
        if (!File.Exists(packagePath)) await Place(package, packagePath, false);
        else if (await Hash(packagePath, token) != hash) throw new InvalidDataException("MSIX 地址已被不同内容占用，不允许覆盖。");
        await Place(descriptor, feedPath, true);
        return new(t.Key, "published", id.Version, feed.Version, previous, new FileInfo(package).Length, hash, Directory: root);
    }

    public static async Task<UpdateResult> InspectAsync(Recipe r, Target t, bool verify, string? input, CancellationToken token)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(verify ? 300 : 20));
        try { return await InspectAsync(r, t, verify, input, client, timeout.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new IOException("更新源检查超时。"); }
    }

    internal static async Task<UpdateResult> InspectAsync(Recipe r, Target t, bool verify, string? input, HttpClient client, CancellationToken token)
    {
        var (feed, id) = Settings(t);
        if (!Planning.ValidName(r.Product.Name) || !Planning.IsId(r.Product.Version)) throw new InvalidDataException("产品名称或版本无效。");
        async Task<HttpResponseMessage> Fetch(HttpMethod method, string address, string mime, bool partial = false)
        {
            using var request = new HttpRequestMessage(method, address);
            if (partial) request.Headers.Range = new RangeHeaderValue(0, 3);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.StatusCode != (partial ? HttpStatusCode.PartialContent : HttpStatusCode.OK) ||
                !string.Equals(response.Content.Headers.ContentType?.MediaType, mime, StringComparison.OrdinalIgnoreCase))
            {
                response.Dispose();
                throw new InvalidDataException($"更新源 {method} 响应错误：HTTP {(int)response.StatusCode}，需要 {mime}" + (partial ? " 和 206 字节范围响应。" : "。"));
            }
            return response;
        }
        using var response = await Fetch(HttpMethod.Get, feed.Uri, FeedMime);
        await response.Content.LoadIntoBufferAsync(MaxDescriptorSize, token);
        var bytes = await response.Content.ReadAsByteArrayAsync(token);
        var remote = Parse(t, new MemoryStream(bytes));
        var cmp = Version.Parse(remote.PackageVersion).CompareTo(Version.Parse(id.Version));
        if (!verify) return new(t.Key, cmp > 0 ? "newer" : cmp < 0 ? "older" : "current", remote.PackageVersion, remote.Version);
        if (cmp != 0 || remote.Version != feed.Version || remote.Package != new Uri(feed.PackageUri) || remote.Hours != feed.OnLaunchHours)
            throw new InvalidDataException("线上主包地址、版本或更新策略与方案不一致。");
        // Never follow a URL supplied by the downloaded XML. Both URLs must have
        // been explicitly configured, and redirects are disabled in production.
        using var head = await Fetch(HttpMethod.Head, feed.PackageUri, PackageMime);
        var length = head.Content.Headers.ContentLength;
        if (length is null or < 4 or > MaxPackageSize) throw new InvalidDataException("MSIX 长度无效或超出 8 GiB 限制。");
        using var slice = await Fetch(HttpMethod.Get, feed.PackageUri, PackageMime, partial: true);
        if (slice.Content.Headers.ContentRange is not { From: 0, To: 3, Unit: "bytes" } range || range.Length != length ||
            slice.Content.Headers.ContentLength != 4) throw new InvalidDataException("服务未正确返回 MSIX 字节范围。");
        var header = await slice.Content.ReadAsByteArrayAsync(token);
        if (!header.AsSpan().SequenceEqual("PK\x03\x04"u8)) throw new InvalidDataException("线上 MSIX 不是有效的包。");
        var temp = Directory.CreateTempSubdirectory("kapsel-check-");
        try
        {
            var package = Path.Combine(temp.FullName, t.Filename(r));
            using var download = await Fetch(HttpMethod.Get, feed.PackageUri, PackageMime);
            if (download.Content.Headers.ContentLength != length) throw new InvalidDataException("下载期间 MSIX 长度发生变化。");
            await using (var file = File.Create(package)) await download.Content.CopyToAsync(file, token);
            if (new FileInfo(package).Length != length) throw new InvalidDataException("MSIX 文件下载不完整。");
            await File.WriteAllBytesAsync(Path.Combine(temp.FullName, t.AppInstallerName(r)), bytes, token);
            Builder.CompleteMsix(t, r, package, received: true);
            var hash = await Hash(package, token);
            if (input != null)
            {
                var reference = temp.CreateSubdirectory("reference");
                if ((await CopyDelivery(r, t, input, reference.FullName, token)).Sha256 != hash) throw new InvalidDataException("线上 MSIX 与交付清单 SHA-256 不同。");
            }
            if (OperatingSystem.IsWindows()) await Builder.RunProcess(temp.FullName, "signtool", ["verify", "/pa", package], token, true);
            return new(t.Key, "verified", id.Version, feed.Version, Bytes: length, Sha256: hash, SignatureVerified: OperatingSystem.IsWindows());
        }
        finally { temp.Delete(true); }
    }
}
