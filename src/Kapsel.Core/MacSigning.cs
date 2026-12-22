using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Kapsel.Core;

public sealed partial class Builder
{
    // A custom XML plist can request additional capabilities. Never apply the
    // main application's entitlements to libraries or the disk image.
    internal static XDocument? MacPermissions(bool jit, string? custom)
    {
        XElement dict = new("dict");
        if (custom != null)
        {
            using var reader = XmlReader.Create(custom, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 1_048_576 });
            var plist = XDocument.Load(reader).Root;
            if (plist?.Name != "plist" || plist.Elements().Count() != 1 || plist.Element("dict") is not { } root)
                throw new InvalidDataException("签名权限文件需要 XML plist 的 dict 根节点");
            dict = root;
            var values = dict.Elements().ToArray();
            if (values.Length % 2 != 0 || values.Where((_, i) => i % 2 == 0).Any(k => k.Name != "key") || dict.Elements("key").Select(k => k.Value).Distinct().Count() != values.Length / 2)
                throw new InvalidDataException("权限文件中存在未配对或重复的键");
        }
        const string allowJit = "com.apple.security.cs.allow-jit";
        if (jit)
        {
            var key = dict.Elements("key").FirstOrDefault(x => x.Value == allowJit);
            if (key == null) dict.Add(new XElement("key", allowJit), new XElement("true"));
            else if (key.ElementsAfterSelf().FirstOrDefault()?.Name != "true") throw new InvalidDataException("JIT 发布不能关闭 allow-jit，请更改权限或改用 NativeAOT。");
        }
        if (!dict.HasElements) return null;
        return new XDocument(new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null), new XElement("plist", new XAttribute("version", "1.0"), dict));
    }

    async Task SignAndDeliverMac(Target t, string stage, string image, string bundle, string result, string executable, CancellationToken token)
    {
        var distribution = !string.IsNullOrWhiteSpace(t.SigningProfile);
        var identity = distribution ? Secret(t, "IDENTITY") : "-";
        if (distribution && identity == "-") throw new InvalidDataException("正式签名不能使用临时签名标识。");
        _report(new(t.Key, "签名", distribution ? "使用钥匙串身份和 Hardened Runtime" : "本地临时签名，非公证分发包"));
        var separateHosts = t.Universal && t.Mode(R, _work.ModeOverride) != "nativeAot";
        async Task Sign(string path, bool main = false, bool disk = false)
        {
            var args = new List<string> { "--force", "--sign", identity };
            if (distribution)
            {
                args.Add("--timestamp");
                if (!disk) args.AddRange(["--options", "runtime"]);
                if (main)
                {
                    var custom = t.Entitlements is { Length: > 0 } ? Planning.Resolve(_work.Directory, t.Entitlements) : null;
                    // Honor a PublishAot setting inherited from the project as well.
                    var jit = separateHosts || t.Mode(R, _work.ModeOverride) == "singleFile" || File.Exists(Path.Combine(bundle, "Contents", "MacOS", "libcoreclr.dylib"));
                    if (MacPermissions(jit, custom) is { } permissions)
                    {
                        var plist = Path.Combine(stage, "entitlements.plist");
                        permissions.Save(plist);
                        args.AddRange(["--entitlements", plist]);
                    }
                }
            }
            args.Add(path);
            await Run(t, "codesign", args, token, distribution);
        }
        if (distribution)
        {
            var libs = Directory.EnumerateFiles(Path.Combine(bundle, "Contents"), "*.dylib", new EnumerationOptions
            { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false });
            foreach (var file in libs) await Sign(file);
        }
        if (separateHosts)
        {
            foreach (var rid in MacSlices) await Sign(Path.Combine(bundle, "Contents", "MacOS", rid, executable), main: true);
        }
        await Sign(bundle, main: !separateHosts);
        await Run(t, "codesign", ["--verify", "--deep", "--strict", bundle], token);
        if (t.Format == "dmg")
        {
            Directory.CreateSymbolicLink(Path.Combine(image, "Applications"), "/Applications");
            await Run(t, "hdiutil", ["create", "-volname", P.Name, "-srcfolder", image, "-format", "UDZO", result], token);
            if (distribution)
            {
                await Sign(result, disk: true);
                await Run(t, "codesign", ["--verify", "--strict", result], token);
            }
        }
        if (t.Notarize == true)
        {
            var disk = t.Format == "dmg";
            var upload = disk ? result : Path.Combine(stage, "notary.zip");
            if (!disk) await Run(t, "ditto", ["-c", "-k", "--keepParent", bundle, upload], token);
            await Notarize(t, upload, disk ? result : bundle, token);
        }
        // A ZIP cannot be stapled. Archive the app again only after stapling it.
        if (t.Format == "macZip") await Run(t, "ditto", ["-c", "-k", "--keepParent", bundle, result], token);
    }

    async Task Notarize(Target t, string upload, string product, CancellationToken token)
    {
        var profile = Secret(t, "NOTARY_PROFILE");
        _report(new(t.Key, "Apple 公证", "提交签名包"));
        var submission = await Run(t, "xcrun", ["notarytool", "submit", upload, "--keychain-profile", profile, "--output-format", "json"], token, true);
        using var json = JsonDocument.Parse(submission);
        if (!json.RootElement.TryGetProperty("id", out var id) || !id.TryGetGuid(out var request)) throw new IOException("未取得公证请求 ID");
        _report(new(t.Key, "等待公证", request.ToString()));
        var response = await Run(t, "xcrun", ["notarytool", "wait", request.ToString(), "--keychain-profile", profile, "--timeout", "30m", "--output-format", "json"], token, true);
        using var result = JsonDocument.Parse(response);
        if (!result.RootElement.TryGetProperty("status", out var status) || status.GetString() != "Accepted")
            throw new IOException($"Apple 未接受公证，请查询请求 {request}");
        await Run(t, "xcrun", ["stapler", "staple", product], token);
        await Run(t, "xcrun", ["stapler", "validate", product], token);
        _report(new(t.Key, "已装订并验证公证票据", request.ToString()));
    }
}
