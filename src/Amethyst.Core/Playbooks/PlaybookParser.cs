using System.Security.Cryptography;
using System.Text;
using YamlDotNet.RepresentationModel;

namespace Amethyst.Core.Playbooks;

/// <summary>One action from a playbook task file, with the conditions inherited from enclosing tasks.</summary>
public sealed class PlaybookAction
{
    public int Index { get; set; }
    public string Type { get; set; } = "";
    public string SourceFile { get; set; } = "";
    public Dictionary<string, string> Params { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<string>> ListParams { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Options { get; set; } = [];
    public List<string> Builds { get; set; } = [];

    public string? P(string name) => Params.TryGetValue(name, out var v) ? v : null;
    /// <summary>What a registryKey action does. In AME's format it deletes the key unless it says "add"; only values default to being added.</summary>
    public bool DeletesKey => !(P("operation") ?? "delete").Equals("add", StringComparison.OrdinalIgnoreCase);
    public bool Flag(string name, bool fallback = false) => P(name) is { } v ? v.Equals("true", StringComparison.OrdinalIgnoreCase) : fallback;

    /// <summary>Identifies "the same action" across playbook versions, so user choices survive updates.</summary>
    public string Key
    {
        get
        {
            var text = SourceFile + "|" + Type + "|" + string.Join("|", Params.Where(p => !IgnoredForKey.Contains(p.Key)).OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => $"{p.Key}={p.Value}"));
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
        }
    }

    private static readonly HashSet<string> IgnoredForKey = new(StringComparer.OrdinalIgnoreCase) { "weight", "status" };

    public string Summary => Type switch
    {
        "registryValue" => $"{(P("operation") == "delete" ? "Delete" : "Set")} {P("path")}\\{P("value")}{(P("operation") == "delete" ? "" : $" = {P("data")} ({P("type")})")}",
        "registryKey" => $"{(DeletesKey ? "Delete key" : "Create key")} {P("path")}",
        "service" => $"Service {P("name")}: {(P("startup") is { } s ? "startup " + s : P("operation") ?? "change")}",
        "scheduledTask" => $"Scheduled task {P("path")}: {P("operation") ?? "change"}",
        "taskKill" => $"End process {P("name") ?? P("id")}",
        "file" => $"Delete {P("path")}",
        "run" => $"Run {P("exe")} {P("args")}".Trim(),
        "cmd" => $"Command: {P("command")}",
        "powerShell" => $"PowerShell: {P("command")}",
        "appx" => $"Remove app package {P("name")}",
        "writeStatus" or "status" => $"Status: {P("status")}",
        "systemPackage" => $"Remove Windows package {P("name")}",
        _ => $"{Type} {string.Join(" ", Params.Take(2).Select(p => p.Value))}",
    };
}

public sealed class ParsedPlaybook
{
    public PlaybookConfig Config { get; init; } = new();
    public List<PlaybookAction> Actions { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
    public string Root { get; init; } = "";

    public IEnumerable<string> ReferencedOptions =>
        Actions.SelectMany(a => a.Options).Select(o => o.TrimStart('!')).Distinct(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Reads an extracted playbook: playbook.conf plus Configuration/main.yml and the task files it includes.
/// Actions look like "- !registryValue: {path: ..., value: ...}"; the YAML tag is the action type.
/// </summary>
public static class PlaybookParser
{
    public static ParsedPlaybook Parse(string root)
    {
        var confPath = Directory.EnumerateFiles(root, "playbook.conf", SearchOption.AllDirectories).FirstOrDefault()
                       ?? throw new InvalidDataException("This does not look like an AME playbook: playbook.conf is missing.");
        var baseDir = Path.GetDirectoryName(confPath)!;
        var config = PlaybookConfig.Load(confPath);
        var configDir = Path.Combine(baseDir, "Configuration");
        var main = new[] { "main.yml", "custom.yml" }.Select(f => Path.Combine(configDir, f)).FirstOrDefault(File.Exists)
                   ?? throw new InvalidDataException("Configuration/main.yml is missing.");
        var actions = new List<PlaybookAction>();
        var warnings = new List<string>();
        ParseTaskFile(main, configDir, [], [], actions, warnings, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);
        for (var i = 0; i < actions.Count; i++) actions[i].Index = i;
        return new ParsedPlaybook { Config = config, Actions = actions, Warnings = warnings, Root = baseDir };
    }

    private static void ParseTaskFile(string file, string configDir, List<string> options, List<string> builds,
        List<PlaybookAction> into, List<string> warnings, HashSet<string> visiting, int depth)
    {
        if (depth > 20 || !visiting.Add(file)) { warnings.Add($"Skipped recursive include of {Rel(file, configDir)}"); return; }
        if (!File.Exists(file)) { warnings.Add($"Task file not found: {Rel(file, configDir)}"); return; }
        var yaml = new YamlStream();
        using (var reader = new StreamReader(file)) yaml.Load(reader);
        if (yaml.Documents.Count == 0 || yaml.Documents[0].RootNode is not YamlMappingNode root) { warnings.Add($"Empty task file: {Rel(file, configDir)}"); return; }

        var taskOptions = options.Concat(Strings(root, "option")).Concat(Strings(root, "options")).ToList();
        var taskBuilds = builds.Concat(Strings(root, "builds")).ToList();
        if (!root.Children.TryGetValue(new YamlScalarNode("actions"), out var actionsNode) || actionsNode is not YamlSequenceNode seq) return;

        foreach (var item in seq.Children)
        {
            if (item is not YamlMappingNode map) { warnings.Add($"Unreadable action in {Rel(file, configDir)}"); continue; }
            // "- !registryValue: {...}" parses as a flow mapping tagged "!registryValue:" (':' is legal in tags).
            // The block form (tag on its own line, properties indented below) parses as a one-entry mapping with a tagged key.
            string type;
            YamlNode valueNode;
            if (!map.Tag.IsEmpty)
            {
                type = map.Tag.Value.TrimStart('!').TrimEnd(':');
                valueNode = map;
            }
            else if (map.Children.Count == 1)
            {
                var (keyNode, inner) = map.Children.First();
                type = keyNode.Tag.IsEmpty ? ((keyNode as YamlScalarNode)?.Value ?? "") : keyNode.Tag.Value;
                type = type.TrimStart('!').TrimEnd(':');
                valueNode = inner;
            }
            else { warnings.Add($"Unreadable action in {Rel(file, configDir)}"); continue; }
            var action = new PlaybookAction { Type = type, SourceFile = Rel(file, configDir) };
            if (valueNode is YamlMappingNode props)
            {
                foreach (var (k, v) in props.Children)
                {
                    var key = ((YamlScalarNode)k).Value ?? "";
                    if (v is YamlScalarNode sv) action.Params[key] = sv.Value ?? "";
                    else if (v is YamlSequenceNode sq) action.ListParams[key] = sq.Children.OfType<YamlScalarNode>().Select(x => x.Value ?? "").ToList();
                }
            }
            action.Options = taskOptions.Concat(Strings(valueNode, "option")).Concat(Strings(valueNode, "options")).ToList();
            action.Builds = taskBuilds.Concat(Strings(valueNode, "builds")).ToList();

            if (type == "task")
            {
                var path = action.P("path");
                if (path == null) { warnings.Add($"!task without path in {action.SourceFile}"); continue; }
                ParseTaskFile(Path.Combine(configDir, path.Replace('/', Path.DirectorySeparatorChar)), configDir, action.Options, action.Builds, into, warnings, visiting, depth + 1);
                continue;
            }
            into.Add(action);
        }
        visiting.Remove(file);
    }

    private static IEnumerable<string> Strings(YamlNode node, string key)
    {
        if (node is not YamlMappingNode map || !map.Children.TryGetValue(new YamlScalarNode(key), out var v)) return [];
        return v switch
        {
            YamlScalarNode s when !string.IsNullOrWhiteSpace(s.Value) => [s.Value!],
            YamlSequenceNode q => q.Children.OfType<YamlScalarNode>().Select(x => x.Value ?? "").Where(x => x.Length > 0),
            _ => [],
        };
    }

    private static string Rel(string file, string configDir) => Path.GetRelativePath(configDir, file).Replace('\\', '/');

    /// <summary>
    /// Whether an action runs for the chosen options and this Windows build. "option: x" needs x selected;
    /// "option: '!x'" needs it not selected. Build rules: plain numbers are alternatives; rules with
    /// operators (&gt;=, &lt;, !...) must all hold.
    /// </summary>
    public static bool Applies(PlaybookAction a, ISet<string> selected, int build, out string? reason)
    {
        reason = null;
        foreach (var o in a.Options)
        {
            var negate = o.StartsWith('!');
            var name = o.TrimStart('!');
            if (selected.Contains(name) == negate) { reason = negate ? $"Option '{name}' is selected" : $"Option '{name}' is not selected"; return false; }
        }
        if (a.Builds.Count > 0 && !BuildMatches(a.Builds, build)) { reason = $"Not for build {build}"; return false; }
        if (a.Flag("oobe") || a.Flag("iso")) { reason = "Only runs during Windows setup"; return false; }
        if (a.P("cpuArch") is { Length: > 0 } arch)
        {
            var current = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString();
            if (!arch.Equals(current, StringComparison.OrdinalIgnoreCase) && !(arch.Equals("x64", StringComparison.OrdinalIgnoreCase) && current == "X64"))
            { reason = $"Only for {arch}"; return false; }
        }
        return true;
    }

    public static bool BuildMatches(IEnumerable<string> rules, int build)
    {
        var plain = new List<int>();
        foreach (var raw in rules.SelectMany(r => r.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            var r = raw.Trim('\'', '"', ' ');
            var negate = r.StartsWith('!');
            if (negate) r = r[1..];
            string op = "";
            foreach (var candidate in new[] { ">=", "<=", ">", "<", "=" })
                if (r.StartsWith(candidate, StringComparison.Ordinal)) { op = candidate; r = r[candidate.Length..]; break; }
            var dot = r.IndexOf('.');
            if (!int.TryParse(dot >= 0 ? r[..dot] : r, out var n)) continue;
            if (op == "" && !negate) { plain.Add(n); continue; }
            var holds = op switch
            {
                ">=" => build >= n, "<=" => build <= n, ">" => build > n, "<" => build < n, _ => build == n,
            };
            if (holds == negate) return false;
        }
        return plain.Count == 0 || plain.Contains(build);
    }
}
