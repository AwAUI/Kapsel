namespace Kapsel.Core;

// IDs from https://github.com/spdx/license-list-data/tree/v3.29.0/json (CC0).
internal static class Spdx
{
    static readonly HashSet<string> Licenses = Read("SpdxLicenses");
    static readonly HashSet<string> Exceptions = Read("SpdxExceptions");

    static HashSet<string> Read(string name)
    {
        using var reader = new StreamReader(typeof(Spdx).Assembly.GetManifestResourceStream(name)!);
        return new(reader.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
            StringComparer.OrdinalIgnoreCase);
    }

    static bool Reference(string id, string prefix) => id.StartsWith(prefix, StringComparison.Ordinal) &&
        id.Length > prefix.Length && id.Skip(prefix.Length).All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-');

    static bool License(string id)
    {
        if (id.StartsWith("DocumentRef-", StringComparison.Ordinal))
        {
            int split = id.IndexOf(':');
            return split > 0 && Reference(id[..split], "DocumentRef-") && Reference(id[(split + 1)..], "LicenseRef-");
        }
        return !id.EndsWith("++", StringComparison.Ordinal) && (Reference(id, "LicenseRef-") || Licenses.Contains(id.EndsWith('+') ? id[..^1] : id));
    }

    public static bool Valid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl)) return false;
        var tokens = value.Replace("(", " ( ").Replace(")", " ) ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int depth = 0;
        bool needLicense = true;
        for (int i = 0; i < tokens.Length; i++)
        {
            var word = tokens[i];
            if (needLicense)
            {
                if (word == "(") { depth++; continue; }
                if (!License(word)) return false;
                if (i + 1 < tokens.Length && tokens[i + 1] == "WITH")
                {
                    i += 2;
                    if (i >= tokens.Length || !(Exceptions.Contains(tokens[i]) || Reference(tokens[i], "AdditionRef-"))) return false;
                }
                needLicense = false;
            }
            else if (word == ")" && depth > 0) depth--;
            else if (word is "AND" or "OR") needLicense = true;
            else return false;
        }
        return depth == 0 && !needLicense;
    }
}
