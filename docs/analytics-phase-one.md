# Analitik terstruktur — Fase 1

Fase ini menyiapkan data untuk narasi dan rekomendasi owner. Belum ada panggilan
LLM, provider/API key, chatbot, atau halaman frontend baru.

## Endpoint

```http
GET /api/analytics/summary?startDate=2026-02-01&endDate=2026-02-28
Authorization: Bearer <access-token>
```

Tambahkan `outletId=<guid>` untuk satu outlet. Jika tidak diberikan, cakupan adalah
semua outlet dalam bisnis pengguna. Owner/Admin dapat memilih outlet mana pun
dalam bisnisnya, sesuai akses laporan yang sudah ada; outlet pada claim pengguna
bukan pembatas tambahan untuk kedua role tersebut.

- Hanya **Owner/Admin**, dengan JWT valid dan `business_id` terisi.
- Pemeriksaan subscription yang sudah ada tetap berlaku.
- Business ID diambil dari identitas server, bukan parameter request.
- Query penjualan dan retur dibatasi bisnis secara eksplisit, selain filter tenant EF.
- Tidak memuat data pelanggan/kasir, password, token, atau rincian pembayaran.
  Nama produk/kategori/outlet dan SKU tetap tersedia sebagai konteks bisnis.
- Ini endpoint baca saja; tidak membutuhkan migration atau dependency tambahan.

## Tanggal dan validasi

`startDate` dan `endDate` wajib, disarankan format `yyyy-MM-dd`. Bagian waktu
diabaikan; batas hari menggunakan **UTC**, konsisten dengan laporan Fase 0.
Kedua hari termasuk dalam periode. Maksimal **366 hari** per periode.
Pembanding adalah periode tepat sebelumnya dengan jumlah hari sama, bukan otomatis
bulan/tahun kalender sebelumnya. Contoh 1–28 Februari dibandingkan 4–31 Januari.
Tanggal harus berurutan dan periode pembanding harus dapat direpresentasikan.

| Status | Arti |
| --- | --- |
| 200 | Ringkasan, termasuk jika tidak ada aktivitas |
| 400 | Tanggal/parameter tidak valid atau outlet tidak tersedia di bisnis pengguna |
| 401 | Tidak terautentikasi atau konteks bisnis hilang/tidak sesuai |
| 402 | Subscription kedaluwarsa/terkunci, mengikuti middleware yang sudah ada |
| 403 | Role tidak diizinkan |

Outlet tidak dikenal dan outlet bisnis lain menghasilkan pesan yang sama agar
keberadaan outlet bisnis lain tidak diungkapkan.

## Struktur respons

`AnalyticsContracts.cs` adalah definisi kontrak lengkap; JSON memakai camelCase.

| Field | Isi |
| --- | --- |
| `outletId`, `currency`, `timeZone` | Cakupan outlet (`null` berarti semua outlet bisnis), `IDR`, `UTC` |
| `current`, `previous` | `startDate`, `endDate`, `metrics`, `topProducts`, `categories`, `outlets`, `notices` |
| `comparison` | Selisih dan persentase perubahan pendapatan bersih, jumlah transaksi, HPP, laba kotor; selisih poin persentase margin |
| `dataLimitations` | Kode dan penjelasan batas/metode perhitungan yang wajib dibawa ke analisis berikutnya |

Metrik mencakup subtotal (`grossRevenue`), seluruh diskon, refund barang,
pendapatan bersih, jumlah transaksi, qty bersih, HPP, laba kotor, margin,
rata-rata nilai pesanan, pajak dan service charge transaksi asal.
Produk/kategori memiliki qty, pendapatan, HPP dan laba kotor; kategori juga
memiliki kontribusi. Outlet memiliki jumlah transaksi, pendapatan, HPP, laba
kotor dan margin.

### Aturan perhitungan

- Memakai `SalesPeriodLoader` yang sama dengan dashboard/laporan Fase 0.
- Pendapatan bersih = subtotal − seluruh diskon − refund barang pada tanggal retur.
  Pajak/service charge tidak masuk pendapatan barang atau laba kotor.
- HPP = qty terjual × snapshot UnitCost − HPP qty refund; laba kotor = pendapatan bersih − HPP.
  Ini **bukan laba bersih akuntansi** setelah biaya operasional.
- `completed` dan `refunded` dihitung pada periode penjualan asal; void/pending
  tidak dihitung. Refund penjualan lama mengurangi periode retur, tidak menghapus
  penjualan asal. Retur bukan transaksi penjualan baru.
- `averageOrderValue` = pendapatan bersih periode / jumlah transaksi penjualan;
  `null` jika tidak ada penjualan. Refund penjualan lama dapat membuatnya negatif.
- Top produk maksimal 5 berdasarkan qty bersih, dengan ID sebagai pemecah seri.
  Daftar top-5 tidak harus berjumlah sama dengan total keseluruhan.
- Kategori/outlet mencakup seluruh aktivitas penjualan/refund dalam cakupan,
  termasuk outlet refund-only, bukan outlet tanpa aktivitas.
- Margin/kontribusi `null` jika pendapatan bersih nol/negatif. Persentase perubahan
  = `(current - previous) / previous × 100`, hanya jika pembanding positif;
  selain itu `null`, bukan nol. Selisih absolut tetap tersedia.
- Perubahan margin memakai **poin persentase**, bukan persentase pertumbuhan.

### Kualitas data dan batas yang wajib dipertahankan

- Promo/voucher dialokasikan proporsional ke LineTotal setelah diskon manual.
  Angka produk/kategori merupakan aproksimasi atribusi diskon.
- Exchange diabaikan secara finansial karena item pengganti belum tercatat.
- Pajak/service charge merupakan total penjualan asal; pengembalian kedua biaya
  itu tidak tersimpan dalam data retur dan tidak direka oleh endpoint.
- `notices` memberi kode `NO_ACTIVITY`, `REFUND_ONLY`, `NON_POSITIVE_REVENUE`,
  `INCOMPLETE_PERIOD`, dan/atau `ITEM_RECONCILIATION_GAP` sesuai kondisi.
  Gap item dibanding header ditandai jika selisih absolut lebih dari Rp0,01.
- Jangan mengubah `null` menjadi 0 atau menyimpulkan pertumbuhan/margin normal
  pada periode kosong, refund-only, atau pembanding nol/negatif.
- Agregasi masih di memori, maksimal dua periode 366 hari; belum diuji beban besar.
  Hasil adalah pembacaan operasional, bukan snapshot akuntansi terkunci;
  transaksi yang berubah selama request dapat memengaruhi konsistensi pembacaan.

## Pengujian

```bash
dotnet test MorrusPOS.sln --no-restore
```

Unit test mencakup rekonsiliasi Fase 0, diskon/refund lintas periode, pembanding,
batas tanggal, isolasi dua bisnis dengan/tanpa filter EF aktif, akses role,
penolakan outlet asing, data sensitif, ranking, dan catatan kualitas data.
Integration test menguji endpoint melalui JWT/middleware dan PostgreSQL lokal,
termasuk status 400/401/403 dan pencocokan dengan laporan. Test integration
membutuhkan database development terkonfigurasi dengan outlet; test analitik
tidak menyisipkan atau mengubah data bisnis. Startup aplikasi tetap menjalankan
migration/seeding yang sudah ada.
