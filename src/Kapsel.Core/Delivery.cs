using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Kapsel.Core;

public sealed partial class Builder
{
    // Use the same PAX implementation on both ends. macOS bsdtar can split a
    // long name across USTAR prefix/name fields even in an extended PAX entry.
    static async Task ArchiveForRunner(string stage, string final, CancellationToken token)
    {
        var archive = Path.Combine(stage, "delivery.tar.gz");
        await using (var output = File.Create(archive))
        await using (var gzip = new GZipStream(output, CompressionLevel.Optimal))
            await TarFile.CreateFromDirectoryAsync(final, gzip, false, token);
        File.Move(archive, Path.Combine(final, "delivery.tar.gz"));
    }

    // Only an entirely verified payload may be renamed into the user's output tree.
    internal async Task<Outcome> ReceiveDelivery(Target target, BuildRoute route, string folder, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var candidates = Directory.EnumerateFiles(folder, "manifest.json", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = 7,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        }).Take(2).ToArray();
        if (candidates.Length != 1 || new FileInfo(candidates[0]).Length > 16 * 1024 * 1024)
            throw new InvalidDataException("远程产物须包含唯一的 manifest.json，且不超过 16 MiB。");
        var source = Path.GetDirectoryName(candidates[0])!;
        var bytes = await File.ReadAllBytesAsync(candidates[0], token);
        var manifest = JsonSerializer.Deserialize(bytes, CoreJson.Wire.PackageManifest)
            ?? throw new InvalidDataException("远程 manifest.json 无效。");
        if (manifest.Target != target.Key || manifest.Product != P.Name || manifest.Version != target.VersionFor(R) ||
            manifest.Mode != route.Mode || manifest.SigningProfile != target.SigningProfile || manifest.Notarized != (target.Notarize == true))
            throw new InvalidDataException("远程产物的目标、应用、版本、发布模式或签名配置与请求不一致。");
        var bundle = ValidateContents(target, manifest);
        var destination = Path.Combine(_batch, target.Rid, target.Format, target.Channel ?? "");
        var pending = destination + ".remote-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(pending);
        try
        {
            if (Automation.ArchiveDelivery(target))
            {
                var archive = Planning.Resolve(source, "delivery.tar.gz");
                if (!File.Exists(archive)) throw new InvalidDataException("缺少 delivery.tar.gz，请重新生成并提交工作流。");
                await ExtractDelivery(archive, pending, bundle, manifest, bytes, token);
            }
            else
            {
                foreach (var item in manifest.Files)
                {
                    var path = Planning.Resolve(source, item.Name);
                    if (!File.Exists(path) || new FileInfo(path).Length != item.Bytes)
                        throw new InvalidDataException("远程文件缺失或长度不符：" + item.Name);
                    await using var input = File.OpenRead(path);
                    await using var output = File.Open(Planning.Resolve(pending, item.Name), FileMode.CreateNew, FileAccess.Write);
                    await input.CopyToAsync(output, token);
                }
                await File.WriteAllBytesAsync(Path.Combine(pending, "manifest.json"), bytes, token);
            }
            foreach (var item in manifest.Files)
            {
                await using var file = File.OpenRead(Planning.Resolve(pending, item.Name));
                if (file.Length != item.Bytes || !CryptographicOperations.FixedTimeEquals(
                    await SHA256.HashDataAsync(file, token), Convert.FromHexString(item.Sha256)))
                    throw new InvalidDataException("远程文件长度或 SHA-256 不匹配：" + item.Name);
            }
            if (target.Format == "msix") CompleteMsix(target, R, Path.Combine(pending, target.Filename(R)), received: true);
            // A link is never present while we extract, enumerate or hash files.
            foreach (var link in manifest.Links ?? [])
            {
                token.ThrowIfCancellationRequested();
                RestoreLink(pending, link);
            }
            token.ThrowIfCancellationRequested();
            Directory.Move(pending, destination);
            return new(target.Key, "built", destination, "GitHub Actions 已构建；SHA-256 与 manifest 均已验证。", manifest.Files, manifest.Footprint);
        }
        finally { if (Directory.Exists(pending)) Directory.Delete(pending, true); }
    }

    string? ValidateContents(Target target, PackageManifest manifest)
    {
        var wanted = target.Filename(R);
        var bundle = target.Format switch { "app" => wanted, "ipa" => Path.ChangeExtension(wanted, ".xcarchive"), _ => null };
        var required = new HashSet<string>(StringComparer.Ordinal);
        if (target.Format != "app") required.Add(wanted);
        if (target.AppInstaller != null) required.Add(target.AppInstallerName(R));
        if (bundle != null) required.Add(bundle + (target.Format == "app" ? "/Contents/Info.plist" : "/Info.plist"));
        var names = new HashSet<string>(StringComparer.Ordinal);
        bool InBundle(string name) => bundle != null && name.StartsWith(bundle + "/", StringComparison.Ordinal);
        if (manifest.Files is not { Count: > 0 }) throw new InvalidDataException("远程文件清单为空。");
        foreach (var item in manifest.Files)
        {
            if (item == null || !Planning.SafePath(item.Name) || item.Name.Contains('\\') || !names.Add(item.Name) ||
                !required.Contains(item.Name) && !InBundle(item.Name) || item.Bytes < 0 ||
                item.Sha256 is not { Length: 64 } || !item.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException("manifest 含有意外或重复的文件路径、长度或摘要。");
        }
        if (!required.IsSubsetOf(names) || target.Format == "app" && !names.Any(n => n.StartsWith(wanted + "/Contents/MacOS/", StringComparison.Ordinal)))
            throw new InvalidDataException("远程交付文件不完整：" + wanted);
        foreach (var link in manifest.Links ?? [])
            if (link == null || !Planning.SafePath(link.Name) || link.Name.Contains('\\') || !InBundle(link.Name) || !names.Add(link.Name))
                throw new InvalidDataException("manifest 含有无效或重复的链接路径。");
        return bundle;
    }

    static async Task ExtractDelivery(string archive, string root, string? bundle, PackageManifest manifest, byte[] sidecar, CancellationToken token)
    {
        var files = manifest.Files.ToDictionary(f => f.Name, f => f.Bytes, StringComparer.Ordinal);
        files.Add("manifest.json", sidecar.Length);
        var links = (manifest.Links ?? []).ToDictionary(l => l.Name, l => l.Target, StringComparer.Ordinal);
        await using var input = File.OpenRead(archive);
        await using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        long extracted = 0;
        int count = 0;
        while (await reader.GetNextEntryAsync(false, token) is { } entry)
        {
            if (++count > 100_000) throw new InvalidDataException("远程归档条目过多。");
            var name = Planning.NormalizeArchivePath(entry.Name, entry.EntryType == TarEntryType.Directory);
            if (name == null) continue;
            var path = Planning.Resolve(root, name);
            if (entry.EntryType == TarEntryType.Directory)
            {
                if (bundle == null || name != bundle && !name.StartsWith(bundle + "/", StringComparison.Ordinal))
                    throw new InvalidDataException("远程归档含有意外目录：" + name);
                Directory.CreateDirectory(path);
                continue;
            }
            if (entry.EntryType == TarEntryType.SymbolicLink)
            {
                if (!links.Remove(name, out var target) || entry.LinkName != target)
                    throw new InvalidDataException("归档中的链接与 manifest 不一致：" + name);
                continue;
            }
            if (entry.EntryType != TarEntryType.RegularFile || !files.Remove(name, out var size) || entry.Length != size)
                throw new InvalidDataException("归档中的文件与 manifest 不一致：" + name);
            if (bundle == null && name != "manifest.json" && (entry.Mode & UnixFileMode.UserExecute) == 0)
                throw new InvalidDataException("远程 AppImage 缺少执行权限。");
            extracted = checked(extracted + size);
            if (extracted > 4L * 1024 * 1024 * 1024) throw new InvalidDataException("远程交付超过 4 GiB 限制。");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var output = File.Open(path, FileMode.CreateNew, FileAccess.Write);
            if (entry.DataStream != null) await entry.DataStream.CopyToAsync(output, token);
            if (output.Length != entry.Length) throw new InvalidDataException("远程归档文件长度不一致：" + name);
            if (!OperatingSystem.IsWindows())
            {
                const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
                File.SetUnixFileMode(path, File.GetUnixFileMode(path) | (entry.Mode & execute));
            }
        }
        if (files.Count != 0 || links.Count != 0 || !(await File.ReadAllBytesAsync(Path.Combine(root, "manifest.json"), token)).SequenceEqual(sidecar))
            throw new InvalidDataException("交付归档缺少文件或与外部 manifest 不一致。");
    }

    static void RestoreLink(string root, LinkArtifact link)
    {
        var path = Planning.Resolve(root, link.Name);
        var target = link.Target;
        if (string.IsNullOrWhiteSpace(target) || target.StartsWith('/') || target.Contains('\\') || target.Contains(':') || target.Any(char.IsControl))
            throw new InvalidDataException("远程链接目标无效：" + link.Name);
        // Resolve relative to the link itself, never above the .app / .xcarchive.
        var parts = link.Name.Split('/').SkipLast(1).ToList();
        var ascending = true;
        foreach (var part in target.Split('/'))
        {
            if (part is "" or ".") continue;
            if (part != "..") { parts.Add(part); ascending = false; }
            else if (ascending && parts.Count > 1) parts.RemoveAt(parts.Count - 1);
            else throw new InvalidDataException("远程链接目标越界：" + link.Name);
        }
        var relative = string.Join('/', parts);
        var resolved = Planning.Resolve(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(resolved)) File.CreateSymbolicLink(path, target);
        else if (Directory.Exists(resolved) && !link.Name.StartsWith(relative + "/", StringComparison.Ordinal)) Directory.CreateSymbolicLink(path, target);
        else throw new InvalidDataException("远程链接目标缺失或循环引用：" + link.Name);
    }
}
