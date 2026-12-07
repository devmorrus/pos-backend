using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MorrusPOS.Application.Features.Analytics;

namespace MorrusPOS.Api.Controllers;

[ApiController]
[Route("api/analytics")]
[Authorize(Roles = "Owner,Admin")]
public class AnalyticsController : ControllerBase
{
    private readonly IAnalyticsService _analytics;

    public AnalyticsController(IAnalyticsService analytics) => _analytics = analytics;

    [HttpGet("summary")]
    public async Task<ActionResult<AnalyticsSummaryDto>> GetSummary(
        [FromQuery] AnalyticsFilters filters, CancellationToken ct = default)
    {
        return Ok(await _analytics.GetSummaryAsync(filters, ct));
    }

    [HttpPost("analysis")]
    [RequestSizeLimit(4096)]
    [EnableRateLimiting("analytics-ai")]
    public async Task<ActionResult<AiAnalysisDto>> Analyze(
        [FromBody] AnalyticsFilters filters, [FromServices] IAiAnalysisService ai, CancellationToken ct = default)
    {
        Response.Headers.CacheControl = "no-store";
        try { return Ok(await ai.AnalyzeAsync(filters, ct)); }
        catch (AiAnalysisException ex)
        {
            var (status, message) = ex.Failure switch
            {
                AiAnalysisFailure.Timeout => (504, "Provider AI melewati batas waktu. Coba lagi nanti."),
                AiAnalysisFailure.RateLimited => (429, "Batas permintaan provider AI tercapai. Coba lagi nanti."),
                AiAnalysisFailure.InvalidResponse => (502, "Hasil provider AI tidak valid; analisis tidak ditampilkan."),
                AiAnalysisFailure.InputTooLarge => (422, "Data analisis terlalu besar. Pilih satu outlet atau periode lebih pendek."),
                _ => (503, "Layanan analisis AI belum tersedia atau belum dikonfigurasi.")
            };
            return StatusCode(status, new { code = "AI_" + ex.Failure.ToString().ToUpperInvariant(), error = message });
        }
    }
}
