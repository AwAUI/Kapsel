using System.Text;
using System.Text.RegularExpressions;

namespace Kapsel.Core;

/// <summary>Metadata for DEB and RPM. Both formats install the same file layout.</summary>
public static class LinuxPackages
{
    // Neither dpkg-deb nor rpmbuild can see libraries that .NET (ICU, OpenSSL) and AwAUI
    // (X11, Wayland, EGL) load at run time. Vulkan is optional in AwAUI and is not listed.
    static readonly string[] Deb = [
        "libc6", "libgcc-s1", "libstdc++6",
        "libicu78 | libicu77 | libicu76 | libicu75 | libicu74 | libicu72 | libicu70 | libicu67", "libssl3t64 | libssl3",
        "libx11-6", "libxext6", "libxi6", "libxrandr2", "libwayland-client0", "libwayland-egl1", "libxkbcommon0",
        "libegl1", "libgles2", "libglib2.0-0t64 | libglib2.0-0"
    ];
    // Sonames do not depend on how a distribution names its packages. ICU has a versioned
    // soname and .NET accepts any recent version, so it needs the package name. rpmbuild
    // adds the libraries linked by the payload, including the glibc version.
    static readonly string[] Rpm = [
        "libicu", .. new[] { "libssl.so.3", "libX11.so.6", "libXext.so.6", "libXi.so.6", "libXrandr.so.2", "libwayland-client.so.0",
            "libwayland-egl.so.1", "libxkbcommon.so.0", "libEGL.so.1", "libGLESv2.so.2", "libglib-2.0.so.0" }.Select(s => s + "()(64bit)")
    ];
    public static IReadOnlyList<string> Defaults(string format) => format == "rpm" ? Rpm : Deb;
    public static bool ValidDependency(string? value) => value != null && Regex.IsMatch(value.Trim(), @"\A[!-~]([ -~]*[!-~])?\z") && !value.Contains(',') && !value.Contains('%');
    static string[] Dependencies(Target t) => (t.Depends ?? Defaults(t.Format)).Select(d => d.Trim()).ToArray();

    internal static string DebControl(Recipe r, Target t)
    {
        var depends = Dependencies(t);
        return $"Package: {t.PackageName}\nVersion: {r.Product.Version}-{t.Revision}\nArchitecture: {(t.Architecture == "arm64" ? "arm64" : "amd64")}\nMaintainer: {t.Maintainer}\n" +
            (depends.Length == 0 ? "" : $"Depends: {string.Join(", ", depends)}\n") + $"Description: {t.Description}\n";
    }

    /// <param name="root">Prepared file tree, with usr/ at the top level.</param>
    internal static string RpmSpec(Recipe r, Target t, string root)
    {
        static string Text(string? s) => (s ?? "").Replace("%", "%%");
        // Brackets avoid backslashes, which RPM macros and the regex would both unescape.
        static string Literal(string s) => Regex.Replace(s, "[.+]", "[$0]");
        var name = t.PackageName!;
        var app = "/usr/lib/" + name;
        // Libraries shipped in the application folder must not become system requirements. The
        // optional .NET tracing provider links an lttng-ust soname that distributions have dropped.
        var bundled = Directory.EnumerateFiles(Path.Combine(root, "usr", "lib", name), "*", SearchOption.AllDirectories).Select(f => Path.GetFileName(f))
            .Where(f => Regex.IsMatch(f, @"\A[a-zA-Z0-9_.+-]+\.so(\.[0-9]+)*\z")).Distinct().Order(StringComparer.Ordinal).Select(Literal);
        var spec = new StringBuilder();
        // Stripping corrupts .NET single-file executables, so skip all post-install processing.
        spec.Append($"""
            %global debug_package %nil
            %global __os_install_post %nil
            %global _build_id_links none
            %global __provides_exclude_from ^{Literal(app)}/.*$
            %global __requires_exclude ^({string.Join('|', bundled.Prepend("liblttng-ust[.]so[.0-9]*"))})([(].*)?$
            Name: {name}
            Version: {r.Product.Version}
            Release: {t.Revision}
            Summary: {Text(t.Description)}
            License: {r.Product.LicenseId}

            """.ReplaceLineEndings("\n").Replace("%nil", "%{nil}"));
        if (!string.IsNullOrWhiteSpace(r.Product.Publisher)) spec.Append($"Vendor: {Text(r.Product.Publisher)}\n");
        foreach (var d in Dependencies(t)) spec.Append($"Requires: {d}\n");
        spec.Append($"\n%description\n{Text(t.Description)}\n");
        spec.Append($"\n%install\nmkdir -p \"%{{buildroot}}\"\ncp -a '{Text(root.Replace("'", "'\\''"))}/.' \"%{{buildroot}}/\"\nchmod -R u+rwX,go+rX,go-w \"%{{buildroot}}\"\n");
        spec.Append($"\n%files\n%defattr(-,root,root,-)\n{app}\n/usr/bin/{name}\n/usr/share/applications/{name}.desktop\n");
        if (Directory.Exists(Path.Combine(root, "usr", "share", "pixmaps"))) spec.Append($"/usr/share/pixmaps/{name}.png\n");
        return spec.ToString();
    }
}
