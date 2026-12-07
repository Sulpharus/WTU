using System.Globalization;
using System.Text;

namespace WTU.Core.Search;

/// <summary>Minimal BERT "uncased" WordPiece tokenizer (what all-MiniLM-L6-v2 expects).</summary>
public sealed class WordPiece
{
    private readonly Dictionary<string, int> _vocab;
    private readonly int _cls, _sep, _unk;

    public WordPiece(string vocabFile)
    {
        _vocab = new(StringComparer.Ordinal);
        int i = 0;
        foreach (var line in File.ReadLines(vocabFile)) _vocab[line.TrimEnd('\r')] = i++;
        _cls = _vocab["[CLS]"]; _sep = _vocab["[SEP]"]; _unk = _vocab["[UNK]"];
    }

    /// <summary>[CLS] tokens… [SEP], truncated to <paramref name="maxLen"/>.</summary>
    public long[] Encode(string text, int maxLen = 128)
    {
        var ids = new List<long> { _cls };
        foreach (var word in BasicTokens(text))
        {
            foreach (var id in WordPieces(word))
            {
                if (ids.Count >= maxLen - 1) break;
                ids.Add(id);
            }
        }
        ids.Add(_sep);
        return ids.ToArray();
    }

    private static IEnumerable<string> BasicTokens(string text)
    {
        // lower-case, strip accents, split on whitespace and punctuation (punctuation becomes its own token)
        var norm = text.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in norm)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
            }
            else if (char.IsPunctuation(c) || char.IsSymbol(c))
            {
                if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
                yield return c.ToString();
            }
            else sb.Append(c);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    private IEnumerable<int> WordPieces(string word)
    {
        if (word.Length > 100) { yield return _unk; yield break; }
        var pieces = new List<int>();
        int start = 0;
        while (start < word.Length)
        {
            int end = word.Length, found = -1;
            while (start < end)
            {
                var sub = (start > 0 ? "##" : "") + word[start..end];
                if (_vocab.TryGetValue(sub, out var id)) { found = id; break; }
                end--;
            }
            if (found < 0) { yield return _unk; yield break; }
            pieces.Add(found);
            start = end;
        }
        foreach (var p in pieces) yield return p;
    }
}
