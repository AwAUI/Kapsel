using System.Text.RegularExpressions;

namespace Kapsel.Core;

public enum Section { Project, Targets, Installer, Signing, History, Automation, EnvironmentManager }
public record Problem(Section Page, string Message);
public record PlanItem(string Key, string File, List<Problem> Problems, BuildRoute Route)
{
    public bool Ready => Problems.Count == 0;
}

public static partial class Planning
{
    public static string HostLabel(Target t) => Catalog.Platforms[t.Platform == "ios" ? "osx" : t.Platform];
    public static bool SafePath(string? name) => !string.IsNullOrWhiteSpace(name) && !Path.IsPathRooted(name) &&
        name.Split('/', '\\').All(x => x is not (".." or "." or "") && !x.Contains(':') && !x.Any(char.IsControl));
    public static string Resolve(string directory, string name)
    {
        if (!SafePath(name)) throw new InvalidDataException("请使用项目内的相对路径：" + name);
        var path = directory;
        foreach (var part in name.Split('/', '\\'))
        {
            path = Path.Combine(path, part);
            if (new FileInfo(path).LinkTarget != null) throw new InvalidDataException("请勿通过链接访问路径：" + name);
        }
        return path;
    }

    internal static string? NormalizeArchivePath(string name, bool directoryEntry)
    {
        if (string.IsNullOrEmpty(name) || name.Contains('\\')) throw new InvalidDataException("远程归档路径无效。");
        while (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
        if (directoryEntry && name is "." or "") return null;
        if (directoryEntry && name.EndsWith('/')) name = name[..^1];
        if (!SafePath(name)) throw new InvalidDataException("远程归档路径越界。");
        return name;
    }
    public static bool Https(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.UserInfo.Length == 0 && uri.Host.Length > 0 && uri.Fragment.Length == 0 && uri.IsWellFormedOriginalString();
    static bool SameDownload(string? a, string? b) => Https(a) && Https(b) && new Uri(a!) == new Uri(b!);
    public static bool Version4(string? value) => value != null && value.Split('.') is { Length: 4 } parts &&
        parts.All(p => p.Length is > 0 and <= 5 && p.All(char.IsAsciiDigit) && ushort.TryParse(p, out _));
    public static bool ValidMsixVersion(string? value) => Version4(value) && Version.Parse(value!).Major != 0;
    public static bool ValidMsixName(string? value) => value is { Length: >= 3 and <= 50 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') && !value.EndsWith('.') && !IsReservedDevice(value);
    internal static bool IsReservedDevice(string name) => ReservedDevice().IsMatch(name);
    [GeneratedRegex(@"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReservedDevice();
    public static bool ValidMsixPublisher(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl)) return false;
        try
        {
            // Parse the subject only. Matching it to a trusted certificate belongs to signing.
            var subject = new System.Security.Cryptography.X509Certificates.X500DistinguishedName(value);
            return subject.EnumerateRelativeDistinguishedNames().Any() && subject.EnumerateRelativeDistinguishedNames()
                .All(part => part.HasMultipleElements || !string.IsNullOrWhiteSpace(part.GetSingleElementValue()));
        }
        catch (System.Security.Cryptography.CryptographicException) { return false; }
    }
    public static bool IsId(string text) => IdPattern().IsMatch(text);
    [GeneratedRegex(@"\A[a-zA-Z0-9][a-zA-Z0-9._-]{0,119}\z")] private static partial Regex IdPattern();
    [GeneratedRegex(@"\A[\p{L}\p{N}][\p{L}\p{N} ._()-]{0,79}\z")] private static partial Regex NamePattern();
    public static bool ValidName(string name) => NamePattern().IsMatch(name) && !name.EndsWith('.') && !name.EndsWith(' ');
    public static Dictionary<string, PlanItem> CheckAll(Workspace w, IEnumerable<Target> targets, bool local = true)
    {
        var projects = new Dictionary<string, ProjectInfo>();
        return targets.ToDictionary(t => t.Key, t => Check(w, t, local, projects));
    }
    public static PlanItem Check(Workspace w, Target t, bool local = true) => Check(w, t, local, new());
    static PlanItem Check(Workspace w, Target t, bool local, Dictionary<string, ProjectInfo> projects)
    {
        var r = w.Recipe;
        var route = Route(w, t);
        var checkMachine = local && !w.Sample && !route.Remote;
        var issues = new List<Problem>();
        void Error(Section page, string text) => issues.Add(new(page, text));
        void FileCheck(string? path, Section section, string label, bool directory = false)
        {
            if (!SafePath(path)) { Error(section, label + "：请填写项目内相对路径"); return; }
            if (!checkMachine) return;
            try
            {
                var full = Resolve(w.Directory, path!);
                if (!(directory ? Directory.Exists(full) : File.Exists(full))) Error(section, $"找不到{label}：{path}");
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException) { Error(section, ex.Message); }
        }
        if (checkMachine && !route.CanBuildLocally) Error(Section.Targets, route.Reason + " 可配置远程构建。");
        if (!IsExecutor(t.Executor ?? "auto") || !IsExecutor(route.Executor)) Error(Section.Targets, "未知构建位置");
        if (t.RunnerLabel is { Length: > 0 } label && !IsId(label)) Error(Section.Targets, "节点标签只能包含英文字母、数字、点、横线和下划线");
        if (route.Remote)
        {
            if ((route.Executor == "selfHosted") != (t.Executor == "selfHosted")) Error(Section.Targets, "自托管节点需要在目标中明确配置并重新生成工作流");
            if (RemoteProblem(r.Remote) is { } problem) Error(Section.Automation, problem);
            if (local && !w.Sample)
            {
                if (w.File == null) Error(Section.Automation, "请先保存方案并提交到远程分支");
                if (FindTool("gh") == null) Error(Section.EnvironmentManager, "请安装 GitHub CLI (gh)，并运行 gh auth login");
            }
        }
        var p = r.Product;
        if (!ValidName(p.Name)) Error(Section.Project, "应用名称为空或包含不支持的字符");
        if (!IsId(p.Id)) Error(Section.Project, "请填写有效的应用 ID");
        if (!Version.TryParse(p.Version, out _) || !IsId(p.Version)) Error(Section.Project, "请填写数字版本，如 1.4.0");
        if (r.Publish.Configuration is not ("Release" or "Debug") || !IsMode(r.Publish.Mode)) Error(Section.Project, "请检查构建配置和发布模式");
        if (t.EntryId == "desktop" ? !IsMode(route.Mode) || t.PublishMode != null && !IsMode(t.PublishMode) : t.PublishMode != null || w.ModeOverride != null)
            Error(Section.Targets, "发布模式仅适用于桌面目标，支持自包含、单文件和 NativeAOT");
        if (!string.IsNullOrEmpty(p.Icon)) FileCheck(p.Icon, Section.Project, "应用图标");
        if (t.Format is "msix" or "appImage" && p.Icon?.EndsWith(".png", StringComparison.OrdinalIgnoreCase) != true) Error(Section.Project, "此格式需要 PNG 图标");
        if (t.IsSetup && !string.IsNullOrEmpty(p.License)) FileCheck(p.License, Section.Project, "许可协议");
        if (t.Entitlements is { Length: > 0 }) FileCheck(t.Entitlements, Section.Signing, "签名权限文件");
        if (t.Notarize == true || !string.IsNullOrEmpty(t.Entitlements))
        {
            if (t.Platform != "osx" || string.IsNullOrWhiteSpace(t.SigningProfile)) Error(Section.Signing, "自定义权限与公证需要 macOS 正式签名配置");
        }
        if (!r.Projects.TryGetValue(t.EntryId, out var e) || string.IsNullOrEmpty(e.Path)) Error(Section.Project, "请选择" + (t.EntryId == "desktop" ? "桌面" : Catalog.Platforms[t.Platform]) + "入口");
        else
        {
            FileCheck(e.Path, Section.Project, "入口项目");
            if (!e.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || e.Framework is { Length: > 0 } && (!IsId(e.Framework) || Projects.Kind(e.Framework) != t.EntryId)) Error(Section.Project, "请检查入口项目和目标框架");
            if (checkMachine && SafePath(e.Path))
            {
                try
                {
                    var project = Resolve(w.Directory, e.Path);
                    if (File.Exists(project))
                    {
                        if (!projects.TryGetValue(project, out var info)) projects[project] = info = Projects.Inspect(project);
                        if (t.EntryId == "desktop" && info.PublishAot && route.Mode != "nativeAot") Error(Section.Targets, "项目已启用 PublishAot，请选择 NativeAOT 或修改项目设置。");
                        var frameworks = info.FrameworksFor(t.EntryId);
                        if (!info.Supports(t.EntryId)) Error(Section.Project, "该项目不包含对应平台的可执行入口");
                        else if (frameworks.Length > 0 && !string.IsNullOrEmpty(e.Framework) && !frameworks.Contains(e.Framework, StringComparer.OrdinalIgnoreCase)) Error(Section.Project, "入口未声明目标框架 " + e.Framework);
                        else if (frameworks.Length == 0 && string.IsNullOrEmpty(e.Framework) && t.EntryId != "desktop") Error(Section.Project, "请指定移动入口的目标框架");
                        else if (frameworks.Length > 1 && string.IsNullOrEmpty(e.Framework)) Error(Section.Project, "存在多个目标框架，请指定一个");
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or System.Xml.XmlException or UnauthorizedAccessException or ArgumentException) { Error(Section.Project, ex.Message); }
            }
            if (t.EntryId != "desktop")
            {
                if (!Version.TryParse(t.VersionFor(r), out _) || !IsId(t.VersionFor(r))) Error(Section.Signing, "请检查移动显示版本");
                var ios = t.Platform == "ios";
                if (ios && !IsId(e.BundleId ?? "")) Error(Section.Signing, "请检查 Bundle ID");
                if (!ios && !IsId(e.ApplicationId ?? "")) Error(Section.Signing, "请检查 Android 应用 ID");
                var current = BuildVersion(ios ? e.BuildNumber : e.VersionCode?.ToString(), ios);
                if (current == null) Error(Section.Signing, ios ? "请填写有效的 iOS 构建号" : "请填写有效的 Android versionCode");
                if (!string.IsNullOrWhiteSpace(e.LastReleasedBuild))
                {
                    var previous = BuildVersion(e.LastReleasedBuild, ios);
                    if (previous == null) Error(Section.Signing, "请检查上次发布的构建号");
                    else if (current != null && current <= previous) Error(Section.Signing, "构建号必须大于上次发布的 " + e.LastReleasedBuild);
                }
            }
        }
        if (t.IsSetup)
        {
            if (!IsId(t.AppId ?? "") || t.Scope is not ("currentUser" or "allUsers")) Error(Section.Signing, "请检查安装标识和安装范围");
            if (t.Shortcut is not ("selected" or "unselected" or "hidden") || t.Tasks?.Keys.Any(k => k != "desktopShortcut") == true) Error(Section.Installer, "未知安装任务");
            if (t.Components?.Values.Any(a => a is not ("selected" or "unselected" or "required" or "excluded")) == true) Error(Section.Installer, "请检查组件策略");
            if (t.Include != null) Error(Section.Installer, "安装版请使用组件策略 components，而不是固定包的 include。");
            if (r.Targets.Any(other => other.IsSetup && other.Key != t.Key && other.Scope == t.Scope &&
                string.Equals(other.AppId, t.AppId, StringComparison.OrdinalIgnoreCase)))
                Error(Section.Signing, "同一安装范围内的 x64 和 ARM64 安装版需要不同的 AppId，以免覆盖卸载和升级记录。");
        }
        else if (t.Tasks != null || t.Components != null || t.Scope != null || t.AllowDirectoryChange != null) Error(Section.Installer, "当前格式不支持安装向导选项");
        if (t.Format == "portableExe" && t.Include?.Count > 0) Error(Section.Installer, "单文件不能包含外置目录，请改选便携 ZIP 或移除组件");
        if (t.Format != "msix" && t.AppInstaller != null) Error(Section.Signing, "App Installer 只能附属于 MSIX");
        if (t.Format == "msix")
        {
            if (!ValidMsixName(t.Identity?.Name)) Error(Section.Signing, "MSIX 包名称须为 3–50 个英文字母、数字、点或短横线，不能使用系统保留名称。");
            if (!ValidMsixVersion(t.Identity?.Version)) Error(Section.Signing, "MSIX 包版本需要四段 0–65535 的数字，首段不能为 0。");
            if (!ValidMsixPublisher(t.Identity?.Publisher)) Error(Section.Signing, "请填写 MSIX 发布者的完整证书主题，如 CN=Leaf Studio");
            if (t.AppInstaller is { } feed && (!Https(feed.Uri) || !Https(feed.PackageUri) || SameDownload(feed.Uri, feed.PackageUri) || !Version4(feed.Version) || feed.OnLaunchHours is < 0 or > 255)) Error(Section.Signing, "描述文件与主包需独立的 HTTPS 地址（不含凭据或片段）、四段版本及 0–255 小时检查间隔");
            if (t.AppInstaller is { } update && r.Targets.Any(other => other.Key != t.Key && other.AppInstaller is { } previous &&
                new[] { previous.Uri, previous.PackageUri }.Any(uri => SameDownload(uri, update.Uri) || SameDownload(uri, update.PackageUri))))
                Error(Section.Signing, "不同架构的 MSIX 与 .appinstaller 需要各自独立的下载地址。");
        }
        if (t.Format == "deb" && (!Regex.IsMatch(t.PackageName ?? "", @"\A[a-z0-9][a-z0-9+.-]+\z") || t.Revision is not > 0 || string.IsNullOrWhiteSpace(t.Maintainer) || string.IsNullOrWhiteSpace(t.Description))) Error(Section.Signing, "请检查 Debian 包名、维护者、描述与修订号");
        if (t.Format == "rpm")
        {
            if (!Regex.IsMatch(t.PackageName ?? "", @"\A[a-zA-Z0-9][a-zA-Z0-9+._-]+\z") || t.Revision is not > 0 || string.IsNullOrWhiteSpace(t.Description) || t.Description.TrimStart().StartsWith('%')) Error(Section.Signing, "请检查 RPM 包名、描述与修订号");
            if (!Regex.IsMatch(p.LicenseId ?? "", @"\A[a-zA-Z0-9(][a-zA-Z0-9.+() -]*\z")) Error(Section.Project, "RPM 需要 SPDX 许可证标识，如 MIT；专有软件可填 LicenseRef-Proprietary");
        }
        if (t.Depends != null && !t.IsLinuxPackage) Error(Section.Signing, "只有 DEB 和 RPM 支持声明系统依赖");
        else if (t.Depends?.Any(d => !LinuxPackages.ValidDependency(d)) == true) Error(Section.Signing, "请检查系统依赖：每项填写一个包或条件，不能为空或包含逗号、百分号");
        if (t.Format is "msix" or "apk" or "aab" or "ipa" && string.IsNullOrWhiteSpace(t.SigningProfile)) Error(Section.Signing, "请选择签名配置");
        if (!string.IsNullOrEmpty(t.SigningProfile) && !IsId(t.SigningProfile)) Error(Section.Signing, "签名别名只支持字母、数字、点、连字符和下划线");
        var ids = t.IsSetup ? t.Components?.Keys.AsEnumerable() : t.Include;
        foreach (var id in ids ?? []) if (!r.Components.Any(c => c.Id == id)) Error(Section.Installer, "找不到组件：" + id);
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in t.Assets(r))
        {
            var dest = c.Destination.Replace('\\', '/');
            if (!IsId(c.Id) || string.IsNullOrWhiteSpace(c.Name) || !SafePath(dest) || !destinations.Add(dest)) Error(Section.Installer, "检查组件 ID、名称及目标路径：" + c.Id);
            if (t.Platform == "win" && destinations.Any(d => d.StartsWith(dest + "/", StringComparison.OrdinalIgnoreCase) || dest.StartsWith(d + "/", StringComparison.OrdinalIgnoreCase)))
                Error(Section.Installer, "Windows 组件的目标目录不能相互嵌套：" + c.Destination);
            if (t.Format == "msix" && Builder.ReservedMsixPath(dest)) Error(Section.Installer, "组件使用了 MSIX 保留路径：" + c.Destination);
            FileCheck(c.Source, Section.Installer, c.Name, true);
        }
        if (checkMachine && route.CanBuildLocally)
        {
            foreach (var tool in Tools(t, route.Mode, r.Product.Icon).Prepend("dotnet"))
            {
                var path = FindTool(tool);
                if (path == null) Error(Section.EnvironmentManager, $"缺少 {Toolchain.Name(tool)}，查看安装指引");
                else if (tool == "ISCC" && Toolchain.InnoProblem(InnoVersion(path)) is { } reason) Error(Section.EnvironmentManager, reason);
            }
            if (!string.IsNullOrWhiteSpace(t.SigningProfile) && IsId(t.SigningProfile))
                foreach (var variable in Automation.Variables(t))
                {
                    var value = t.Platform == "win" ? WindowsCertificates.Resolve(t, w.Ci).Value : Environment.GetEnvironmentVariable(variable);
                    if (string.IsNullOrWhiteSpace(value)) Error(Section.Signing, "缺少构建机变量：" + variable);
                    else if (t.Platform == "win" && Builder.WindowsThumbprint(value) == null) Error(Section.Signing, "需要 40 位十六进制证书指纹：" + variable);
                }
        }
        return new(t.Key, t.Filename(r), issues.Distinct().ToList(), route);
    }
    static Version? BuildVersion(string? value, bool ios)
    {
        if (string.IsNullOrEmpty(value)) return null;
        var parts = value.Split('.');
        if (parts.Length > (ios ? 3 : 1)) return null;
        var numbers = new int[3];
        for (int i = 0; i < parts.Length; i++)
            if (!parts[i].All(char.IsAsciiDigit) || !int.TryParse(parts[i], out numbers[i])) return null;
        if (numbers[0] == 0 || !ios && numbers[0] > 2_100_000_000) return null;
        return new Version(numbers[0], numbers[1], numbers[2]);
    }
    public static IEnumerable<string> Tools(Target t, string? mode = null, string? icon = null)
    {
        var tools = FormatTools(t).ToList();
        if (t.Platform == "osx")
        {
            tools.Add("codesign");
            if (t.Universal) tools.AddRange(["clang", "lipo"]);
            if (!string.IsNullOrEmpty(icon) && !icon.EndsWith(".icns", StringComparison.OrdinalIgnoreCase)) tools.AddRange(["sips", "iconutil"]);
            if (t.Notarize == true) tools.AddRange(["xcrun", "ditto"]);
        }
        if (t.Platform == "win" && !string.IsNullOrEmpty(t.SigningProfile)) tools.Add("signtool");
        if ((mode ?? t.PublishMode) == "nativeAot")
        {
            if (t.Platform == "win") tools.AddRange(["msvc-" + t.Architecture, "win-sdk-" + t.Architecture]);
            else if (t.Platform == "linux") tools.AddRange(["clang", "objcopy"]);
            else if (t.Platform == "osx") tools.Add("clang");
        }
        return tools.Distinct();
    }
    static IEnumerable<string> FormatTools(Target t) => t.Format switch
    {
        "dmg" => ["hdiutil"],
        "macZip" => ["ditto"],
        "setupExe" => ["ISCC"],
        "deb" => ["dpkg-deb"],
        "rpm" => ["rpmbuild"],
        "appImage" => ["appimagetool"],
        "msix" => ["makeappx", "signtool", "powershell"],
        "ipa" => ["xcodebuild", "xcrun", "codesign", "ditto", "security"],
        "apk" => ["java", "javac", "apksigner"],
        "aab" => ["java", "javac", "jarsigner"],
        _ => []
    };
}
