namespace Kapsel.Core;

// Count uncompressed content, not the signed executable or the download size.
public sealed record InstallFootprint(string Project, string Version, string Configuration, string Mode, string? Framework,
    long CoreBytes, Dictionary<string, long> Components, string? Rid = null)
{
    public bool Matches(Recipe r, Target t) => (Rid ?? "win-x64") == t.Rid && r.Projects.TryGetValue(t.EntryId, out var entry) && Project == entry.Path &&
        Version == t.VersionFor(r) && Configuration == r.Publish.Configuration && Mode == t.Mode(r) && Framework == entry.Framework;

    public static long DirectoryBytes(string folder, CancellationToken token)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        long bytes = 0;
        foreach (var file in Directory.EnumerateFiles(folder, "*", options))
        {
            token.ThrowIfCancellationRequested();
            bytes = checked(bytes + new FileInfo(file).Length);
        }
        return bytes;
    }
    public static InstallFootprint Measure(Workspace work, Target target, string pub, CancellationToken token)
    {
        var r = work.Recipe;
        var entry = r.Projects[target.EntryId];
        return new(entry.Path, target.VersionFor(r), r.Publish.Configuration, target.Mode(r, work.ModeOverride), entry.Framework,
            DirectoryBytes(pub, token), target.Assets(r).ToDictionary(c => c.Id, c => DirectoryBytes(Planning.Resolve(work.Directory, c.Source), token)), target.Rid);
    }
    public static long? Total(long? core, IEnumerable<string> ids, Func<string, long?> measure)
    {
        if (core == null) return null;
        foreach (var id in ids)
        {
            if (measure(id) is not { } size) return null;
            core = checked(core + size);
        }
        return core;
    }
}
