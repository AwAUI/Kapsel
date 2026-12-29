using System.Diagnostics;
using System.Text;

namespace Kapsel.Core;

public sealed record ToolCheck(string Id, string Name, bool Available, bool Required, string? Path, string? Version,
    string? Problem, string Guidance, string? Command, string[] Targets);
public sealed record TargetEnvironment(string Key, BuildRoute Route, string[] Tools, string[] Problems)
{
    public bool Ready => Problems.Length == 0;
}
public sealed record EnvironmentReport(string Host, string Architecture, string? GlobalJson, string[] InstalledSdks,
    ToolCheck[] Tools, TargetEnvironment[] Targets)
{
    public bool Ready => Tools.All(t => t.Available || !t.Required) && Targets.All(t => t.Ready);
    public string Describe()
    {
        var text = new StringBuilder($"{Host} · {Architecture}\n");
        if (GlobalJson != null) text.AppendLine("global.json: " + GlobalJson);
        if (InstalledSdks.Length != 0) text.AppendLine(".NET SDK: " + string.Join(", ", InstalledSdks));
        foreach (var t in Tools)
        {
            text.AppendLine($"[{(t.Available ? "OK" : t.Required ? "缺少" : "可选")}] {t.Name}  {t.Version}  {t.Path}");
            if (!t.Available) text.AppendLine($"  {t.Problem} {t.Guidance} {t.Command}");
        }
        foreach (var t in Targets) text.AppendLine($"[{(t.Ready ? "OK" : "需处理")}] {t.Key} · {t.Route.ModeLabel} · {t.Route.Runner} {string.Join("；", t.Problems)}");
        return text.ToString().TrimEnd();
    }
}

/// <summary>Read-only host diagnostics. Do not invoke MSBuild, modify the host or query a remote service.</summary>
public static class Toolchain
{
    public static string Name(string id) => Help(id).Name;
    internal static string? InnoProblem(Version? version) => version != null && version < new Version(6, 3)
        ? "Inno Setup 版本过低，请安装 6.3 或更高版本。" : null;
    static (string Name, string Guidance, string? Command) Help(string id) => id switch
    {
        "dotnet" => (".NET SDK", "安装与 global.json 和项目框架匹配的 SDK，不要只安装运行时。", "https://dotnet.microsoft.com/download"),
        "gh" => ("GitHub CLI", "安装 gh 并运行 gh auth login。连接状态需在远程构建页单独检查。", "https://cli.github.com/"),
        "ISCC" => ("Inno Setup 6", "安装 Inno Setup 6.3 或更高 6.x 版，将 ISCC.exe 加入 PATH。", "https://jrsoftware.org/isdl.php"),
        "msvc-x64" or "msvc-arm64" => ("Visual Studio C++ · " + id[5..], "安装 Visual Studio Build Tools，勾选 C++ 桌面开发、对应架构的 MSVC 和 Windows SDK。", "https://visualstudio.microsoft.com/downloads/"),
        "win-sdk-x64" or "win-sdk-arm64" => ("Windows SDK 链接库 · " + id[8..], "通过 Visual Studio Installer 安装 Windows 10 或 11 SDK，确认目标架构的 UM 和 UCRT 库齐全。自定义安装可设置 WindowsSdkDir。", "https://developer.microsoft.com/windows/downloads/windows-sdk/"),
        "signtool" or "makeappx" => ("Windows SDK · " + id, "安装 Windows SDK 的签名与打包工具。", "https://developer.microsoft.com/windows/downloads/windows-sdk/"),
        "powershell" => ("Windows PowerShell", "启用 Windows PowerShell 并检查 PATH。", null),
        "xcodebuild" or "iphoneos-sdk" => (id == "xcodebuild" ? "Xcode" : "iOS SDK", "安装完整 Xcode，选择开发者目录并安装 iOS 平台支持。", "https://developer.apple.com/xcode/"),
        "xcrun" or "lipo" or "clang" when OperatingSystem.IsMacOS() => (id == "lipo" ? "lipo · Universal" : id, "安装或修复 Xcode 命令行工具。", "xcode-select --install"),
        "clang" or "objcopy" => (id, "在 Linux 构建机安装 LLVM、binutils 和 zlib 开发包（以下为 Ubuntu 示例）。", "sudo apt install clang binutils zlib1g-dev"),
        "dpkg-deb" => ("dpkg-deb", "在 Debian / Ubuntu 上安装 dpkg。", "sudo apt install dpkg"),
        "rpmbuild" => ("rpmbuild", "安装 RPM 打包工具：Fedora 上为 rpm-build，Debian / Ubuntu 上为 rpm。", File.Exists("/etc/debian_version") ? "sudo apt install rpm" : "sudo dnf install rpm-build"),
        "appimagetool" => ("AppImageTool", "安装与构建机架构匹配的 appimagetool 并加入 PATH。", "https://github.com/AppImage/appimagetool/releases"),
        "android-sdk" or "apksigner" => (id == "android-sdk" ? "Android SDK" : "Android · apksigner", "在 Android SDK Manager 中安装 SDK Platform 和 Build-Tools，设置 ANDROID_HOME。", "https://developer.android.com/studio"),
        "java" or "javac" or "jarsigner" => ("JDK · " + id, "安装与 .NET Android 兼容的 JDK，设置 JAVA_HOME 并将 bin 加入 PATH。", "https://learn.microsoft.com/java/openjdk/download"),
        "workload-android" or "workload-ios" => (id == "workload-ios" ? ".NET iOS 工作负载" : ".NET Android 工作负载", "在方案目录使用当前 SDK 安装工作负载。", "dotnet workload install " + id[9..]),
        _ => (id, "检查系统工具是否已安装并可通过 PATH 访问。", null)
    };

    static IEnumerable<string> Inventory()
    {
        yield return "gh";
        foreach (var target in Catalog.All.Where(f => f.Platform == Catalog.Host || f.Platform == "android" || f.Platform == "ios" && OperatingSystem.IsMacOS()))
        {
            var t = target.Create(new());
            foreach (var tool in Planning.Tools(t, t.EntryId == "desktop" ? "nativeAot" : null, "icon.png")) yield return tool;
        }
        if (OperatingSystem.IsMacOS()) { yield return "workload-ios"; yield return "iphoneos-sdk"; }
        yield return "android-sdk";
        yield return "workload-android";
    }

    static string? GlobalJson(string directory)
    {
        for (var d = new DirectoryInfo(directory); d != null; d = d.Parent)
        {
            var file = Path.Combine(d.FullName, "global.json");
            if (File.Exists(file)) return file;
        }
        return null;
    }
    internal static string? WorkloadVersion(string list, string id)
    {
        foreach (var line in list.Split('\n'))
        {
            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length > 1 && fields[0].Equals(id, StringComparison.OrdinalIgnoreCase)) return fields[1];
        }
        return null;
    }
    internal static string? JavaProblem(string? tfm, string? version)
    {
        var minimum = FrameworkMajor(tfm) switch { 11 => 21, 10 => 17, _ => 0 };
        if (minimum == 0 || version == null) return null;
        var match = System.Text.RegularExpressions.Regex.Match(version, @"[0-9]+");
        return int.TryParse(match.Value, out int major) && major < minimum
            ? $"{tfm} 需要 JDK {minimum} 或更新版本，当前为 {major}，请设置 JAVA_HOME。" : null;
    }

    static int FrameworkMajor(string? tfm)
    {
        if (tfm == null || !tfm.StartsWith("net", StringComparison.OrdinalIgnoreCase)) return 0;
        var dot = tfm.IndexOf('.');
        return dot > 3 && int.TryParse(tfm.AsSpan(3, dot - 3), out var major) ? major : 0;
    }
    public static async Task<EnvironmentReport> InspectAsync(Workspace work, IEnumerable<Target> targets, bool all, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var plans = targets.Select(t => (Target: t, Route: Planning.Route(work, t))).ToArray();
        var byTool = new Dictionary<string, List<string>>();
        void Need(string tool, string key)
        {
            if (!byTool.TryGetValue(tool, out var users)) byTool[tool] = users = [];
            users.Add(key);
        }
        if (plans.Length == 0) byTool["dotnet"] = [];
        foreach (var (t, route) in plans)
        {
            if (route.Remote) { Need("gh", t.Key); continue; }
            Need("dotnet", t.Key);
            if (!route.CanBuildLocally) continue;
            foreach (var tool in Planning.Tools(t, route.Mode, work.Recipe.Product.Icon)) Need(tool, t.Key);
            if (t.EntryId != "desktop") Need("workload-" + t.EntryId, t.Key);
            if (t.Platform == "android") Need("android-sdk", t.Key);
            if (t.Platform == "ios") Need("iphoneos-sdk", t.Key);
        }
        var ids = byTool.Keys.Concat(all ? Inventory().Prepend("dotnet") : []).Distinct().ToArray();
        async Task<string> Query(string tool, params string[] args)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            try { return (await Builder.RunProcess(work.Directory, tool, args, timeout.Token, diagnostic: true)).Trim(); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new IOException("检测超时"); }
        }
        string[] sdks = [];
        string? workloads = null;
        if (ids.Any(id => id.StartsWith("workload-", StringComparison.Ordinal)) && Planning.FindTool("dotnet") != null)
        {
            try { workloads = await Query("dotnet", "workload", "list"); }
            catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { }
        }
        var checks = new List<ToolCheck>();
        foreach (var id in ids)
        {
            token.ThrowIfCancellationRequested();
            var (name, guidance, command) = Help(id);
            string? version = null, problem = null, path = null;
            try
            {
                if (id.StartsWith("workload-", StringComparison.Ordinal))
                {
                    version = WorkloadVersion(workloads ?? "", id[9..]);
                    if (version == null) problem = workloads == null ? "无法读取工作负载。" : "当前 SDK 未安装该工作负载。";
                }
                else if (id == "android-sdk")
                {
                    path = Planning.AndroidSdk();
                    var platforms = path == null ? null : Path.Combine(path, "platforms");
                    if (platforms != null && Directory.Exists(platforms)) version = string.Join(", ", Directory.GetDirectories(platforms)
                        .Where(d => File.Exists(Path.Combine(d, "android.jar"))).Select(Path.GetFileName).Order());
                    if (string.IsNullOrEmpty(version)) problem = "未找到 Android SDK Platform。";
                }
                else if (id == "iphoneos-sdk")
                {
                    version = await Query("xcrun", "--sdk", "iphoneos", "--show-sdk-version");
                    path = await Query("xcrun", "--sdk", "iphoneos", "--show-sdk-path");
                }
                else if (id is "win-sdk-x64" or "win-sdk-arm64")
                {
                    path = Planning.FindTool(id);
                    if (path == null) problem = "未找到同一版本、同一架构的 kernel32.lib 和 ucrt.lib。";
                    else version = Path.GetFileName(path);
                }
                else if ((path = Planning.FindTool(id)) == null) problem = "未找到工具。";
                else if (id == "dotnet")
                {
                    sdks = (await Query(id, "--list-sdks")).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                        .Select(s => s.Split(' ')[0]).Where(s => char.IsAsciiDigit(s[0])).ToArray();
                    version = (await Query(id, "--version")).Split('\n').Last().Trim();
                    if (!Version.TryParse(version.Split('-')[0], out _)) problem = "没有可用的 .NET SDK。";
                }
                else if (id == "lipo") path = await Query("xcrun", "--find", "lipo");
                else if (id is "gh" or "clang" or "java" or "javac" or "xcodebuild" or "dpkg-deb" or "rpmbuild" or "objcopy")
                    version = (await Query(id, id is "java" or "javac" or "xcodebuild" ? "-version" : "--version")).Split('\n')[0].Trim();
                else if (id == "ISCC")
                {
                    var inno = Planning.InnoVersion(path);
                    version = inno?.ToString();
                    problem = InnoProblem(inno);
                }
                else if (OperatingSystem.IsWindows() && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    version = FileVersionInfo.GetVersionInfo(path).ProductVersion;
                else if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0)
                    problem = "文件没有执行权限。";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                problem = id == "dotnet" ? "无法选择 SDK，请检查 global.json。" : "工具无法运行，请检查安装与权限。";
            }
            checks.Add(new(id, name, problem == null, byTool.ContainsKey(id), path, version, problem, guidance, command, byTool.GetValueOrDefault(id)?.ToArray() ?? []));
        }
        var result = new List<TargetEnvironment>();
        var activeSdk = checks.FirstOrDefault(c => c.Id == "dotnet" && c.Available)?.Version;
        foreach (var (t, route) in plans)
        {
            var used = checks.Where(c => c.Targets.Contains(t.Key)).ToList();
            var issues = used.Where(c => !c.Available).Select(c => c.Name + " 不可用").ToList();
            if (route.Remote)
            {
                if (Planning.RemoteProblem(work.Recipe.Remote) is { } problem) issues.Add(problem);
            }
            else if (!route.CanBuildLocally) issues.Add(route.Reason);
            else if (activeSdk != null && Version.TryParse(activeSdk.Split('-')[0], out var sdk) && work.Recipe.Projects.TryGetValue(t.EntryId, out var entry))
            {
                var tfm = entry.Framework;
                if (string.IsNullOrEmpty(tfm) && !work.Sample && Planning.SafePath(entry.Path))
                {
                    try
                    {
                        var project = Planning.Resolve(work.Directory, entry.Path);
                        if (File.Exists(project) && Projects.Inspect(project).FrameworksFor(t.EntryId) is [var framework]) tfm = framework;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException)
                    { issues.Add("无法读取项目的目标框架，请运行 check 检查入口。"); }
                }
                if (t.Platform == "android")
                    foreach (var tool in used.Where(c => c.Id is "java" or "javac"))
                        if (JavaProblem(tfm, tool.Version) is { } warning) issues.Add(tool.Name + "：" + warning);
                if (FrameworkMajor(tfm) > sdk.Major) issues.Add("当前 SDK 低于目标框架，请更新 .NET SDK 或调整 global.json。");
            }
            result.Add(new(t.Key, route, used.Select(c => c.Id).ToArray(), issues.ToArray()));
        }
        return new(Catalog.Platforms[Catalog.Host], Catalog.HostArchitecture, GlobalJson(work.Directory), sdks, checks.ToArray(), result.ToArray());
    }
}
