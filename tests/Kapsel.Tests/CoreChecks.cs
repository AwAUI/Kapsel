using Kapsel.Core;

static class CoreChecks
{
    static void Check(bool value, string label)
    {
        if (!value) throw new Exception(label);
    }
    public static void Run()
    {
        using var sample = new StreamReader(typeof(Kapsel.Desktop.MainPage).Assembly.GetManifestResourceStream("Leaf.json")!);
        var r = Recipe.Parse(sample.ReadToEnd());
        var w = new Workspace(r, Environment.CurrentDirectory, null, true);
        Check(r.Targets.Count == 11 && r.Targets.All(t => Planning.Check(w, t).Ready), "Leaf recipe");
        var installer = r.Targets.Single(t => t.IsSetup);
        Check(installer.Shortcut == "unselected" && installer.Policy("help") == "selected", "Installer defaults");
        Check(r.Targets.Where(t => t.EntryId != "desktop").All(t => t.Tasks == null && t.Policy("help") == "required"), "Mobile content");
        var feed = r.Targets.Single(t => t.Format == "msix");
        var snapshot = r.Snapshot();
        feed.AppInstaller!.Uri = "http://invalid.local/";
        Check(!Planning.Check(w, feed).Ready && snapshot.Targets.Single(t => t.Format == "msix").AppInstaller!.Uri.StartsWith("https://"), "Update validation / snapshot");
        Check(!Planning.SafePath("../escape") && !Planning.SafePath("a\\..\\b") && !Planning.SafePath("C:\\bad"), "Relative paths");
        Check(Planning.NormalizeArchivePath("./", true) == null && Planning.NormalizeArchivePath("./app/file", false) == "app/file", "GNU tar path normalization");
        foreach (var path in new[] { "./app/../escape", "/", ".//", "./C:/bad", "./app\\file" })
        {
            var rejected = false;
            try { Planning.NormalizeArchivePath(path, true); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Invalid tar path: " + path);
        }
        var yaml = Automation.Workflow(snapshot.Targets);
        Check(yaml.Contains("windows-latest") && yaml.Contains("macos-latest") && yaml.Contains("ubuntu-latest") && yaml.Contains("--target ios-arm64:ipa:adHoc"), "Workflow target selection");
        var test = Directory.CreateTempSubdirectory("kapsel-test-");
        try
        {
            var file = Path.Combine(test.FullName, "kapsel.json");
            snapshot.Save(file);
            Check(Projects.Open(file).Recipe.Serialize() == snapshot.Serialize(), "Configuration roundtrip");
            var mobile = Path.Combine(test.FullName, "Demo.Android.csproj");
            File.WriteAllText(mobile, "<Project><PropertyGroup><TargetFramework>net10.0-android</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>");
            Check(Projects.Open(mobile).Recipe.Targets.Single().Format == "apk", "Mobile-only import");
            var output = Path.Combine(test.FullName, "artifacts");
            var preview = new Builder(w, output, _ => { }).BuildAsync([installer.Key], CancellationToken.None).GetAwaiter().GetResult();
            Check(preview.Single().Status == "preview" && !Directory.Exists(output), "No output in preview mode");
            var future = false; try { Recipe.Parse("{\"schemaVersion\":2}"); } catch (InvalidDataException) { future = true; }
            Check(future, "Future schema rejected");
        }
        finally { test.Delete(true); }
        Console.WriteLine("Core checks passed.");
    }
}
