namespace MorrusPOS.Application.Features.Analytics;

public record AiEvidenceDto(string Path, decimal Value);
public record AiInsightDto(string Text, IReadOnlyList<AiEvidenceDto> Evidence);
public record AiRecommendationDto(string Action, string Reason, IReadOnlyList<AiEvidenceDto> Evidence);
public record AiAnalysisDto(
    string Status,
    DateTime GeneratedAt,
    string? Model,
    AnalyticsSummaryDto Analytics,
    AiInsightDto Summary,
    IReadOnlyList<AiInsightDto> Highlights,
    IReadOnlyList<AiRecommendationDto> Recommendations);

public enum AiAnalysisFailure { Unavailable, Timeout, RateLimited, InvalidResponse, InputTooLarge }

public class AiAnalysisException(AiAnalysisFailure failure) : Exception("Analisis AI tidak dapat diselesaikan.")
{
    public AiAnalysisFailure Failure { get; } = failure;
}

public interface IAiAnalysisService
{
    Task<AiAnalysisDto> AnalyzeAsync(AnalyticsFilters filters, CancellationToken ct = default);
}
