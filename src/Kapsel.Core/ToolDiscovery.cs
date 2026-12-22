namespace Kapsel.Core;

public static partial class Planning
{
    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static string? FolderVariable(string key) => Environment.GetEnvironmentVariable(key) is { } path && Path.IsPathFullyQualified(path) ? path : null;
    static IEnumerable<string> Subfolders(string root)
    {
        try { return Directory.GetDirectories(root).OrderByDescending(f => Version.TryParse(Path.GetFileName(f), out var v) ? v : null).ToArray(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
    }
    internal static string? AndroidSdk()
    {
        var path = FolderVariable("ANDROID_HOME") ?? FolderVariable("ANDROID_SDK_ROOT") ??
            (OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk") :
            OperatingSystem.IsMacOS() ? Path.Combine(Home, "Library", "Android", "sdk") : Path.Combine(Home, "Android", "Sdk"));
        return Directory.Exists(path) ? path : null;
    }
    internal static string? JavaHome()
    {
        var home = FolderVariable("JAVA_HOME");
        if (home != null) return home;
        if (!OperatingSystem.IsMacOS()) return null;
        // /usr/bin/java on a Mac may be a placeholder, not a JDK.
        foreach (var root in new[] { "/opt/homebrew", "/usr/local" })
            foreach (var version in new[] { "openjdk@21", "openjdk@17", "openjdk" })
            {
                var path = Path.Combine(root, "opt", version, "libexec/openjdk.jdk/Contents/Home");
                if (File.Exists(Path.Combine(path, "bin", "javac"))) return path;
            }
        const string studio = "/Applications/Android Studio.app/Contents/jbr/Contents/Home";
        return File.Exists(Path.Combine(studio, "bin", "javac")) ? studio : null;
    }
    static IEnumerable<string> ProgramRoots() => new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
        .Select(Environment.GetFolderPath).Where(Path.IsPathFullyQualified).Distinct();
    static string? RegistryText(string key, string name)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try { return Microsoft.Win32.Registry.GetValue(key, name, null) as string; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }
    // Some signed ISCC releases carry 0.0.0.0 in the Win32 version resource.
    // Never attribute an unrelated registered installation's version to a PATH override.
    static IEnumerable<(string Directory, string? Version)> InnoInstallations()
    {
        foreach (var root in new[] { @"HKEY_CURRENT_USER\Software", @"HKEY_LOCAL_MACHINE\Software", @"HKEY_LOCAL_MACHINE\Software\WOW6432Node" })
        {
            var key = root + @"\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1";
            if (RegistryText(key, "InstallLocation") is { } path && Path.IsPathFullyQualified(path))
                yield return (Path.TrimEndingDirectorySeparator(path), RegistryText(key, "DisplayVersion"));
        }
    }
    internal static Version? InnoVersion(string path)
    {
        try
        {
            var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
            if (info.FileMajorPart > 0) return new(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
            var installed = InnoInstallations().FirstOrDefault(entry =>
                string.Equals(entry.Directory, Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase));
            return Version.TryParse(installed.Version, out var version) ? version : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
    static IEnumerable<string> WindowsKits()
    {
        if (FolderVariable("WindowsSdkDir") is { } kit) yield return kit;
        // A custom SDK location is registered even outside a VS developer shell.
        var installed = RegistryText(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows Kits\Installed Roots", "KitsRoot10");
        if (installed != null && Path.IsPathFullyQualified(installed)) yield return installed;
        foreach (var root in ProgramRoots()) yield return Path.Combine(root, "Windows Kits", "10");
    }
    internal static string? WindowsSdkLibraries(IEnumerable<string> kits, string architecture) => kits
        .SelectMany(kit => Subfolders(Path.Combine(kit, "Lib")))
        .FirstOrDefault(dir => Version.TryParse(Path.GetFileName(dir), out _) &&
            File.Exists(Path.Combine(dir, "um", architecture, "kernel32.lib")) &&
            File.Exists(Path.Combine(dir, "ucrt", architecture, "ucrt.lib")));
    static string? MsvcLinker(string architecture)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var installations = ProgramRoots().SelectMany(root => Subfolders(Path.Combine(root, "Microsoft Visual Studio"))).SelectMany(Subfolders);
        if (FolderVariable("VSINSTALLDIR") is { } vs) installations = installations.Prepend(vs);
        var versions = installations.SelectMany(dir => Subfolders(Path.Combine(dir, "VC", "Tools", "MSVC")));
        if (FolderVariable("VCToolsInstallDir") is { } vc) versions = versions.Prepend(vc);
        foreach (var bin in versions)
            foreach (var host in new[] { "Host" + Catalog.HostArchitecture, "Hostx64" }.Distinct())
            {
                var folder = Path.Combine(bin, "bin", host, architecture);
                var linker = Path.Combine(folder, "link.exe");
                if (File.Exists(linker) && File.Exists(Path.Combine(folder, "cl.exe"))) return linker;
            }
        return null;
    }
    public static string? FindTool(string tool)
    {
        if (tool is "msvc-x64" or "msvc-arm64") return MsvcLinker(tool[5..]);
        if (tool is "win-sdk-x64" or "win-sdk-arm64")
            return OperatingSystem.IsWindows() ? WindowsSdkLibraries(WindowsKits(), tool[8..]) : null;
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim('"')).Where(Path.IsPathFullyQualified);
        if (OperatingSystem.IsMacOS()) folders = folders.Concat(["/opt/homebrew/bin", "/usr/local/bin", "/usr/local/share/dotnet", Path.Combine(Home, ".dotnet")]);
        if (tool is "java" or "javac" or "jarsigner" && JavaHome() is { } java)
            return LocateTool(tool, [Path.Combine(java, "bin")], OperatingSystem.IsWindows());
        if (tool == "apksigner" && AndroidSdk() is { } sdk) folders = Subfolders(Path.Combine(sdk, "build-tools")).Concat(folders);
        if (OperatingSystem.IsWindows())
        {
            if (tool == "ISCC")
            {
                folders = folders.Concat(ProgramRoots().Select(d => Path.Combine(d, "Inno Setup 6")));
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (Path.IsPathFullyQualified(local)) folders = folders.Append(Path.Combine(local, "Programs", "Inno Setup 6"));
                folders = folders.Concat(InnoInstallations().Select(entry => entry.Directory));
            }
            if (tool is "signtool" or "makeappx")
            {
                folders = folders.Concat(WindowsKits().SelectMany(d => Subfolders(Path.Combine(d, "bin")))
                    .SelectMany(d => new[] { Path.Combine(d, Catalog.HostArchitecture), Path.Combine(d, "x64") }));
            }
        }
        var found = LocateTool(tool, folders, OperatingSystem.IsWindows());
        return found ?? (tool == "objcopy" ? LocateTool("llvm-objcopy", folders, false) : null);
    }
    internal static string? LocateTool(string tool, IEnumerable<string> folders, bool windows)
    {
        foreach (var folder in folders)
        {
            var executable = Path.Combine(folder, windows ? tool + ".exe" : tool);
            if (File.Exists(executable)) return executable;
            if (windows && tool == "apksigner")
            {
                var jar = Path.Combine(folder, "lib", "apksigner.jar");
                if (File.Exists(jar)) return jar;
            }
        }
        return null;
    }
}
