# Data demo analisis AI

Fixture lokal untuk `morruspos_feat_ai`, khusus business development bawaan.
Tidak berjalan otomatis saat startup dan tidak mengubah data lama.

Jalankan dari folder `backend` (password diminta oleh PostgreSQL jika perlu):

```bash
psql -X -h localhost -U morrus -d morruspos_feat_ai -f scripts/seed-analytics-demo.sql
```

Script menambahkan tiga bulan berjalan mundur sampai kemarin (UTC):
- Outlet Utama dan satu `[DEMO] Outlet Cabang`.
- Tiga kategori, enam produk `[DEMO]`, snapshot harga jual dan HPP.
- Penjualan harian, tren outlet berbeda, variasi akhir pekan, diskon promo 10%.
- Pajak 11%, service charge 5%, pembayaran cash/QRIS/transfer, refund parsial.
- Saldo awal stok dan mutasi penjualan/refund melalui trigger stok aplikasi.

Nomor transaksi/SKU memakai prefix `DEMO-AI-`. Semua insert dan pemeriksaan
rekonsiliasi berada dalam satu transaksi database. Eksekusi kedua ditolak agar
data tidak ganda. Script hanya diizinkan pada database lokal yang disebut di atas.
Backup dahulu jika database tersebut sudah berisi data penting.

Di frontend, login Owner development lalu pilih **Laporan → Analisis AI**.
Gunakan satu bulan terakhir sampai kemarin untuk mendapat periode pembanding
yang juga berisi transaksi, atau pilih seluruh tiga bulan untuk ringkasan penuh.
Contoh seed pada 8 Desember 2026: 8 September–7 Desember 2026.
Contoh perbandingan: 8 November–7 Desember vs 9 Oktober–7 November 2026.

Data dummy ikut terhitung dalam dashboard/laporan bisnis development ini.
Fixture ini bukan simulasi seluruh modul POS: tidak membuat sesi kasir, supplier,
pembelian, jurnal akuntansi, pelanggan, atau integrasi channel. Modul AI sekarang
membaca penjualan/item/refund, bukan modul-modul tersebut. Jangan gunakan angka
demo sebagai pembukuan nyata atau menjalankan backfill akuntansi atasnya.

Tidak ada panggilan AI dalam script. Gemini tetap membutuhkan konfigurasi backend
yang valid; hasil provider baru terverifikasi setelah status `generated` diterima.
