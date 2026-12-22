using System.Text.RegularExpressions;

namespace Kapsel.Core;

public sealed record BuildRoute(string Mode, string Executor, string Runner, bool CanBuildLocally, string Reason)
{
    public bool Remote => Executor is "github" or "selfHosted";
    public string Label => Executor switch
    {
        "github" => "GitHub Actions",
        "selfHosted" => "自托管节点",
        _ when !CanBuildLocally => "需切换构建机",
        _ => "本机"
    };
    public string ModeLabel => Mode switch { "nativeAot" => "NativeAOT", "singleFile" => "单文件", "mobile" => "移动工作负载", _ => "自包含" };
}

public static partial class Planning
{
    public static bool IsMode(string? mode) => mode is "selfContained" or "singleFile" or "nativeAot";
    public static bool IsExecutor(string? value) => value is "auto" or "local" or "github" or "selfHosted";
    public static bool IsWorkflow(string? file) => file != null && IsId(file) &&
        (file.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase));
    public static string? RemoteProblem(RemoteOptions? remote)
    {
        if (remote?.Repository is not { } repo || !Regex.IsMatch(repo, @"\A[a-zA-Z0-9][a-zA-Z0-9-]{0,38}/[a-zA-Z0-9_.-]{1,100}\z") || repo.Split('/')[1] is "." or "..")
            return "请在 CLI 与 CI → 远程构建填写 GitHub 仓库 owner/repo";
        if (remote.Ref is not { Length: > 0 and <= 240 } branch || !branch.Split('/').All(IsId) || branch.Contains("..") || branch.EndsWith('.') || branch.EndsWith(".lock"))
            return "请填写有效的分支或标签，如 main 或 release/v1";
        if (!IsWorkflow(remote.Workflow))
            return "请填写 .github/workflows 下的文件名，如 package.yml";
        return null;
    }

    public static string HostedRunner(Target t) => t.Rid switch
    {
        "win-arm64" => "windows-11-arm",
        "win-x64" => "windows-latest",
        "linux-arm64" => "ubuntu-24.04-arm",
        "osx-x64" => "macos-15-intel",
        _ when t.Platform is "osx" or "ios" => "macos-latest",
        _ => "ubuntu-latest"
    };
    public static string Runner(Target t) => t.Executor == "selfHosted" ? SelfHostedRunner(t) : HostedRunner(t);
    internal static string SelfHostedRunner(Target t)
    {
        var os = t.Platform switch { "win" => "Windows", "osx" or "ios" => "macOS", _ => "Linux" };
        var arch = t.EntryId != "desktop" || t.Universal ? "" : ", " + t.Architecture.ToUpperInvariant();
        return $"[self-hosted, {os}{arch}" + (string.IsNullOrEmpty(t.RunnerLabel) ? "" : $", '{t.RunnerLabel}'") + "]";
    }

    public static BuildRoute Route(Workspace w, Target t, string? host = null, string? hostArchitecture = null)
    {
        host ??= Catalog.Host;
        hostArchitecture ??= Catalog.HostArchitecture;
        var mode = t.Mode(w.Recipe, w.ModeOverride);
        var same = t.Platform == host || t.Platform == "android" || t.Platform == "ios" && host == "osx";
        var portable = t.Format is "portableExe" or "portableZip" && string.IsNullOrEmpty(t.SigningProfile);
        var nativeHost = t.Format == "appImage" || mode == "nativeAot" && t.Platform is "win" or "linux";
        var wrongCpu = nativeHost && t.Architecture != hostArchitecture;
        var can = same && !wrongCpu || !same && mode != "nativeAot" && (portable || t.Format == "tarGz" && host != "win");
        var reason = same && wrongCpu ? $"此目标需要 {HostLabel(t)} {t.Architecture} 构建机，本机为 {hostArchitecture}。" :
            same && t.Universal ? "分别发布 Apple 芯片与 Intel 版本，合并为一个双架构应用。" :
            same ? "本机系统匹配，仍需目标工具链。" : can ? $"可从 {Catalog.Platforms[host]} 交叉发布，无需目标系统安装工具。" :
            mode == "nativeAot" ? $"NativeAOT 不能跨系统编译，需在 {HostLabel(t)} 上构建。" :
            t.Platform == "win" && !string.IsNullOrEmpty(t.SigningProfile) ? "Authenticode 签名需要 Windows 和 signtool。" :
            t.Format == "tarGz" ? "需在 Linux 或 macOS 上保留可执行权限。" : $"该格式需在 {HostLabel(t)} 上构建。";
        var executor = w.ExecutorOverride ?? t.Executor ?? "auto";
        if (executor == "auto") executor = !can && !string.IsNullOrEmpty(w.Recipe.Remote?.Repository) ? "github" : "local";
        var runner = executor switch { "selfHosted" => SelfHostedRunner(t), "github" => HostedRunner(t), _ => can ? Catalog.Platforms[host] : HostLabel(t) + (nativeHost ? " " + t.Architecture : "") };
        return new(mode, executor, runner, can, reason);
    }
}
