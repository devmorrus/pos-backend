using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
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
}
