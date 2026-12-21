using System.Text.RegularExpressions;

namespace VersoPdf.Ocr;

// Page: null when nothing was read. Turns: quarter turns clockwise given to the picture before it was read.
// Missing: the language the page seems written in, when Windows does not have it ("fr").
public sealed record OcrReading(OcrPage? Page, int Turns, string Language, string? Missing = null);

// F27: one page read, in the right direction and language. engine: a seam for the tests.
public sealed partial class OcrReader(IReadOnlyList<string> languages, Func<byte[], int, int, string, CancellationToken, Task<OcrPage>> engine)
{
    const int FewWords = 4;

    // The small words that tell English, French, German and Italian apart.
    static readonly Dictionary<string, string[]> s_smallWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = ["the", "and", "of", "to", "in", "is", "for", "with", "that", "on", "are", "by"],
        ["fr"] = ["le", "la", "les", "des", "et", "du", "une", "dans", "est", "pour", "au", "sur", "par", "un"],
        ["de"] = ["der", "die", "das", "und", "ist", "des", "den", "mit", "von", "für", "auf", "im", "dem"],
        ["it"] = ["il", "di", "che", "della", "per", "del", "una", "con", "sono", "gli", "nel", "alla"],
    };

    // The language of the last page that had words: a document seldom changes.
    string _language = languages.Count > 0 ? languages[0] : throw new ArgumentException("no language", nameof(languages));

    public async Task<OcrReading> ReadAsync(byte[] grey, int width, int height, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(grey);
        var best = await engine(grey, width, height, _language, cancellation).ConfigureAwait(false);
        var turns = 0;
        // Small words are a quarter of any text. Without them the page may be a table, or lie on its side or upside down: the engine then gives
        // stray letters, or as many words as there are, all wrong. The four directions are compared.
        if (SmallWords(best) * 10 < Words(best) || Words(best) < FewWords)
        {
            var asItLies = Quality(best);
            foreach (var t in (int[])[1, 2, 3])
            {
                var (turned, w, h) = Turn(grey, width, height, t);
                var other = await engine(turned, w, h, _language, cancellation).ConfigureAwait(false);
                // Clearly better than as it lies: a page that holds nothing to tell which way is up stays as it is.
                if (Quality(other) > Math.Max(Quality(best), 1.5 * asItLies + 10)) (best, turns) = (other, t);
            }
        }
        if (Words(best) == 0) return new OcrReading(null, 0, _language);
        var guessed = Guess(best);
        if (guessed is null || guessed == Base(_language)) return new OcrReading(best, turns, _language);
        if (languages.FirstOrDefault(l => Base(l) == guessed) is not { } installed) return new OcrReading(best, turns, _language, guessed);
        var (upright, uprightWidth, uprightHeight) = Turn(grey, width, height, turns);
        var again = await engine(upright, uprightWidth, uprightHeight, installed, cancellation).ConfigureAwait(false);
        if (Words(again) > 0) (best, _language) = (again, installed);
        return new OcrReading(best, turns, _language);
    }

    static string Base(string tag) => tag.Split('-')[0].ToLowerInvariant();
    static int Words(OcrPage page) => page.Lines.Sum(l => l.Count);

    // Characters of what looks written on purpose: small words above all, words in one case or with a capital, numbers, codes.
    static int Quality(OcrPage page) => 30 * SmallWords(page) + page.Lines.SelectMany(l => l).Where(w => Regular().IsMatch(w.Text)).Sum(w => w.Text.Count(char.IsLetterOrDigit));

    [GeneratedRegex(@"^[(""'«]?(\p{Lu}?\p{Ll}{2,}|\p{Lu}{3,}|[+-]?\d[\d.,'’]*\d%?|\p{Lu}{2,4}\d{3,})[)""'».,:;]?$")]
    private static partial Regex Regular();

    static int SmallWords(OcrPage page) => page.Lines.SelectMany(l => l).Count(w => s_smallWords.Values.Any(words => words.Contains(w.Text, StringComparer.OrdinalIgnoreCase)));

    // The language whose small words are clearly the most frequent, or null.
    internal static string? Guess(OcrPage page)
    {
        var words = page.Lines.SelectMany(l => l).Select(w => w.Text.Trim('.', ',', ';', ':', '(', ')', '"')).ToList();
        var counts = s_smallWords.Select(l => (Language: l.Key, Count: words.Count(w => l.Value.Contains(w, StringComparer.OrdinalIgnoreCase)))).OrderByDescending(c => c.Count).ToList();
        return counts[0].Count >= 3 && counts[0].Count >= 2 * counts[1].Count ? counts[0].Language : null;
    }

    // Quarter turns clockwise.
    internal static (byte[] Grey, int Width, int Height) Turn(byte[] grey, int width, int height, int turns)
    {
        if (turns == 0) return (grey, width, height);
        var (w, h) = turns == 2 ? (width, height) : (height, width);
        var turned = new byte[grey.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var to = turns switch
                {
                    1 => x * w + (w - 1 - y),
                    2 => (h - 1 - y) * w + (w - 1 - x),
                    _ => (h - 1 - x) * w + y,
                };
                turned[to] = grey[y * width + x];
            }
        }
        return (turned, w, h);
    }
}
