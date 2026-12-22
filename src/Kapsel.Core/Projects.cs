using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Kapsel.Core;

public record Workspace(Recipe Recipe, string Directory, string? File, bool Sample = false,
    string? ModeOverride = null, string? ExecutorOverride = null, bool Ci = false);
public record ProjectInfo(string Path, string Name, string[] Frameworks, string? Version, string? Publisher,
    string? Id, bool Executable, bool AwA, string? DisplayVersion, string? BuildNumber,
    string? Host, bool Test, string? Title, bool PublishAot = false)
{
    public string[] FrameworksFor(string kind) => Frameworks.Where(f => Projects.Kind(f) == kind).ToArray();
    public bool Supports(string kind) => Executable && !Test && (Host == null || Host == kind)
        && (Frameworks.Length == 0 ? kind == (Host ?? "desktop") : FrameworksFor(kind).Length > 0);
}

public sealed class EntryChoiceException(string kind, string[] paths) : Exception(
    $"发现多个 {kind} 入口，请用 --entry {kind}=相对路径 指定：{string.Join("、", paths)}")
{
    public string Kind => kind;
    public string[] Paths => paths;
}

public static partial class Projects
{
    static readonly string[] Kinds = ["desktop", "android", "ios"];
    public static Workspace Open(string input, IReadOnlyDictionary<string, string>? choices = null)
    {
        var path = Path.GetFullPath(input);
        var folder = Directory.Exists(path);
        var dir = folder ? path : Path.GetDirectoryName(path)!;
        if (folder && File.Exists(Path.Combine(dir, "kapsel.json"))) path = Path.Combine(dir, "kapsel.json");
        if (File.Exists(path) && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return new(Recipe.Parse(File.ReadAllText(path)), dir, path);

        var candidates = (Directory.Exists(path) ? Walk(dir) : Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".csproj" => [path],
            ".slnx" => ReadXml(path).Descendants("Project").Select(x => (string?)x.Attribute("Path") ?? ""),
            ".sln" => SolutionProject().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value),
            _ => throw new InvalidDataException("请选择 .csproj、.sln、.slnx、kapsel.json 或项目目录。")
        }).Where(p => p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
          .Select(p => Path.GetRelativePath(dir, Path.GetFullPath(p.Replace('\\', '/'), dir)))
          .Where(Planning.SafePath).Distinct().Select(p => Planning.Resolve(dir, p))
          .Where(File.Exists).Select(Inspect).OrderBy(p => p.Name).ToArray();
        var selected = new Dictionary<string, ProjectInfo>();
        foreach (var kind in Kinds)
        {
            var matches = candidates.Where(p => p.Supports(kind)).ToArray();
            if (choices != null && choices.TryGetValue(kind, out var choice))
            {
                var requested = Planning.Resolve(dir, choice);
                selected[kind] = matches.SingleOrDefault(p => p.Path == requested)
                    ?? throw new InvalidDataException($"未找到可用的 {kind} 入口：{choice}");
                continue;
            }
            // Prioritize concrete AwAUI application hosts over supporting executables.
            if (matches.Any(p => p.Host == kind)) matches = matches.Where(p => p.Host == kind).ToArray();
            else if (matches.Any(p => p.AwA)) matches = matches.Where(p => p.AwA).ToArray();
            if (matches.Length > 1) throw new EntryChoiceException(kind, matches.Select(p => Relative(dir, p.Path)).ToArray());
            if (matches.Length == 1) selected[kind] = matches[0];
        }
        if (selected.Count == 0) throw new InvalidDataException("未找到可执行的桌面、Android 或 iOS 入口。共享库、测试、Browser 和 HarmonyOS 项目不能作为桌面入口。");
        var first = selected.Values.First();
        var version = first.DisplayVersion ?? first.Version ?? selected.Values.Select(i => i.DisplayVersion).FirstOrDefault(v => v != null) ?? "1.0.0";
        var recipe = new Recipe
        {
            Product = new()
            {
                Name = first.Title ?? first.Name,
                Publisher = first.Publisher ?? "",
                Version = version,
                Id = first.Id ?? $"com.example.{Slug().Replace(first.Name.ToLowerInvariant(), "")}"
            }
        };
        var help = Path.Combine(dir, "extras", "help");
        if (Directory.Exists(help) && new DirectoryInfo(help).LinkTarget == null && new DirectoryInfo(Path.GetDirectoryName(help)!).LinkTarget == null && Directory.EnumerateFileSystemEntries(help).Any())
            recipe.Components.Add(new Asset { Id = "help", Name = "离线帮助", Source = "extras/help", Destination = "help" });
        foreach (var (kind, info) in selected)
        {
            if (kind == "desktop" && info.PublishAot) recipe.Publish.Mode = "nativeAot";
            recipe.Projects.Add(kind, FromProject(info, kind, dir, recipe.Product));
            var format = kind switch { "android" => "apk", "ios" => "ipa", _ => Catalog.Host switch { "win" => "setupExe", "osx" => "dmg", _ => "tarGz" } };
            var infoTarget = Catalog.All.First(f => f.Format == format && (kind != "desktop" || f.Architecture == Catalog.HostArchitecture));
            recipe.Targets.Add(infoTarget.Create(recipe));
        }
        return new(recipe, dir, null);
    }

    static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
    public static Entry FromProject(ProjectInfo info, string kind, string dir, Product product)
    {
        if (!info.Supports(kind)) throw new InvalidDataException($"不是 {kind} 应用入口：{info.Name}");
        var tfms = info.FrameworksFor(kind);
        var entry = new Entry { Path = Relative(dir, info.Path), Framework = tfms.Length == 1 ? tfms[0] : null };
        if (kind == "desktop") return entry;
        if (info.DisplayVersion != null && info.DisplayVersion != product.Version) entry.DisplayVersion = info.DisplayVersion;
        if (kind == "android")
        {
            entry.ApplicationId = info.Id ?? product.Id;
            entry.VersionCode = int.TryParse(info.BuildNumber, out var code) ? code : null;
        }
        else { entry.BundleId = info.Id ?? product.Id; entry.BuildNumber = info.BuildNumber; }
        return entry;
    }

    public static ProjectInfo Inspect(string file)
    {
        var xml = ReadXml(file);
        var properties = xml.Root!.Elements().Where(g => g.Name.LocalName == "PropertyGroup").SelectMany(g => g.Elements()).ToArray();
        string? Get(string key)
        {
            var definitions = properties.Where(x => x.Name.LocalName == key).ToArray();
            if (definitions.Length == 0) return null;
            var value = definitions[^1].Value.Trim();
            return value.Length == 0 || value.Contains("$(") || definitions.Any(x => x.Value.Trim() != value) ? null : value;
        }
        var refs = xml.Descendants().Where(x => x.Name.LocalName is "PackageReference" or "ProjectReference")
            .Select(x => Path.GetFileName(((string?)x.Attribute("Include") ?? "").Replace('\\', '/')).Replace(".csproj", "", StringComparison.OrdinalIgnoreCase)).ToArray();
        bool Has(string id) => refs.Any(x => x.Equals(id, StringComparison.OrdinalIgnoreCase) || x.StartsWith(id + ".", StringComparison.OrdinalIgnoreCase));
        var name = Get("AssemblyName") ?? Path.GetFileNameWithoutExtension(file);
        var tfms = (Get("TargetFrameworks") ?? Get("TargetFramework") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var sdk = (string?)xml.Root.Attribute("Sdk") ?? "";
        var test = Get("IsTestProject")?.ToLowerInvariant() == "true" || Has("Microsoft.NET.Test.Sdk") || Has("xunit");
        var multi = tfms.Select(Kind).Distinct().Count() > 1;
        var host = multi ? null : sdk.Contains("WebAssembly", StringComparison.OrdinalIgnoreCase) || Has("AwAUI.Browser") ? "browser" :
            Has("AwAUI.HarmonyOS") || Get("AwAUIHarmonyOS") == "true" ? "harmony" : Has("AwAUI.Android") ? "android" :
            Has("AwAUI.iOS") ? "ios" : Has("AwAUI.Desktop") ? "desktop" : null;
        var executable = Get("OutputType")?.ToLowerInvariant() is "exe" or "winexe" || Get("AndroidApplication") == "true";
        return new(file, name, tfms, Get("Version"), Get("Company") ?? Get("Authors"), Get("ApplicationId"), executable, Has("AwAUI"),
            Get("ApplicationDisplayVersion"), Get("ApplicationVersion"), host, test, Get("ApplicationTitle"),
            properties.Any(x => x.Name.LocalName == "PublishAot" && x.Attribute("Condition") == null &&
                x.Parent!.Attribute("Condition") == null && x.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase)));
    }
    public static string Kind(string framework)
    {
        var suffix = framework.Split('-', 2).ElementAtOrDefault(1)?.ToLowerInvariant();
        if (suffix == null || suffix.StartsWith("windows") || suffix.StartsWith("macos") || suffix.StartsWith("linux")) return "desktop";
        if (suffix.StartsWith("android")) return "android";
        if (suffix.StartsWith("ios")) return "ios";
        return "unsupported";
    }
    static XDocument ReadXml(string file)
    {
        using var reader = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 8_000_000 });
        return XDocument.Load(reader);
    }
    static IEnumerable<string> Walk(string dir) => Directory.EnumerateFiles(dir, "*.csproj", new EnumerationOptions
    {
        RecurseSubdirectories = true,
        MaxRecursionDepth = 6,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden
    }).Where(x => !Path.GetRelativePath(dir, x).Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj" or "artifacts" or "node_modules"));
    [GeneratedRegex("\"([^\"]+\\.csproj)\"", RegexOptions.IgnoreCase)] private static partial Regex SolutionProject();
    [GeneratedRegex("[^a-z0-9]")] private static partial Regex Slug();
}
