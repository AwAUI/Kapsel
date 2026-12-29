using System.Xml.Linq;
using System.Formats.Tar;
using System.IO.Compression;

namespace Kapsel.Core;

public sealed partial class Builder
{
    async Task Mac(Target t, string stage, string pub, string result, string exe, CancellationToken token)
    {
        var image = Path.Combine(stage, "image");
        var bundle = t.Format == "app" ? result : Path.Combine(image, P.Name + ".app");
        var contents = Path.Combine(bundle, "Contents");
        var resources = Path.Combine(contents, "Resources");
        Directory.CreateDirectory(resources);
        var macos = Path.Combine(contents, "MacOS");
        if (t.Universal && t.Mode(R, _work.ModeOverride) != "nativeAot")
        {
            foreach (var rid in MacSlices)
                PlaceMacPayload(Path.Combine(stage, rid), exe, Path.Combine(macos, rid), Path.Combine(resources, rid));
            await UniversalLauncher(t, stage, Path.Combine(macos, exe), token);
        }
        else PlaceMacPayload(pub, exe, macos, Path.Combine(resources, "app"));
        if (t.Universal) await VerifyMacSlices(t, Path.Combine(macos, exe), token, "arm64", "x86_64");
        var dict = new XElement("dict");
        void Add(string key, string value) => dict.Add(new XElement("key", key), new XElement("string", value));
        Add("CFBundleExecutable", exe); Add("CFBundleName", P.Name); Add("CFBundleIdentifier", P.Id); Add("CFBundlePackageType", "APPL");
        Add("CFBundleShortVersionString", P.Version); Add("CFBundleVersion", P.Version);
        if (!string.IsNullOrEmpty(P.Icon))
        {
            var icon = Planning.Resolve(_work.Directory, P.Icon);
            var icns = Path.Combine(resources, "AppIcon.icns");
            if (Path.GetExtension(icon).Equals(".icns", StringComparison.OrdinalIgnoreCase)) File.Copy(icon, icns);
            else
            {
                var folder = Path.Combine(stage, "AppIcon.iconset"); Directory.CreateDirectory(folder);
                foreach (var size in new[] { 16, 32, 128, 256, 512 }) foreach (var scale in new[] { 1, 2 })
                {
                    var px = (size * scale).ToString();
                    await Run(t, "sips", ["-s", "format", "png", "-z", px, px, icon, "--out", Path.Combine(folder, $"icon_{size}x{size}{(scale == 2 ? "@2x" : "")}.png")], token);
                }
                await Run(t, "iconutil", ["-c", "icns", folder, "-o", icns], token);
            }
            Add("CFBundleIconFile", "AppIcon.icns");
        }
        var info = new XDocument(new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null), new XElement("plist", new XAttribute("version", "1.0"), dict));
        info.Save(Path.Combine(contents, "Info.plist"));
        await SignAndDeliverMac(t, stage, image, bundle, result, exe, token);
    }
    static void PlaceMacPayload(string pub, string exe, string macos, string managed)
    {
        // Only put executable code in MacOS. The host expects its resources and
        // dylibs next to it, while hostfxr also probes the physical config path.
        Directory.CreateDirectory(macos);
        foreach (var file in Directory.GetFiles(pub))
        {
            var name = Path.GetFileName(file);
            if (name == exe || name.EndsWith(".dylib", StringComparison.OrdinalIgnoreCase))
                File.Move(file, Path.Combine(macos, name));
            else File.CreateSymbolicLink(Path.Combine(macos, name), Path.GetRelativePath(macos, Path.Combine(managed, name)));
        }
        foreach (var folder in Directory.GetDirectories(pub))
        {
            var name = Path.GetFileName(folder);
            Directory.CreateSymbolicLink(Path.Combine(macos, name), Path.GetRelativePath(macos, Path.Combine(managed, name)));
        }
        Directory.Move(pub, managed);
        foreach (var lib in Directory.GetFiles(macos, "*.dylib"))
            File.CreateSymbolicLink(Path.Combine(managed, Path.GetFileName(lib)), Path.GetRelativePath(managed, lib));
    }
    internal static async Task WriteTar(string root, Stream output, string? epoch, CancellationToken token)
    {
        long seconds = 0;
        if (!string.IsNullOrEmpty(epoch) && (!long.TryParse(epoch, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out seconds) || seconds > 8589934591L))
            throw new InvalidDataException("SOURCE_DATE_EPOCH 需要 0 到 8589934591 之间的 Unix 秒数。");
        var stamp = DateTimeOffset.FromUnixTimeSeconds(seconds);
        // Avoid process-specific PAX header names. TarWriter uses each entry’s own format.
        await using var writer = new TarWriter(output, TarEntryFormat.Ustar, leaveOpen: true);
        await AddDirectory(new DirectoryInfo(root));

        async Task AddDirectory(DirectoryInfo directory)
        {
            foreach (var file in directory.EnumerateFileSystemInfos().OrderBy(f => f.Name, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                var link = file.LinkTarget;
                var kind = link != null ? TarEntryType.SymbolicLink :
                    file is DirectoryInfo ? TarEntryType.Directory : TarEntryType.RegularFile;
                var name = Path.GetRelativePath(root, file.FullName).Replace(Path.DirectorySeparatorChar, '/');
                // Python tarfile treats GNU atime as a USTAR path prefix on ordinary entries.
                // Use GNU long-name records only when a name or link exceeds the USTAR field.
                PosixTarEntry entry;
                if (System.Text.Encoding.UTF8.GetByteCount(name) > 100 ||
                    link != null && System.Text.Encoding.UTF8.GetByteCount(link) > 100)
                {
                    entry = new GnuTarEntry(kind, name) { AccessTime = stamp, ChangeTime = stamp };
                }
                else entry = new UstarTarEntry(kind, name);
                entry.ModificationTime = stamp;
                entry.Mode = link != null ? (UnixFileMode)511 : file.UnixFileMode;
                entry.Uid = entry.Gid = 0;
                entry.UserName = entry.GroupName = "";
                if (link != null) entry.LinkName = link;
                await using var data = kind == TarEntryType.RegularFile ? File.OpenRead(file.FullName) : null;
                if (data != null) entry.DataStream = data;
                await writer.WriteEntryAsync(entry, token);
                if (kind == TarEntryType.Directory) await AddDirectory((DirectoryInfo)file);
            }
        }
    }

    async Task Linux(Target t, string stage, string pub, string result, string exe, CancellationToken token)
    {
        if (t.Format == "tarGz")
        {
            await using var stream = File.Create(result);
            await using var gzip = new GZipStream(stream, CompressionLevel.Optimal);
            await WriteTar(pub, gzip, Environment.GetEnvironmentVariable("SOURCE_DATE_EPOCH"), token);
            return;
        }
        var root = Path.Combine(stage, "AppDir");
        var slug = t.IsLinuxPackage ? t.PackageName! : P.Id;
        var apps = Path.Combine(root, "usr", "share", "applications");
        var bin = Path.Combine(root, "usr", "bin");
        var lib = Path.Combine(root, "usr", "lib", slug);
        foreach (var d in new[] { apps, bin, Path.GetDirectoryName(lib)! }) Directory.CreateDirectory(d);
        Directory.Move(pub, lib);
        File.CreateSymbolicLink(Path.Combine(bin, slug), "../lib/" + slug + "/" + exe);
        var desktop = $"[Desktop Entry]\nType=Application\nName={P.Name}\nExec={slug}\nIcon={slug}\nCategories=Utility;\n";
        File.WriteAllText(Path.Combine(apps, slug + ".desktop"), desktop);
        if (P.Icon?.EndsWith(".png", StringComparison.OrdinalIgnoreCase) == true)
        {
            var icons = Path.Combine(root, "usr", "share", "pixmaps"); Directory.CreateDirectory(icons);
            File.Copy(Planning.Resolve(_work.Directory, P.Icon), Path.Combine(icons, slug + ".png"));
        }
        if (t.IsLinuxPackage && (P.Publisher + t.Maintainer + t.Description).Any(char.IsControl)) throw new InvalidDataException("DEB 和 RPM 字段不得包含控制字符");
        if (t.Format == "deb")
        {
            Directory.CreateDirectory(Path.Combine(root, "DEBIAN"));
            File.WriteAllText(Path.Combine(root, "DEBIAN", "control"), LinuxPackages.DebControl(R, t));
            await Run(t, "dpkg-deb", ["--build", "--root-owner-group", root, result], token);
        }
        else if (t.Format == "rpm")
        {
            // rpmbuild scripts mishandle some paths, so keep its work tree out of the user's output folder.
            var top = Directory.CreateTempSubdirectory("kapsel-rpm-").FullName;
            try
            {
                var spec = Path.Combine(top, "package.spec");
                File.WriteAllText(spec, LinuxPackages.RpmSpec(R, t, root));
                await Run(t, "rpmbuild", ["-bb", "--target", t.Architecture == "arm64" ? "aarch64" : "x86_64", "--define", "_topdir " + top,
                    "--define", "_rpmdir " + top, "--define", "_rpmfilename package.rpm", spec], token);
                File.Move(Path.Combine(top, "package.rpm"), result);
            }
            finally { Directory.Delete(top, true); }
        }
        else
        {
            if (P.Icon?.EndsWith(".png", StringComparison.OrdinalIgnoreCase) != true) throw new InvalidDataException("AppImage 需要 PNG 图标");
            File.Copy(Planning.Resolve(_work.Directory, P.Icon), Path.Combine(root, slug + ".png"));
            File.WriteAllText(Path.Combine(root, slug + ".desktop"), desktop);
            File.CreateSymbolicLink(Path.Combine(root, "AppRun"), "usr/bin/" + slug);
            await Run(t, "appimagetool", [root, result], token);
            _report(new(t.Key, "校验 AppImage 架构", VerifyCrossPublish(t.Rid, result)));
        }
    }
}
