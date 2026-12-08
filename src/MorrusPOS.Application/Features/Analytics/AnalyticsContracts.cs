namespace MorrusPOS.Application.Features.Analytics;

public record AnalyticsFilters(DateTime? StartDate, DateTime? EndDate, Guid? OutletId);

public record AnalyticsNoticeDto(string Code, string Message);

public record AnalyticsMetricsDto(
    decimal GrossRevenue,
    decimal TotalDiscount,
    decimal TotalRefund,
    decimal NetRevenue,
    int TransactionCount,
    decimal NetQty,
    decimal CostOfGoodsSold,
    decimal GrossProfit,
    decimal? GrossMarginPercentage,
    decimal? AverageOrderValue,
    decimal TotalTax,
    decimal TotalServiceCharge);

public record AnalyticsProductDto(
    Guid ProductId, string ProductName, string Sku,
    decimal NetQty, decimal NetRevenue, decimal CostOfGoodsSold, decimal GrossProfit);

public record AnalyticsCategoryDto(
    Guid CategoryId, string CategoryName,
    decimal NetQty, decimal NetRevenue, decimal CostOfGoodsSold, decimal GrossProfit,
    decimal? ContributionPercentage);

public record AnalyticsOutletDto(
    Guid OutletId, string OutletName, int TransactionCount,
    decimal NetRevenue, decimal CostOfGoodsSold, decimal GrossProfit, decimal? GrossMarginPercentage);

public record AnalyticsPeriodDto(
    DateTime StartDate,
    DateTime EndDate,
    AnalyticsMetricsDto Metrics,
    IReadOnlyList<AnalyticsProductDto> TopProducts,
    IReadOnlyList<AnalyticsCategoryDto> Categories,
    IReadOnlyList<AnalyticsOutletDto> Outlets,
    IReadOnlyList<AnalyticsNoticeDto> Notices);

public record AnalyticsMetricChangeDto(decimal Difference, decimal? PercentageChange);

public record AnalyticsComparisonDto(
    AnalyticsMetricChangeDto NetRevenue,
    AnalyticsMetricChangeDto TransactionCount,
    AnalyticsMetricChangeDto CostOfGoodsSold,
    AnalyticsMetricChangeDto GrossProfit,
    decimal? GrossMarginPercentagePointChange);

public record AnalyticsSummaryDto(
    Guid? OutletId,
    string Currency,
    string TimeZone,
    AnalyticsPeriodDto Current,
    AnalyticsPeriodDto Previous,
    AnalyticsComparisonDto Comparison,
    IReadOnlyList<AnalyticsNoticeDto> DataLimitations);

public interface IAnalyticsService
{
    Task<AnalyticsSummaryDto> GetSummaryAsync(AnalyticsFilters filters, CancellationToken ct = default);
}
