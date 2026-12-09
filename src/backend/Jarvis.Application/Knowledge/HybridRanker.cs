namespace Jarvis.Application.Knowledge;

public sealed record RankedCandidate(
    Guid ChunkId,
    Guid DocumentId,
    string DocumentTitle,
    string SourceKind,
    string? SourceRef,
    string? HeadingPath,
    int ChunkIndex,
    string Content,
    IReadOnlyList<string> Tags,
    double RawScore);

public sealed record FusedSearchHit(
    Guid DocumentId,
    Guid ChunkId,
    string DocumentTitle,
    string SourceKind,
    string? SourceRef,
    string? HeadingPath,
    int ChunkIndex,
    string Content,
    double Score,
    double? FtsScore,
    double? VectorScore,
    IReadOnlyList<string> Tags);

public sealed record HybridFusionResult(
    string SearchMode,
    IReadOnlyList<FusedSearchHit> Hits);

public static class HybridRanker
{
    public const int RrfK = 60;
    public const double FtsWeight = 1.0;
    public const double VectorWeight = 1.2;

    public static HybridFusionResult Fuse(
        IReadOnlyList<RankedCandidate> ftsCandidates,
        IReadOnlyList<RankedCandidate> vectorCandidates,
        int topK)
    {
        topK = Math.Clamp(topK, 1, 50);

        var hasFts = ftsCandidates.Count > 0;
        var hasVector = vectorCandidates.Count > 0;
        var mode = (hasFts, hasVector) switch
        {
            (true, true) => "hybrid",
            (false, true) => "vector",
            _ => "fts"
        };

        if (!hasFts && !hasVector)
        {
            return new HybridFusionResult(mode, []);
        }

        var merged = new Dictionary<Guid, MutableEntry>();

        for (var i = 0; i < ftsCandidates.Count; i++)
        {
            var c = ftsCandidates[i];
            var rrf = FtsWeight / (RrfK + i + 1);
            if (!merged.TryGetValue(c.ChunkId, out var entry))
            {
                entry = new MutableEntry(c);
                merged[c.ChunkId] = entry;
            }

            entry.Score += rrf;
            entry.FtsScore = c.RawScore;
        }

        for (var i = 0; i < vectorCandidates.Count; i++)
        {
            var c = vectorCandidates[i];
            var rrf = VectorWeight / (RrfK + i + 1);
            if (!merged.TryGetValue(c.ChunkId, out var entry))
            {
                entry = new MutableEntry(c);
                merged[c.ChunkId] = entry;
            }

            entry.Score += rrf;
            entry.VectorScore = c.RawScore;
        }

        var hits = merged.Values
            .OrderByDescending(e => e.Score)
            .ThenByDescending(e => e.VectorScore ?? double.MinValue)
            .ThenByDescending(e => e.FtsScore ?? double.MinValue)
            .Take(topK)
            .Select(e => new FusedSearchHit(
                e.Candidate.DocumentId,
                e.Candidate.ChunkId,
                e.Candidate.DocumentTitle,
                e.Candidate.SourceKind,
                e.Candidate.SourceRef,
                e.Candidate.HeadingPath,
                e.Candidate.ChunkIndex,
                e.Candidate.Content,
                Math.Round(e.Score, 6),
                e.FtsScore.HasValue ? Math.Round(e.FtsScore.Value, 4) : null,
                e.VectorScore.HasValue ? Math.Round(e.VectorScore.Value, 4) : null,
                e.Candidate.Tags))
            .ToArray();

        return new HybridFusionResult(mode, hits);
    }

    private sealed class MutableEntry(RankedCandidate candidate)
    {
        public RankedCandidate Candidate { get; } = candidate;
        public double Score { get; set; }
        public double? FtsScore { get; set; }
        public double? VectorScore { get; set; }
    }
}
