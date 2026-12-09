using System.Text;

namespace Twisty.Utilities;

/// <summary>
/// Helpers that make network-supplied text safe to show in TextMeshPro (no rich-text injection,
/// bounded length). They allocate, so only call them when the source text changes.
/// </summary>
public static class TextUtil
{
    [System.ThreadStatic] private static StringBuilder? s_builder;

    private static StringBuilder Builder()
    {
        var sb = s_builder ??= new StringBuilder(64);
        sb.Length = 0;
        return sb;
    }

    /// <summary>Upper-case ASCII letters and digits only, at most <paramref name="maxLength"/> characters.</summary>
    public static string AlphaNumericUpper(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text))
            return "";

        var sb = Builder();
        foreach (char c in text!)
        {
            if (sb.Length >= maxLength)
                break;
            if (c is >= 'a' and <= 'z')
                sb.Append((char)(c - 32));
            else if (c is >= 'A' and <= 'Z' or >= '0' and <= '9')
                sb.Append(c);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Keeps printable ASCII except rich-text delimiters, collapses control characters to spaces and
    /// truncates to <paramref name="maxLength"/> characters (ending with "..").
    /// </summary>
    public static string Clean(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text) || maxLength <= 0)
            return "";

        var sb = Builder();
        bool truncated = false;
        foreach (char c in text!)
        {
            if (sb.Length >= maxLength)
            {
                truncated = true;
                break;
            }

            if (c is '<' or '>' or '{' or '}')
                continue;
            sb.Append(c is >= ' ' and <= '~' ? c : ' ');
        }

        if (truncated && maxLength > 2)
        {
            sb.Length = maxLength - 2;
            sb.Append("..");
        }

        return sb.ToString().Trim();
    }

    /// <summary>True if <paramref name="text"/> contains only ASCII letters and digits.</summary>
    public static bool IsAlphaNumeric(string text)
    {
        foreach (char c in text)
        {
            if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9'))
                return false;
        }

        return true;
    }
}
