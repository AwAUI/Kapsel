using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Kapsel.Core;

static class DeliveryChecks
{
    static void Expect(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    static readonly byte[] Data = "Kapsel payload"u8.ToArray();
    static Artifact Item(string name) => new(name, Data.Length, Convert.ToHexStringLower(SHA256.HashData(Data)));

    static void Archive(string folder, PackageManifest manifest, string? extraFile = null, bool mismatch = false)
    {
        var sidecar = JsonSerializer.SerializeToUtf8Bytes(manifest, CoreJson.Wire.PackageManifest);
        File.WriteAllBytes(Path.Combine(folder, "manifest.json"), sidecar);
        using var stream = File.Create(Path.Combine(folder, "delivery.tar.gz"));
        using var gzip = new GZipStream(stream, CompressionMode.Compress);
        using var tar = new TarWriter(gzip);
        tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "./"));
        void Add(string name, byte[] bytes)
        {
            using var data = new MemoryStream(bytes);
            var entry = new PaxTarEntry(TarEntryType.RegularFile, "./" + name) { DataStream = data };
            entry.Mode |= UnixFileMode.UserExecute;
            tar.WriteEntry(entry);
        }
        // Links may precede their targets. The import must not follow them while extracting.
        foreach (var link in manifest.Links ?? [])
            tar.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "./" + link.Name) { LinkName = link.Target });
        if (mismatch) sidecar[0] = (byte)' ';
        Add("manifest.json", sidecar);
        foreach (var file in manifest.Files) Add(file.Name, Data);
        if (extraFile != null) Add(extraFile, Data);
    }

    public static async Task Run()
    {
        var temp = Directory.CreateTempSubdirectory("kapsel-delivery-");
        try
        {
            var recipe = new Recipe { Product = new Product { Name = "Test App", Version = "4.0.0", Id = "io.test.app" } };
            var work = new Workspace(recipe, temp.FullName, null, ExecutorOverride: "github");
            var output = Path.Combine(temp.FullName, "out");
            var source = temp.CreateSubdirectory("download").FullName;
            var builder = new Builder(work, output, _ => { });
            Target TargetFor(string key) => Catalog.All.Single(t => t.Key == key).Create(recipe);
            PackageManifest Manifest(Target t, params Artifact[] files) => new(t.Key, recipe.Product.Name, t.VersionFor(recipe), t.Mode(recipe),
                [.. files], null, t.SigningProfile, false);
            Task<Outcome> Import(Target t) => builder.ReceiveDelivery(t, Planning.Route(work, t), source, CancellationToken.None);
            async Task Reject(Target t, string label)
            {
                try { await Import(t); }
                catch (InvalidDataException)
                {
                    Expect(!Directory.Exists(output) || !Directory.EnumerateDirectories(output, "*.remote-*", SearchOption.AllDirectories).Any(), "Left staging files after " + label);
                    return;
                }
                throw new Exception("Accepted " + label);
            }

            var win = TargetFor("win-x64:portableExe"); win.PublishMode = "nativeAot";
            var exe = win.Filename(recipe);
            var windows = Manifest(win, Item(exe));
            var manifestPath = Path.Combine(source, "manifest.json");
            void Sidecar(PackageManifest m) => File.WriteAllBytes(manifestPath, JsonSerializer.SerializeToUtf8Bytes(m, CoreJson.Wire.PackageManifest));
            Sidecar(windows with { Mode = "singleFile" });
            await Reject(win, "wrong NativeAOT mode");
            Sidecar(windows);
            File.WriteAllBytes(Path.Combine(source, exe), new byte[Data.Length]);
            await Reject(win, "wrong SHA-256");
            File.WriteAllBytes(Path.Combine(source, exe), Data);
            var portable = await Import(win);
            Expect(File.ReadAllBytes(Path.Combine(portable.Directory!, exe)).SequenceEqual(Data), "Verified Windows delivery");

            var msix = TargetFor("win-x64:msix"); msix.AppInstaller = new();
            Sidecar(Manifest(msix, Item(msix.Filename(recipe))));
            await Reject(msix, "missing appinstaller");

            var ipa = TargetFor("ios-arm64:ipa:adHoc");
            var ipaName = ipa.Filename(recipe);
            var archive = Path.ChangeExtension(ipaName, ".xcarchive");
            Archive(source, Manifest(ipa, Item(ipaName)));
            await Reject(ipa, "missing xcarchive");
            Archive(source, Manifest(ipa, Item(ipaName), Item(archive + "/Info.plist")));
            var mobile = await Import(ipa);
            Expect(File.Exists(Path.Combine(mobile.Directory!, ipaName)) && Directory.Exists(Path.Combine(mobile.Directory!, archive)), "IPA is a file alongside its Xcode archive");

            var image = TargetFor("linux-x64:appImage");
            var appImage = Manifest(image, Item(image.Filename(recipe)));
            Archive(source, appImage, "../outside");
            await Reject(image, "tar traversal");
            Archive(source, appImage, "unlisted");
            await Reject(image, "undeclared file");
            Archive(source, appImage, mismatch: true);
            await Reject(image, "different embedded manifest");
            Archive(source, appImage);
            var linux = await Import(image);
            if (!OperatingSystem.IsWindows())
                Expect((File.GetUnixFileMode(Path.Combine(linux.Directory!, image.Filename(recipe))) & UnixFileMode.UserExecute) != 0, "AppImage executable bit");
            Expect(Directory.GetFileSystemEntries(linux.Directory!).Length == 2, "No duplicate delivery or staging folders");

            var app = TargetFor("osx-arm64:app");
            var contents = app.Filename(recipe) + "/Contents/";
            var appManifest = Manifest(app, Item(contents + "Info.plist"), Item(contents + "MacOS/Test"), Item(contents + "Resources/app/manifest.json"));
            var link = contents + "MacOS/Resources";
            Archive(source, appManifest with { Links = [new(link, "../../../outside")] });
            await Reject(app, "external bundle link");
            if (!OperatingSystem.IsWindows())
            {
                Archive(source, appManifest with { Links = [new(link, "../Resources/app")] });
                var mac = await Import(app);
                var restored = Path.Combine(mac.Directory!, link);
                Expect(new DirectoryInfo(restored).LinkTarget == "../Resources/app" && File.ReadAllBytes(Path.Combine(restored, "manifest.json")).SequenceEqual(Data), "Preserve internal macOS symlinks and nested application manifests");
                Expect(Directory.GetFileSystemEntries(mac.Directory!).Length == 2, "Only the verified app and manifest remain");
            }
            Console.WriteLine("Remote delivery checks passed.");
        }
        finally { temp.Delete(true); }
    }
}
