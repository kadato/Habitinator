using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace App.Shared.RCL.Services;

/// <summary>Lightweight, safe Markdown to HTML formatter for AI chat messages.</summary>
public static partial class MarkdownFormatter
{
    private const string UnorderedListCloseTag = "</ul>";
    private const string OrderedListCloseTag = "</ol>";

    public static string ToHtml(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return string.Empty;
        }

        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var state = new MarkdownParserState();

        while (state.LineIndex < lines.Length)
        {
            var line = lines[state.LineIndex];
            var trimmed = line.TrimStart();

            if (TryRenderCodeFence(state, trimmed)
                || TryRenderCodeBlockLine(state, line)
                || TryRenderTable(state, lines, trimmed)
                || TryRenderHorizontalRule(state, trimmed)
                || TryRenderBlankLine(state, line)
                || TryRenderChecklistItem(state, trimmed)
                || TryRenderHeading(state, trimmed)
                || TryRenderBlockquote(state, trimmed)
                || TryRenderListItem(state, trimmed))
            {
                continue;
            }

            RenderParagraph(state, line);
        }

        state.CloseList();
        if (state.InCodeBlock)
        {
            state.Builder.Append("</code></pre>");
        }

        return state.Builder.ToString();
    }

    private static bool TryRenderCodeFence(MarkdownParserState state, string trimmed)
    {
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return false;
        }

        state.CloseList();
        if (!state.InCodeBlock)
        {
            state.InCodeBlock = true;
            var lang = trimmed[3..].Trim();
            var langClass = string.IsNullOrWhiteSpace(lang) ? "" : $" class=\"language-{WebUtility.HtmlEncode(lang)}\"";
            state.Builder.Append(CultureInfo.InvariantCulture, $"<pre class=\"ai-code-block\"><code{langClass}>");
        }
        else
        {
            state.InCodeBlock = false;
            state.Builder.Append("</code></pre>");
        }

        state.LineIndex++;
        return true;
    }

    private static bool TryRenderCodeBlockLine(MarkdownParserState state, string line)
    {
        if (!state.InCodeBlock)
        {
            return false;
        }

        state.Builder.AppendLine(WebUtility.HtmlEncode(line));
        state.LineIndex++;
        return true;
    }

    private static bool TryRenderTable(MarkdownParserState state, string[] lines, string trimmed)
    {
        if (!IsTableRow(trimmed) || state.LineIndex + 1 >= lines.Length || !IsTableSeparator(lines[state.LineIndex + 1]))
        {
            return false;
        }

        state.CloseList();

        var headerCells = SplitTableRow(trimmed);
        state.LineIndex += 1; // Skip separator.
        state.Builder.Append("<div class=\"ai-md-table-wrap\"><table class=\"ai-md-table\"><thead><tr>");
        foreach (var cell in headerCells)
        {
            state.Builder.Append(CultureInfo.InvariantCulture, $"<th>{FormatInline(cell)}</th>");
        }

        state.Builder.Append("</tr></thead><tbody>");
        while (state.LineIndex + 1 < lines.Length && IsTableRow(lines[state.LineIndex + 1].TrimStart()))
        {
            state.LineIndex++;
            state.Builder.Append("<tr>");
            foreach (var cell in SplitTableRow(lines[state.LineIndex].TrimStart()))
            {
                state.Builder.Append(CultureInfo.InvariantCulture, $"<td>{FormatInline(cell)}</td>");
            }

            state.Builder.Append("</tr>");
        }

        state.Builder.Append("</tbody></table></div>");
        state.LineIndex++;
        return true;
    }

    private static bool TryRenderHorizontalRule(MarkdownParserState state, string trimmed)
    {
        if (!IsHorizontalRule(trimmed))
        {
            return false;
        }

        state.CloseList();
        state.Builder.Append("<hr class=\"ai-md-hr\" />");
        state.LineIndex++;
        return true;
    }

    private static bool TryRenderBlankLine(MarkdownParserState state, string line)
    {
        if (!string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        state.CloseList();
        state.Builder.Append("<div class=\"ai-md-spacer\"></div>");
        state.LineIndex++;
        return true;
    }

    private static bool TryRenderChecklistItem(MarkdownParserState state, string trimmed)
    {
        var isUnchecked = trimmed.StartsWith("- [ ] ", StringComparison.OrdinalIgnoreCase)
                          || trimmed.StartsWith("* [ ] ", StringComparison.OrdinalIgnoreCase);
        var isChecked = !isUnchecked
                        && (trimmed.StartsWith("- [x] ", StringComparison.OrdinalIgnoreCase)
                            || trimmed.StartsWith("* [x] ", StringComparison.OrdinalIgnoreCase));
        if (!isUnchecked && !isChecked)
        {
            return false;
        }

        state.CloseList();
        var itemText = FormatInline(trimmed[6..]);
        if (isChecked)
        {
            state.Builder.Append(CultureInfo.InvariantCulture, $"<div class=\"ai-checklist-item ai-checklist-item--done\"><span class=\"ai-check-icon ai-check-icon--checked\" aria-hidden=\"true\">☑</span> <span class=\"ai-checked-text\">{itemText}</span></div>");
        }
        else
        {
            state.Builder.Append(CultureInfo.InvariantCulture, $"<div class=\"ai-checklist-item\"><span class=\"ai-check-icon\" aria-hidden=\"true\">☐</span> <span>{itemText}</span></div>");
        }

        state.LineIndex++;
        return true;
    }

    private static bool TryRenderHeading(MarkdownParserState state, string trimmed)
    {
        if (trimmed.StartsWith("### ", StringComparison.Ordinal))
        {
            state.CloseList();
            state.Builder.Append(CultureInfo.InvariantCulture, $"<h5 class=\"ai-md-h5\">{FormatInline(trimmed[4..])}</h5>");
        }
        else if (trimmed.StartsWith("## ", StringComparison.Ordinal))
        {
            state.CloseList();
            state.Builder.Append(CultureInfo.InvariantCulture, $"<h4 class=\"ai-md-h4\">{FormatInline(trimmed[3..])}</h4>");
        }
        else if (trimmed.StartsWith("# ", StringComparison.Ordinal))
        {
            state.CloseList();
            state.Builder.Append(CultureInfo.InvariantCulture, $"<h3 class=\"ai-md-h3\">{FormatInline(trimmed[2..])}</h3>");
        }
        else
        {
            return false;
        }

        state.LineIndex++;
        return true;
    }

    private static bool TryRenderBlockquote(MarkdownParserState state, string trimmed)
    {
        if (!trimmed.StartsWith("> ", StringComparison.Ordinal))
        {
            return false;
        }

        state.CloseList();
        state.Builder.Append(CultureInfo.InvariantCulture, $"<blockquote class=\"ai-md-quote\">{FormatInline(trimmed[2..])}</blockquote>");
        state.LineIndex++;
        return true;
    }

    private static bool TryRenderListItem(MarkdownParserState state, string trimmed)
    {
        if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
        {
            StartList(state, isOrdered: false);
            state.Builder.Append(CultureInfo.InvariantCulture, $"<li>{FormatInline(trimmed[2..])}</li>");
            state.LineIndex++;
            return true;
        }

        var orderedMatch = OrderedListRegex().Match(trimmed);
        if (!orderedMatch.Success)
        {
            return false;
        }

        StartList(state, isOrdered: true);
        var content = trimmed[orderedMatch.Length..];
        state.Builder.Append(CultureInfo.InvariantCulture, $"<li>{FormatInline(content)}</li>");
        state.LineIndex++;
        return true;
    }

    private static void StartList(MarkdownParserState state, bool isOrdered)
    {
        if (state.InList && state.IsOrderedList == isOrdered)
        {
            return;
        }

        state.CloseList();
        state.Builder.Append(isOrdered ? "<ol class=\"ai-md-list\">" : "<ul class=\"ai-md-list\">");
        state.InList = true;
        state.IsOrderedList = isOrdered;
    }

    private static void RenderParagraph(MarkdownParserState state, string line)
    {
        state.CloseList();
        state.Builder.Append(CultureInfo.InvariantCulture, $"<p class=\"ai-md-p\">{FormatInline(line)}</p>");
        state.LineIndex++;
    }

    private sealed class MarkdownParserState
    {
        public StringBuilder Builder { get; } = new();

        public bool InCodeBlock { get; set; }

        public bool InList { get; set; }

        public bool IsOrderedList { get; set; }

        public int LineIndex { get; set; }

        public void CloseList()
        {
            if (!InList)
            {
                return;
            }

            Builder.Append(IsOrderedList ? OrderedListCloseTag : UnorderedListCloseTag);
            InList = false;
        }
    }

    private static bool IsHorizontalRule(string trimmed) =>
        trimmed is "---" or "***" or "___" ||
        (trimmed.Length >= 3 && trimmed.Trim('-', '*', '_', ' ').Length == 0 && trimmed.Contains('-', StringComparison.Ordinal));

    private static bool IsTableRow(string trimmed) =>
        trimmed.StartsWith('|') && trimmed.EndsWith('|') && trimmed.Contains('|', StringComparison.Ordinal);

    private static bool IsTableSeparator(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        var t = line.Trim();
        if (!t.Contains('|') || !t.Contains('-'))
        {
            return false;
        }

        return t.Trim('|', '-', ':', ' ', '\t').Length == 0;
    }

    private static List<string> SplitTableRow(string row)
    {
        var t = row.Trim();
        if (t.StartsWith('|'))
        {
            t = t[1..];
        }

        if (t.EndsWith('|'))
        {
            t = t[..^1];
        }

        return t.Split('|').Select(c => c.Trim()).ToList();
    }

    private static string FormatInline(string text)
    {
        // 1. HTML Encode first to eliminate XSS
        var encoded = WebUtility.HtmlEncode(text);

        // Protect inline code spans with placeholders so link and emphasis regexes skip them.
        var codePlaceholders = new List<string>();
        encoded = InlineCodeRegex().Replace(encoded, m =>
        {
            codePlaceholders.Add(m.Groups[1].Value);
            return $"\u0000CODE{codePlaceholders.Count - 1}\u0000";
        });

        // 2. Markdown links: [text](url)
        encoded = LinkRegex().Replace(encoded, m => BuildLink(m.Groups[1].Value, m.Groups[2].Value));

        // 3. Autolink bare URLs.
        encoded = AutolinkRegex().Replace(encoded, m => BuildLink(m.Value, m.Value));

        // 4. Bold: **text**
        encoded = BoldRegex().Replace(encoded, "<strong>$1</strong>");

        // 5. Italic: *text*
        encoded = ItalicRegex().Replace(encoded, "<em>$1</em>");

        // 6. Strikethrough: ~~text~~
        encoded = StrikeRegex().Replace(encoded, "<del>$1</del>");

        // 7. Restore code spans.
        for (var i = 0; i < codePlaceholders.Count; i++)
        {
            encoded = encoded.Replace($"\u0000CODE{i}\u0000", $"<code class=\"ai-inline-code\">{codePlaceholders[i]}</code>", StringComparison.Ordinal);
        }

        return encoded;
    }

    private static string BuildLink(string text, string url)
    {
        var href = url.Trim();
        if (!IsSafeUrl(href))
        {
            return WebUtility.HtmlEncode($"[{WebUtility.HtmlDecode(text)}]({url})");
        }

        // Text is already encoded; href needs attribute encoding without breaking ://.
        var safeHref = WebUtility.HtmlEncode(href);
        return $"<a class=\"ai-md-link\" href=\"{safeHref}\" target=\"_blank\" rel=\"noopener\">{text}</a>";
    }

    private static bool IsSafeUrl(string url) =>
        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
        (url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal));

    [GeneratedRegex(@"^\d+\.\s+")]
    private static partial Regex OrderedListRegex();

    [GeneratedRegex(@"`([^`]+)`")]
    private static partial Regex InlineCodeRegex();

    [GeneratedRegex(@"\*\*([^*]+)\*\*")]
    private static partial Regex BoldRegex();

    [GeneratedRegex(@"(?<!\*)\*([^*]+)\*(?!\*)")]
    private static partial Regex ItalicRegex();

    [GeneratedRegex(@"~~([^~]+)~~")]
    private static partial Regex StrikeRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)\)")]
    private static partial Regex LinkRegex();

    [GeneratedRegex(@"(?<![""'=])(https?://[^\s<]+)")]
    private static partial Regex AutolinkRegex();
}
