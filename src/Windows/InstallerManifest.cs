using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ServerPatch.Windows;

// Only metadata for direct machine installers crosses this boundary. Switches,
// commands and nested installer instructions are never part of the result.
internal sealed class InstallerManifest
{
    internal string Architecture { get; private set; }
    internal string InstallerType { get; private set; }
    internal string Scope { get; private set; }
    internal string InstallerLocale { get; private set; }
    internal string InstallerUrl { get; private set; }
    internal string InstallerSha256 { get; private set; }
    internal string MinimumOSVersion { get; private set; }
    internal string ProductCode { get; private set; }
    internal string UpgradeCode { get; private set; }
    internal string DisplayVersion { get; private set; }
    internal string UpgradeBehavior { get; private set; }
    internal bool HasDependencies { get; private set; }
    internal string[] UnsupportedOSArchitectures { get; private set; }

    private static InvalidDataException Invalid() =>
        new("I dati di installazione di WinGet non sono validi o hanno un formato non supportato. Nessun programma di installazione selezionato.");

    internal static List<InstallerManifest> Read(string yaml, string expectedId, string expectedVersion)
    {
        var root = new BlockReader(yaml).Read();
        if (string.IsNullOrEmpty(expectedId) || string.IsNullOrEmpty(expectedVersion) ||
            root.Text("PackageIdentifier") != expectedId || root.Text("PackageVersion") != expectedVersion ||
            root.Text("ManifestType") != "installer" ||
            !Regex.IsMatch(root.Text("ManifestVersion"), @"\A1\.(?:[01245679]|10|12|28)\.0\z"))
            throw Invalid();

        var entries = root.Items<Fields>("Installers");
        if (entries.Count is 0 or > 1024) throw Invalid();
        const string apps = "AppsAndFeaturesEntries";
        const string excluded = "UnsupportedOSArchitectures";
        var displayDefaults = root.Items<Fields>(apps);
        var unsupported = root.Items<string>(excluded);
        if (displayDefaults.Count > 128 || unsupported.Count > 4) throw Invalid();
        var results = new List<InstallerManifest>();
        foreach (var item in entries)
        {
            string Field(string key) => item.ContainsKey(key) ? item.Text(key) : root.Text(key);
            var arch = item.Text("Architecture");
            var type = Field("InstallerType");
            var scope = Field("Scope");
            if (arch is not ("x86" or "x64") || scope is not ("" or "machine") ||
                type is not ("msi" or "wix" or "exe" or "burn" or "nullsoft" or "inno")) continue;

            string url = item.Text("InstallerUrl"), hash = item.Text("InstallerSha256");
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || !uri.IsDefaultPort ||
                url.Contains("\\") || url.Any(char.IsWhiteSpace) || !Regex.IsMatch(hash, @"\A[0-9A-Fa-f]{64}\z"))
                throw Invalid();

            var display = item.ContainsKey(apps) ? item.Items<Fields>(apps) : displayDefaults;
            var blocked = unsupported.Concat(item.Items<string>(excluded)).Distinct().ToArray();
            if (display.Count > 128 || blocked.Any(name => name is not ("x86" or "x64" or "arm" or "arm64")))
                throw Invalid();
            // A multilingual installer may list one product code per locale.
            // Never pick one arbitrarily or accept conflicting display versions.
            var versions = display.Select(entry => entry.Text("DisplayVersion")).Distinct().ToList();
            if (versions.Count > 1) continue;
            var product = Field("ProductCode");
            if (product == "" && display.Count == 1) product = display[0].Text("ProductCode");
            // Distinct installer and ARP identities cannot authorize MSI replacement.
            string upgrade = display.Count == 1 && display[0].Text("ProductCode") == product
                ? display[0].Text("UpgradeCode") : "";
            results.Add(new InstallerManifest
            {
                Architecture = arch, InstallerType = type, Scope = scope, InstallerUrl = url,
                InstallerSha256 = hash.ToUpperInvariant(), ProductCode = product, UpgradeCode = upgrade,
                DisplayVersion = versions.SingleOrDefault() ?? "",
                MinimumOSVersion = Field("MinimumOSVersion"), InstallerLocale = Field("InstallerLocale"),
                UpgradeBehavior = Field("UpgradeBehavior"),
                HasDependencies = item.ContainsKey("Dependencies") || root.ContainsKey("Dependencies"),
                UnsupportedOSArchitectures = blocked
            });
        }
        return results;
    }

    private sealed class Fields : Dictionary<string, object>
    {
        internal Fields() : base(StringComparer.OrdinalIgnoreCase) { }

        internal string Text(string key) => TryGetValue(key, out var value)
            ? value as string ?? throw Invalid() : "";

        internal List<T> Items<T>(string key) where T : class
        {
            if (!TryGetValue(key, out var value)) return new();
            if (value is not List<object> list) throw Invalid();
            return list.Select(entry => entry as T ?? throw Invalid()).ToList();
        }
    }

    // A deliberately small YAML subset for the generated WinGet installer files.
    // Accept only block maps, block sequences and one-line scalar values. Preserve
    // depth even for fields we ignore so metadata cannot leak across scopes.
    private sealed class BlockReader
    {
        private readonly List<Line> lines = new();
        private int index;
        private bool More => index < lines.Count;
        private Line Current => lines[index];

        private sealed class Line
        {
            internal int Indent;
            internal string Content;
            internal bool Item => Content.StartsWith("- ", StringComparison.Ordinal);
        }

        internal BlockReader(string yaml)
        {
            if (string.IsNullOrEmpty(yaml) || yaml.Length > 512 * 1024) throw Invalid();
            using var reader = new StringReader(yaml.TrimStart('\uFEFF'));
            while (reader.ReadLine() is string raw)
            {
                if (raw.Length > 4096 || raw.Any(char.IsControl) ||
                    raw.IndexOfAny(new[] { '\u2028', '\u2029', '\uFEFF' }) >= 0) throw Invalid();
                string content = raw.TrimStart(' ');
                if (content == "" || content[0] == '#') continue;
                if (lines.Count >= 16000) throw Invalid();
                lines.Add(new Line { Indent = raw.Length - content.Length, Content = content.TrimEnd(' ') });
            }
        }

        internal Fields Read()
        {
            var root = Map(0, 0);
            if (More) throw Invalid();
            return root;
        }

        private Fields Map(int indent, int depth, string first = null)
        {
            if (depth > 12) throw Invalid();
            var fields = new Fields();
            while (first != null || More && Current.Indent == indent && !Current.Item)
            {
                var line = first ?? lines[index++].Content;
                first = null;
                int colon = line.IndexOf(':');
                if (colon <= 0 || colon + 1 < line.Length && line[colon + 1] != ' ') throw Invalid();
                var key = line.Substring(0, colon);
                if (!Regex.IsMatch(key, @"\A[A-Z][a-zA-Z0-9]{0,79}\z") || fields.ContainsKey(key))
                    throw Invalid();
                string value = line.Substring(colon + 1).TrimStart(' ');
                if (value.Length > 0 && value[0] != '#') fields.Add(key, Scalar(value));
                else
                {
                    if (!More || Current.Indent < indent || Current.Indent == indent && !Current.Item) throw Invalid();
                    fields.Add(key, Current.Item ? Sequence(Current.Indent, depth + 1) : Map(Current.Indent, depth + 1));
                }
            }
            return fields;
        }

        private List<object> Sequence(int indent, int depth)
        {
            var items = new List<object>();
            while (More && Current.Indent == indent && Current.Item)
            {
                var line = lines[index++].Content.Substring(2);
                items.Add(line.Contains(": ") || line.EndsWith(":", StringComparison.Ordinal)
                    ? Map(indent + 2, depth, line) : Scalar(line));
            }
            return items;
        }

        private static string Scalar(string raw)
        {
            if (raw.Length == 0 || raw[0] == ' ') throw Invalid();
            if (raw[0] is '\'' or '"')
            {
                int end = raw.IndexOf(raw[0], 1);
                if (end <= 1 || end + 1 < raw.Length &&
                    (raw[end + 1] != ' ' || raw.Substring(end + 1).TrimStart(' ').FirstOrDefault() != '#'))
                    throw Invalid();
                string value = raw.Substring(1, end - 1);
                if (raw[0] == '"' && value.Contains("\\")) throw Invalid();
                return value;
            }

            int comment = raw.IndexOf(" #", StringComparison.Ordinal);
            var plain = comment < 0 ? raw : raw.Substring(0, comment).TrimEnd(' ');
            if ("!&*[]{},|>#%@\u0060".IndexOf(plain[0]) >= 0 || plain.Contains(": ") ||
                plain.EndsWith(":", StringComparison.Ordinal) || plain.StartsWith("- ", StringComparison.Ordinal))
                throw Invalid();
            return plain;
        }
    }
}
