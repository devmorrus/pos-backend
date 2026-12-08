using Microsoft.EntityFrameworkCore;
using MorrusPOS.Domain.Entities;
using MorrusPOS.Infrastructure.Persistence;

namespace MorrusPOS.Infrastructure.Services;

internal sealed record SalesLine(
    Guid TransactionId,
    Guid OutletId,
    string OutletName,
    string Channel,
    DateTime OccurredAt,
    Guid ProductId,
    string ProductName,
    string Sku,
    Guid CategoryId,
    string CategoryName,
    decimal Qty,
    decimal Revenue,
    decimal Cost);

internal sealed record SalesTransactionLine(
    Guid Id,
    Guid OutletId,
    string OutletName,
    string Channel,
    DateTime OccurredAt,
    decimal Subtotal,
    decimal DiscountTotal,
    decimal TaxTotal,
    decimal ServiceChargeTotal,
    IReadOnlyList<SalesLine> Items);

internal sealed class SalesPeriodSnapshot
{
    public SalesPeriodSnapshot(
        IReadOnlyList<SalesTransactionLine> transactions,
        IReadOnlyList<SalesLine> refundLines)
    {
        Transactions = transactions;
        RefundLines = refundLines;
    }

    public IReadOnlyList<SalesTransactionLine> Transactions { get; }
    public IReadOnlyList<SalesLine> RefundLines { get; }

    public IEnumerable<SalesLine> NetLines => Transactions.SelectMany(transaction => transaction.Items).Concat(RefundLines);

    public decimal GrossRevenue => Transactions.Sum(transaction => transaction.Subtotal);
    public decimal TotalDiscount => Transactions.Sum(transaction => transaction.DiscountTotal);
    // Return records have no tax/service-charge amounts, so these remain original-sale totals.
    public decimal TotalTax => Transactions.Sum(transaction => transaction.TaxTotal);
    public decimal TotalServiceCharge => Transactions.Sum(transaction => transaction.ServiceChargeTotal);
    public decimal TotalRefund => -RefundLines.Sum(line => line.Revenue);
    public decimal NetRevenue => Transactions.Sum(transaction => transaction.Subtotal - transaction.DiscountTotal) + RefundLines.Sum(line => line.Revenue);
    public decimal CostOfGoodsSold => Transactions.Sum(transaction => transaction.Items.Sum(item => item.Cost)) + RefundLines.Sum(line => line.Cost);
    public decimal GrossProfit => NetRevenue - CostOfGoodsSold;
}

internal static class SalesPeriodLoader
{
    private sealed record ItemRow(
        Guid TransactionId,
        Guid ProductId,
        string ProductName,
        string Sku,
        Guid CategoryId,
        string CategoryName,
        decimal Qty,
        decimal UnitCost,
        decimal DiscountAmount,
        decimal LineTotal);

    public static async Task<SalesPeriodSnapshot> LoadAsync(
        AppDbContext dbContext,
        Guid? outletId,
        DateTime startUtc,
        DateTime endUtc,
        CancellationToken ct = default,
        Guid? businessId = null)
    {
        var transactionQuery = dbContext.Transactions
            .AsNoTracking()
            .Where(transaction =>
                (transaction.Status == TransactionStatus.Completed || transaction.Status == TransactionStatus.Refunded)
                && transaction.CreatedAt >= startUtc
                && transaction.CreatedAt <= endUtc);

        if (outletId.HasValue)
        {
            transactionQuery = transactionQuery.Where(transaction => transaction.OutletId == outletId.Value);
        }

        if (businessId.HasValue)
        {
            transactionQuery = transactionQuery.Where(transaction => transaction.Outlet.BusinessId == businessId.Value);
        }

        var transactionHeaders = await transactionQuery
            .Select(transaction => new
            {
                transaction.Id,
                transaction.OutletId,
                OutletName = transaction.Outlet.Name,
                transaction.Channel,
                transaction.CreatedAt,
                transaction.Subtotal,
                transaction.DiscountTotal,
                transaction.TaxTotal,
                transaction.ServiceChargeTotal
            })
            .ToListAsync(ct);

        // shortcut: exchange returns are ignored because the system does not record the replacement item;
        // deducting them would fabricate a return value. Revisit when exchange is modeled as return + new sale.
        var refundQuery = dbContext.Returns
            .AsNoTracking()
            .Where(returnRow =>
                returnRow.RefundMethod == "refund"
                && returnRow.CreatedAt >= startUtc
                && returnRow.CreatedAt <= endUtc
                && (returnRow.Transaction.Status == TransactionStatus.Completed || returnRow.Transaction.Status == TransactionStatus.Refunded));

        if (outletId.HasValue)
        {
            refundQuery = refundQuery.Where(returnRow => returnRow.Transaction.OutletId == outletId.Value);
        }

        if (businessId.HasValue)
        {
            refundQuery = refundQuery.Where(returnRow => returnRow.Transaction.Outlet.BusinessId == businessId.Value);
        }

        var refundRows = await refundQuery
            .Select(returnRow => new
            {
                returnRow.TransactionId,
                returnRow.Qty,
                returnRow.CreatedAt,
                OutletId = returnRow.Transaction.OutletId,
                OutletName = returnRow.Transaction.Outlet.Name,
                Channel = returnRow.Transaction.Channel,
                TransactionDiscountTotal = returnRow.Transaction.DiscountTotal,
                ItemQty = returnRow.TransactionItem.Qty,
                ItemLineTotal = returnRow.TransactionItem.LineTotal,
                ItemUnitCost = returnRow.TransactionItem.UnitCost,
                ProductId = returnRow.TransactionItem.ProductId,
                ProductName = returnRow.TransactionItem.Product.Name,
                Sku = returnRow.TransactionItem.Product.Sku,
                CategoryId = returnRow.TransactionItem.Product.CategoryId,
                CategoryName = returnRow.TransactionItem.Product.Category != null
                    ? returnRow.TransactionItem.Product.Category.Name
                    : "Tanpa Kategori"
            })
            .ToListAsync(ct);

        var transactionIds = transactionHeaders.Select(transaction => transaction.Id)
            .Concat(refundRows.Select(returnRow => returnRow.TransactionId))
            .Distinct()
            .ToList();

        var itemRows = new List<ItemRow>();
        if (transactionIds.Count > 0)
        {
            var rawItemRows = await dbContext.TransactionItems
                .AsNoTracking()
                .Where(item => transactionIds.Contains(item.TransactionId))
                .Select(item => new
                {
                    item.TransactionId,
                    item.ProductId,
                    ProductName = item.Product.Name,
                    Sku = item.Product.Sku,
                    CategoryId = item.Product.CategoryId,
                    CategoryName = item.Product.Category != null ? item.Product.Category.Name : "Tanpa Kategori",
                    item.Qty,
                    item.UnitCost,
                    item.DiscountAmount,
                    item.LineTotal
                })
                .ToListAsync(ct);

            itemRows = rawItemRows
                .Select(item => new ItemRow(
                    item.TransactionId,
                    item.ProductId,
                    item.ProductName,
                    item.Sku,
                    item.CategoryId,
                    item.CategoryName,
                    item.Qty,
                    item.UnitCost,
                    item.DiscountAmount,
                    item.LineTotal))
                .ToList();
        }

        var itemsByTransaction = itemRows
            .GroupBy(item => item.TransactionId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var transactions = new List<SalesTransactionLine>(transactionHeaders.Count);
        foreach (var header in transactionHeaders)
        {
            var items = itemsByTransaction.GetValueOrDefault(header.Id) ?? new List<ItemRow>();
            var totalLineTotal = items.Sum(item => item.LineTotal);
            // shortcut: promo/voucher discounts are allocated proportionally because pricing lines are not
            // persisted per item. Replace with an exact per-item discount snapshot if attribution must be exact.
            var unallocatedDiscount = header.DiscountTotal - items.Sum(item => item.DiscountAmount);

            var lines = items.Select(item =>
            {
                var revenue = AllocateLineRevenue(item.LineTotal, unallocatedDiscount, totalLineTotal);
                return new SalesLine(
                    header.Id,
                    header.OutletId,
                    header.OutletName,
                    header.Channel,
                    header.CreatedAt,
                    item.ProductId,
                    item.ProductName,
                    item.Sku,
                    item.CategoryId,
                    item.CategoryName,
                    item.Qty,
                    revenue,
                    item.Qty * item.UnitCost);
            }).ToList();

            transactions.Add(new SalesTransactionLine(
                header.Id,
                header.OutletId,
                header.OutletName,
                header.Channel,
                header.CreatedAt,
                header.Subtotal,
                header.DiscountTotal,
                header.TaxTotal,
                header.ServiceChargeTotal,
                lines));
        }

        var refundLines = new List<SalesLine>(refundRows.Count);
        foreach (var refund in refundRows)
        {
            var transactionItems = itemsByTransaction.GetValueOrDefault(refund.TransactionId) ?? new List<ItemRow>();
            var totalLineTotal = transactionItems.Sum(item => item.LineTotal);
            var unallocatedDiscount = refund.TransactionDiscountTotal - transactionItems.Sum(item => item.DiscountAmount);
            var netItemRevenue = AllocateLineRevenue(refund.ItemLineTotal, unallocatedDiscount, totalLineTotal);
            var netUnitRevenue = refund.ItemQty != 0 ? netItemRevenue / refund.ItemQty : 0;

            refundLines.Add(new SalesLine(
                refund.TransactionId,
                refund.OutletId,
                refund.OutletName,
                refund.Channel,
                refund.CreatedAt,
                refund.ProductId,
                refund.ProductName,
                refund.Sku,
                refund.CategoryId,
                refund.CategoryName,
                -refund.Qty,
                -(netUnitRevenue * refund.Qty),
                -(refund.ItemUnitCost * refund.Qty)));
        }

        return new SalesPeriodSnapshot(transactions, refundLines);
    }

    private static decimal AllocateLineRevenue(decimal lineTotal, decimal unallocatedDiscount, decimal totalLineTotal)
    {
        if (unallocatedDiscount == 0 || totalLineTotal <= 0)
        {
            return lineTotal;
        }

        return lineTotal - (unallocatedDiscount * (lineTotal / totalLineTotal));
    }
}
