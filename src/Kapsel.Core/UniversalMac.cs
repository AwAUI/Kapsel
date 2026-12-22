using System.Security.Cryptography;

namespace Kapsel.Core;

public sealed partial class Builder
{
    static readonly string[] MacSlices = ["osx-arm64", "osx-x64"];

    async Task VerifyMacSlices(Target target, string path, CancellationToken token, params string[] expected)
    {
        var slices = (await Run(target, "lipo", ["-archs", path], token)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (expected.Except(slices).Any()) throw new InvalidDataException($"{Path.GetFileName(path)} 缺少所需架构：{string.Join(", ", expected)}");
    }

    // ReadyToRun assemblies and single-file overlays are architecture-specific and
    // cannot be joined by lipo. Use a real universal Mach-O entry which replaces
    // itself with the matching intact payload, retaining arguments and environment.
    async Task UniversalLauncher(Target target, string stage, string entry, CancellationToken token)
    {
        _report(new(target.Key, "合并架构", "Universal 启动器 · ARM64 + x86_64"));
        var source = Path.Combine(stage, "universal.c");
        await File.WriteAllTextAsync(source, """
            #include <mach-o/dyld.h>
            #include <limits.h>
            #include <stdio.h>
            #include <string.h>
            #include <unistd.h>
            #if defined(__arm64__)
            #define RID "osx-arm64"
            #elif defined(__x86_64__)
            #define RID "osx-x64"
            #else
            #error Unsupported architecture
            #endif
            int main(int argc, char **argv) {
                char path[PATH_MAX], host[PATH_MAX];
                uint32_t size = sizeof(path);
                if (_NSGetExecutablePath(path, &size) != 0) return 126;
                char *name = strrchr(path, '/');
                if (!name) return 126;
                *name++ = 0;
                int length = snprintf(host, sizeof(host), "%s/%s/%s", path, RID, name);
                if (length < 0 || length >= sizeof(host)) return 126;
                argv[0] = host;
                execv(host, argv);
                perror(host);
                return 126;
            }
            """, token);
        await Run(target, "clang", ["-arch", "arm64", "-arch", "x86_64", "-mmacosx-version-min=11.0", "-Os", source, "-o", entry], token);
    }

    async Task MergeNativeMac(Target target, string stage, string output, string exe, CancellationToken token)
    {
        _report(new(target.Key, "合并架构", "NativeAOT · lipo · ARM64 + x86_64"));
        var arm = Path.Combine(stage, MacSlices[0]);
        var intel = Path.Combine(stage, MacSlices[1]);
        var names = ResourceFiles(arm).Select(f => Path.GetRelativePath(arm, f)).ToHashSet(StringComparer.Ordinal);
        if (!names.SetEquals(ResourceFiles(intel).Select(f => Path.GetRelativePath(intel, f))))
            throw new InvalidDataException("两个 NativeAOT 版本的文件清单不同，请分别构建 ARM64 和 Intel 包。");
        foreach (var name in names)
        {
            token.ThrowIfCancellationRequested();
            var a = Path.Combine(arm, name);
            var b = Path.Combine(intel, name);
            var result = Path.Combine(output, name);
            Directory.CreateDirectory(Path.GetDirectoryName(result)!);
            if (name == exe || name.EndsWith(".dylib", StringComparison.OrdinalIgnoreCase))
            {
                // A dependency may already be a universal library in both outputs.
                if (name != exe && await Identical(a, b, token)) File.Copy(a, result);
                else await Run(target, "lipo", ["-create", a, b, "-output", result], token);
                await VerifyMacSlices(target, result, token, "arm64", "x86_64");
                if (name != exe && string.IsNullOrEmpty(target.SigningProfile))
                    await Run(target, "codesign", ["--force", "--sign", "-", result], token);
            }
            else
            {
                if (!await Identical(a, b, token)) throw new InvalidDataException("两种架构的资源不同，无法无损合并：" + name);
                File.Copy(a, result);
            }
        }
        foreach (var asset in target.Assets(R)) CopyAsset(asset, output);
    }
    static async Task<bool> Identical(string a, string b, CancellationToken token)
    {
        await using var left = File.OpenRead(a);
        await using var right = File.OpenRead(b);
        if (left.Length != right.Length) return false;
        var hash = await SHA256.HashDataAsync(left, token);
        return (await SHA256.HashDataAsync(right, token)).SequenceEqual(hash);
    }
}
