using Kapsel.Core;
using System.Text.Json;

static class RegressionChecks
{
    static void Expect(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }
    static void Invalid(Action action, string message)
    {
        try { action(); } catch (InvalidDataException) { return; }
        throw new Exception(message);
    }
    public static async Task Run()
    {
        var root = Directory.CreateTempSubdirectory("kapsel-regression-");
        try
        {
            var dir = root.FullName;
            void FileAt(string name, string content)
            {
                var path = Path.Combine(dir, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, content);
            }
            void Project(string name, string tfm, string package, string properties = "", string type = "Exe") =>
                FileAt($"src/{name}.csproj", $"""
                    <Project Sdk="Microsoft.NET.Sdk">
                      <PropertyGroup>
                        <TargetFramework>{tfm}</TargetFramework>
                        <OutputType>{type}</OutputType>{properties}
                      </PropertyGroup>
                      <ItemGroup><PackageReference Include="{package}" /></ItemGroup>
                    </Project>
                    """);
            Project("Leaf.Browser", "net10.0-browser", "AwAUI.Browser");
            Project("Leaf.HarmonyOS", "net10.0", "AwAUI.HarmonyOS");
            Project("Leaf.Core", "net10.0", "AwAUI", type: "Library");
            Project("Leaf.Tests", "net10.0", "AwAUI.Desktop", "<IsTestProject>true</IsTestProject>");
            Project("Leaf.Desktop", "net10.0", "AwAUI.Desktop.Windows", "<Version>1.0.4</Version>");
            const string mobile = "<ApplicationDisplayVersion>3.2.1</ApplicationDisplayVersion><ApplicationVersion>321</ApplicationVersion><ApplicationId>com.example.leaf</ApplicationId>";
            Project("Leaf.Android", "net10.0-android", "AwAUI.Android", mobile);
            Project("Leaf.iOS", "net10.0-ios", "AwAUI.iOS", mobile);
            FileAt("Leaf.slnx", "<Solution><Folder Name=\"/src/\">" + string.Concat(Directory.EnumerateFiles(Path.Combine(dir, "src"), "*.csproj").Select(p => $"<Project Path=\"src/{Path.GetFileName(p)}\" />")) + "</Folder></Solution>");
            FileAt("extras/help/index.txt", "example");
            var work = Projects.Open(Path.Combine(dir, "Leaf.slnx"));
            var r = work.Recipe;
            Expect(r.Projects.Count == 3 && r.Projects["desktop"].Path == "src/Leaf.Desktop.csproj", "Skip browser, tests, Harmony and shared libraries");
            Expect(Projects.Open(dir).Recipe.Projects["desktop"].Path == r.Projects["desktop"].Path, "Directory and solution disagree");
            Expect(r.Projects["ios"].BuildNumber == "321" && r.Projects["android"].VersionCode == 321, "Mobile build inheritance");
            var android = r.Targets.Single(t => t.Platform == "android");
            var ios = r.Targets.Single(t => t.Platform == "ios");
            Expect(android.Filename(r).Contains("3.2.1") && ios.VersionFor(r) == "3.2.1" && r.Product.Version == "1.0.4", "Platform versions must be independent");
            android.SigningProfile = "play"; ios.SigningProfile = "device";
            r.Projects["android"].LastReleasedBuild = "321";
            r.Projects["ios"].LastReleasedBuild = "322";
            Expect(!Planning.Check(work, android, false).Ready && !Planning.Check(work, ios, false).Ready, "Do not accept equal or decreasing version");
            r.Projects["android"].VersionCode = 322;
            r.Projects["ios"].BuildNumber = "322.0.1";
            Expect(Planning.Check(work, android, false).Ready && Planning.Check(work, ios, false).Ready, "Accept increasing versions");
            foreach (var kind in new[] { "Browser", "HarmonyOS", "Core", "Tests" }) Invalid(() => Projects.Open(Path.Combine(dir, "src", $"Leaf.{kind}.csproj")), "Not a desktop head: " + kind);
            var native = r.Targets.First(t => t.EntryId == "desktop");
            var original = r.Projects["desktop"].Framework;
            r.Projects["desktop"].Framework = "net9.0";
            Expect(Planning.Check(work, native).Problems.Any(p => p.Page == Section.Project), "Unavailable framework should be blocked");
            r.Projects["desktop"].Framework = original;
            Project("Second", "net10.0", "AwAUI.Desktop");
            try { Projects.Open(dir); throw new Exception("Silently selected an ambiguous project"); }
            catch (EntryChoiceException ex) { Expect(ex.Kind == "desktop" && ex.Paths.Length == 2, "Choice list"); }
            Expect(Projects.Open(dir, new Dictionary<string, string> { { "desktop", "src/Second.csproj" } }).Recipe.Projects["desktop"].Path == "src/Second.csproj", "Manual entry");

            var win = r.Enable(Catalog.All.Single(f => f.Key == "win-x64:setupExe"));
            Expect(win.Policy("help") == "selected" && win.Shortcut == "unselected", "Auto-detect existing help");
            var other = new Asset { Id = "help.zh-CN", Name = "中文教程", Source = "extras/tutorial", Destination = "tutorial" };
            FileAt("extras/tutorial/text.md", "text");
            r.Components.Add(other); win.Components![other.Id] = "unselected";
            var core = Path.Combine(dir, "publish"); FileAt("publish/Leaf.exe", "123456789");
            var footprint = InstallFootprint.Measure(work, win, core, CancellationToken.None);
            Expect(footprint.CoreBytes == 9 && InstallFootprint.Total(footprint.CoreBytes, ["help"], id => footprint.Components[id]) == 16, "Actual uncompressed sizes");
            Expect(InstallFootprint.Total(footprint.CoreBytes, [], _ => null) == 9 && InstallFootprint.Total(9, ["missing"], _ => null) == null, "Missing data must not count as zero");
            string Script()
            {
                var builder = new Builder(work, Path.Combine(dir, "out"), _ => { });
                return builder.InstallerScript(win, core, "Leaf.exe", Path.Combine(dir, "Leaf-Setup.exe"));
            }
            var before = Script();
            r.Components.Reverse();
            var after = Script();
            foreach (var line in before.Split('\n').Where(s => s.StartsWith("Name: asset_") || s.Contains("Components: asset_")))
                Expect(after.Contains(line.TrimEnd()), "Inno component identity changed with order");
            Expect(after.Contains("Components: " + Builder.ComponentName(other)) && after.Contains("Flags: unchecked"), "Inno task and file mapping");
            win.AppId = "com.leaf.custom"; win.Scope = "allUsers"; r.Disable(win);
            var roundtrip = r.Snapshot();
            Expect(!roundtrip.Targets.Any(t => t.Key == win.Key) && !Automation.Workflow(roundtrip.Targets).Contains(win.Key), "Disabled targets must not build");
            var restored = roundtrip.Enable(win.Info);
            Expect(restored.Scope == "allUsers" && restored.AppId == win.AppId && restored.Policy(other.Id) == "unselected", "Restored target settings");
            FileAt("tools/apksigner.bat", ""); FileAt("tools/lib/apksigner.jar", "");
            Expect(Planning.LocateTool("apksigner", [Path.Combine(dir, "tools")], true) == Path.Combine(dir, "tools", "lib", "apksigner.jar"), "Android SDK Windows launcher");
            FileAt(".git", "gitdir: ../worktree");
            var rootDir = Automation.RepositoryRoot(Path.Combine(dir, "src"));
            var config = Automation.ConfigurationPath(rootDir, Path.Combine(dir, "src/Leaf App/kapsel.json"));
            var workflow = Automation.Workflow([Catalog.All.Single(t => t.Key == "linux-x64:appImage").Create(r)], config: config).ReplaceLineEndings("\n");
            Expect(workflow.Contains("--config \"src/Leaf App/kapsel.json\"") && workflow.Contains("/*/*/linux-x64/appImage/delivery.tar.gz") &&
                workflow.Contains("/delivery.tar.gz\n") && workflow.Contains("/manifest.json\n"), "Workflow location / AppImage permissions without duplicate raw payload");
            Expect(workflow.Contains("run-name: Kapsel ${{ inputs.request_id || github.ref_name }}") && workflow.Contains("KAPSEL_CI_RECIPE: ${{ inputs.recipe_hash }}") && workflow.Contains("--executor local --ci"), "CI pins recipe and runs locally on the assigned runner");
            var crossWin = Catalog.All.Single(f => f.Key == "win-x64:portableExe").Create(r);
            var macRoute = Planning.Route(work, crossWin, "osx");
            Expect(macRoute.CanBuildLocally && macRoute.Mode == "singleFile" && macRoute.Executor == "local", "macOS cross-publishes Windows self-contained single-file EXE");
            crossWin.PublishMode = "nativeAot";
            var aotRoute = Planning.Route(work, crossWin, "osx");
            Expect(!aotRoute.CanBuildLocally && aotRoute.Mode == "nativeAot" && aotRoute.Executor == "local", "Never silently cross-compile Windows NativeAOT");
            r.Remote = new RemoteOptions { Repository = "awa/leaf", Ref = "release/v1", Workflow = "package.yml" };
            var automaticAot = Planning.Route(work, crossWin, "osx");
            Expect(automaticAot.Remote && automaticAot.Runner == "windows-latest", "NativeAOT routes to Windows Actions when remote is configured");
            crossWin.Executor = "selfHosted"; crossWin.RunnerLabel = "signing-node";
            Expect(Planning.Runner(crossWin) == "[self-hosted, Windows, X64, 'signing-node']", "Runner labels are statically generated from target OS");
            var selfHostedYaml = Automation.Workflow([crossWin]);
            Expect(selfHostedYaml.Contains("[self-hosted, Windows, X64, 'signing-node']") && selfHostedYaml.Contains("inputs.executor == 'selfHosted'"), "Self-hosted workflow uses a fixed runner label and selection gate");
            Expect(Automation.Command("build", crossWin).Contains("--allow-remote"), "CLI command includes remote consent for explicit runner");
            Expect(Planning.RemoteProblem(new RemoteOptions { Repository = "a/b", Ref = "feature/one", Workflow = "package.yml" }) == null &&
                Planning.RemoteProblem(new RemoteOptions { Repository = "a/b; malicious", Ref = "main", Workflow = "../bad.yml" }) != null, "Validate remote identifiers without shell interpolation");
            var publishedAot = Path.Combine(dir, "Native.csproj");
            File.WriteAllText(publishedAot, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType><PublishAot>true</PublishAot></PropertyGroup></Project>");
            Expect(Projects.Inspect(publishedAot).PublishAot, "Detect inherited PublishAot from the project without building");
            var events = new List<BuildEvent>();
            string? dispatchTitle = null;
            var calls = new List<string[]>();
            var runCommit = new string('a', 40);
            var workflowState = "active";
            using var cancel = new CancellationTokenSource();
            bool stopAfterDispatch = false;
            GitHubActions.Run RunInfo() => new(234L, dispatchTitle!, runCommit, "completed", "success",
                [new("completed", "success", [new("Build", "completed", "success")])]);
            Task<string> FakeGh(string[] args, CancellationToken ct)
            {
                calls.Add(args);
                ct.ThrowIfCancellationRequested();
                if (args.Take(2).SequenceEqual(["workflow", "run"]))
                {
                    dispatchTitle = "Kapsel " + args.Single(a => a.StartsWith("request_id=", StringComparison.Ordinal))["request_id=".Length..];
                    if (stopAfterDispatch) cancel.Cancel();
                    return Task.FromResult("dispatched");
                }
                if (args.Take(2).SequenceEqual(["run", "list"]))
                    return Task.FromResult(JsonSerializer.Serialize([RunInfo() with { DatabaseId = 235, DisplayTitle = "Kapsel unrelated" }, RunInfo()], CoreJson.Wire.RunArray));
                if (args.Take(2).SequenceEqual(["run", "view"]))
                    return Task.FromResult(JsonSerializer.Serialize(RunInfo(), CoreJson.Wire.Run));
                if (args.Take(3).SequenceEqual(["run", "cancel", "234"])) return Task.FromResult("requested");
                if (args.Take(2).SequenceEqual(["run", "download"]))
                {
                    var folder = args[Array.IndexOf(args, "--dir") + 1]; Directory.CreateDirectory(folder);
                    return Task.FromResult("downloaded");
                }
                if (args.Take(2).SequenceEqual(["api", "user"])) return Task.FromResult("tester\n");
                if (args.Any(a => a.Contains("/actions/workflows/", StringComparison.Ordinal))) return Task.FromResult(workflowState + "\n");
                if (args.Any(a => a.Contains("/commits/", StringComparison.Ordinal))) return Task.FromResult(new string('a', 40) + "\n");
                throw new Exception("Unexpected fake gh invocation: " + string.Join(" ", args));
            }
            var actions = new GitHubActions(FakeGh, TimeSpan.Zero);
            var probe = await actions.ProbeAsync(r.Remote, CancellationToken.None);
            Expect(probe.ToString().Contains("awa/leaf@release/v1") && probe.Account == "tester" && calls.Count == 3, "Probe GitHub account, workflow and selected commit without dispatch");
            Task<Outcome> Dispatch() => actions.DispatchAsync(r.Remote, crossWin, automaticAot, r.Fingerprint(), events.Add,
                (folder, _) => Task.FromResult(new Outcome(crossWin.Key, "built", folder, "verified", [])), cancel.Token);
            var received = await Dispatch();
            Expect(received.Status == "built" && received.RunUrl!.EndsWith("/234") && received.Commit == new string('a', 40) && events.Any(e => e.Stage == "下载产物"), "Track one correlated run and return progress and commit");
            Expect(calls.Single(a => a[0] == "workflow").Contains("expected_commit=" + probe.Commit) && workflow.Contains("inputs.expected_commit == github.sha"), "Pin the checked commit before assigning a runner");
            calls.Clear(); workflowState = "disabled_manually";
            Expect((await Dispatch()).Status == "failed" && calls.All(a => a[0] == "api"), "Do not dispatch a disabled workflow");
            calls.Clear(); workflowState = "active"; runCommit = new string('b', 40);
            Expect((await Dispatch()).Status == "failed" && !calls.Any(a => a[1] is "download" or "cancel" or "view"), "Never consume a run for a moved ref");
            calls.Clear(); runCommit = probe.Commit; stopAfterDispatch = true;
            var stopped = await Dispatch();
            Expect(stopped.Status == "cancelled" && stopped.RunUrl!.EndsWith("/234") && calls.Single(a => a[1] == "cancel")[2] == "234", "Cancel only the correlated run, even when cancelled during dispatch");
            Expect(Builder.MacPermissions(false, null) == null && Builder.MacPermissions(true, null)!.ToString().Contains("allow-jit"), "NativeAOT vs JIT permissions");
            FileAt("app.plist", "<plist><dict><key>com.example.option</key><true/></dict></plist>");
            var custom = Builder.MacPermissions(true, Path.Combine(dir, "app.plist"))!.ToString();
            Expect(custom.Contains("allow-jit") && custom.Contains("com.example.option"), "Merge plist");
            FileAt("app.plist", "<plist><dict><key>com.apple.security.cs.allow-jit</key><false/></dict></plist>");
            Invalid(() => Builder.MacPermissions(true, Path.Combine(dir, "app.plist")), "Conflicting JIT setting");
            var mac = Catalog.All.First(f => f.Format == "macZip").Create(r); mac.Notarize = true;
            Expect(!Planning.Check(work, mac, false).Ready, "Do not notarize ad-hoc packages");
            mac.SigningProfile = "mac-release";
            Expect(Automation.Variables(mac).Contains("KAPSEL_MAC_RELEASE_NOTARY_PROFILE"), "Keychain profile alias");
            var diagnostic = Builder.FailureDetail(new string('w', 2500) + "\nerror CS0234: missing type", "", dir, false);
            Expect(diagnostic.Contains("CS0234"), "Keep errors after long compiler warnings");
        }
        finally { root.Delete(true); }
        Console.WriteLine("Regression checks passed.");
    }
}
