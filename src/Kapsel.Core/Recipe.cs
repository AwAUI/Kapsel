using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kapsel.Core;

public abstract class Extensible
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class Recipe : Extensible
{
    public int SchemaVersion { get; set; } = 1;
    public Dictionary<string, Entry> Projects { get; set; } = [];
    public Product Product { get; set; } = new();
    public PublishOptions Publish { get; set; } = new();
    public RemoteOptions? Remote { get; set; }
    public List<Asset> Components { get; set; } = [];
    public List<Target> Targets { get; set; } = [];
    public List<Target>? DisabledTargets { get; set; }

    public void Disable(Target target)
    {
        if (Targets.Remove(target)) (DisabledTargets ??= []).Add(target);
    }

    public Target Enable(FormatInfo format)
    {
        if (Targets.FirstOrDefault(t => t.Key == format.Key) is { } active) return active;
        var target = DisabledTargets?.FirstOrDefault(t => t.Key == format.Key) ?? format.Create(this);
        DisabledTargets?.Remove(target);
        if (DisabledTargets?.Count == 0) DisabledTargets = null;
        Targets.Add(target);
        return target;
    }

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public string Serialize() => JsonSerializer.Serialize(this, CoreJson.Wire.Recipe);
    public string Fingerprint() => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(Serialize().ReplaceLineEndings("\n"))));
    public Recipe Snapshot() => Parse(Serialize());
    public static Recipe Parse(string text)
    {
        var r = JsonSerializer.Deserialize(text, CoreJson.Wire.Recipe) ?? throw new InvalidDataException("方案为空");
        if (r.SchemaVersion != 1) throw new InvalidDataException($"不支持方案版本 {r.SchemaVersion}，未修改原文件。");
        if (r.Projects is null || r.Product is null || r.Publish is null || r.Targets is null || r.Components is null)
            throw new InvalidDataException("方案包含空字段");
        if (r.Extra?.Remove("project", out var project) == true && !r.Projects.ContainsKey("desktop"))
            r.Projects["desktop"] = new() { Path = project.GetString() ?? "" };
        var all = r.Targets.Concat(r.DisabledTargets ?? []).ToArray();
        if (r.Projects.Values.Any(e => e?.Path is null) || r.Components.Any(c => c?.Id is null || c.Source is null || c.Destination is null || c.Name is null)
            || all.Any(t => t?.Format is null || t.Rid is null || Catalog.Find(t) is null)
            || r.Product.Name is null || r.Product.Id is null || r.Product.Version is null)
            throw new InvalidDataException("方案字段为空或存在未支持的格式、架构或渠道。");
        if (all.Select(t => t.Key).Distinct().Count() != all.Length || r.Components.Select(c => c.Id).Distinct().Count() != r.Components.Count)
            throw new InvalidDataException("目标或组件 ID 重复");
        return r;
    }

    public void Save(string path)
    {
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        try { File.WriteAllText(temp, Serialize() + "\n"); File.Move(temp, path, true); }
        finally { File.Delete(temp); }
    }
}

public sealed class Entry : Extensible
{
    public string Path { get; set; } = "";
    public string? Framework { get; set; }
    public string? ApplicationId { get; set; }
    public int? VersionCode { get; set; }
    public string? BundleId { get; set; }
    public string? BuildNumber { get; set; }
    public string? DisplayVersion { get; set; }
    public string? LastReleasedBuild { get; set; }
}

public sealed class Product : Extensible
{
    public string Name { get; set; } = "";
    public string Version { get; set; } = "1.0.0";
    public string Publisher { get; set; } = "";
    public string Id { get; set; } = "";
    public string? Icon { get; set; }
    public string? License { get; set; }
    // SPDX expression. License above is the path of the text shown by the installer.
    public string? LicenseId { get; set; }
}

public sealed class PublishOptions : Extensible
{
    public string Configuration { get; set; } = "Release";
    public string Mode { get; set; } = "selfContained";
}

public sealed class RemoteOptions : Extensible
{
    public string Repository { get; set; } = "";
    public string Ref { get; set; } = "main";
    public string Workflow { get; set; } = "package.yml";
}

public sealed class Asset : Extensible
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Source { get; set; } = "";
    public string Destination { get; set; } = "";
}

public sealed class Target : Extensible
{
    public string? PublishMode { get; set; }
    public string? Executor { get; set; }
    public string? RunnerLabel { get; set; }
    public string Format { get; set; } = "";
    public string Rid { get; set; } = "";
    public string? Channel { get; set; }
    public string? SigningProfile { get; set; }
    public string? Entitlements { get; set; }
    public bool? Notarize { get; set; }
    public List<string>? Include { get; set; }
    public string? AppId { get; set; }
    public string? Scope { get; set; }
    public bool? AllowDirectoryChange { get; set; }
    public Dictionary<string, string>? Components { get; set; }
    public Dictionary<string, string>? Tasks { get; set; }
    public Identity? Identity { get; set; }
    public UpdateFeed? AppInstaller { get; set; }
    public string? PackageName { get; set; }
    public int? Revision { get; set; }
    public string? Maintainer { get; set; }
    public string? Description { get; set; }
    // DEB / RPM runtime dependencies. Null uses LinuxPackages.Defaults, [] declares none.
    public List<string>? Depends { get; set; }
    [JsonIgnore] public string Key => $"{Rid}:{Format}" + (Channel is null ? "" : $":{Channel}");
    [JsonIgnore] public string Architecture => Info.Architecture;
    [JsonIgnore] public bool Universal => Rid == "osx-universal";
    public string AppInstallerName(Recipe recipe) => $"{recipe.Product.Name}-{Architecture}.appinstaller";
    public string InstallationName(Recipe recipe) => recipe.Product.Name + (Rid == "win-arm64" ? " (ARM64)" : "");
    [JsonIgnore] public bool IsSetup => Format == "setupExe";
    [JsonIgnore] public bool IsLinuxPackage => Format is "deb" or "rpm";
    [JsonIgnore] public string Platform => Rid.Split('-')[0];
    [JsonIgnore] public string EntryId => Platform is "android" or "ios" ? Platform : "desktop";
    [JsonIgnore] public string Shortcut => Tasks?.GetValueOrDefault("desktopShortcut") ?? "hidden";
    [JsonIgnore] public FormatInfo Info => Catalog.Find(this) ?? throw new InvalidDataException($"未知目标 {Key}");
    public string Mode(Recipe r, string? modeOverride = null)
    {
        if (EntryId != "desktop") return "mobile";
        var mode = modeOverride ?? PublishMode ?? r.Publish.Mode;
        return Format == "portableExe" && mode == "selfContained" ? "singleFile" : mode;
    }
    public string Policy(string id) => IsSetup ? Components?.GetValueOrDefault(id) ?? "excluded" : Include?.Contains(id) == true ? "required" : "excluded";
    public IEnumerable<Asset> Assets(Recipe recipe) => recipe.Components.Where(c => Policy(c.Id) != "excluded");
    public string VersionFor(Recipe recipe) => EntryId != "desktop" && recipe.Projects.GetValueOrDefault(EntryId)?.DisplayVersion is { Length: > 0 } version ? version : recipe.Product.Version;
    public string Filename(Recipe recipe) => $"{recipe.Product.Name}-{VersionFor(recipe)}-{Rid}" + (Channel == null ? "" : $"-{Channel}") + Info.Suffix;
}

public sealed class Identity : Extensible
{
    public string Name { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Version { get; set; } = "";
}

public sealed class UpdateFeed : Extensible
{
    public string Uri { get; set; } = "";
    public string PackageUri { get; set; } = "";
    public string Version { get; set; } = "";
    public int OnLaunchHours { get; set; } = 24;
}
