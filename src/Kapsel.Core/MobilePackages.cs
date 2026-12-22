using System.Xml.Linq;

namespace Kapsel.Core;

public sealed partial class Builder
{
    async Task Mobile(Target t, Entry entry, string stage, string pub, string path, List<string> args, CancellationToken token)
    {
        var android = t.Platform == "android";
        if (!args.Contains("-f")) throw new InvalidDataException("请指定移动目标框架（TFM）");
        var items = new XElement("ItemGroup", new XAttribute("Condition", "'$(MSBuildProjectFullPath)' == '" + Planning.Resolve(_work.Directory, entry.Path).Replace("'", "%27") + "'"));
        foreach (var c in t.Assets(R))
        {
            var source = Planning.Resolve(_work.Directory, c.Source);
            foreach (var file in ResourceFiles(source))
            {
                var name = Path.Combine(c.Destination, Path.GetRelativePath(source, file)).Replace('\\', '/');
                if (file.IndexOfAny(['$', '@', '%', ';', '*', '?']) >= 0) throw new InvalidDataException("移动资源路径包含 MSBuild 保留字符");
                items.Add(new XElement(android ? "AndroidAsset" : "BundleResource", new XAttribute("Include", file), new XAttribute("LogicalName", name)));
            }
        }
        var assets = Path.Combine(stage, "Kapsel.targets");
        new XElement("Project", items).Save(assets);
        args.AddRange(["-p:CustomAfterMicrosoftCommonTargets=" + assets, "-p:ApplicationDisplayVersion=" + t.VersionFor(R)]);
        if (android)
        {
            if (Planning.JavaHome() is { } java) args.Add("-p:JavaSdkDirectory=" + java);
            if (Planning.AndroidSdk() is { } sdk) args.Add("-p:AndroidSdkDirectory=" + sdk);
            var store = Path.GetFullPath(Secret(t, "KEYSTORE"), _work.Directory);
            if (!File.Exists(store)) throw new FileNotFoundException("签名密钥库不存在");
            // Passwords never appear in the command line, .csproj, recipe, or build log.
            var secretDir = Directory.CreateTempSubdirectory("kapsel-");
            try
            {
                string Password(string variable)
                {
                    var p = Path.Combine(secretDir.FullName, variable);
                    File.WriteAllText(p, Secret(t, variable)); return "file:" + p;
                }
                args.AddRange(["-p:ApplicationId="+entry.ApplicationId,"-p:ApplicationVersion="+entry.VersionCode,
                    "-p:AndroidPackageFormats="+t.Format,"-p:AndroidKeyStore=true","-p:AndroidSigningKeyStore="+store,
                    "-p:AndroidSigningKeyAlias="+Secret(t,"ALIAS"),"-p:AndroidSigningKeyPass="+Password("KEY_PASSWORD"),"-p:AndroidSigningStorePass="+Password("STORE_PASSWORD")]);
                await Run(t, "dotnet", args, token, true);
            }
            finally { secretDir.Delete(true); }
        }
        else
        {
            var archive = Path.ChangeExtension(path, ".xcarchive");
            args.AddRange(["-p:ArchiveDir="+archive,"-p:ApplicationId="+entry.BundleId,"-p:ApplicationVersion="+entry.BuildNumber,"-p:ArchiveOnBuild=true","-p:BuildIpa=true",
                "-p:CodesignKey="+Secret(t,"IDENTITY"),"-p:CodesignProvision="+Secret(t,"PROVISION")]);
            await Run(t, "dotnet", args, token, true);
            if (!File.Exists(Path.Combine(archive, "Info.plist"))) throw new InvalidDataException("未找到 Xcode 归档");
        }
        var pattern = android ? "*-Signed." + t.Format : "*.ipa";
        var files = Directory.EnumerateFiles(pub, pattern, SearchOption.AllDirectories).ToList();
        if (files.Count != 1) throw new InvalidDataException("未找到唯一签名产物：" + pattern);
        File.Copy(files[0], path);
        if (t.Format == "aab")
        {
            using var bundle = System.IO.Compression.ZipFile.OpenRead(path);
            if (!bundle.Entries.Any(e => e.FullName.StartsWith("META-INF/") && e.FullName.EndsWith(".SF"))) throw new InvalidDataException("AAB 缺少签名文件");
            await Run(t, "jarsigner", ["-verify", path], token);
        }
        if (t.Format == "ipa")
        {
            var unpack = Path.Combine(stage, "ipa-check");
            await Run(t, "ditto", ["-x", "-k", path, unpack], token);
            var app = Directory.GetDirectories(Path.Combine(unpack, "Payload"), "*.app").Single();
            await Run(t, "codesign", ["--verify", "--strict", app], token, true);
            var profile = Path.Combine(stage, "profile.plist");
            await Run(t, "security", ["cms", "-D", "-i", Path.Combine(app, "embedded.mobileprovision"), "-o", profile], token, true);
            var dict = XDocument.Load(profile).Root!.Element("dict")!;
            XElement? Value(string key) => dict.Elements("key").FirstOrDefault(e => e.Value == key)?.ElementsAfterSelf().FirstOrDefault();
            var devices = Value("ProvisionedDevices")?.Elements("string").Any() == true;
            var debug = Value("Entitlements")?.Elements("key").FirstOrDefault(e => e.Value == "get-task-allow")?.ElementsAfterSelf().FirstOrDefault()?.Name == "true";
            if (debug || Value("ProvisionsAllDevices")?.Name == "true" || devices != (t.Channel == "adHoc")) throw new InvalidDataException("签名描述文件与所选分发渠道不匹配");
            if (!DateTimeOffset.TryParse(Value("ExpirationDate")?.Value, out var expires) || expires <= DateTimeOffset.UtcNow) throw new InvalidDataException("描述文件已过期或无有效期");
        }
        if (t.Format == "apk") await Run(t, "apksigner", ["verify", path], token);
    }
}
