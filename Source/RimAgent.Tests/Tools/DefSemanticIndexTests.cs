using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using NUnit.Framework;
using RimAgent.Game;
using RimAgent.Tools;

namespace RimAgent.Tests;

[TestFixture]
public class DefSemanticIndexTests
{
    private FakeGameWorld _world;
    private string _cache;

    [SetUp]
    public void SetUp()
    {
        _world = new FakeGameWorld();
        _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Hediff, DefName = "PegLeg", Label = "木腿" });
        _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Thing, DefName = "Wall", Label = "墙" });
        _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Thing, DefName = "SimpleProstheticLeg", Label = "假腿" });
        _cache = Path.Combine(Path.GetTempPath(), "rimagent-semantic-" + Guid.NewGuid().ToString("N"));
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_cache)) Directory.Delete(_cache, recursive: true);
    }

    [Test]
    public async Task FirstMissBuildsTheCatalogInTheBackgroundAndLaterMissesGetCandidates()
    {
        var generator = new KeywordEmbeddings();
        var index = new DefSemanticIndex(() => generator, () => _cache);
        var tools = new DefLookupTools(_world, index);

        string first = await tools.LookupDefAsync("wooden peg", DefLookupKind.Thing);
        await index.Building;
        string second = await tools.LookupDefAsync("wooden peg", DefLookupKind.Thing);

        Assert.That(first, Does.StartWith("Error:").And.Not.Contain("Closest in meaning"), "the first miss must not wait for the catalog");
        Assert.That(second, Does.StartWith("Error:").And.Contain("Closest in meaning: PegLeg (木腿), hediff"));
    }

    [Test]
    public async Task CatalogIsEmbeddedOnceAndReadBackFromDiskInANewSession()
    {
        var generator = new KeywordEmbeddings();
        var index = new DefSemanticIndex(() => generator, () => _cache);
        var tools = new DefLookupTools(_world, index);
        await tools.LookupDefAsync("wooden peg");
        await index.Building;
        await tools.LookupDefAsync("stone barrier");
        Assert.That(generator.TextsEmbedded, Is.EqualTo(2 + 3), "two queries plus the three-def catalog once");

        var fresh = new KeywordEmbeddings();
        string text = await new DefLookupTools(_world, new DefSemanticIndex(() => fresh, () => _cache)).LookupDefAsync("stone barrier");

        Assert.That(fresh.TextsEmbedded, Is.EqualTo(1), "only the query; the catalog comes from the disk cache");
        Assert.That(text, Does.Contain("Closest in meaning: Wall (墙), thing"));
    }

    [Test]
    public async Task OnlyTheLatestCatalogStaysOnDisk()
    {
        var index = new DefSemanticIndex(() => new KeywordEmbeddings(), () => _cache);
        var tools = new DefLookupTools(_world, index);
        await tools.LookupDefAsync("wooden peg");
        await index.Building;

        _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Thing, DefName = "Door", Label = "门" });
        await tools.LookupDefAsync("wooden peg");
        await index.Building;

        Assert.That(Directory.GetFiles(_cache, "def-embeddings-*.bin"), Has.Length.EqualTo(1));
    }

    [Test]
    public async Task UnavailableEmbeddingServiceLeavesThePlainError()
    {
        var tools = new DefLookupTools(_world, new DefSemanticIndex(() => throw new InvalidOperationException("No embedding provider is configured"), () => _cache));

        string text = await tools.LookupDefAsync("wooden peg");

        Assert.That(text, Does.StartWith("Error:").And.Not.Contain("Closest in meaning"));
        Assert.That(await tools.LookupDefAsync("PegLeg"), Does.StartWith("木腿 (PegLeg), hediff"));
    }

    [Test]
    public async Task TimeoutIsAServiceFailureThatIsWarnedOnce()
    {
        var warnings = new List<string>();
        var tools = new DefLookupTools(_world, new DefSemanticIndex(() => new KeywordEmbeddings { Fail = new TaskCanceledException("timed out") }, () => _cache, warnings.Add));

        string text = await tools.LookupDefAsync("wooden peg");
        await tools.LookupDefAsync("wooden peg");

        Assert.That(text, Does.StartWith("Error:").And.Not.Contain("Closest in meaning"));
        Assert.That(warnings, Has.Count.EqualTo(1).And.Some.Contain("timed out"));
    }

    [Test]
    public async Task ZeroVectorRanksAsUnrelatedRatherThanLast()
    {
        var generator = new MappedEmbeddings(t => t switch { "zero" => [0f, 0f], "opposite" => [-1f, 0f], _ => [1f, 0f] });
        var index = new DefSemanticIndex(() => generator, () => _cache);
        string[] texts = ["zero", "opposite", "same"];
        await index.FindAsync("query", texts, 3, CancellationToken.None);
        await index.Building;

        IReadOnlyList<int> ranked = await index.FindAsync("query", texts, 3, CancellationToken.None);

        Assert.That(ranked, Is.EqualTo(new[] { 2, 0, 1 }));
    }

    [Test]
    public async Task EmptyVectorsGiveNoCandidatesWithoutWarning()
    {
        var warnings = new List<string>();
        var index = new DefSemanticIndex(() => new MappedEmbeddings(_ => []), () => _cache, warnings.Add);
        string[] texts = ["a", "b"];
        await index.FindAsync("query", texts, 2, CancellationToken.None);
        await index.Building;

        IReadOnlyList<int> ranked = await index.FindAsync("query", texts, 2, CancellationToken.None);

        Assert.That(ranked, Is.Empty);
        Assert.That(warnings, Is.Empty);
    }

    private sealed class MappedEmbeddings(Func<string, float[]> map) : IEmbeddingGenerator<string, Embedding<float>>
    {
        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions options = null, CancellationToken cancellationToken = default)
            => Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(values.Select(t => new Embedding<float>(map(t)) { ModelId = "fake" })));

        public object GetService(Type serviceType, object serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    /// <summary>含「peg、木腿」的文字指向第一維、含「wall、barrier、墙」的指向第二維，其他指向第三維。</summary>
    private sealed class KeywordEmbeddings : IEmbeddingGenerator<string, Embedding<float>>
    {
        public int TextsEmbedded { get; private set; }

        public Exception Fail { get; init; }

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions options = null, CancellationToken cancellationToken = default)
        {
            if (Fail != null) return Task.FromException<GeneratedEmbeddings<Embedding<float>>>(Fail);
            List<string> texts = [.. values];
            TextsEmbedded += texts.Count;
            return Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(texts.Select(t => new Embedding<float>(Vector(t)) { ModelId = "fake" })));
        }

        private static float[] Vector(string text)
        {
            if (text.Contains("peg", StringComparison.OrdinalIgnoreCase) || text.Contains("木腿", StringComparison.Ordinal)) return [1f, 0f, 0.1f];
            if (text.Contains("wall", StringComparison.OrdinalIgnoreCase) || text.Contains("barrier", StringComparison.Ordinal) || text.Contains('墙', StringComparison.Ordinal)) return [0f, 1f, 0.1f];
            return [0f, 0f, 1f];
        }

        public object GetService(Type serviceType, object serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
