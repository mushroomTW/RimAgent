using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using RimAgent.Tools;

namespace RimAgent.Knowledge;

public sealed record WikiSearchHit(WikiDocument Document, double Score);

public sealed class WikiBm25Index
{
    private const double K1 = 1.5;
    private const double B = 0.75;
    private const float TitleWeight = 6.0f;
    private const float SectionTitleInheritanceWeight = 2.0f;
    private const float AliasWeight = 6.0f;
    private const float SectionAliasInheritanceWeight = 1.5f;
    private const float ZhHintsWeight = 2.5f;
    private const float HeadingWeight = 3.0f;
    private const float BodyWeight = 1.0f;
    private const double ExactTitleBonus = 8.0;
    private const int MaxBlockChars = 1400;
    private const string DefaultSourceKey = "__default__";

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "that", "this", "with", "from", "are", "was", "were", "have", "has", "had",
        "not", "but", "can", "will", "into", "than", "then", "also", "when", "where", "which", "their",
        "there", "they", "them", "its", "more", "most", "some", "such", "only", "very", "used", "using",
        "each", "other", "about", "after", "before", "between", "does", "may", "might", "must", "should",
        "would", "could", "all", "any", "both", "one", "two", "per", "see", "note", "rimworld", "pawn",
        "pawns", "colonist", "colonists", "colony", "item", "items", "building", "buildings", "time"
    };

    private readonly record struct Posting(int BlockId, float WeightedTf);
    private readonly record struct PhraseTarget(string Phrase, string CanonicalTitle, bool IsModContent);

    private readonly bool _includeBilingualFields;
    private readonly ReaderWriterLockSlim _lock = new(LockRecursionPolicy.NoRecursion);
    private readonly List<WikiBlock?> _blocks = [];
    private readonly List<float> _blockLengths = [];
    private readonly Dictionary<string, List<Posting>> _postings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<int>> _sourceBlocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<WikiDocument>> _sourceDocs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WikiDocument> _docByExactKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _overviewBlockByExactKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<PhraseTarget>> _phrasesByFirstToken = new(StringComparer.Ordinal);

    private int _activeBlockCount;
    private int _tombstoneCount;
    private int _documentCount;
    private double _totalBlockLength;

    public WikiBm25Index(bool includeBilingualFields = true)
    {
        _includeBilingualFields = includeBilingualFields;
    }

    public WikiBm25Index(IReadOnlyList<WikiDocument> documents, bool includeBilingualFields = true)
        : this(includeBilingualFields)
    {
        ArgumentNullException.ThrowIfNull(documents);
        UpsertSource(DefaultSourceKey, documents);
    }

    public int DocumentCount
    {
        get
        {
            _lock.EnterReadLock();
            try { return _documentCount; }
            finally { _lock.ExitReadLock(); }
        }
    }

    public bool IncludeBilingualFields => _includeBilingualFields;

    public void UpsertSource(string sourceKey, IReadOnlyList<WikiDocument> documents)
    {
        if (string.IsNullOrWhiteSpace(sourceKey)) throw new ArgumentException("Source key is required.", nameof(sourceKey));
        ArgumentNullException.ThrowIfNull(documents);

        _lock.EnterWriteLock();
        try
        {
            RemoveSourceCore(sourceKey);
            if (documents.Count > 0)
            {
                var docTerms = new Dictionary<string, float>(256, StringComparer.Ordinal);
                IndexSourceDocumentsCore(sourceKey, documents, docTerms);
            }
            MaybeCompactCore();
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    public bool RemoveSource(string sourceKey)
    {
        if (string.IsNullOrWhiteSpace(sourceKey)) return false;

        _lock.EnterWriteLock();
        try
        {
            bool removed = RemoveSourceCore(sourceKey);
            if (removed) MaybeCompactCore();
            return removed;
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    public WikiDocument? FindByTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        string key = NormalizeExactKey(title);
        if (key.Length == 0) return null;

        _lock.EnterReadLock();
        try
        {
            return _docByExactKey.TryGetValue(key, out WikiDocument? doc) ? doc : null;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public IReadOnlyList<WikiSearchHit> Search(string query, int topK = 5)
    {
        if (string.IsNullOrWhiteSpace(query) || topK <= 0) return [];
        IReadOnlyList<WikiBlockHit> blockHits = SearchBlocks(query, topK * 4);
        return DeduplicateDocuments(blockHits, topK);
    }

    public static IReadOnlyList<WikiSearchHit> DeduplicateDocuments(IReadOnlyList<WikiBlockHit> blocks, int topK)
    {
        if (blocks == null || blocks.Count == 0 || topK <= 0) return [];

        // Hop 1 為原始查詢直接命中，Hop 2 為多跳聯想詞展開（分數尺度不同），去重排序時保留 Hop 優先序
        var bestByTitle = new Dictionary<string, (int Hop, WikiSearchHit Hit)>(StringComparer.OrdinalIgnoreCase);
        foreach (WikiBlockHit hit in blocks)
        {
            string title = hit.Block.Document.Title;
            if (!bestByTitle.TryGetValue(title, out (int Hop, WikiSearchHit Hit) cur)
                || hit.Hop < cur.Hop
                || (hit.Hop == cur.Hop && hit.Score > cur.Hit.Score))
            {
                bestByTitle[title] = (hit.Hop, new WikiSearchHit(hit.Block.Document, hit.Score));
            }
        }

        return [.. bestByTitle.Values
            .OrderBy(x => x.Hop)
            .ThenByDescending(x => x.Hit.Score)
            .ThenBy(x => x.Hit.Document.Title, StringComparer.OrdinalIgnoreCase)
            .Take(topK)
            .Select(x => x.Hit)];
    }

    public IReadOnlyList<WikiBlockHit> SearchBlocks(string query, int topK = 5, IReadOnlySet<int>? excludedBlockIds = null)
    {
        if (string.IsNullOrWhiteSpace(query) || topK <= 0) return [];

        List<string> terms = Tokenize(query);
        if (terms.Count == 0) return [];

        _lock.EnterReadLock();
        try
        {
            if (_activeBlockCount == 0) return [];

            int n = _activeBlockCount;
            double avgLen = _totalBlockLength > 0 ? _totalBlockLength / n : 1.0;
            var scores = new Dictionary<int, double>();
            AccumulateBlockTermScores(terms, n, avgLen, _tombstoneCount > 0, excludedBlockIds, scores);

            string exactKey = NormalizeExactKey(query);
            if (exactKey.Length > 0
                && _overviewBlockByExactKey.TryGetValue(exactKey, out int exactBlockId)
                && _blocks[exactBlockId] != null
                && (excludedBlockIds == null || !excludedBlockIds.Contains(exactBlockId)))
            {
                ref double score = ref CollectionsMarshal.GetValueRefOrAddDefault(scores, exactBlockId, out _);
                score += ExactTitleBonus;
            }

            if (scores.Count == 0) return [];

            return [.. scores
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => _blocks[kv.Key]!.Document.Title, StringComparer.OrdinalIgnoreCase)
                .ThenBy(kv => _blocks[kv.Key]!.SectionIndex)
                .Take(topK)
                .Select(kv => new WikiBlockHit(_blocks[kv.Key]!, kv.Value))];
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    private void AccumulateBlockTermScores(
        List<string> terms, int n, double avgLen, bool hasTombstones,
        IReadOnlySet<int>? excludedBlockIds, Dictionary<int, double> scores)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string term in terms)
        {
            if (!seen.Add(term) || !_postings.TryGetValue(term, out List<Posting>? postings)) continue;
            int df = hasTombstones ? CountActivePostingsCore(postings) : postings.Count;
            if (df == 0) continue;

            double idf = Math.Log(((n - df + 0.5) / (df + 0.5)) + 1.0);
            AccumulatePostingScores(postings, idf, avgLen, hasTombstones, excludedBlockIds, scores);
        }
    }

    private void AccumulatePostingScores(
        List<Posting> postings, double idf, double avgLen, bool hasTombstones,
        IReadOnlySet<int>? excludedBlockIds, Dictionary<int, double> scores)
    {
        foreach (Posting p in postings)
        {
            if (hasTombstones && _blocks[p.BlockId] == null) continue;
            if (excludedBlockIds != null && excludedBlockIds.Contains(p.BlockId)) continue;
            double dl = _blockLengths[p.BlockId];
            double tf = p.WeightedTf;
            double denom = tf + (K1 * (1.0 - B + (B * dl / avgLen)));
            double contrib = idf * (tf * (K1 + 1.0)) / denom;
            ref double score = ref CollectionsMarshal.GetValueRefOrAddDefault(scores, p.BlockId, out _);
            score += contrib;
        }
    }

    public IReadOnlyList<string> ExtractAssociativeTerms(
        IReadOnlyList<WikiBlockHit> seedBlocks,
        string originalQuery,
        int maxTerms = 8)
    {
        if (seedBlocks == null || seedBlocks.Count == 0 || maxTerms <= 0) return [];

        var queryTokens = new HashSet<string>(Tokenize(originalQuery), StringComparer.Ordinal);
        var seedTitles = new HashSet<string>(seedBlocks.Select(b => b.Block.Document.Title), StringComparer.OrdinalIgnoreCase);

        _lock.EnterReadLock();
        try
        {
            if (_activeBlockCount == 0) return [];

            var results = new List<string>(maxTerms);
            var addedNorm = new HashSet<string>(StringComparer.Ordinal);

            Dictionary<string, int> titleHits = CollectPhraseTitleHits(seedBlocks, seedTitles);
            if (AddTopTitleTerms(titleHits, maxTerms, addedNorm, results)) return results;

            int n = _activeBlockCount;
            int maxDf = Math.Max(4, (int)(n * 0.08));
            Dictionary<string, double> termScores = CollectCooccurringTerms(seedBlocks, queryTokens, _tombstoneCount > 0, n, maxDf);

            foreach (string term in termScores.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).Where(addedNorm.Add))
            {
                results.Add(term);
                if (results.Count >= maxTerms) break;
            }

            return results;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    private Dictionary<string, int> CollectPhraseTitleHits(IReadOnlyList<WikiBlockHit> seedBlocks, HashSet<string> seedTitles)
    {
        var titleHits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (WikiBlock block in seedBlocks.Select(hit => hit.Block))
        {
            string blockText = block.Text;
            if (string.IsNullOrWhiteSpace(blockText)) continue;
            string foldedLowerText = " " + (ContainsCjk(blockText) ? ChineseScript.Fold(blockText) : blockText).ToLowerInvariant() + " ";
            var blockTokens = new HashSet<string>(Tokenize(blockText), StringComparer.Ordinal);

            foreach (string tok in blockTokens)
            {
                if (!_phrasesByFirstToken.TryGetValue(tok, out List<PhraseTarget>? candidates)) continue;
                CountMatchingPhrases(foldedLowerText, candidates, linkToMods: block.Document.IsModContent, seedTitles, titleHits);
            }
        }
        return titleHits;
    }

    private static void CountMatchingPhrases(
        string foldedLowerText, List<PhraseTarget> candidates, bool linkToMods,
        HashSet<string> seedTitles, Dictionary<string, int> titleHits)
    {
        foreach (PhraseTarget target in candidates)
        {
            // 模組常用 charge、guard 這類通用詞當名稱；原版內文碰巧出現不代表在說那個模組。
            if (target.IsModContent && !linkToMods) continue;
            if (seedTitles.Contains(target.CanonicalTitle)) continue;
            if (!ContainsWholePhrase(foldedLowerText, target.Phrase)) continue;
            ref int cnt = ref CollectionsMarshal.GetValueRefOrAddDefault(titleHits, target.CanonicalTitle, out _);
            cnt++;
        }
    }

    private static bool AddTopTitleTerms(
        Dictionary<string, int> titleHits, int maxTerms, HashSet<string> addedNorm, List<string> results)
    {
        foreach (string linkedTitle in titleHits
            .OrderByDescending(kv => kv.Value)
            .ThenByDescending(kv => kv.Key.Length)
            .Select(kv => kv.Key))
        {
            string norm = NormalizeExactKey(linkedTitle);
            if (norm.Length == 0 || !addedNorm.Add(norm)) continue;
            results.Add(linkedTitle);
            if (results.Count >= maxTerms) return true;
        }
        return false;
    }

    private Dictionary<string, double> CollectCooccurringTerms(
        IReadOnlyList<WikiBlockHit> seedBlocks, HashSet<string> queryTokens, bool hasTombstones, int n, int maxDf)
    {
        var termScores = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (WikiBlockHit hit in seedBlocks)
        {
            Dictionary<string, int> localTf = CollectLocalTermFrequencies(hit.Block.Text, queryTokens);
            AccumulateTermIdfScores(localTf, hasTombstones, n, maxDf, termScores);
        }
        return termScores;
    }

    private static Dictionary<string, int> CollectLocalTermFrequencies(string text, HashSet<string> queryTokens)
    {
        var localTf = new Dictionary<string, int>(StringComparer.Ordinal);
        ForEachToken(text, tok =>
        {
            if (tok.Length < 3 || queryTokens.Contains(tok) || StopWords.Contains(tok)) return;
            ref int tf = ref CollectionsMarshal.GetValueRefOrAddDefault(localTf, tok, out _);
            tf++;
        });
        return localTf;
    }

    private void AccumulateTermIdfScores(
        Dictionary<string, int> localTf, bool hasTombstones, int n, int maxDf, Dictionary<string, double> termScores)
    {
        foreach (KeyValuePair<string, int> kv in localTf)
        {
            if (!_postings.TryGetValue(kv.Key, out List<Posting>? postings)) continue;
            int df = hasTombstones ? CountActivePostingsCore(postings) : postings.Count;
            if (df < 2 || df > maxDf) continue;
            double idf = Math.Log(((n - df + 0.5) / (df + 0.5)) + 1.0);
            double score = (1.0 + Math.Log(kv.Value)) * idf;
            ref double total = ref CollectionsMarshal.GetValueRefOrAddDefault(termScores, kv.Key, out _);
            total += score;
        }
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

    private void IndexSourceDocumentsCore(string sourceKey, IReadOnlyList<WikiDocument> documents, Dictionary<string, float> docTerms)
    {
        var blockIds = new List<int>(documents.Count * 2);
        var validDocs = new List<WikiDocument>(documents.Count);

        foreach (WikiDocument doc in documents)
        {
            if (string.IsNullOrWhiteSpace(doc.Title)) continue;
            validDocs.Add(doc);
            int overviewBlockId = AddOverviewBlockCore(sourceKey, doc, docTerms);
            blockIds.Add(overviewBlockId);
            RegisterDocumentKeysCore(doc, overviewBlockId);

            for (int secIdx = 0; secIdx < doc.Sections.Count; secIdx++)
            {
                WikiSection sec = doc.Sections[secIdx];
                if (string.IsNullOrWhiteSpace(sec.Heading) && string.IsNullOrWhiteSpace(sec.Content)) continue;
                foreach (string chunk in SplitSectionChunks(sec.Content, MaxBlockChars))
                    blockIds.Add(AddSectionBlockCore(sourceKey, doc, sec.Heading, secIdx + 1, chunk, docTerms));
            }
        }

        _sourceBlocks[sourceKey] = blockIds;
        _sourceDocs[sourceKey] = validDocs;
        _documentCount += validDocs.Count;
    }

    private int AddOverviewBlockCore(string sourceKey, WikiDocument doc, Dictionary<string, float> terms)
    {
        terms.Clear();
        AddWeightedTerms(doc.Title, TitleWeight, terms);
        foreach (string cat in doc.Categories) AddWeightedTerms(cat, HeadingWeight, terms);
        AddWeightedTerms(doc.Overview, BodyWeight, terms);

        var textBuilder = new StringBuilder();
        if (doc.Infobox.Count > 0)
        {
            foreach (KeyValuePair<string, string> kv in doc.Infobox)
            {
                AddWeightedTerms(kv.Key, BodyWeight, terms);
                AddWeightedTerms(kv.Value, BodyWeight, terms);
                if (textBuilder.Length < 400)
                    textBuilder.Append(kv.Key).Append(": ").Append(kv.Value).Append("; ");
            }
        }
        if (!string.IsNullOrWhiteSpace(doc.Overview))
        {
            if (textBuilder.Length > 0) textBuilder.Append('\n');
            textBuilder.Append(doc.Overview.Trim());
        }

        if (_includeBilingualFields)
        {
            foreach (string alias in doc.Aliases) AddWeightedTerms(alias, AliasWeight, terms);
            if (!string.IsNullOrWhiteSpace(doc.ZhHints)) AddWeightedTerms(doc.ZhHints, ZhHintsWeight, terms);
        }

        return AppendBlockCore(sourceKey, doc, "Overview", 0, textBuilder.ToString().Trim(), terms);
    }

    private int AddSectionBlockCore(
        string sourceKey,
        WikiDocument doc,
        string heading,
        int sectionIndex,
        string content,
        Dictionary<string, float> terms)
    {
        terms.Clear();
        AddWeightedTerms(doc.Title, SectionTitleInheritanceWeight, terms);
        AddWeightedTerms(heading, HeadingWeight, terms);
        AddWeightedTerms(content, BodyWeight, terms);
        if (_includeBilingualFields)
        {
            foreach (string alias in doc.Aliases) AddWeightedTerms(alias, SectionAliasInheritanceWeight, terms);
        }

        return AppendBlockCore(sourceKey, doc, string.IsNullOrWhiteSpace(heading) ? "Section" : heading, sectionIndex, content, terms);
    }

    private int AppendBlockCore(
        string sourceKey,
        WikiDocument doc,
        string sectionHeading,
        int sectionIndex,
        string text,
        Dictionary<string, float> terms)
    {
        int blockId = _blocks.Count;
        _blocks.Add(new WikiBlock(blockId, sourceKey, doc, sectionHeading, sectionIndex, text));

        float len = 0f;
        foreach (KeyValuePair<string, float> kv in terms)
        {
            len += kv.Value;
            ref List<Posting>? list = ref CollectionsMarshal.GetValueRefOrAddDefault(_postings, kv.Key, out bool exists);
            if (!exists) list = new List<Posting>(4);
            list!.Add(new Posting(blockId, kv.Value));
        }

        _blockLengths.Add(len);
        _totalBlockLength += len;
        _activeBlockCount++;
        return blockId;
    }

    private int CountActivePostingsCore(List<Posting> postings)
    {
        int count = 0;
        foreach (Posting p in postings)
        {
            if (_blocks[p.BlockId] != null) count++;
        }
        return count;
    }

    private void RegisterDocumentKeysCore(WikiDocument doc, int overviewBlockId)
    {
        RegisterExactKeyCore(doc.Title, doc, overviewBlockId);
        RegisterPhraseTargetCore(doc.Title, doc);
        if (_includeBilingualFields)
        {
            foreach (string alias in doc.Aliases)
            {
                RegisterExactKeyCore(alias, doc, overviewBlockId);
                RegisterPhraseTargetCore(alias, doc);
            }
        }
    }

    private void RegisterPhraseTargetCore(string phrase, WikiDocument doc)
    {
        if (string.IsNullOrWhiteSpace(phrase)) return;
        bool isCjk = ContainsCjk(phrase);
        int minLen = isCjk ? 2 : 5;
        string trimmed = phrase.Trim();
        if (trimmed.Length < minLen || (!isCjk && StopWords.Contains(trimmed.ToLowerInvariant())))
            return;

        string foldedLower = (isCjk ? ChineseScript.Fold(trimmed) : trimmed).ToLowerInvariant();
        List<string> tokens = Tokenize(foldedLower);
        if (tokens.Count == 0) return;

        ref List<PhraseTarget>? list = ref CollectionsMarshal.GetValueRefOrAddDefault(_phrasesByFirstToken, tokens[0], out _);
        list ??= [];
        var target = new PhraseTarget(foldedLower, doc.Title, doc.IsModContent);
        if (!list.Contains(target))
            list.Add(target);
    }

    private void RegisterExactKeyCore(string raw, WikiDocument doc, int overviewBlockId)
    {
        string key = NormalizeExactKey(raw);
        if (key.Length == 0) return;
        if (doc.IsModContent && _docByExactKey.TryGetValue(key, out WikiDocument? existing) && !existing.IsModContent) return;
        _docByExactKey[key] = doc;
        _overviewBlockByExactKey[key] = overviewBlockId;
    }

    private bool RemoveSourceCore(string sourceKey)
    {
        if (!_sourceBlocks.Remove(sourceKey, out List<int>? oldBlocks))
            return false;

        foreach (int blockId in oldBlocks)
        {
            if (blockId < _blocks.Count && _blocks[blockId] != null)
            {
                _blocks[blockId] = null;
                _totalBlockLength = Math.Max(0, _totalBlockLength - _blockLengths[blockId]);
                _blockLengths[blockId] = 0f;
                _activeBlockCount--;
                _tombstoneCount++;
            }
        }

        if (_sourceDocs.Remove(sourceKey, out List<WikiDocument>? oldDocs))
        {
            _documentCount = Math.Max(0, _documentCount - oldDocs.Count);
            RebuildExactKeysCore();
        }

        return true;
    }

    private void RebuildExactKeysCore()
    {
        _docByExactKey.Clear();
        _overviewBlockByExactKey.Clear();
        _phrasesByFirstToken.Clear();
        foreach (WikiBlock block in _blocks.OfType<WikiBlock>().Where(b => b.SectionIndex == 0))
            RegisterDocumentKeysCore(block.Document, block.BlockId);
    }

    private void MaybeCompactCore()
    {
        if (_tombstoneCount == 0 || _blocks.Count < 128) return;
        if (_tombstoneCount * 4 < _blocks.Count) return;

        var survivingSources = new Dictionary<string, List<WikiDocument>>(_sourceDocs, StringComparer.OrdinalIgnoreCase);
        _blocks.Clear();
        _blockLengths.Clear();
        _postings.Clear();
        _sourceBlocks.Clear();
        _sourceDocs.Clear();
        _docByExactKey.Clear();
        _overviewBlockByExactKey.Clear();
        _phrasesByFirstToken.Clear();
        _activeBlockCount = 0;
        _tombstoneCount = 0;
        _documentCount = 0;
        _totalBlockLength = 0;

        var docTerms = new Dictionary<string, float>(256, StringComparer.Ordinal);
        foreach (KeyValuePair<string, List<WikiDocument>> kv in survivingSources)
            IndexSourceDocumentsCore(kv.Key, kv.Value, docTerms);
    }

    private static IEnumerable<string> SplitSectionChunks(string content, int maxChars)
    {
        string trimmed = (content ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            yield return string.Empty;
            yield break;
        }
        if (trimmed.Length <= maxChars)
        {
            yield return trimmed;
            yield break;
        }

        int start = 0;
        while (start < trimmed.Length)
        {
            int remaining = trimmed.Length - start;
            if (remaining <= maxChars)
            {
                yield return trimmed[start..].Trim();
                yield break;
            }

            int cut = trimmed.LastIndexOf('\n', start + maxChars, maxChars / 2);
            if (cut <= start) cut = trimmed.LastIndexOf(' ', start + maxChars, maxChars / 3);
            if (cut <= start) cut = start + maxChars;

            string slice = trimmed[start..cut].Trim();
            if (slice.Length > 0) yield return slice;
            start = cut;
            while (start < trimmed.Length && char.IsWhiteSpace(trimmed[start])) start++;
        }
    }

    private static bool ContainsWholePhrase(string lowerPaddedText, string lowerPhrase)
    {
        int idx = lowerPaddedText.IndexOf(lowerPhrase, StringComparison.Ordinal);
        bool isCjk = ContainsCjk(lowerPhrase);
        while (idx >= 0)
        {
            if (isCjk) return true;
            char before = idx > 0 ? lowerPaddedText[idx - 1] : ' ';
            int afterIdx = idx + lowerPhrase.Length;
            char after = afterIdx < lowerPaddedText.Length ? lowerPaddedText[afterIdx] : ' ';
            if (!IsWordChar(before) && !IsWordChar(after))
                return true;
            idx = lowerPaddedText.IndexOf(lowerPhrase, idx + 1, StringComparison.Ordinal);
        }
        return false;
    }

    private static string NormalizeExactKey(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string folded = ChineseScript.Fold(raw).ToLowerInvariant();
        var sb = new StringBuilder(folded.Length);
        foreach (char c in folded.Where(c => IsWordChar(c) || IsUnspacedScript(c)))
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
            if (IsWordChar(c))
                ConsumeWordToken(folded, ref i, emit);
            else if (IsUnspacedScript(c))
                ConsumeBigramTokens(folded, ref i, emit);
            else
                i++;
        }
    }

    private static void ConsumeWordToken(string folded, ref int i, Action<string> emit)
    {
        int start = i;
        while (i < folded.Length && IsWordChar(folded[i])) i++;
        int wordLen = i - start;
        if (wordLen < 2 && !char.IsDigit(folded[start])) return;
        string word = folded.Substring(start, wordLen).ToLowerInvariant();
        emit(word);
        if (wordLen >= 4 && word[^1] == 's' && word[^2] != 's')
            emit(word[..^1]);
        else if (wordLen >= 7 && word.EndsWith("ing", StringComparison.Ordinal))
            emit(word[..^3]);
    }

    private static void ConsumeBigramTokens(string folded, ref int i, Action<string> emit)
    {
        int start = i;
        while (i < folded.Length && IsUnspacedScript(folded[i])) i++;
        if (i - start == 1)
        {
            emit(folded.Substring(start, 1));
            return;
        }
        for (int j = start; j < i - 1; j++)
            emit(folded.Substring(j, 2));
    }

    private static bool IsWordChar(char c) =>
        char.IsAsciiLetterOrDigit(c) || (c > '\u007F' && char.IsLetter(c) && !IsUnspacedScript(c));

    /// <summary>漢字、假名與韓文以雙字切詞：前兩者沒有空格，韓文名詞後面會黏助詞。</summary>
    private static bool IsUnspacedScript(char c) =>
        IsCjk(c) || (c >= '\u3041' && c <= '\u30FF' && c != '\u30FB') || (c >= '\uAC00' && c <= '\uD7A3');

    private static bool IsCjk(char c) => c >= '\u4E00' && c <= '\u9FFF';
}
