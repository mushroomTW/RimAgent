using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using RimAgent.Tools;

namespace RimAgent.Knowledge;

public sealed record WikiSearchHit(WikiDocument Document, double Score);

public sealed class WikiBm25Index
{
    private const double K1 = 1.5;
    private const double B = 0.75;
    private const float TitleWeight = 6.0f;
    private const float AliasWeight = 6.0f;
    private const float ZhHintsWeight = 2.5f;
    private const float HeadingWeight = 2.0f;
    private const float BodyWeight = 1.0f;
    private const double ExactTitleBonus = 8.0;

    private readonly record struct Posting(int DocIndex, float WeightedTf);

    private readonly IReadOnlyList<WikiDocument> _docs;
    private readonly bool _includeBilingualFields;
    private readonly Dictionary<string, List<Posting>> _postings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _docIndexByExactKey = new(StringComparer.Ordinal);
    private readonly float[] _docLengths;
    private readonly double _avgLen;

    public WikiBm25Index(IReadOnlyList<WikiDocument> documents, bool includeBilingualFields = true)
    {
        ArgumentNullException.ThrowIfNull(documents);
        _docs = documents;
        _includeBilingualFields = includeBilingualFields;
        int n = documents.Count;
        _docLengths = new float[n];

        double totalLen = 0;
        var docTerms = new Dictionary<string, float>(256, StringComparer.Ordinal);

        for (int docIdx = 0; docIdx < n; docIdx++)
        {
            WikiDocument doc = documents[docIdx];
            RegisterExactKey(doc.Title, docIdx);
            if (includeBilingualFields)
            {
                foreach (string alias in doc.Aliases) RegisterExactKey(alias, docIdx);
            }

            docTerms.Clear();
            AddWeightedTerms(doc.Title, TitleWeight, docTerms);
            foreach (string cat in doc.Categories) AddWeightedTerms(cat, HeadingWeight, docTerms);
            foreach (WikiSection sec in doc.Sections) AddWeightedTerms(sec.Heading, HeadingWeight, docTerms);
            AddWeightedTerms(doc.Overview, BodyWeight, docTerms);
            foreach (KeyValuePair<string, string> kv in doc.Infobox)
            {
                AddWeightedTerms(kv.Key, BodyWeight, docTerms);
                AddWeightedTerms(kv.Value, BodyWeight, docTerms);
            }
            foreach (WikiSection sec in doc.Sections) AddWeightedTerms(sec.Content, BodyWeight, docTerms);

            if (includeBilingualFields)
            {
                foreach (string alias in doc.Aliases) AddWeightedTerms(alias, AliasWeight, docTerms);
                if (!string.IsNullOrWhiteSpace(doc.ZhHints)) AddWeightedTerms(doc.ZhHints, ZhHintsWeight, docTerms);
            }

            float len = 0f;
            foreach (KeyValuePair<string, float> kv in docTerms)
            {
                len += kv.Value;
                ref List<Posting>? list = ref CollectionsMarshal.GetValueRefOrAddDefault(_postings, kv.Key, out bool exists);
                if (!exists) list = new List<Posting>(4);
                list!.Add(new Posting(docIdx, kv.Value));
            }
            _docLengths[docIdx] = len;
            totalLen += len;
        }

        _avgLen = n > 0 && totalLen > 0 ? totalLen / n : 1.0;
    }

    public int DocumentCount => _docs.Count;
    public bool IncludeBilingualFields => _includeBilingualFields;

    public WikiDocument? FindByTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        string key = NormalizeExactKey(title);
        return _docIndexByExactKey.TryGetValue(key, out int idx) ? _docs[idx] : null;
    }

    public IReadOnlyList<WikiSearchHit> Search(string query, int topK = 5)
    {
        if (string.IsNullOrWhiteSpace(query) || topK <= 0 || _docs.Count == 0) return [];

        List<string> terms = Tokenize(query);
        if (terms.Count == 0) return [];

        int n = _docs.Count;
        var scores = new Dictionary<int, double>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (string term in terms)
        {
            if (!seen.Add(term) || !_postings.TryGetValue(term, out List<Posting>? postings)) continue;
            int df = postings.Count;
            double idf = Math.Log(((n - df + 0.5) / (df + 0.5)) + 1.0);
            foreach (Posting p in postings)
            {
                double dl = _docLengths[p.DocIndex];
                double tf = p.WeightedTf;
                double denom = tf + (K1 * (1.0 - B + (B * dl / _avgLen)));
                double contrib = idf * (tf * (K1 + 1.0)) / denom;
                ref double score = ref CollectionsMarshal.GetValueRefOrAddDefault(scores, p.DocIndex, out _);
                score += contrib;
            }
        }

        string exactKey = NormalizeExactKey(query);
        if (exactKey.Length > 0 && _docIndexByExactKey.TryGetValue(exactKey, out int exactIdx))
        {
            ref double score = ref CollectionsMarshal.GetValueRefOrAddDefault(scores, exactIdx, out _);
            score += ExactTitleBonus;
        }

        if (scores.Count == 0) return [];

        return [.. scores
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => _docs[kv.Key].Title, StringComparer.OrdinalIgnoreCase)
            .Take(topK)
            .Select(kv => new WikiSearchHit(_docs[kv.Key], kv.Value))];
    }

    public static bool ContainsCjk(string text)
    {
        return !string.IsNullOrEmpty(text) && text.Any(IsCjk);
    }

    public static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return tokens;
        ForEachToken(text, tokens.Add);
        return tokens;
    }

    private void RegisterExactKey(string raw, int docIdx)
    {
        string key = NormalizeExactKey(raw);
        if (key.Length > 0) _docIndexByExactKey.TryAdd(key, docIdx);
    }

    private static string NormalizeExactKey(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string folded = ChineseScript.Fold(raw).ToLowerInvariant();
        var sb = new StringBuilder(folded.Length);
        foreach (char c in folded.Where(c => IsAsciiAlphaNum(c) || IsCjk(c)))
            sb.Append(c);
        return sb.ToString();
    }

    private static void AddWeightedTerms(string text, float weight, Dictionary<string, float> target)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        ForEachToken(text, token =>
        {
            ref float current = ref CollectionsMarshal.GetValueRefOrAddDefault(target, token, out _);
            current += weight;
        });
    }

    private static void ForEachToken(string text, Action<string> emit)
    {
        string folded = ContainsCjk(text) ? ChineseScript.Fold(text) : text;
        int i = 0;
        int len = folded.Length;
        while (i < len)
        {
            char c = folded[i];
            if (IsAsciiAlphaNum(c))
            {
                int start = i;
                while (i < len && IsAsciiAlphaNum(folded[i])) i++;
                int wordLen = i - start;
                if (wordLen >= 2 || char.IsDigit(folded[start]))
                {
                    string word = folded.Substring(start, wordLen).ToLowerInvariant();
                    emit(word);
                    if (wordLen >= 4 && word[^1] == 's' && word[^2] != 's')
                        emit(word[..^1]);
                }
            }
            else if (IsCjk(c))
            {
                int start = i;
                while (i < len && IsCjk(folded[i])) i++;
                if (i - start == 1)
                {
                    emit(folded.Substring(start, 1));
                }
                else
                {
                    for (int j = start; j < i - 1; j++)
                        emit(folded.Substring(j, 2));
                }
            }
            else
            {
                i++;
            }
        }
    }

    private static bool IsAsciiAlphaNum(char c) =>
        (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');

    private static bool IsCjk(char c) => c >= '\u4E00' && c <= '\u9FFF';
}
