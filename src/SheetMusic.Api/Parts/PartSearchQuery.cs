using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SheetMusic.Api.Parts;

/// <summary>Builds the full Lucene query text for a <see cref="PartIndex"/> search from user input.</summary>
public static class PartSearchQuery
{
    private const string LuceneSpecialCharacters = "+-&|!(){}[]^\"~*?:\\/";

    // The index analyzer always breaks words on these. The fuzzy term is not analyzed, so it must be split here too.
    private static readonly char[] WordSeparators = ['/', '(', ')'];

    /// <summary>
    /// A fuzzy query requiring every word, or <c>null</c> when the input holds no letters or digits.
    /// </summary>
    public static string? Build(IEnumerable<string> searchFragments)
    {
        var words = searchFragments
            .Select(fragment => fragment
                .Replace("[", "l")
                .Replace("]", "l")
                .Replace("'", "")
                .Replace("`", ""))
            .SelectMany(fragment => fragment.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .SelectMany(word => word.Split(WordSeparators, StringSplitOptions.RemoveEmptyEntries))
            // A word of only punctuation would otherwise be required to match, and can never do so.
            .Where(word => word.Any(char.IsLetterOrDigit))
            .Select(Escape)
            .ToList();

        return words.Count == 0 ? null : $"{string.Join(" AND ", words)}~";
    }

    private static string Escape(string word)
    {
        // Upper case AND, OR and NOT are operators; matching is case insensitive, so lower case them.
        if (word is "AND" or "OR" or "NOT")
            return word.ToLowerInvariant();

        var escaped = new StringBuilder(word.Length);
        foreach (var character in word)
        {
            if (LuceneSpecialCharacters.Contains(character))
                escaped.Append('\\');

            escaped.Append(character);
        }

        return escaped.ToString();
    }
}
