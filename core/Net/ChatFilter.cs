using System.Text;

namespace FishingGame.Core.Net;

/// <summary>
/// Masks blocked words in chat with asterisks. The host runs it on every ChatMessage before broadcasting, and each
/// receiver runs its own copy again, so a modified host can't push words past a receiver's filter.
///
/// What it sees through: case, accents, the common leetspeak digits and symbols (0 o, 1 i or l, 3 e, 4 a, 5 s,
/// 7 t, @ a, $ s, and ! between letters as i), letters repeated for emphasis ("fuuuck"), and punctuation inside a
/// word ("f.u.c.k"). Spaces are not seen through: "f u c k" passes, because treating spaces as noise would mask
/// innocent text.
///
/// What it avoids (the Scunthorpe problem): a blocked word matches only a whole word, or a whole word plus a
/// common ending (s, es, ed, er, ers, ing, in, y). "class", "assassin" and "Scunthorpe" pass. A list entry that
/// starts with '*' also matches inside longer words ("motherfucker"); use that only for words no innocent word
/// contains.
///
/// The list format is one word per line, case-insensitive; blank lines and lines starting with '#' are ignored.
/// </summary>
public sealed class ChatFilter
{
    private static readonly string[] Endings = ["s", "es", "ed", "er", "ers", "ing", "in", "y"];

    private sealed record Entry(char[] RunChars, int[] RunCounts, bool Embedded);

    private readonly List<Entry> _entries = [];

    /// <summary>A filter with no words. Useful when the data file is missing; chat then passes unchanged.</summary>
    public static ChatFilter Empty { get; } = new([]);

    public ChatFilter(IEnumerable<string> words)
    {
        foreach (var raw in words)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            bool embedded = line[0] == '*';
            var letters = Letters(embedded ? line[1..] : line);
            if (letters.Length < 2) continue;
            var (chars, counts) = Runs(letters);
            _entries.Add(new Entry(chars, counts, embedded));
        }
    }

    public int WordCount => _entries.Count;

    /// <summary>Parses the text of a word list file.</summary>
    public static ChatFilter FromText(string text) =>
        new(text.Split('\n', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Loads a word list file. A missing or unreadable file gives an empty filter; it never throws.</summary>
    public static ChatFilter LoadFile(string path)
    {
        try { return FromText(File.ReadAllText(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Empty; }
    }

    public bool IsClean(string text) => Apply(text) == text;

    /// <summary>Returns the text with every blocked word replaced by asterisks of the same length.</summary>
    public string Apply(string text)
    {
        if (_entries.Count == 0 || text.Length == 0) return text;

        StringBuilder? result = null;
        int start = 0;
        while (start < text.Length)
        {
            if (char.IsWhiteSpace(text[start])) { start++; continue; }
            int end = start;
            while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
            MaskChunk(text, start, end, ref result);
            start = end;
        }
        return result?.ToString() ?? text;
    }

    private void MaskChunk(string text, int start, int end, ref StringBuilder? result)
    {
        // First the chunk as one word with its punctuation removed ("b.a.d"), then each piece between punctuation.
        if (Matches(text, start, end, out int from, out int to))
        {
            Mask(text, from, to, ref result);
            return;
        }

        int i = start;
        while (i < end)
        {
            while (i < end && !char.IsLetterOrDigit(text[i]) && !IsLeetSymbol(text[i])) i++;
            int pieceStart = i;
            while (i < end && (char.IsLetterOrDigit(text[i]) || IsLeetSymbol(text[i]))) i++;
            if (i > pieceStart && (pieceStart > start || i < end) && Matches(text, pieceStart, i, out from, out to))
                Mask(text, from, to, ref result);
        }
    }

    private static void Mask(string text, int from, int to, ref StringBuilder? result)
    {
        result ??= new StringBuilder(text);
        for (int i = from; i < to; i++) result[i] = '*';
    }

    /// <summary>Whether the chunk is a blocked word; from and to bound the characters to mask.</summary>
    private bool Matches(string text, int start, int end, out int from, out int to)
    {
        from = to = 0;
        // '1' is ambiguous (i or l), so try the chunk both ways.
        for (int variant = 0; variant < 2; variant++)
        {
            var folded = new StringBuilder(end - start);
            int first = -1, last = -1;
            bool anyLetter = false;
            for (int i = start; i < end; i++)
            {
                char c = Fold(text, i, start, end, variant);
                if (c == '\0') continue;
                if (first < 0) first = i;
                last = i;
                anyLetter |= char.IsLetter(text[i]);
                folded.Append(c);
            }
            // Digits alone ("455 coins") are numbers, not leetspeak.
            if (folded.Length < 2 || !anyLetter) return false;
            if (MatchesFolded(folded.ToString()))
            {
                from = first;
                to = last + 1;
                return true;
            }
            if (!text.AsSpan(start, end - start).Contains('1')) break;
        }
        return false;
    }

    private bool MatchesFolded(string folded)
    {
        var runs = Runs(folded);
        foreach (var entry in _entries)
            if (WholeWord(runs, entry) || (entry.Embedded && Contains(runs, entry))) return true;

        foreach (var ending in Endings)
        {
            if (folded.Length <= ending.Length || !folded.EndsWith(ending, StringComparison.Ordinal)) continue;
            var stem = Runs(folded[..^ending.Length]);
            foreach (var entry in _entries) if (WholeWord(stem, entry)) return true;
        }
        return false;
    }

    /// <summary>The word, each letter allowed to repeat: "fuuuck" matches fuck, "as" does not match ass.</summary>
    private static bool WholeWord((char[] Chars, int[] Counts) runs, Entry entry)
    {
        if (runs.Chars.Length != entry.RunChars.Length) return false;
        for (int i = 0; i < runs.Chars.Length; i++)
            if (runs.Chars[i] != entry.RunChars[i] || runs.Counts[i] < entry.RunCounts[i]) return false;
        return true;
    }

    private static bool Contains((char[] Chars, int[] Counts) runs, Entry entry)
    {
        for (int at = 0; at + entry.RunChars.Length <= runs.Chars.Length; at++)
        {
            bool all = true;
            for (int k = 0; k < entry.RunChars.Length && all; k++)
                all = runs.Chars[at + k] == entry.RunChars[k] && runs.Counts[at + k] >= entry.RunCounts[k];
            if (all) return true;
        }
        return false;
    }

    /// <summary>
    /// The lower-case letter or digit for the character at i, or '\0' when it is punctuation to see through.
    /// </summary>
    private static char Fold(string text, int i, int start, int end, int variant)
    {
        char c = text[i];
        switch (c)
        {
            case '0': return 'o';
            case '1': return variant == 0 ? 'i' : 'l';
            case '3': return 'e';
            case '4': return 'a';
            case '5': return 's';
            case '7': return 't';
            case '@': return 'a';
            case '$': return 's';
            case '!':
                return i > start && i < end - 1 && char.IsLetter(text[i - 1]) && char.IsLetter(text[i + 1]) ? 'i' : '\0';
        }
        if (!char.IsLetterOrDigit(c)) return '\0';

        // Drop accents: "é" becomes "e". Characters with no plain form (other scripts) stay as they are.
        char folded = char.ToLowerInvariant(c);
        if (folded > 127)
        {
            var decomposed = folded.ToString().Normalize(NormalizationForm.FormKD);
            if (decomposed.Length > 0 && decomposed[0] < 128 && char.IsLetterOrDigit(decomposed[0]))
                folded = char.ToLowerInvariant(decomposed[0]);
        }
        return folded;
    }

    private static bool IsLeetSymbol(char c) => c is '@' or '$' or '!';

    private static string Letters(string word)
    {
        var sb = new StringBuilder(word.Length);
        foreach (var c in word) if (char.IsLetter(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    private static (char[] Chars, int[] Counts) Runs(string s)
    {
        var chars = new List<char>(s.Length);
        var counts = new List<int>(s.Length);
        foreach (var c in s)
        {
            if (chars.Count > 0 && chars[^1] == c) counts[^1]++;
            else { chars.Add(c); counts.Add(1); }
        }
        return (chars.ToArray(), counts.ToArray());
    }
}
