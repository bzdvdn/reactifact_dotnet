using System.Net;
using System.Text.RegularExpressions;

namespace Reactifact.AspNetCore;

/// <summary>Loads editable embedded HTML/CSS templates and replaces placeholders.</summary>
internal static partial class HtmlTemplates
{
    private const string ResourcePrefix = "Reactifact.AspNetCore.Dashboard.templates.";

    [GeneratedRegex(@"\{\{([A-Za-z0-9_]+)\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex MustachePattern();

    [GeneratedRegex(@"__([A-Z][A-Z0-9_]*)__", RegexOptions.CultureInvariant)]
    private static partial Regex LegacyPattern();

    [GeneratedRegex(@"<(script|style)(?=[\s>])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NonceTagPattern();

    public static string Render(
        string name,
        IReadOnlyDictionary<string, string> values,
        string? overrideDirectory = null,
        string? nonce = null)
    {
        var template = LoadRaw(name, overrideDirectory);
        template = MustachePattern().Replace(template, match => Resolve(name, values, match.Groups[1].Value));
        template = LegacyPattern().Replace(template, match => Resolve(name, values, match.Groups[1].Value));
        if (!string.IsNullOrEmpty(nonce))
        {
            var encoded = WebUtility.HtmlEncode(nonce);
            template = NonceTagPattern().Replace(
                template, match => $"<{match.Groups[1].Value} nonce=\"{encoded}\"");
        }
        return template;
    }

    public static string LoadRaw(string name, string? overrideDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!string.IsNullOrWhiteSpace(overrideDirectory))
        {
            var path = Path.Combine(overrideDirectory, name);
            if (File.Exists(path))
            {
                return File.ReadAllText(path);
            }
        }
        var assembly = typeof(HtmlTemplates).Assembly;
        var resourceName = ResourcePrefix + name;
        using var stream = assembly.GetManifestResourceStream(resourceName)
                           ?? throw new FileNotFoundException(
                               $"HTML template '{name}' is not embedded (resource '{resourceName}' not found)");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string Resolve(
        string templateName,
        IReadOnlyDictionary<string, string> values,
        string key)
    {
        if (values.TryGetValue(key, out var value))
        {
            return value;
        }
        if (key == key.ToUpperInvariant() &&
            values.TryGetValue(key.ToLowerInvariant(), out value))
        {
            return value;
        }
        throw new InvalidOperationException(
            $"HTML template '{templateName}' has no value for placeholder '{key}'");
    }
}
