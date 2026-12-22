using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Kapsel.Core;

public sealed partial class Builder
{
    static readonly XNamespace PackageNs = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
    internal static bool ReservedMsixPath(string path) => path.Split('/', '\\')[0].ToLowerInvariant() is
        "appxmanifest.xml" or "appxblockmap.xml" or "appxsignature.p7x" or "[content_types].xml" or "appxmetadata" or "kapselassets";

    internal async Task PackMsix(Target t, string pub, string exe, string path, CancellationToken token)
    {
        var id = t.Identity!;
        if (P.Icon?.EndsWith(".png", StringComparison.OrdinalIgnoreCase) != true) throw new InvalidDataException("MSIX 需要 PNG 图标");
        foreach (var item in Directory.EnumerateFileSystemEntries(pub))
            if (ReservedMsixPath(Path.GetFileName(item))) throw new InvalidDataException("发布目录占用了 MSIX 保留路径：" + Path.GetFileName(item));
        // Use Windows' image codecs to create the three unplated manifest assets.
        var assets = Path.Combine(pub, "KapselAssets"); Directory.CreateDirectory(assets);
        var logo = Planning.Resolve(_work.Directory, P.Icon);
        using (var file = File.OpenRead(logo))
        {
            Span<byte> signature = stackalloc byte[8];
            if (file.Length < 8 || file.Read(signature) != 8 || !signature.SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                throw new InvalidDataException("MSIX 图标不是有效的 PNG 文件。");
        }
        _report(new(t.Key, "生成 MSIX 图标", "44 / 50 / 150 px"));
        var script = Path.Combine(Path.GetDirectoryName(pub)!, "icons.ps1");
        File.WriteAllText(script, """
            param($Source, $Output)
            $ErrorActionPreference = 'Stop'
            Add-Type -AssemblyName System.Drawing
            $im = [System.Drawing.Image]::FromFile($Source)
            try {
              foreach ($size in 44,50,150) {
                $icon = [System.Drawing.Bitmap]::new($size,$size)
                try {
                  $g = [System.Drawing.Graphics]::FromImage($icon)
                  try {
                    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                    $scale = $size / [Math]::Max($im.Width,$im.Height)
                    $w = [Math]::Max(1,[int]($im.Width*$scale)); $h = [Math]::Max(1,[int]($im.Height*$scale))
                    $g.DrawImage($im,[int](($size-$w)/2),[int](($size-$h)/2),$w,$h)
                  } finally { $g.Dispose() }
                  $icon.Save((Join-Path $Output "$size.png"), [System.Drawing.Imaging.ImageFormat]::Png)
                } finally { $icon.Dispose() }
              }
            } finally { $im.Dispose() }
            """);
        await Run(t, "powershell", ["-NoProfile", "-NonInteractive", "-File", script, logo, assets], token);
        XNamespace ns = PackageNs, uap = "http://schemas.microsoft.com/appx/manifest/uap/windows10", cap = "http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities";
        var identity = new XElement(ns + "Identity", new XAttribute("Name", id.Name), new XAttribute("Publisher", id.Publisher), new XAttribute("Version", id.Version), new XAttribute("ProcessorArchitecture", t.Architecture));
        var manifest = new XElement(ns + "Package", new XAttribute(XNamespace.Xmlns + "uap", uap), new XAttribute(XNamespace.Xmlns + "rescap", cap), new XAttribute("IgnorableNamespaces", "uap rescap"), identity,
            new XElement(ns + "Properties", new XElement(ns + "DisplayName", P.Name), new XElement(ns + "PublisherDisplayName", string.IsNullOrWhiteSpace(P.Publisher) ? P.Name : P.Publisher), new XElement(ns + "Logo", @"KapselAssets\50.png")),
            new XElement(ns + "Dependencies", new XElement(ns + "TargetDeviceFamily", new XAttribute("Name", "Windows.Desktop"), new XAttribute("MinVersion", "10.0.19041.0"), new XAttribute("MaxVersionTested", "10.0.26100.0"))),
            new XElement(ns + "Resources", new XElement(ns + "Resource", new XAttribute("Language", "zh-CN"))),
            new XElement(ns + "Applications", new XElement(ns + "Application", new XAttribute("Id", "App"), new XAttribute("Executable", exe), new XAttribute("EntryPoint", "Windows.FullTrustApplication"),
                new XElement(uap + "VisualElements", new XAttribute("DisplayName", P.Name), new XAttribute("Description", P.Name), new XAttribute("BackgroundColor", "transparent"), new XAttribute("Square44x44Logo", @"KapselAssets\44.png"), new XAttribute("Square150x150Logo", @"KapselAssets\150.png")))),
            new XElement(ns + "Capabilities", new XElement(cap + "Capability", new XAttribute("Name", "runFullTrust"))));
        manifest.Save(Path.Combine(pub, "AppxManifest.xml"));
        _report(new(t.Key, "生成 MSIX", "MakeAppx · " + t.Architecture));
        await Run(t, "makeappx", ["pack", "/d", pub, "/p", path], token);
    }

    // Structural checks are also run on downloaded packages. They are not a
    // substitute for SignTool's trust validation on the Windows build host.
    internal static void CompleteMsix(Target t, Recipe recipe, string path, bool received = false)
    {
        using var package = ZipFile.OpenRead(path);
        ZipArchiveEntry Required(string name)
        {
            var encoded = Uri.EscapeDataString(name);
            var entries = package.Entries.Where(e => string.Equals(e.FullName, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(e.FullName, encoded, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            return entries.Length == 1 && entries[0].Length > 0 ? entries[0] : throw new InvalidDataException("MSIX 包内文件缺失、为空或重复：" + name);
        }
        using (var signature = Required("AppxSignature.p7x").Open())
        {
            Span<byte> prefix = stackalloc byte[4];
            if (signature.ReadAtLeast(prefix, 4, throwOnEndOfStream: false) != 4 || !prefix.SequenceEqual("PKCX"u8))
                throw new InvalidDataException("MSIX 签名文件格式无效。");
        }
        Required("AppxBlockMap.xml");
        using var stream = Required("AppxManifest.xml").Open();
        var manifest = ReadPackageXml(stream);
        var identities = manifest.Elements(PackageNs + "Identity").ToArray();
        var id = t.Identity ?? throw new InvalidDataException("缺少 MSIX 包身份。");
        if (manifest.Name != PackageNs + "Package" || identities.Length != 1 ||
            (string?)identities[0].Attribute("Name") != id.Name || (string?)identities[0].Attribute("Publisher") != id.Publisher ||
            (string?)identities[0].Attribute("Version") != id.Version || (string?)identities[0].Attribute("ProcessorArchitecture") != t.Architecture)
            throw new InvalidDataException("MSIX 包内身份、版本或处理器架构与方案不一致。");
        var exe = (string?)manifest.Element(PackageNs + "Applications")?.Element(PackageNs + "Application")?.Attribute("Executable");
        if (exe == null || !Planning.SafePath(exe) || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("MSIX 清单中的应用入口无效。");
        Required(exe);
        if (t.AppInstaller is not { } feed) return;
        XNamespace ai = "http://schemas.microsoft.com/appx/appinstaller/2018";
        var expected = new XElement(ai + "AppInstaller", new XAttribute("Version", feed.Version), new XAttribute("Uri", feed.Uri), new XAttribute("xmlns", ai.NamespaceName),
            new XElement(ai + "MainPackage", new XAttribute("Uri", feed.PackageUri), identities[0].Attributes()
                .Where(a => a.Name.LocalName is "Name" or "Publisher" or "Version" or "ProcessorArchitecture")),
            new XElement(ai + "UpdateSettings", new XElement(ai + "OnLaunch", new XAttribute("HoursBetweenUpdateChecks", feed.OnLaunchHours))));
        var sidecar = Path.Combine(Path.GetDirectoryName(path)!, t.AppInstallerName(recipe));
        if (!received) expected.Save(sidecar);
        using var input = File.OpenRead(sidecar);
        if (!XNode.DeepEquals(expected, ReadPackageXml(input)))
            throw new InvalidDataException(".appinstaller 的下载地址、包身份或更新策略与方案不一致。");
    }

    internal static XElement ReadPackageXml(Stream stream)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreWhitespace = true, MaxCharactersInDocument = 1024 * 1024 });
        try { return XElement.Load(reader); }
        catch (XmlException ex) { throw new InvalidDataException("MSIX 或 .appinstaller 清单 XML 无效。", ex); }
    }
}
