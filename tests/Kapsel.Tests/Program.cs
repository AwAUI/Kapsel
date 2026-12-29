using AwAUI;
using AwAUI.Desktop;
using AwAUI.Headless;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.UI;
using Kapsel.Desktop;
using Kapsel.Core;

if (args is ["--windows-msix-smoke"] or ["--windows-msix-deploy", "--trust-test-leaf"])
{
    try { await WindowsMsixChecks.Run(deploy: args[0] == "--windows-msix-deploy"); }
    catch (Exception ex) { Console.Error.WriteLine(ex.Message); Environment.ExitCode = 1; }
    return;
}
if (args.Any(arg => arg.StartsWith("--windows-msix-", StringComparison.Ordinal) || arg == "--trust-test-leaf"))
{
    Console.Error.WriteLine("Use --windows-msix-smoke for packaging only. Real deployment requires --windows-msix-deploy --trust-test-leaf on a Windows test desktop.");
    Environment.ExitCode = 2;
    return;
}

CoreChecks.Run();
await IssueChecks.Run();
await RegressionChecks.Run();
await DeliveryChecks.Run();
await ArchitectureChecks.Run();
UpdateChecks.Run();
var platform = new HeadlessPlatform();
var errors = new List<Exception>();
using var builder = Kapsel.Desktop.Program.Configure(AwAppBuilder.Create().UsePlatform(platform).UseSoftwareRenderer())
    .UseWindowOptions(new WindowOptions { Size = new Size(1320, 816) })
    .ConfigureHost(h => { h.Root.UnhandledError += e => errors.Add(e.Exception); h.Root.Diagnostic += d => Console.Error.WriteLine(d); });
using var host = builder.CreateHost(new MainPage { Temporary = true });
var screenshotFolder = args.FirstOrDefault();
if (screenshotFolder != null) Directory.CreateDirectory(screenshotFolder);
void Frame(int n = 4)
{
    for (int i = 0; i < n; i++) { platform.RunFrame(); host.RunFrame(); }
    if (errors.Count != 0) throw new AggregateException(errors);
}
void Shot(string name)
{
    Frame();
    if (screenshotFolder == null) return;
    if (name is "workflow" or "remote" or "arm64" or "universal" or "environment") { Thread.Sleep(300); Frame(); }
    using var bmp = host.CaptureSnapshot()!;
    PngCodec.Save(bmp, Path.Combine(screenshotFolder, name + ".png"));
}
IEnumerable<Element> Tree(Element element)
{
    yield return element;
    foreach (var child in element.Children) foreach (var node in Tree(child)) yield return node;
}
Element Find(string label) => Tree(host.Root.RootElement).FirstOrDefault(e => e.TextContent == label && e.IsRendered && e.Tag == "text" || e.AriaLabel == label && e.IsRendered)
    ?? throw new Exception($"Missing {label} on page: " + string.Join(" / ", Tree(host.Root.RootElement).Where(e => e.Tag == "text").Select(e => e.TextContent)));
void Click(string label)
{
    var el = Find(label);
    var rect = el.GetBoundingClientRect();
    var point = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
    var win = (HeadlessWindow)host.Window;
    win.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, point, PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(Environment.TickCount64)));
    win.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, point, PointerButtons.Left, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(Environment.TickCount64)));
    Frame();
}
void Absent(string text)
{
    if (Tree(host.Root.RootElement).Any(e => e.IsRendered && e.Tag == "text" && e.TextContent == text)) throw new Exception("Unexpected: " + text);
}
Shot("home");
Click("体验示例"); Shot("install"); Find("60 MB");
Click("离线帮助（默认选中）"); Shot("minimal"); Find("48 MB"); Absent("60 MB");
Click("恢复默认"); Find("60 MB");
Click("预览向导"); Shot("wizard"); Find("安装目录");
Click("下一步"); Find("选择组件"); Click("下一步"); Find("附加任务"); Click("下一步"); Find("确认安装"); Click("模拟安装"); Click("完成");
Click("绿色 EXE"); Find("文件清单"); Absent("创建桌面快捷方式");
Click("Windows"); Click("Android"); Shot("android"); Find("Google Play AAB"); Absent("创建桌面快捷方式");
Click("Google Play AAB"); Click("Android"); Click("iOS"); Shot("ios"); Find("商店 IPA"); Absent("安装范围");
Click("iOS"); Click("Windows"); Find("60 MB");
Click("添加组件"); Find("安装相对路径"); Click("取消");
Click("项目信息"); Shot("project"); Find("应用名称");
Click("打包目标"); Shot("targets"); Find("所有平台");
Click("ARM64"); Shot("arm64"); Find("绿色 EXE · ARM64"); Absent("win-x64");
Click("Universal"); Shot("universal"); Find("应用 ZIP · Universal"); Absent("win-arm64"); Click("全部架构");
Click("检查构建环境");
for (int i = 0; i < 600 && !Tree(host.Root.RootElement).Any(e => e.TextContent == "本机构建机"); i++) { Thread.Sleep(25); Frame(); }
Find("本机构建机"); Find(".NET SDK"); Find("目标所需"); Shot("environment");
Click("详情"); Find("安装指引"); Shot("tool-details"); Click("关闭"); Click("全部工具"); Find("GitHub CLI");
Click("签名与更新"); Click("MSIX"); Shot("signing"); Find("描述文件地址");
Click("证书管理器"); Find("Windows 签名证书管理器"); Find("读取证书"); Shot("signing-certs"); Click("关闭");
Click("更新服务"); Find("检查线上版本"); Shot("update-verify"); Click("发布更新"); Find("发布到站点"); Shot("update-publish");
Click("本地服务"); Find("启动只读服务"); Shot("update-server"); Click("关闭");
Console.WriteLine("UI checks passed.");
Click("CLI 与 CI"); Shot("cli"); Find("执行打包"); Click("GitHub Actions"); Shot("workflow"); Find("复制 YAML");
Click("远程构建"); Shot("remote"); Find("检查 GitHub 连接和工作流"); Find("kapsel probe --config \"kapsel.json\""); Absent("复制 YAML");
Click("检查并构建"); Shot("review"); Find("开始预演"); Click("开始预演"); Shot("running"); Find("取消构建");
Click("取消构建"); Shot("cancel");
var cancel = Tree(host.Root.RootElement).Last(e => e.TextContent == "取消构建" && e.Tag == "text");
var button = cancel.Parent!; while (button.Tag != "button") button = button.Parent!;
host.Root.Input.Click(button);
for (int i = 0; i < 80; i++) { Frame(); if (Tree(host.Root.RootElement).Any(e => e.TextContent == "已取消")) break; Thread.Sleep(20); }
Find("已取消"); Shot("cancelled");
Click("安装体验"); Click("安装版 EXE"); Shot("returned");
((HeadlessWindow)host.Window).Resize(new Size(900, 685), 1); Frame(); Shot("small"); Click("预览"); Shot("preview-small");
Click("深色模式"); Shot("dark");
Console.WriteLine("Automation checks passed.");
var native = (HeadlessWindow)host.Window;
native.Resize(new Size(1100, 760), 1); Frame();
Click("浅色模式"); Click("切换项目"); Click("返回首页"); Find("打开 AwAUI 项目");
var temp = Directory.CreateTempSubdirectory("kapsel-ui-");
try
{
    var file = Path.Combine(temp.FullName, "NewApp.csproj");
    File.WriteAllText(file, "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>WinExe</OutputType></PropertyGroup></Project>");
    var transfer = new DataTransfer { Files = [HeadlessStorageFile.FromTempPath(file)] };
    var point = new Point(280, 300);
    native.SendDragEnter(transfer, point); native.SendDragOver(transfer, point); native.SendDrop(transfer, point); Frame();
    Find("应用入口"); Click("打包目标"); Click("便携 ZIP"); Find("保存方案"); Click("保存方案");
    var recipe = Projects.Open(Path.Combine(temp.FullName, "kapsel.json")).Recipe;
    if (recipe.Product.Name != "NewApp" || !recipe.Targets.Any(t => t.Format == "portableZip")) throw new Exception("Save mismatch");
    Shot("saved");
    native.Resize(new Size(1320, 905), 1); Frame();
    var help = Directory.CreateDirectory(Path.Combine(temp.FullName, "extras", "help"));
    var published = Directory.CreateDirectory(Path.Combine(temp.FullName, "published"));
    File.WriteAllBytes(Path.Combine(published.FullName, "NewApp.exe"), new byte[2048]);
    File.WriteAllBytes(Path.Combine(help.FullName, "help.txt"), new byte[512]);
    recipe.Components.Add(new Asset { Id = "help", Name = "离线帮助", Source = "extras/help", Destination = "help" });
    recipe.Targets.Clear();
    recipe.Enable(Catalog.All.Single(f => f.Key == "win-x64:setupExe"));
    var saved = Path.Combine(temp.FullName, "kapsel.json");
    recipe.Save(saved);
    var savedDrop = new DataTransfer { Files = [HeadlessStorageFile.FromTempPath(saved)] };
    native.SendDragEnter(savedDrop, point); native.SendDragOver(savedDrop, point); native.SendDrop(savedDrop, point); Frame();
    Click("安装体验");
    platform.HeadlessStorageProvider.EnqueueOpenFolder(HeadlessStorageFolder.FromTempPath(published.FullName));
    Click("选择发布目录");
    for (int i = 0; i < 80 && !Tree(host.Root.RootElement).Any(e => e.TextContent == "2.5 KB"); i++) { Thread.Sleep(10); Frame(); }
    Find("2.5 KB"); Shot("measured");
    Click("离线帮助（默认选中）"); Absent("2.5 KB"); Find("2 KB");
    Click("恢复默认"); Find("2.5 KB");
    Click("打包目标"); Click("安装版 EXE"); Click("保存方案");
    var disabled = Projects.Open(saved).Recipe;
    if (disabled.Targets.Count != 0 || disabled.DisabledTargets?.Single().Policy("help") != "selected") throw new Exception("Disabled settings missing");
    native.SendDragEnter(savedDrop, point); native.SendDragOver(savedDrop, point); native.SendDrop(savedDrop, point); Frame();
    Click("安装版 EXE"); Click("安装体验"); Find("离线帮助（默认选中）");
    Shot("restored");
}
finally { temp.Delete(true); }
Console.WriteLine("Project import and save checks passed.");
