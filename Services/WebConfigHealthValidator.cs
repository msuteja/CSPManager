using System.Xml;

namespace CspWebConfigService.Services;

// This verifies file-level health without IIS or external libraries. It can be
// subclassed later if an environment-specific IIS validation command is needed.
public class WebConfigHealthValidator
{
    public virtual void ValidateReadable(string webConfigPath)
    {
        var document = new XmlDocument { PreserveWhitespace = true };
        document.Load(webConfigPath);
        XmlElement? configuration = document.DocumentElement;
        if (configuration is null ||
            !configuration.LocalName.Equals("configuration", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"'{webConfigPath}' does not have a valid <configuration> root.");
        }
    }

    public virtual void Validate(
        string webConfigPath,
        string headerName,
        string? expectedPolicy)
    {
        var document = new XmlDocument { PreserveWhitespace = true };
        document.Load(webConfigPath);

        XmlElement? configuration = document.DocumentElement;
        if (configuration is null ||
            !configuration.LocalName.Equals("configuration", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"'{webConfigPath}' no longer has a valid <configuration> root.");
        }

        XmlElement? customHeaders = FindDirectChild(
            FindDirectChild(
                FindDirectChild(configuration, "system.webServer"),
                "httpProtocol"),
            "customHeaders");
        List<XmlElement> matchingHeaders = customHeaders?.ChildNodes
            .OfType<XmlElement>()
            .Where(element =>
                (element.LocalName.Equals("add", StringComparison.OrdinalIgnoreCase) ||
                 element.LocalName.Equals("remove", StringComparison.OrdinalIgnoreCase)) &&
                element.GetAttribute("name").Equals(headerName, StringComparison.OrdinalIgnoreCase))
            .ToList() ?? new List<XmlElement>();
        List<XmlElement> matchingAdds = matchingHeaders
            .Where(element => element.LocalName.Equals("add", StringComparison.OrdinalIgnoreCase))
            .ToList();
        bool hasMatchingRemove = matchingHeaders.Any(element =>
            element.LocalName.Equals("remove", StringComparison.OrdinalIgnoreCase));

        if (expectedPolicy is not null)
        {
            // A matching <remove> before the local <add> is valid and intentional:
            // it clears an inherited CSP header. Validate the local add without
            // treating the preserved remove entry as a duplicate.
            if (matchingAdds.Count != 1 ||
                !matchingAdds[0].GetAttribute("value").Equals(expectedPolicy, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "The saved web.config does not contain exactly one local CSP add entry with the expected policy.");
            }

            // Parsing again verifies that the written policy remains structurally valid.
            CspPolicy.Parse(matchingAdds[0].GetAttribute("value"));
            return;
        }

        if (matchingAdds.Count != 0 || !hasMatchingRemove)
        {
            throw new InvalidDataException(
                "The saved web.config does not contain the expected CSP header removal entry.");
        }
    }

    private static XmlElement? FindDirectChild(XmlElement? parent, string localName) =>
        parent?.ChildNodes.OfType<XmlElement>().FirstOrDefault(element =>
            element.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));
}
