using System.Text.Json;
using AwAUI.Platform;

namespace Kapsel.Desktop;

sealed class UserSettings
{
    public double SplitRatio { get; set; } = 0.61;
    public bool? Dark { get; set; }
    public List<string> Recent { get; set; } = [];
    public Dictionary<string, Section> Pages { get; set; } = [];
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kapsel");
    static string Filename => Path.Combine(Folder, "preferences.json");
    public static UserSettings Load()
    {
        try { if (File.Exists(Filename)) return JsonSerializer.Deserialize(File.ReadAllText(Filename), DesktopJson.Default.UserSettings) ?? new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { Console.Error.WriteLine(ex.Message); }
        return new();
    }
    public void Write()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Filename, JsonSerializer.Serialize(this, DesktopJson.Default.UserSettings));
    }
}

public partial class MainPage
{
    void SaveSettings()
    {
        if (Temporary) return;
        try { _settings.Write(); }
        catch (Exception e) { Tell(e.Message); }
    }
    void Recent(string path)
    {
        _settings.Recent.Remove(path); _settings.Recent.Insert(0, path);
        _settings.Recent = _settings.Recent.Take(6).ToList(); SaveSettings();
    }
    void Show(Func<Node> content)
    {
        StopReleaseTask();
        _dialogError = ""; _dialogId++; _dialog = content; Refresh();
    }
    void Dismiss() { StopReleaseTask(); _dialog = null; _dialogError = ""; Refresh(); }
    void Error(string text)
    {
        if (_dialog != null) { _dialogError = text; Refresh(); }
        else Show(() => Popup("操作未完成", Note(text), Button("知道了", Dismiss, true)));
    }
    Node Modal()
    {
        int id = _dialogId;
        return new Dialog { Key = id, Open = true, Modal = true, OpenChanged = enabled => { if (!enabled && _dialogId == id) Dismiss(); }, Children = [_dialog!()] };
    }
    Node Popup(string title, Node body, params Node[] actions) => new DialogContent
    {
        Class = "kp-dialog" + (_dark ? " kp-night" : ""),
        ShowCloseButton = true,
        CloseLabel = "关闭",
        Children = [new DialogTitle{Children=[Heading(title)]},Box("kp-modal-content",body),
            _dialogError=="" ? Box("") : T(_dialogError,"kp-error"),Box("kp-actions",actions)]
    };
    void Confirm(string title, string message, string yes, Action confirmed) => Show(() => Popup(title, Note(message), Button("返回", Dismiss), Button(yes, () => { Dismiss(); confirmed(); }, css: "kp-danger")));
    void RequestOpen(Action next)
    {
        if (Running) { Confirm("构建还在进行", "取消后不会保留未保存的修改。", "取消构建并继续", () => { _cancel?.Cancel(); next(); }); return; }
        if (_dirty) Confirm("放弃未保存的修改？", "返回工作台可以先保存方案。", "放弃并继续", next);
        else { Dismiss(); next(); }
    }
    void ProjectMenu() => Show(() => Popup("当前项目", Col(
        T(R.Product.Name, "kp-medium"), Note(_workspace!.File ?? (_workspace.Sample ? "Leaf · 内置示例" : _workspace.Directory)),
        Card("保存方案", "保存到项目目录的 kapsel.json", SaveIcon, () => { Dismiss(); Save(); }),
        Card("打开其他项目", "选择方案、项目或解决方案", L.Folder, () => RequestOpen(() => PickFile(TryOpen))),
        Card("返回首页", "最近项目与示例方案", L.LayoutDashboard, () => RequestOpen(() => { CancelValidation(); ResetProbe(); CancelEnvironmentScan(); ClearMeasurements(); _workspace = null; _dirty = false; _path = ""; Refresh(); }))), Button("关闭", Dismiss)));
    void DragOver(DragEvent e) { if (e.Data.Files?.Count > 0 || e.Data.Uris?.Count > 0) { e.Effect = DragDropEffects.Copy; e.PreventDefault(); } }
    void Dropped(DragEvent e)
    {
        if (_dialog != null) return;
        var path = e.Data.Files?.FirstOrDefault()?.Path ?? e.Data.Uris?.FirstOrDefault(u => u.IsFile)?.LocalPath;
        if (path != null) { e.PreventDefault(); e.Effect = DragDropEffects.Copy; RequestOpen(() => TryOpen(path)); }
    }
    async void PickFile(Action<string> use, bool directory = false, string? saveName = null)
    {
        var storage = Root?.Platform.Files;
        if (storage == null || !storage.IsSupported) { PathDialog(use, saveName); return; }
        try
        {
            var options = new FilePickerOptions { Title = saveName != null ? "保存文件" : directory ? "选择目录" : "选择文件", SuggestedFileName = saveName };
            var path = directory ? (await storage.OpenFolderAsync(options))?.Path : saveName != null ? (await storage.SaveFileAsync(options))?.Path : (await storage.OpenFileAsync(options))?.Path;
            if (path != null && IsMounted) use(path);
        }
        catch (Exception e) { Error(e.Message); }
    }
    void PathDialog(Action<string> use, string? name)
    {
        var typed = name ?? "";
        Show(() => Popup("输入本地路径", Input(typed, s => typed = s), Button("取消", Dismiss), Button("确定", () => { Dismiss(); use(typed); }, true)));
    }
    async void Copy(string value)
    {
        try { Tell(Root?.Platform.Clipboard is { } clipboard && await clipboard.SetTextAsync(value) ? "已复制到剪贴板" : "剪贴板不可用"); }
        catch (Exception e) { Error(e.Message); }
    }
    async void Reveal(string path)
    {
        try
        {
            if (Root?.Platform.Files is { } storage && Root.Platform.Launcher is { } launcher && await storage.TryGetFolderFromPathAsync(path) is { } folder && await launcher.LaunchFolderAsync(folder)) return;
            Error("无法打开目录：" + path);
        }
        catch (Exception e) { Error(e.Message); }
    }
    async void OpenHelp(string path)
    {
        try
        {
            if (Root?.Platform.Files is { } storage && Root.Platform.Launcher is { } launcher &&
                await storage.TryGetFileFromPathAsync(path) is { } file && await launcher.LaunchFileAsync(file)) return;
            Error("无法打开离线帮助：" + path);
        }
        catch (Exception e) { Error(e.Message); }
    }
    void TryOpen(string input) => TryOpen(input, new());
    void TryOpen(string input, Dictionary<string, string> choices)
    {
        try
        {
            var path = input.Trim().Trim('"');
            if (string.IsNullOrEmpty(path)) throw new InvalidDataException("请先填写项目路径。");
            var work = Projects.Open(path, choices);
            Open(work, work.File != null ? _settings.Pages.GetValueOrDefault(work.File) : Section.Project);
            Recent(Path.GetFullPath(path));
        }
        catch (EntryChoiceException pick)
        {
            var label = Entries.First(e => e.Id == pick.Kind).Title;
            Show(() => Popup("选择" + label + "入口", Col(pick.Paths.Select(p => Card(Path.GetFileName(p), p, L.Folder, () =>
            {
                choices[pick.Kind] = p;
                Dismiss();
                TryOpen(input, choices);
            })).ToArray()), Button("取消", Dismiss)));
        }
        catch (Exception e) { Error(e.Message); }
    }
    void Open(Workspace workspace, Section first)
    {
        CancelEnvironmentScan(); _environment = null; _environmentError = ""; _architecture = "all"; _environmentTarget = "all";
        _workspace = workspace; _dialog = null; _dirty = false; _previewOnly = false; _filter = "all"; _section = first;
        ClearMeasurements(); _offsets.Clear(); _notice = ""; _targetKey = R.Targets.FirstOrDefault()?.Key ?? "";
        _entry = R.Projects.Keys.FirstOrDefault() ?? "desktop"; _feeds.Clear(); GetFrameworks(); ResetPreview(); LoadHistory(); Recheck(); Refresh();
    }
    void Demo()
    {
        using var stream = new StreamReader(typeof(MainPage).Assembly.GetManifestResourceStream("Leaf.json")!);
        Open(new(Recipe.Parse(stream.ReadToEnd()), Environment.CurrentDirectory, null, true), Section.Installer);
    }
    void Save()
    {
        if (_workspace!.Sample) { PickFile(path => Write(path, true), saveName: "kapsel.json"); return; }
        var path = _workspace.File ?? Path.Combine(_workspace.Directory, "kapsel.json");
        if (_workspace.File == null && File.Exists(path)) Confirm("覆盖原方案？", path, "确认覆盖", () => Write(path));
        else Write(path);
    }
    void Write(string path, bool sample = false)
    {
        try
        {
            R.Save(path);
            if (!sample)
            {
                _workspace = _workspace! with { File = path }; Recent(path); _settings.Pages[path] = _section; SaveSettings();
            }
            _dirty = false; Tell(sample ? "示例副本已保存，请替换示例路径后再构建。" : "方案已保存");
        }
        catch (Exception e) { Error(e.Message); }
    }
    Node Welcome()
    {
        var help = Path.Combine(AppContext.BaseDirectory, "help", "index.html");
        var recent = _settings.Recent.Select(path => Card(Path.GetFileName(path), path, L.Folder, () => TryOpen(path))).ToArray();
        return Box("kp-start", Box("kp-start-wrap",
            Spread(Brand(), !Temporary && File.Exists(help) ? Row(Link("离线帮助", () => OpenHelp(help)), ThemeButton()) : ThemeButton()),
            Box("kp-field", T("打开 AwAUI 项目", "kp-intro"), Note("从项目到安装包，统一管理 Windows、macOS、Linux、Android 和 iOS 的发布方案。")),
            Box("kp-start-grid", Box("kp-start-panel",
                new FileDropzone { Title = "拖入项目或打包方案", Subtitle = ".csproj  ·  .sln  ·  .slnx  ·  kapsel.json", Multiple = false, OnBrowseClick = () => PickFile(TryOpen) },
                Row(Grow(Button("选择文件", () => PickFile(TryOpen), true, icon: L.Folder)), Grow(Button("打开目录", () => PickFile(TryOpen, true)))),
                Field("本地路径", Row(Grow(Input(_path, s => _path = s, "粘贴项目或方案路径", submit: () => TryOpen(_path))), Button("打开", () => TryOpen(_path))))),
                Box("kp-start-panel", Spread(Heading("最近项目"), recent.Length > 0 ? Link("清空", () => { _settings.Recent.Clear(); SaveSettings(); Refresh(); }) : Box("")),
                    recent.Length == 0 ? Box("kp-blank", Box("kp-box", Glyph(L.Folder, 24)), T("尚未打开项目", "kp-medium"), Caption("打开过的项目会显示在这里。")) : Col(recent))),
            Box("kp-sample", Box("kp-box", Glyph(Package, 24)), Grow(T("Leaf · 示例方案", "kp-medium"), Note("试选安装组件、预览五平台配置，或生成 GitHub Actions 工作流。")), Button("体验示例", Demo, icon: L.ArrowRight)),
            Caption("项目只在本地读取。打开方案不会执行构建、上传文件或访问签名密钥。")));
    }
}
