namespace EventTriage.Core.Rules;

/// <summary>Removes invisible characters Windows puts in event text.</summary>
public static class TextCleanup
{
    /// <summary>
    /// Strips Unicode bidi marks and embeddings (U+200E, U+200F, U+202A-U+202E, U+2066-U+2069).
    /// EventLog 6008 dates arrive as "\u200E12/\u200E3/\u200E2026"; they look fine on screen but break
    /// searching and show as junk when pasted into some PSA tools.
    /// </summary>
    public static string StripBidiMarks(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        if (!ContainsBidi(text)) return text;
        return string.Concat(text.Where(c => !IsBidi(c)));
    }

    private static bool ContainsBidi(string text)
    {
        foreach (var c in text)
            if (IsBidi(c)) return true;
        return false;
    }

    private static bool IsBidi(char c) =>
        c is '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');
}
