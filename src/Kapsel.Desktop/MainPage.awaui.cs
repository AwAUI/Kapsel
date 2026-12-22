using AwAUI.Platform;

namespace Kapsel.Desktop;

public partial class MainPage
{
    static readonly (string Title, string Detail, SvgDocument Icon)[] Pages = [
        ("项目信息","管理应用标识、版本和各平台的项目入口。",L.Folder),
        ("打包目标","选择交付格式、架构和分发渠道。",L.LayoutDashboard),
        ("安装体验","设置安装者可以选择的内容，并在右侧试用安装流程。",Install),
        ("签名与更新","按渠道配置身份和签名，只在方案中保存别名。",Shield),
        ("构建记录","查看构建进度、产物和诊断信息。",History),
        ("CLI 与 CI","使用同一份方案在终端或 GitHub Actions 中打包。",ConsoleIcon),
        ("构建环境","检查本机工具链和目标架构，查看缺失依赖的安装指引。",L.Settings)
    ];
    readonly State<int> _revision = new(0);
    readonly Dictionary<Section, ScrollController> _offsets = [];
    Dictionary<string, PlanItem> _plan = [];
    IDisposable? _validation;
    int _validationId;
    Workspace? _workspace;
    Recipe R => _workspace!.Recipe;
    Target? Current => R.Targets.FirstOrDefault(t => t.Key == _targetKey) ?? R.Targets.FirstOrDefault();
    string _targetKey = "", _path = "", _notice = "", _dialogError = "";
    string _filter = "all";
    string _architecture = "all";
    bool _dirty, _dark, _previewOnly, _allowClose;
    double _width = 1320;
    Section _section;
    bool Small => _width < 960;
    bool Compact => _width < 1200;
    Func<Node>? _dialog;
    int _dialogId;
    IDisposable? _noticeTimer;
    Window? _window;
    UserSettings _settings = new();
    public string? InitialPath { get; set; }
    public bool Temporary { get; set; }
    public string ShellClass
    {
        get
        {
            _ = _revision.Value;
            return "kp-app" + (_dark ? " kp-night" : "") + (Compact ? " kp-compact" : "") + (Small ? " kp-small" : "");
        }
    }
    protected override void OnMount()
    {
        _settings = Temporary ? new() : UserSettings.Load();
        _window = Root?.Host?.TopLevel;
        if (_window != null) _window.ClosingRequested += Closing;
        if (Root is { } root)
        {
            root.LayoutCompleted += LayoutChanged;
            root.Input.PreviewKeyDown += KeyDown;
            _dark = _settings.Dark ?? ArcTheme.Current.Appearance == ArcAppearance.Dark;
            if (_settings.Dark != null) ArcTheme.SetDark(root, _dark);
            root.Host?.Dispatcher?.Post(() =>
            {
                if (!IsMounted) return;
                if (InitialPath == "--demo") Demo();
                else if (InitialPath is { } path) TryOpen(path);
                else Refresh();
            });
        }
    }
    protected override void OnUnmount()
    {
        if (Root is { } root) { root.LayoutCompleted -= LayoutChanged; root.Input.PreviewKeyDown -= KeyDown; }
        if (_window != null) _window.ClosingRequested -= Closing;
        _noticeTimer?.Dispose();
        CancelValidation();
        ClearMeasurements();
        SaveSettings();
        _cancel?.Cancel();
        ResetProbe();
        StopReleaseTask();
        CancelEnvironmentScan();
    }
    void LayoutChanged(UIRoot root)
    {
        var w = root.ViewportSize.Width;
        if (w > 0 && w != _width) { _width = w; Refresh(); }
    }
    void Refresh() => _revision.Value = _revision.Peek() + 1;
    void Changed(bool preview = false)
    {
        _environment = null;
        _dirty = true;
        if (preview) ResetPreview();
        CancelValidation();
        _plan = Planning.CheckAll(_workspace!, R.Targets, false);
        if (!_workspace!.Sample) ValidateAfterEdit();
        Refresh();
    }
    // Only cheap, in-memory checks run on keystrokes. The last edit wins;
    // Review always makes a fresh, synchronous preflight before starting a build.
    void CancelValidation()
    {
        ++_validationId;
        _validation?.Dispose();
        _validation = null;
    }
    void ValidateAfterEdit()
    {
        var generation = _validationId;
        _validation = Root?.Clock?.Schedule(TimeSpan.FromMilliseconds(250), () =>
        {
            if (generation != _validationId || !IsMounted || _workspace == null) return;
            var snapshot = _workspace with { Recipe = R.Snapshot() };
            var dispatcher = Root!.Host!.Dispatcher!;
            _ = Task.Run(() =>
            {
                try
                {
                    var plans = Planning.CheckAll(snapshot, snapshot.Recipe.Targets);
                    dispatcher.Post(() =>
                    {
                        if (generation != _validationId || !IsMounted) return;
                        _validation = null;
                        _plan = plans;
                        Refresh();
                    });
                }
                catch (Exception ex)
                {
                    dispatcher.Post(() =>
                    {
                        if (generation != _validationId || !IsMounted) return;
                        _validation = null;
                        Tell("校验失败：" + ex.Message);
                    });
                }
            });
        });
    }
    void Recheck()
    {
        CancelValidation();
        _plan = Planning.CheckAll(_workspace!, R.Targets);
    }
    void Tell(string text)
    {
        _notice = text;
        _noticeTimer?.Dispose();
        _noticeTimer = Root?.Clock?.Schedule(TimeSpan.FromSeconds(4), () => { _notice = ""; Refresh(); }); Refresh();
    }
    void Nav(Section page, string? focusTarget = null)
    {
        if (_section == Section.EnvironmentManager) CancelEnvironmentScan();
        _section = page; _previewOnly = false; _notice = ""; _dialog = null;
        if (page == Section.EnvironmentManager)
        {
            _environmentTarget = focusTarget ?? "all";
            _toolFilter = "required";
            ScanEnvironment();
        }
        if (_workspace?.File is { } file) _settings.Pages[file] = page;
        SaveSettings(); Refresh();
    }
    void PickTarget(string key)
    {
        _targetKey = key; ResetPreview(); _previewOnly = false; Refresh();
    }
    void Go(Target target, Section to)
    {
        if (to == Section.Automation) { _autoTarget = target.Key; _automationTab = "remote"; }
        if (to == Section.Targets) _architecture = "all";
        PickTarget(target.Key); Nav(to, target.Key);
    }
    void KeyDown(KeyEvent e)
    {
        if (_dialog != null || e.IsRepeat || !e.HasPrimaryModifier) return;
        if (e.PhysicalKey == PhysicalKey.KeyS && _workspace != null) { e.PreventDefault(); Save(); }
        if (e.PhysicalKey == PhysicalKey.KeyO) { e.PreventDefault(); RequestOpen(() => PickFile(TryOpen)); }
    }
    void Closing(WindowClosingEventArgs e)
    {
        if (_allowClose || (!_dirty && !Running)) return;
        e.Cancel = true;
        RequestOpen(() => { _allowClose = true; _window?.Close(); });
    }
    void Theme()
    {
        _settings.Dark = _dark = !_dark;
        if (Root is { } root) ArcTheme.SetDark(root, _dark);
        SaveSettings(); Refresh();
    }
    Node Brand(bool mini = false) => Box("kp-brand", mini ? [Box("kp-logo", Glyph(Package, 23))] : [Box("kp-logo", Glyph(Package, 23)), T("Kapsel", "kp-brand-name")]);
    Node Sidebar()
    {
        var items = new List<Node> {Brand(Small),Clickable("切换项目","kp-project",ProjectMenu,
            Small ? [Glyph(L.Folder)] : [Grow(Clip(R.Product.Name,"kp-medium"),Clip(R.Product.Version+"   /   "+R.Publish.Configuration,"kp-caption")),Glyph(L.ChevronDown,16)])};
        foreach (var section in Enum.GetValues<Section>())
        {
            var page = Pages[(int)section];
            items.Add(Clickable(page.Title, "kp-nav" + (_section == section ? " kp-current" : ""), () => Nav(section),
                Small ? [Glyph(page.Icon, 20)] : [Glyph(page.Icon, 20), new Text(page.Title)]));
        }
        items.Add(Grow());
        items.Add(Box("kp-side-foot", Small ? [ThemeButton()] : [Spread(Caption(Catalog.Platforms[Catalog.Host] + "  ·  " + System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()), ThemeButton())]));
        return Box("kp-side", items.ToArray());
    }
    Node ThemeButton() => IconButton(_dark ? "浅色模式" : "深色模式", _dark ? L.Sun : L.Moon, Theme);
    Node Header()
    {
        var (title, detail, _) = Pages[(int)_section];
        var specific = _section is Section.Installer or Section.Signing && Current != null;
        if (_section == Section.Installer && Current is { IsSetup: false }) { title = "包含内容"; detail = "选择随包交付的资源。此格式不提供安装时选装。"; }
        var labels = new List<Node> { Grow(T(title, "kp-title"), Note(detail)) };
        if (_workspace!.Sample) labels.Add(Pill("示例方案", "kp-blue"));
        if (!_dirty && _workspace.File != null) labels.Add(Pill("方案已保存", "kp-good", L.Check));
        else labels.Add(Button(_dirty ? "保存方案" : "另存为", () => Save(), icon: SaveIcon));
        if (Compact && CanPreview) labels.Add(Button(_previewOnly ? "配置" : "预览", () => { _previewOnly = !_previewOnly; Refresh(); }));
        var head = Box("kp-head", Row(labels.ToArray()));
        if (specific)
        {
            var groups = R.Targets.GroupBy(t => t.Platform).ToList();
            var curr = Current!;
            var peers = R.Targets.Where(t => t.Platform == curr.Platform).ToList();
            var choices = peers.Select(t => (t.Key, t.Info.Label + (t.Platform is "win" or "linux" && t.Architecture == "x64" && peers.Any(p => p.Format == t.Format && p != t) ? " · x64" : ""))).ToArray();
            var formats = choices.Length > 3 || curr.Platform == "osx" || Compact && choices.Length > 2 ? Box("kp-wide", Choose(curr.Key, PickTarget, choices)) : Tabs(curr.Key, PickTarget, choices);
            head.Children!.Add(Row(formats, Grow(), Box("kp-min", Choose(curr.Platform, id => PickTarget(R.Targets.First(t => t.Platform == id).Key), groups.Select(g => (g.Key, Catalog.Platforms[g.Key])).ToArray()))));
        }
        return head;
    }
    bool CanPreview => _section is Section.Project or Section.Installer or Section.Signing or Section.Automation;
    Node Split(Node editor, Node preview)
    {
        if (Compact) return _previewOnly ? preview : editor;
        return new ResizablePanels
        {
            Class = "kp-resize",
            InitialRatio = 0.61,
            MinRatio = .55,
            MaxRatio = .65,
            Ratio = _settings.SplitRatio,
            RatioChanged = v => { _settings.SplitRatio = v; Refresh(); },
            First = Box("kp-pane-left", editor),
            Second = Box("kp-pane-right", preview)
        };
    }
    Node CurrentView()
    {
        var node = _section switch
        {
            Section.Project => ProjectView(),
            Section.Targets => TargetsView(),
            Section.History => HistoryView(),
            Section.Automation => AutomationView(),
            Section.EnvironmentManager => EnvironmentView(),
            _ when Current == null => Blank(Package, "还没有打包目标", "选择格式后即可设置安装内容和签名。", Button("选择目标", () => Nav(Section.Targets), true)),
            Section.Installer => InstallerView(Current!),
            _ => SigningView(Current!)
        };
        if (!_offsets.TryGetValue(_section, out var scroll)) _offsets[_section] = scroll = new();
        return new Div { Class = "kp-scroll", Key = $"{_section}:{_targetKey}:{_previewOnly}", ScrollController = scroll, Children = [node] };
    }
    Node StatusBar()
    {
        var ready = _plan.Values.Count(p => p.Ready);
        var info = Running ? "正在构建 · 查看进度" : _workspace!.Sample ? $"示例 · {ready} / {_plan.Count} 个目标可预演" : $"{ready} / {_plan.Count} 个目标就绪";
        if (_validation != null && !Running) info = "正在检查本机环境…";
        if (_notice != "") info = _notice;
        return Box("kp-status", Grow(Row(Glyph(ready == _plan.Count ? L.CircleCheck : L.Info), Grow(Clip(info, "kp-note")))),
            Running ? Button("查看进度", () => Nav(Section.History), true, css: "kp-big") : Button("检查并构建", () => Review(), true, css: "kp-big"));
    }
}
