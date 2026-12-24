namespace Kapsel.Core;

public record FormatInfo(string Rid, string Format, string Title, string Suffix, string Detail, string? Channel = null)
{
    public string Platform => Rid.Split('-')[0];
    public string Key => $"{Rid}:{Format}" + (Channel is null ? "" : $":{Channel}");
    public string Architecture => Rid.Split('-')[1];
    public string Label => Title + (Rid switch
    {
        "osx-arm64" => " · Apple 芯片",
        "osx-x64" => " · Intel",
        "osx-universal" => " · Universal",
        "win-arm64" or "linux-arm64" => " · ARM64",
        _ => ""
    });

    public Target Create(Recipe recipe)
    {
        var p = recipe.Product;
        var t = new Target { Format = Format, Rid = Rid, Channel = Channel };
        if (t.IsSetup)
        {
            t.Scope = "currentUser";
            // Keep the original x64 identity stable across upgrades.
            t.AppId = p.Id + (Architecture == "arm64" ? ".setup.arm64" : ".setup");
            t.AllowDirectoryChange = true;
            t.Components = recipe.Components.ToDictionary(a => a.Id, a => a.Id == "help" ? "selected" : "unselected");
            t.Tasks = new() { ["desktopShortcut"] = "unselected" };
        }
        else t.Include = [];
        if (Format == "msix")
            t.Identity = new() { Name = p.Id, Publisher = string.IsNullOrWhiteSpace(p.Publisher) ? "" : $"CN={p.Publisher}", Version = Version.TryParse(p.Version, out var version) ? $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}.{Math.Max(0, version.Revision)}" : p.Version };
        if (t.IsLinuxPackage)
        {
            t.PackageName = p.Name.ToLowerInvariant().Replace(' ', '-');
            if (Format == "deb") t.Maintainer = p.Publisher;
            t.Description = p.Name;
            t.Revision = 1;
        }
        return t;
    }
}

public static class Catalog
{
    public static readonly Dictionary<string, string> Platforms = new()
    {
        ["win"] = "Windows",
        ["osx"] = "macOS",
        ["linux"] = "Linux",
        ["android"] = "Android",
        ["ios"] = "iOS"
    };
    public static string Host => OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
    public static string HostArchitecture => System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
    public static readonly FormatInfo[] All = [
        .. Windows("win-x64"), .. Windows("win-arm64"),
        .. Mac("osx-arm64"), .. Mac("osx-x64"), .. Mac("osx-universal"),
        .. Linux("linux-x64"), .. Linux("linux-arm64"),
        new("android-arm64", "apk", "直接安装 APK", ".apk", "将签名 APK 传到 Android 设备安装"),
        new("android-arm64", "aab", "Google Play AAB", ".aab", "提交到 Play Console，不能直接安装"),
        new("ios-arm64", "ipa", "注册设备 IPA", ".ipa", "仅描述文件内的注册设备可安装", "adHoc"),
        new("ios-arm64", "ipa", "商店 IPA", ".ipa", "提交 App Store Connect，用于 TestFlight 或商店分发", "appStore")
    ];
    static FormatInfo[] Windows(string rid) => [
        new(rid, "setupExe", "安装版 EXE", "-Setup.exe", "安装向导、组件选择与快捷方式"),
        new(rid, "portableExe", "绿色 EXE", ".exe", "独立运行，无需安装；可能解压临时文件"),
        new(rid, "portableZip", "便携 ZIP", ".zip", "解压文件夹，运行主程序"),
        new(rid, "msix", "MSIX", ".msix", "系统安装，支持 App Installer 更新")
    ];
    static FormatInfo[] Linux(string rid) => [
        new(rid, "appImage", "AppImage", ".AppImage", "赋予执行权限后直接运行"),
        new(rid, "deb", "DEB", ".deb", "由 Debian / Ubuntu 包管理器安装"),
        new(rid, "rpm", "RPM", ".rpm", "由 Fedora 等系统的 dnf 安装"),
        new(rid, "tarGz", "tar.gz", ".tar.gz", "解压后运行，保留执行权限")
    ];
    static FormatInfo[] Mac(string rid) => [
        new(rid, "app", "应用 APP", ".app", "复制到“应用程序”后启动"),
        new(rid, "dmg", "磁盘映像 DMG", ".dmg", "打开映像，拖入“应用程序”"),
        new(rid, "macZip", "应用 ZIP", ".zip", "解压后将 APP 移入“应用程序”")
    ];
    public static FormatInfo? Find(Target t) => All.FirstOrDefault(f => f.Format == t.Format && f.Rid == t.Rid && f.Channel == t.Channel);
}
