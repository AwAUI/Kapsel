using Kapsel.Core;
using System.Formats.Tar;

static class IssueChecks
{
    static void Expect(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    public static async Task Run()
    {
        foreach (var id in new[] { "MIT OR", "(MIT", "MIT OR AND BSD-3-Clause", "GPL-2.0++", "MIT WITH", "NotAnId", "%{lua:x}" })
            Expect(!Spdx.Valid(id), id);
        foreach (var id in new[] { "LicenseRef-Proprietary", "MIT OR (GPL-2.0+ WITH Classpath-exception-2.0 AND Apache-2.0)" })
            Expect(Spdx.Valid(id), id);

        var detail = Builder.FailureDetail("error XA0031: password=hidden", "error NETSDK1147: hidden", "/tmp", true, true);
        Expect(detail.Contains("XA0031") && detail.Contains("NETSDK1147") && !detail.Contains("hidden"), "Signed publish diagnostics");
        Expect(Toolchain.JavaProblem("net11.0-android", "openjdk version \"17.0.1\"") != null &&
            Toolchain.JavaProblem("net10.0-android", "javac 17") == null &&
            Toolchain.JavaProblem("net11.0-android", "javac 21") == null, "Android Java requirements");

        foreach (var (rid, arch) in new[] { ("linux-arm64", "aarch64"), ("linux-x64", "x86_64") })
        {
            var image = new Target { Rid = rid, Format = "appImage" };
            var yaml = Automation.Workflow([image]);
            Expect(yaml.Contains($"appimagetool-{arch}.AppImage") && yaml.Contains("APPIMAGE_EXTRACT_AND_RUN=1") &&
                yaml.Contains("sha256sum -c") && yaml.IndexOf("sha256sum", StringComparison.Ordinal) < yaml.IndexOf("kapsel doctor", StringComparison.Ordinal), rid);
            image.Executor = "selfHosted";
            Expect(!Automation.Workflow([image]).Contains("Prepare appimagetool"), "Self-hosted provisioning");
        }

        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var recipe = new Recipe { Product = new() { Name = "Demo", Id = "org.demo" },
                Projects = new() { ["desktop"] = new() { Path = "Demo.csproj" } } };
            var workspace = new Workspace(recipe, dir.FullName, null);
            var target = new Target { Rid = "win-x64", Format = "portableZip", PublishMode = "selfContained" };
            File.WriteAllText(Path.Combine(dir.FullName, "Demo.csproj"),
                "<Project><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><PublishAot>true</PublishAot></PropertyGroup></Project>");
            Expect(Planning.Check(workspace, target, false).Problems.Any(p => p.Message.Contains("PublishAot")), "Static AOT conflict");
            target.PublishMode = "nativeAot";
            Expect(Planning.Check(workspace, target, false).Ready, "NativeAOT plan");

            if (!OperatingSystem.IsWindows())
            {
                var path = Path.Combine(dir.FullName, new string('z', 110));
                File.WriteAllText(path, "test");
                File.CreateSymbolicLink(Path.Combine(dir.FullName, "link"), Path.GetFileName(path));
                async Task<byte[]> Archive()
                {
                    using var stream = new MemoryStream();
                    await Builder.WriteTar(dir.FullName, stream, "1700000000", default);
                    return stream.ToArray();
                }
                var bytes = await Archive();
                File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch);
                var rebuilt = await Archive();
                Expect(bytes.SequenceEqual(rebuilt), "Stable tar");
                using var reader = new TarReader(new MemoryStream(bytes));
                var first = reader.GetNextEntry();
                Expect(first?.Format == TarEntryFormat.Ustar && first.ModificationTime.ToUnixTimeSeconds() == 1700000000 &&
                    reader.GetNextEntry()?.LinkName == Path.GetFileName(path) &&
                    reader.GetNextEntry()?.Name == Path.GetFileName(path), "Tar metadata, order and links");
            }
        }
        finally { dir.Delete(true); }
        Console.WriteLine("Issue regression checks passed.");
    }
}
