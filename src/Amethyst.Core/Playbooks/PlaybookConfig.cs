using System.Xml;
using System.Xml.Linq;

namespace Amethyst.Core.Playbooks;

public sealed class PlaybookOption
{
    public string Name { get; set; } = "";
    public string Text { get; set; } = "";
    public string Page { get; set; } = "";
    public bool DefaultOn { get; set; }
}

/// <summary>playbook.conf, the XML manifest at the root of every AME playbook.</summary>
public sealed class PlaybookConfig
{
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public string Username { get; set; } = "";
    public string ShortDescription { get; set; } = "";
    public string Description { get; set; } = "";
    public string Details { get; set; } = "";
    public string Version { get; set; } = "";
    public string UniqueId { get; set; } = "";
    public string? Git { get; set; }
    public string? Website { get; set; }
    public List<string> SupportedBuilds { get; set; } = [];
    public List<string> Requirements { get; set; } = [];
    public List<PlaybookOption> Options { get; set; } = [];

    public string DisplayName => string.IsNullOrWhiteSpace(Title) ? Name : Title;

    public static PlaybookConfig Load(string path)
    {
        XDocument doc;
        using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            doc = XDocument.Load(reader);
        var root = doc.Root ?? throw new InvalidDataException("playbook.conf is empty.");
        string V(string name) => root.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? "";
        IEnumerable<string> List(string name) =>
            root.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Elements().Select(e => e.Value.Trim()).Where(s => s.Length > 0) ?? [];

        var config = new PlaybookConfig
        {
            Name = V("Name"), Title = V("Title"), Username = V("Username"), ShortDescription = V("ShortDescription"),
            Description = V("Description"), Details = V("Details"), Version = V("Version"), UniqueId = V("UniqueId"),
            Git = NullIfEmpty(V("Git")), Website = NullIfEmpty(V("Website")),
            SupportedBuilds = List("SupportedBuilds").ToList(), Requirements = List("Requirements").ToList(),
        };
        if (config.Name.Length == 0) throw new InvalidDataException("playbook.conf has no <Name>.");
        if (config.Version.Length == 0) throw new InvalidDataException("playbook.conf has no <Version>.");

        // Feature pages: read every option (any element with <Name> and <Text>) and its default state.
        var pages = root.Elements().FirstOrDefault(e => e.Name.LocalName == "FeaturePages");
        if (pages != null)
        {
            foreach (var page in pages.Elements())
            {
                var pageTitle = page.Attribute("Description")?.Value ?? page.Elements().FirstOrDefault(e => e.Name.LocalName == "Description")?.Value ?? page.Name.LocalName;
                var defaultOption = page.Attribute("DefaultOption")?.Value;
                foreach (var opt in page.Descendants().Where(e => e.Elements().Any(c => c.Name.LocalName == "Name")))
                {
                    var name = opt.Elements().First(c => c.Name.LocalName == "Name").Value.Trim();
                    if (name.Length == 0 || config.Options.Any(o => o.Name == name)) continue;
                    var isChecked = (opt.Elements().FirstOrDefault(c => c.Name.LocalName == "IsChecked")?.Value ?? opt.Attribute("IsChecked")?.Value)?.Trim();
                    // AME Wizard checkbox options start checked unless IsChecked is false; radio options follow the page's DefaultOption.
                    var isCheckbox = opt.Name.LocalName.Contains("Checkbox", StringComparison.OrdinalIgnoreCase) || page.Name.LocalName.Contains("Checkbox", StringComparison.OrdinalIgnoreCase);
                    var defaultOn = isCheckbox
                        ? !string.Equals(isChecked, "false", StringComparison.OrdinalIgnoreCase)
                        : string.Equals(isChecked, "true", StringComparison.OrdinalIgnoreCase) || name == defaultOption;
                    config.Options.Add(new PlaybookOption
                    {
                        Name = name,
                        Text = opt.Elements().FirstOrDefault(c => c.Name.LocalName == "Text")?.Value.Trim() ?? name,
                        Page = pageTitle,
                        DefaultOn = defaultOn,
                    });
                }
            }
        }
        return config;
    }

    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;
}
