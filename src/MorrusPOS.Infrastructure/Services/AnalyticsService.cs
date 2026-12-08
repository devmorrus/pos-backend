using Microsoft.EntityFrameworkCore;
using MorrusPOS.Application.Common.Interfaces;
using MorrusPOS.Application.Features.Analytics;
using MorrusPOS.Infrastructure.Persistence;

namespace MorrusPOS.Infrastructure.Services;

public class AnalyticsService : IAnalyticsService
{
    private readonly AppDbContext _db;
    private readonly ICurrentUserService _user;

    public AnalyticsService(AppDbContext db, ICurrentUserService user)
    {
        _db = db;
        _user = user;
    }

    public async Task<AnalyticsSummaryDto> GetSummaryAsync(AnalyticsFilters filters, CancellationToken ct = default)
    {
        if (!_user.IsAuthenticated || _user.Role is not ("Owner" or "Admin")
            || !_user.BusinessId.HasValue || _user.BusinessId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("Analitik hanya tersedia untuk Owner/Admin dengan konteks bisnis.");
        }

        var businessId = _user.BusinessId.Value;
        if (_db.CurrentBusinessId.HasValue && _db.CurrentBusinessId != businessId)
        {
            throw new UnauthorizedAccessException("Konteks bisnis tidak sesuai.");
        }

        if (!filters.StartDate.HasValue || !filters.EndDate.HasValue)
        {
            throw new InvalidOperationException("Tanggal mulai dan akhir wajib diisi.");
        }

        var start = DateTime.SpecifyKind(filters.StartDate.Value.Date, DateTimeKind.Utc);
        var end = DateTime.SpecifyKind(filters.EndDate.Value.Date, DateTimeKind.Utc);
        var days = (end - start).Days + 1;
        if (days < 1 || days > 366 || start.Ticks < TimeSpan.FromDays(days).Ticks || end == DateTime.MaxValue.Date)
        {
            throw new InvalidOperationException("Periode harus berurutan, maksimal 366 hari, dan memiliki periode pembanding yang valid.");
        }

        if (filters.OutletId.HasValue && !await _db.Outlets.AsNoTracking()
                .AnyAsync(outlet => outlet.Id == filters.OutletId.Value && outlet.BusinessId == businessId, ct))
        {
            // Do not disclose whether an outlet exists in another business.
            throw new InvalidOperationException("Outlet tidak ditemukan dalam bisnis Anda.");
        }

        var previousStart = start.AddDays(-days);
        var previousEnd = start.AddDays(-1);
        // shortcut: aggregate at most two 366-day periods in memory; move grouping to SQL if measured tenant volume requires it.
        var current = BuildPeriod(await SalesPeriodLoader.LoadAsync(_db, filters.OutletId,
            start, end.AddDays(1).AddTicks(-1), ct, businessId), start, end);
        var previous = BuildPeriod(await SalesPeriodLoader.LoadAsync(_db, filters.OutletId,
            previousStart, start.AddTicks(-1), ct, businessId), previousStart, previousEnd);

        return new AnalyticsSummaryDto(filters.OutletId, "IDR", "UTC", current, previous,
            new AnalyticsComparisonDto(
                Change(current.Metrics.NetRevenue, previous.Metrics.NetRevenue),
                Change(current.Metrics.TransactionCount, previous.Metrics.TransactionCount),
                Change(current.Metrics.CostOfGoodsSold, previous.Metrics.CostOfGoodsSold),
                Change(current.Metrics.GrossProfit, previous.Metrics.GrossProfit),
                current.Metrics.GrossMarginPercentage - previous.Metrics.GrossMarginPercentage),
            new[]
            {
                new AnalyticsNoticeDto("GOODS_REVENUE_BASIS", "Pendapatan bersih = subtotal - seluruh diskon - refund barang pada tanggal retur; tidak termasuk pajak/service charge. HPP memakai snapshot UnitCost. Laba kotor bukan laba bersih setelah biaya operasional."),
                new AnalyticsNoticeDto("PROPORTIONAL_DISCOUNT_ALLOCATION", "Diskon promo/voucher dialokasikan proporsional terhadap LineTotal; atribusi produk/kategori merupakan aproksimasi, bukan snapshot diskon per item."),
                new AnalyticsNoticeDto("EXCHANGES_EXCLUDED", "Exchange tidak mengurangi omzet/HPP karena produk pengganti belum dicatat."),
                new AnalyticsNoticeDto("REFUND_FEES_UNAVAILABLE", "Pajak/service charge adalah total transaksi penjualan asal pada periode ini; pengembaliannya tidak tersedia dalam data retur."),
                new AnalyticsNoticeDto("UNDEFINED_PERCENTAGES", "Margin/kontribusi tidak tersedia jika pendapatan bersih nol atau negatif. Persentase perubahan tidak tersedia jika pembanding nol atau negatif; gunakan selisih absolut."),
                new AnalyticsNoticeDto("PERIOD_AND_RANKING_BASIS", "Tanggal berdasarkan UTC; pembanding adalah periode tepat sebelumnya dengan jumlah hari sama. Top produk maksimal 5 berdasarkan qty bersih; kategori/outlet mencakup seluruh aktivitas penjualan/refund, bukan outlet tanpa aktivitas."),
                new AnalyticsNoticeDto("NET_ORDER_VALUE_BASIS", "Jumlah transaksi menghitung penjualan completed/refunded pada periode asal, tidak menghitung retur sebagai transaksi baru. Nilai rata-rata pesanan menggunakan pendapatan bersih periode dibagi jumlah transaksi; refund penjualan lama dapat memengaruhinya.")
            });
    }

    private static AnalyticsPeriodDto BuildPeriod(SalesPeriodSnapshot snapshot, DateTime start, DateTime end)
    {
        var lines = snapshot.NetLines.ToList();
        var revenue = snapshot.NetRevenue;
        var metrics = new AnalyticsMetricsDto(snapshot.GrossRevenue, snapshot.TotalDiscount, snapshot.TotalRefund,
            revenue, snapshot.Transactions.Count, lines.Sum(line => line.Qty), snapshot.CostOfGoodsSold,
            snapshot.GrossProfit, Percentage(snapshot.GrossProfit, revenue),
            snapshot.Transactions.Count > 0 ? revenue / snapshot.Transactions.Count : null,
            snapshot.TotalTax, snapshot.TotalServiceCharge);

        var products = lines.GroupBy(line => new { line.ProductId, line.ProductName, line.Sku })
            .Select(group => new AnalyticsProductDto(group.Key.ProductId, group.Key.ProductName, group.Key.Sku,
                group.Sum(line => line.Qty), group.Sum(line => line.Revenue), group.Sum(line => line.Cost),
                group.Sum(line => line.Revenue - line.Cost)))
            .OrderByDescending(product => product.NetQty).ThenBy(product => product.ProductId).Take(5).ToList();
        var categories = lines.GroupBy(line => new { line.CategoryId, line.CategoryName })
            .Select(group => new AnalyticsCategoryDto(group.Key.CategoryId, group.Key.CategoryName,
                group.Sum(line => line.Qty), group.Sum(line => line.Revenue), group.Sum(line => line.Cost),
                group.Sum(line => line.Revenue - line.Cost), Percentage(group.Sum(line => line.Revenue), revenue)))
            .OrderByDescending(category => category.NetRevenue).ThenBy(category => category.CategoryId).ToList();

        var headersByOutlet = snapshot.Transactions.GroupBy(transaction => transaction.OutletId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var linesByOutlet = lines.GroupBy(line => line.OutletId).ToDictionary(group => group.Key, group => group.ToList());
        var refundsByOutlet = snapshot.RefundLines.GroupBy(line => line.OutletId)
            .ToDictionary(group => group.Key, group => group.Sum(line => line.Revenue));
        var outlets = headersByOutlet.Keys.Union(linesByOutlet.Keys).Select(outletId =>
        {
            var headers = headersByOutlet.GetValueOrDefault(outletId) ?? new List<SalesTransactionLine>();
            var outletLines = linesByOutlet.GetValueOrDefault(outletId) ?? new List<SalesLine>();
            var net = headers.Sum(transaction => transaction.Subtotal - transaction.DiscountTotal)
                + refundsByOutlet.GetValueOrDefault(outletId);
            var cost = outletLines.Sum(line => line.Cost);
            return new AnalyticsOutletDto(outletId, headers.FirstOrDefault()?.OutletName ?? outletLines[0].OutletName,
                headers.Count, net, cost, net - cost, Percentage(net - cost, net));
        }).OrderByDescending(outlet => outlet.NetRevenue).ThenBy(outlet => outlet.OutletId).ToList();

        var notices = new List<AnalyticsNoticeDto>();
        if (snapshot.Transactions.Count == 0)
        {
            notices.Add(snapshot.RefundLines.Count == 0
                ? new("NO_ACTIVITY", "Tidak ada penjualan atau refund pada periode ini.")
                : new("REFUND_ONLY", "Periode hanya berisi refund penjualan sebelumnya; nilai negatif bukan penjualan baru."));
        }
        if (revenue <= 0)
            notices.Add(new("NON_POSITIVE_REVENUE", "Pendapatan bersih nol/negatif; jangan menafsirkan margin atau kontribusi sebagai persentase normal."));
        if (Math.Abs(lines.Sum(line => line.Revenue) - revenue) > 0.01m)
            notices.Add(new("ITEM_RECONCILIATION_GAP", "Total pendapatan rincian item tidak cocok dengan header transaksi; periksa kelengkapan data sebelum menyimpulkan performa produk/kategori."));
        if (end >= DateTime.UtcNow.Date)
            notices.Add(new("INCOMPLETE_PERIOD", "Periode mencakup hari berjalan atau tanggal mendatang; data belum final."));

        return new AnalyticsPeriodDto(start, end, metrics, products, categories, outlets, notices);
    }

    private static decimal? Percentage(decimal amount, decimal basis) => basis > 0 ? amount / basis * 100 : null;

    private static AnalyticsMetricChangeDto Change(decimal current, decimal previous) =>
        new(current - previous, previous > 0 ? (current - previous) / previous * 100 : null);
}
