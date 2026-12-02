using System.Net;
using System.Text.RegularExpressions;

namespace WiiUUnityTools;

/// <summary>Links of XHTML manuals to websites, which the console opens in its browser. docs/MANUAL_LINKS.md has what it does.</summary>
internal static partial class WebLink
{
    /// <summary>The address as the console gets it, or null when it isn't one of a website.</summary>
    public static string? Address(string typed)
    {
        typed = typed.Trim();
        if (!ManualText.IsAddress(typed) || typed.Any(char.IsWhiteSpace) || typed.Contains('\\')) return null;
        if (!Uri.TryCreate(typed, UriKind.Absolute, out var uri) || uri.UserInfo != "") return null;
        var host = uri.IdnHost;
        if (host == "" || uri.HostNameType == UriHostNameType.Dns && !host.Contains('.')) return null;
        // Brackets and quotes would end the line or attribute it's in.
        return new UriBuilder(uri) { Host = host }.Uri.AbsoluteUri.Replace("[", "%5B").Replace("]", "%5D").Replace("\"", "%22");
    }

    /// <summary>The address without what everyone knows.</summary>
    public static string Short(string address) => Regex.Replace(address, "^https?://(www\\.)?", "", RegexOptions.IgnoreCase).TrimEnd('/');

    public static string Line(string address, string label) => $"[link: {address}{(label == "" ? "" : " " + label)}]";

    /// <summary>The same for a page of XHTML files. Everything in it is good HTML and XHTML.</summary>
    public static string Element(string address, string label) =>
        $"<a href=\"{WebUtility.HtmlEncode(address)}\">{(label == "" ? Short(address) : label).Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")}</a>";

    /// <summary>Whether a link can be at this place of a page: in its body, between tags, and in nothing that only looks like text.</summary>
    public static bool Fits(string page, int at)
    {
        var (body, inLink) = (false, 0);
        for (var i = 0; i < at;)
        {
            var match = Tag().Match(page, i);
            if (!match.Success || match.Index >= at) break;
            i = match.Index + match.Length;
            if (i > at) return false;
            if (!match.Groups[2].Success) continue;
            var (name, ends, empty) = (match.Groups[2].Value.ToLowerInvariant(), match.Groups[1].Value != "", match.Groups[3].Value != "");
            if (name == "body") body = !ends && !empty;
            else if (empty) continue;
            else if (name == "a") inLink = Math.Max(0, inLink + (ends ? -1 : 1));
            else if (!ends && name is "script" or "style" or "textarea" or "svg" or "title" or "select")
            {
                var end = page.IndexOf($"</{name}", i, StringComparison.OrdinalIgnoreCase);
                if (end < 0 || end >= at) return false;
                i = end;
            }
        }
        // A tag that isn't finished.
        return body && inLink == 0;
    }

    /// <summary>A globe, as Nintendo's button has one.</summary>
    public static string Icon(string color) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <svg xmlns="http://www.w3.org/2000/svg" width="32" height="32" viewBox="0 0 32 32">
          <g fill="none" stroke="{color}" stroke-width="2.4">
            <circle cx="16" cy="16" r="13"/>
            <ellipse cx="16" cy="16" rx="6" ry="13"/>
            <path d="M3 16H29M5 9H27M5 23H27"/>
          </g>
        </svg>

        """.ReplaceLineEndings("\n");

    [GeneratedRegex("""<!--.*?(?:-->|$)|<!\[CDATA\[.*?(?:\]\]>|$)|<[!?][^>]*>?|<(/?)([A-Za-z][\w:.-]*)(?:[^>"']|"[^"]*"|'[^']*')*?(/?)(?:>|$)""", RegexOptions.Singleline)]
    private static partial Regex Tag();
}
