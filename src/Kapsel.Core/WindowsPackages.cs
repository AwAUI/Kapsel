using System.IO.Compression;
using System.Text;

namespace Kapsel.Core;

public sealed partial class Builder
{
    internal static string? WindowsThumbprint(string value)
    {
        var thumbprint = string.Concat(value.Where(c => !char.IsWhiteSpace(c) && c != '\u200e'));
        return thumbprint.Length == 40 && thumbprint.All(Uri.IsHexDigit) ? thumbprint : null;
    }
    async Task Windows(Target t, string stage, string pub, string result, string exe, string? thumbprint, CancellationToken token)
    {
        var main = Path.Combine(pub, exe);
        if (thumbprint == null && (t.Format == "msix" || !string.IsNullOrEmpty(t.SigningProfile))) throw new InvalidDataException("缺少签名证书。");
        async Task Sign(string file)
        {
            if (thumbprint == null) return;
            _report(new(t.Key, "签名", Path.GetFileName(file)));
            await Run(t, "signtool", ["sign", "/sha1", thumbprint, "/fd", "SHA256", file], token, true);
            _report(new(t.Key, "验证签名", "SignTool /pa · " + Path.GetFileName(file)));
            await Run(t, "signtool", ["verify", "/pa", file], token, true);
        }
        await Sign(main);
        switch (t.Format)
        {
            case "portableZip": await ZipFile.CreateFromDirectoryAsync(pub, result, CompressionLevel.Optimal, false, token); return;
            case "portableExe":
                if (Directory.EnumerateFiles(pub, "*", SearchOption.AllDirectories).Any(f => f != main)) throw new InvalidDataException("发布目录仍有依赖文件，请改用便携 ZIP。");
                File.Move(main, result); return;
            case "setupExe":
                var script = Path.Combine(stage, "setup.iss");
                File.WriteAllText(script, InstallerScript(t, pub, exe, result), new UTF8Encoding(true));
                _report(new(t.Key, "编译安装向导", "Inno Setup · " + t.Architecture));
                await Run(t, "ISCC", ["/Q", script], token); break;
            case "msix":
                await PackMsix(t, pub, exe, result, token); break;
        }
        await Sign(result);
        if (t.Format == "msix") CompleteMsix(t, R, result);
    }
    // Inno names are case-insensitive. Hex keeps punctuation and case distinct
    // without tying upgrade choices to the order of components in the recipe.
    internal static string ComponentName(Asset c) => "asset_" + Convert.ToHexString(Encoding.UTF8.GetBytes(c.Id));
    internal string InstallerScript(Target t, string pub, string exe, string result)
    {
        static string Literal(string s)
        {
            if (s.Contains('"') || s.Contains('{') || s.Any(char.IsControl)) throw new InvalidDataException("Inno Setup 字段包含不支持的字符");
            return s;
        }
        var b = new StringBuilder();
        void Add(string line) => b.AppendLine(line);
        var name = Literal(t.InstallationName(R));
        Add("[Setup]"); Add("AppId=" + t.AppId); Add("AppName=" + name); Add("AppVersion=" + P.Version);
        if (!string.IsNullOrWhiteSpace(P.Publisher)) Add("AppPublisher=" + Literal(P.Publisher));
        Add("WizardStyle=modern"); Add("UninstallDisplayIcon={app}\\" + Literal(exe));
        Add("UsePreviousAppDir=yes"); Add("UsePreviousSetupType=yes"); Add("UsePreviousTasks=yes");
        Add("DefaultDirName={autopf}\\" + name); Add("DisableProgramGroupPage=yes"); Add("PrivilegesRequired=" + (t.Scope == "allUsers" ? "admin" : "lowest"));
        var arch = t.Architecture == "arm64" ? "arm64" : "x64compatible";
        Add("DisableDirPage=" + (t.AllowDirectoryChange == true ? "no" : "yes")); Add("ArchitecturesAllowed=" + arch); Add("ArchitecturesInstallIn64BitMode=" + arch);
        Add("OutputDir=" + Literal(Path.GetDirectoryName(result)!)); Add("OutputBaseFilename=" + Literal(Path.GetFileNameWithoutExtension(result)));
        if (P.Icon?.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) == true) Add("SetupIconFile=" + Literal(Planning.Resolve(_work.Directory, P.Icon)));
        if (!string.IsNullOrWhiteSpace(P.License)) Add("LicenseFile=" + Literal(Planning.Resolve(_work.Directory, P.License)));
        Add(InstallerMessages);
        var assets = t.Assets(R).ToList();
        if (assets.Any(c => t.Policy(c.Id) != "required"))
        {
            Add("[Types]"); Add("Name: recommended; Description: \"推荐\""); Add("Name: minimal; Description: \"最小\""); Add("Name: custom; Description: \"自定义\"; Flags: iscustom");
            Add("[Components]"); Add("Name: core; Description: \"主程序（必装）\"; Types: recommended minimal custom; Flags: fixed");
            foreach (var c in assets)
            {
                var policy = t.Policy(c.Id) switch { "selected" => "; Types: recommended", "required" => "; Types: recommended minimal custom; Flags: fixed", _ => "" };
                Add($"Name: {ComponentName(c)}; Description: \"{Literal(c.Name)}\"{policy}");
            }
        }
        Add("[Files]");
        Add($"Source: \"{Literal(pub)}\\*\"; DestDir: \"{{app}}\"; Flags: ignoreversion recursesubdirs createallsubdirs");
        foreach (var c in assets)
        {
            var from = Planning.Resolve(_work.Directory, c.Source);
            if (!ResourceFiles(from).Any()) throw new InvalidDataException($"组件 {c.Name} 为空");
            var dest = Planning.Resolve(pub, c.Destination);
            if (Directory.Exists(dest) || File.Exists(dest)) throw new InvalidDataException("组件路径与主程序冲突：" + c.Destination);
            var mapping = t.Policy(c.Id) == "required" ? "" : $"; Components: {ComponentName(c)}";
            Add($"Source: \"{Literal(from)}\\*\"; DestDir: \"{{app}}\\{Literal(c.Destination.Replace('/', '\\'))}\"; Flags: ignoreversion recursesubdirs createallsubdirs{mapping}");
        }
        Add("[Icons]");
        Add($"Name: \"{{autoprograms}}\\{name}\"; Filename: \"{{app}}\\{Literal(exe)}\"; WorkingDir: \"{{app}}\"");
        if (t.Shortcut != "hidden")
        {
            Add($"Name: \"{{autodesktop}}\\{name}\"; Filename: \"{{app}}\\{Literal(exe)}\"; WorkingDir: \"{{app}}\"; Tasks: desktopicon");
            Add("[Tasks]"); Add("Name: desktopicon; Description: \"创建桌面快捷方式\"" + (t.Shortcut == "selected" ? "" : "; Flags: unchecked"));
        }
        return b.ToString();
    }

    // The official 6.x installer does not ship a Simplified Chinese .isl. Keep
    // the native wizard pages consistent with the workbench without a download.
    const string InstallerMessages = """
        [Messages]
        SetupWindowTitle=安装 %1
        UninstallAppFullTitle=卸载 %1
        ButtonBack=< 上一步(&B)
        ButtonNext=下一步(&N) >
        ButtonInstall=安装(&I)
        ButtonCancel=取消
        ButtonFinish=完成(&F)
        ButtonBrowse=浏览(&B)...
        ButtonWizardBrowse=浏览(&R)...
        ButtonYes=是(&Y)
        ButtonNo=否(&N)
        ButtonOK=确定
        ExitSetupTitle=退出安装
        ExitSetupMessage=安装尚未完成。确定要退出吗？
        WizardLicense=许可协议
        LicenseLabel=继续前请阅读以下条款。
        LicenseLabel3=必须接受许可协议才能继续安装。
        LicenseAccepted=我接受协议(&A)
        LicenseNotAccepted=我不接受协议(&D)
        WizardSelectDir=安装位置
        SelectDirDesc=要将 [name] 安装到哪里？
        SelectDirLabel3=[name] 将安装到以下文件夹。
        SelectDirBrowseLabel=如需更改目录，请点击“浏览”。
        DiskSpaceGBLabel=至少需要 [gb] GB 可用空间。
        DiskSpaceMBLabel=至少需要 [mb] MB 可用空间。
        WizardSelectComponents=选择组件
        SelectComponentsDesc=选择要安装的内容。
        SelectComponentsLabel2=主程序必须安装，其他可选内容可按需勾选。
        ComponentsDiskSpaceGBLabel=当前选择至少需要 [gb] GB 空间。
        ComponentsDiskSpaceMBLabel=当前选择至少需要 [mb] MB 空间。
        NoUninstallWarningTitle=检测到已安装的组件
        NoUninstallWarning=以下组件已安装：%n%n%1%n%n取消选择不会删除旧文件。是否继续？
        WizardSelectTasks=附加任务
        SelectTasksDesc=还需要执行哪些操作？
        SelectTasksLabel2=选择安装 [name] 时要执行的附加任务。
        WizardReady=确认安装
        ReadyLabel1=准备安装 [name]。
        ReadyLabel2a=点击“安装”开始，或返回上一步修改设置。
        ReadyLabel2b=点击“安装”开始。
        ReadyMemoDir=安装位置：
        ReadyMemoType=安装类型：
        ReadyMemoComponents=已选组件：
        ReadyMemoTasks=附加任务：
        WizardPreparing=准备安装
        PreparingDesc=正在准备安装 [name]。
        WizardInstalling=正在安装
        InstallingLabel=正在安装 [name]，请稍候。
        FinishedHeadingLabel=安装完成
        FinishedLabelNoIcons=[name] 已安装到此电脑。
        FinishedLabel=[name] 已安装到此电脑。
        ClickFinish=点击“完成”退出安装向导。
        """;
}
