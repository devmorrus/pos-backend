\set ON_ERROR_STOP on
-- Local analytics fixture only. No checkout, supplier, or accounting posting is simulated.
BEGIN;
SET LOCAL TIME ZONE 'UTC';
SET LOCAL lock_timeout = '5s';
SELECT pg_advisory_xact_lock(612082026);

DO $$
BEGIN
    IF current_database() <> 'morruspos_feat_ai' OR inet_server_addr() NOT IN ('127.0.0.1'::inet, '::1'::inet) THEN
        RAISE EXCEPTION 'Seed hanya boleh dijalankan pada database lokal morruspos_feat_ai';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM outlets WHERE "Id" = '8bba5427-017e-40fb-886f-5e4c6c9a3809'
                   AND "BusinessId" = '11111111-2222-3333-4444-555555555555')
       OR NOT EXISTS (SELECT 1 FROM users WHERE "Id" = 'a4f78de1-8a9d-4e96-857e-399fa5b5f25a'
                      AND "BusinessId" = '11111111-2222-3333-4444-555555555555') THEN
        RAISE EXCEPTION 'Business/outlet/owner development tidak sesuai';
    END IF;
    IF EXISTS (SELECT 1 FROM transactions WHERE "TransactionNumber" LIKE 'DEMO-AI-%')
       OR EXISTS (SELECT 1 FROM products WHERE "Sku" LIKE 'DEMO-AI-%')
       OR EXISTS (SELECT 1 FROM outlets WHERE "Code" = 'DEMO-AI-02') THEN
        RAISE EXCEPTION 'Data DEMO-AI sudah ada; dihentikan agar tidak menggandakan data';
    END IF;
END $$;

CREATE TEMP TABLE demo_config ON COMMIT DROP AS
SELECT (CURRENT_DATE - INTERVAL '3 months')::date AS start_date, CURRENT_DATE - 1 AS end_date;

CREATE TEMP TABLE demo_outlets (id uuid, n int) ON COMMIT DROP;
INSERT INTO demo_outlets VALUES ('8bba5427-017e-40fb-886f-5e4c6c9a3809', 1), (gen_random_uuid(), 2);
INSERT INTO outlets ("Id", "BusinessId", "Code", "Name", "IsActive", "CreatedAt", "UpdatedAt")
SELECT id, '11111111-2222-3333-4444-555555555555', 'DEMO-AI-02', '[DEMO] Outlet Cabang', true,
       c.start_date, c.start_date FROM demo_outlets CROSS JOIN demo_config c WHERE n = 2;

CREATE TEMP TABLE demo_categories (id uuid, n int, name text) ON COMMIT DROP;
INSERT INTO demo_categories VALUES
    (gen_random_uuid(), 1, '[DEMO] Makanan'),
    (gen_random_uuid(), 2, '[DEMO] Minuman'),
    (gen_random_uuid(), 3, '[DEMO] Camilan');
INSERT INTO categories ("Id", "BusinessId", "Name", "CreatedAt", "UpdatedAt")
SELECT id, '11111111-2222-3333-4444-555555555555', name, c.start_date, c.start_date
FROM demo_categories CROSS JOIN demo_config c;

CREATE TEMP TABLE demo_products (id uuid, n int, category int, name text, price numeric, cost numeric) ON COMMIT DROP;
INSERT INTO demo_products VALUES
    (gen_random_uuid(), 1, 1, '[DEMO] Nasi Goreng', 25000, 11000),
    (gen_random_uuid(), 2, 1, '[DEMO] Ayam Geprek', 28000, 14000),
    (gen_random_uuid(), 3, 2, '[DEMO] Es Teh', 7000, 1800),
    (gen_random_uuid(), 4, 2, '[DEMO] Kopi Susu', 18000, 6500),
    (gen_random_uuid(), 5, 3, '[DEMO] Kentang Goreng', 15000, 6000),
    (gen_random_uuid(), 6, 3, '[DEMO] Roti Bakar', 17000, 7000);
INSERT INTO products ("Id", "BusinessId", "CategoryId", "Sku", "Name", "BasePrice", "CostPrice",
                      "Unit", "IsConsignment", "HasVariants", "IsRawMaterial", "IsActive", "CreatedAt", "UpdatedAt")
SELECT p.id, '11111111-2222-3333-4444-555555555555', cat.id, 'DEMO-AI-00' || p.n,
       p.name, p.price, p.cost, 'porsi', false, false, false, true, c.start_date, c.start_date
FROM demo_products p JOIN demo_categories cat ON cat.n = p.category CROSS JOIN demo_config c;

-- Deterministic daily variation: weekends busier, main outlet grows, branch slows later.
CREATE TEMP TABLE demo_sales ON COMMIT DROP AS
SELECT gen_random_uuid() AS id, o.id AS outlet_id, o.n AS outlet_n, d::date AS day,
       (d::date - c.start_date) AS day_index, seq,
       d + INTERVAL '3 hours' + seq * INTERVAL '17 minutes' AS created_at
FROM demo_config c
CROSS JOIN generate_series(c.start_date::timestamp, c.end_date::timestamp, INTERVAL '1 day') d
CROSS JOIN demo_outlets o
CROSS JOIN LATERAL generate_series(1,
    7 + ((d::date - c.start_date) % 4)
    + CASE WHEN extract(isodow FROM d) IN (6, 7) THEN 5 ELSE 0 END
    + CASE WHEN o.n = 1 THEN (d::date - c.start_date) / 20
           ELSE 3 - (d::date - c.start_date) / 30 END) seq;

INSERT INTO transactions ("Id", "OutletId", "UserId", "TransactionNumber", "Channel", "Status",
                          "CustomerType", "Subtotal", "DiscountTotal", "ManualDiscountTotal", "PromoDiscountTotal",
                          "VoucherDiscountTotal", "ServiceChargeTotal", "TaxTotal", "GrandTotal", "AmountPaid", "DueAmount", "CreatedAt")
SELECT id, outlet_id, 'a4f78de1-8a9d-4e96-857e-399fa5b5f25a',
       'DEMO-AI-' || to_char(day, 'YYYYMMDD') || '-' || outlet_n || '-' || lpad(seq::text, 3, '0'),
       'pos', 'completed', 'guest', 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, created_at
FROM demo_sales;

INSERT INTO transaction_items ("Id", "TransactionId", "ProductId", "Qty", "UnitPrice", "UnitCost", "DiscountAmount", "LineTotal", "IsReturned")
SELECT gen_random_uuid(), s.id, p.id, q.qty, p.price,
       p.cost + CASE WHEN p.n = 2 AND s.day_index >= 60 THEN 2000 ELSE 0 END,
       0, q.qty * p.price, false
FROM demo_sales s
CROSS JOIN generate_series(0, 2) line
JOIN demo_products p ON p.n = 1 + ((s.seq + line * 2 + s.day_index / 15) % 6)
CROSS JOIN LATERAL (SELECT 1 + ((s.seq + line + s.day_index) % 3) AS qty) q
WHERE line < 1 + s.seq % 3;

UPDATE transactions t SET
    "Subtotal" = totals.subtotal,
    "DiscountTotal" = amounts.discount,
    "PromoDiscountTotal" = amounts.discount,
    "AppliedPromoName" = CASE WHEN amounts.discount > 0 THEN '[DEMO] Promo 10%' END,
    "ServiceChargeTotal" = fees.service,
    "TaxTotal" = fees.tax,
    "GrandTotal" = totals.subtotal - amounts.discount + fees.service + fees.tax,
    "AmountPaid" = totals.subtotal - amounts.discount + fees.service + fees.tax
FROM demo_sales s
JOIN (SELECT "TransactionId", sum("LineTotal") AS subtotal FROM transaction_items GROUP BY "TransactionId") totals
    ON totals."TransactionId" = s.id
CROSS JOIN LATERAL (SELECT CASE WHEN s.seq % 5 = 0 THEN round(totals.subtotal * 0.10, 2) ELSE 0 END AS discount) amounts
CROSS JOIN LATERAL (SELECT round((totals.subtotal - amounts.discount) * 0.05, 2) AS service,
                          round((totals.subtotal - amounts.discount) * 0.11, 2) AS tax) fees
WHERE t."Id" = s.id;

INSERT INTO payments ("Id", "TransactionId", "Method", "Amount", "ReferenceNumber", "CreatedAt")
SELECT gen_random_uuid(), s.id,
       CASE s.seq % 3 WHEN 0 THEN 'cash' WHEN 1 THEN 'qris' ELSE 'transfer' END,
       t."GrandTotal", t."TransactionNumber", s.created_at
FROM demo_sales s JOIN transactions t ON t."Id" = s.id;

-- One-item partial refunds, two days after selected sales; never beyond yesterday.
INSERT INTO returns ("Id", "TransactionId", "TransactionItemId", "Qty", "Reason", "RefundMethod", "ProcessedBy", "CreatedAt")
SELECT gen_random_uuid(), s.id, item."Id", 1, '[DEMO] Simulasi refund satu porsi', 'refund',
       'a4f78de1-8a9d-4e96-857e-399fa5b5f25a', s.created_at + INTERVAL '2 days'
FROM demo_sales s CROSS JOIN demo_config c
CROSS JOIN LATERAL (SELECT "Id" FROM transaction_items WHERE "TransactionId" = s.id ORDER BY "ProductId" LIMIT 1) item
WHERE s.seq = 3 AND s.day_index % 7 = 0 AND s.day + 2 <= c.end_date;
UPDATE transaction_items i SET "IsReturned" = (r."Qty" >= i."Qty")
FROM returns r JOIN demo_sales s ON s.id = r."TransactionId" WHERE i."Id" = r."TransactionItemId";

-- Stock flows through the existing trigger, never by overwriting real inventory.
INSERT INTO stock_ledger ("Id", "ProductId", "OutletId", "MovementType", "QtyChange", "ReferenceType", "ReferenceId", "Note", "CreatedBy", "CreatedAt")
SELECT gen_random_uuid(), p.id, o.id, 'opname_adjustment', 10000, 'demo_seed', p.id,
       '[DEMO] Saldo awal simulasi analitik', 'a4f78de1-8a9d-4e96-857e-399fa5b5f25a', c.start_date
FROM demo_products p CROSS JOIN demo_outlets o CROSS JOIN demo_config c;
INSERT INTO stock_ledger ("Id", "ProductId", "OutletId", "MovementType", "QtyChange", "ReferenceType", "ReferenceId", "Note", "CreatedBy", "CreatedAt")
SELECT gen_random_uuid(), i."ProductId", s.outlet_id, 'sale', -i."Qty", 'transaction', s.id,
       '[DEMO] Penjualan simulasi', 'a4f78de1-8a9d-4e96-857e-399fa5b5f25a', s.created_at
FROM demo_sales s JOIN transaction_items i ON i."TransactionId" = s.id;
INSERT INTO stock_ledger ("Id", "ProductId", "OutletId", "MovementType", "QtyChange", "ReferenceType", "ReferenceId", "Note", "CreatedBy", "CreatedAt")
SELECT gen_random_uuid(), i."ProductId", s.outlet_id, 'return', r."Qty", 'transaction', s.id,
       '[DEMO] Refund simulasi', r."ProcessedBy", r."CreatedAt"
FROM returns r JOIN demo_sales s ON s.id = r."TransactionId" JOIN transaction_items i ON i."Id" = r."TransactionItemId";

-- Self-checks run before commit; any failure rolls back the entire fixture.
DO $$
BEGIN
    IF (SELECT count(*) FROM demo_sales) < 1000 THEN RAISE EXCEPTION 'Jumlah transaksi dummy tidak cukup'; END IF;
    IF EXISTS (
        SELECT 1 FROM transactions t JOIN demo_sales s ON s.id = t."Id"
        JOIN (SELECT "TransactionId", sum("LineTotal") AS subtotal FROM transaction_items GROUP BY "TransactionId") i ON i."TransactionId" = t."Id"
        JOIN payments p ON p."TransactionId" = t."Id"
        WHERE t."Subtotal" <> i.subtotal OR t."GrandTotal" <> t."Subtotal" - t."DiscountTotal" + t."TaxTotal" + t."ServiceChargeTotal"
           OR p."Amount" <> t."GrandTotal" OR t."AmountPaid" <> p."Amount"
    ) THEN RAISE EXCEPTION 'Rekonsiliasi transaksi/item/pembayaran gagal'; END IF;
    IF EXISTS (
        SELECT 1 FROM inventory_stock i JOIN demo_products p ON p.id = i."ProductId"
        JOIN (SELECT "ProductId", "OutletId", sum("QtyChange") qty FROM stock_ledger GROUP BY "ProductId", "OutletId") l
          ON l."ProductId" = i."ProductId" AND l."OutletId" = i."OutletId"
        WHERE i."QtyOnHand" <> l.qty OR i."QtyOnHand" < 0
    ) THEN RAISE EXCEPTION 'Rekonsiliasi stok gagal'; END IF;
    IF EXISTS (
        SELECT 1 FROM returns r JOIN demo_sales s ON s.id = r."TransactionId"
        JOIN transaction_items i ON i."Id" = r."TransactionItemId" CROSS JOIN demo_config c
        WHERE r."Qty" > i."Qty" OR r."CreatedAt" < s.created_at OR r."CreatedAt"::date > c.end_date
    ) THEN RAISE EXCEPTION 'Refund tidak valid'; END IF;
END $$;

SELECT c.start_date, c.end_date, count(*) AS transactions, sum(t."Subtotal" - t."DiscountTotal") AS sales_before_refunds
FROM demo_sales s JOIN transactions t ON t."Id" = s.id CROSS JOIN demo_config c GROUP BY c.start_date, c.end_date;
COMMIT;
