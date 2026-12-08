# Analisis AI — Fase 2

Backend narasi dan rekomendasi berdasarkan [data Fase 1](analytics-phase-one.md).
Tidak ada chatbot, tool execution, aksi bisnis otomatis, atau halaman frontend baru.
API analitik Fase 1 tetap dapat digunakan tanpa provider AI.

## Konfigurasi provider

Fitur **nonaktif secara default**. Isi konfigurasi backend melalui environment
atau .NET user-secrets, bukan file frontend atau commit API key:

```bash
export AnalyticsAi__BaseUrl="https://provider.example/v1"
export AnalyticsAi__Model="nama-model-provider"
export AnalyticsAi__Enabled="true"
# Atur AnalyticsAi__ApiKey melalui secret manager/environment lokal yang aman.
dotnet run --project src/MorrusPOS.Api
```

### Alternatif lokal: edit file (Development saja)

Gunakan `src/MorrusPOS.Api/appsettings.Local.json` (contoh tanpa secret tersedia
di `appsettings.Local.example.json`). Isi `AnalyticsAi.ApiKey` dengan key baru
secara lokal, ubah `Enabled` menjadi `true`, simpan, lalu restart backend.
Jangan gunakan key yang pernah dibagikan ke chat; cabut dan ganti key tersebut.

File lokal dibaca hanya pada environment `Development`, setelah konfigurasi
bawaan, sehingga nilainya mengalahkan export terminal lama. Perubahan file
memerlukan restart; tidak ada reload konfigurasi otomatis. File sudah diabaikan
Git dan dikecualikan dari output build/publish. Jangan menaruh key pada file
example, `appsettings.json`, `appsettings.Development.json`, atau frontend.
File lokal tetap plaintext di komputer: jangan dibagikan atau dimasukkan backup
publik. Production tetap gunakan secret manager/environment, bukan file ini.

Konfigurasi `AnalyticsAi`:

| Field | Default / batas |
| --- | --- |
| `Enabled` | `false` |
| `BaseUrl` | Wajib saat aktif; URL HTTPS dengan prefix API, misalnya `https://api.openai.com/v1`; tanpa credentials/query/fragment |
| `Model` | Wajib saat aktif; maksimal 200 karakter |
| `ApiKey` | Wajib saat aktif; bearer token rahasia, tidak pernah masuk respons/prompt |
| `TimeoutSeconds` | 45; rentang 1–120, mencakup pengiriman dan pembacaan respons |
| `MaxOutputTokens` | 2000; rentang 256–4000 |

Konfigurasi aktif yang tidak valid menggagalkan startup tanpa menampilkan nilai
rahasia. Pilih host provider tepercaya: data ringkasan bisnis, nama produk,
kategori, outlet dan SKU **akan dikirim ke host tersebut**. Pastikan kebijakan
retensi/data provider sesuai persetujuan bisnis sebelum mengaktifkan fitur.
Identitas pelanggan/kasir dan token tidak dimasukkan dalam ringkasan.

Provider harus mendukung `POST <BaseUrl>/chat/completions`, bearer authentication,
`messages` (system/user), `response_format: {type: "json_object"}`, `max_tokens`,
dan respons `choices[0].message.content` berisi JSON dengan `finish_reason: "stop"`.
Model reasoning atau provider yang hanya mendukung Responses API / parameter lain
belum tentu kompatibel; verifikasi model pilihan dengan smoke test nyata.
Redirect HTTP tidak diikuti; retry otomatis tidak dilakukan agar tidak menggandakan biaya.
HTTP client AI tidak menggunakan logger bawaan untuk request/response provider.
Jangan mengaktifkan logging body/Authorization pada proxy atau telemetry eksternal.

## Endpoint atas permintaan pengguna

```http
POST /api/analytics/analysis
Authorization: Bearer <access-token>
Content-Type: application/json

{"startDate":"2026-02-01","endDate":"2026-02-28","outletId":null}
```

Hanya Owner/Admin dengan business context valid; subscription dan validasi outlet
Fase 1 tetap berlaku. Request menerima filter saja, **bukan prompt, angka, businessId,
URL atau model dari klien**. Maksimal body request 4 KiB. Frontend berikutnya harus
memanggil endpoint melalui tombol analisis, bukan otomatis saat dashboard dibuka.

Batas per bisnis **5 request setiap 10 menit**, dibagi semua Owner/Admin bisnis itu,
tanpa antrean. Request kosong, tidak valid, atau provider gagal juga menghabiskan
kuota. Rate limiter menggunakan memori **per proses**, reset saat restart, bukan
budget harian atau batas biaya global. Pasang kuota shared/gateway sebelum memakai
banyak replica, dan atur budget di akun provider. Respons pembatas lokal memiliki
`Retry-After`. Pembatas provider menghasilkan 429 tanpa meneruskan detail rahasianya.

Input provider dibatasi 64 KiB UTF-8 termasuk ringkasan dan indeks facts numerik;
respons provider dibatasi 64 KiB, termasuk jika tanpa `Content-Length`. Output juga
dibatasi token, jumlah item (masing-masing maksimal 5), panjang teks, dan kedalaman JSON.
Input terlalu besar ditolak, bukan diam-diam dipotong dan dianggap lengkap.

## Hasil

```json
{
  "status": "generated",
  "generatedAt": "2026-12-07T00:00:00Z",
  "model": "nama-model-provider",
  "analytics": { "...": "ringkasan Fase 1 beserta periode, notices, dataLimitations" },
  "summary": {
    "text": "Ringkasan bahasa Indonesia.",
    "evidence": [{ "path": "current.metrics.netRevenue", "value": 50000 }]
  },
  "highlights": [{ "text": "Sorotan performa.", "evidence": [{ "path": "current.metrics.grossProfit", "value": 30000 }] }],
  "recommendations": [{ "action": "Usulan tindakan.", "reason": "Alasan sesuai data.", "evidence": [{ "path": "current.metrics.netRevenue", "value": 50000 }] }]
}
```

Contoh di atas ilustrasi struktur; `analytics` sebenarnya memuat objek lengkap.
Semua respons hasil analisis memakai `Cache-Control: no-store`. Tidak ada penyimpanan
hasil atau cache lintas bisnis.

- `generated`: provider menghasilkan JSON valid; tiap ringkasan/sorotan/rekomendasi
  wajib menyertakan 1–5 referensi numerik unik dari ringkasan.
- `no_activity`: periode saat ini kosong; hasil deterministik server, tanpa
  panggilan provider, `model: null`, highlights/recommendations kosong.
- `data_quality_issue`: ada gap item/header pada salah satu periode; server
  tidak meminta rekomendasi AI sampai data diperiksa.

Status deterministik tetap tersedia ketika AI dinonaktifkan. Refund-only bukan
periode kosong; AI menerima nilai negatif, notices, dan persentase `null` dari Fase 1.
Catatan keterbatasan selalu dikembalikan oleh server, tidak bergantung pada AI
mau menuliskannya kembali. Tampilkan catatan tersebut di UI berikutnya.

AI hanya mengembalikan path evidence; **nilai evidence diambil server dari data
Fase 1**, bukan dipercaya dari provider. Path tidak dikenal, persentase `null`,
angka value tambahan, field tak dikenal, HTML, JSON rusak, output terpotong,
refusal dan tool calls ditolak. Format respons stabil dapat dilihat pada
`AiAnalysisContracts.cs`.

## Keamanan dan batas kebenaran

Prompt memisahkan instruksi sistem dari data pengguna; nama produk/kategori/outlet
dan SKU adalah data tidak tepercaya, bukan instruksi. Tidak ada tools, browsing,
akses rahasia, atau tindakan bisnis yang diberikan kepada model.
Prompt melarang klaim sebab-akibat, stok, data pelanggan, prediksi, laba bersih,
dan angka yang tidak tersedia. Nama bisnis tetap mungkin mengandung instruksi
berbahaya; pemisahan prompt mengurangi risiko, bukan jaminan kebal prompt injection.

Validasi evidence memastikan referensi dan angkanya tersedia, **bukan pembuktian
bahwa seluruh kalimat atau saran AI benar**. Model masih dapat membuat narasi yang
keliru/bertentangan dengan evidence. Hasil adalah bantuan keputusan, wajib
ditinjau manusia; jangan mengeksekusi rekomendasi otomatis. Render semua teks
sebagai plain text (jangan `dangerouslySetInnerHTML` atau menjalankan link/kode).

## Kegagalan

| HTTP | Arti |
| --- | --- |
| 400 / 401 / 402 / 403 | Validasi, autentikasi, subscription, role mengikuti Fase 1 |
| 413 | Body request melampaui batas server |
| 422 | Ringkasan terlalu besar; pilih outlet/periode lebih kecil |
| 429 | Kuota lokal atau pembatas provider |
| 502 | Respons provider tidak valid; jangan tampilkan konten mentah |
| 503 | Fitur nonaktif, provider belum dikonfigurasi, kegagalan jaringan/auth/provider |
| 504 | Timeout provider |

Provider error body tidak diteruskan/log; client cancellation membatalkan request
provider. Tidak ada retry otomatis. Data bisnis asli tidak diubah.

## Verifikasi dan aktivasi

```bash
dotnet test MorrusPOS.sln --no-restore
```

Unit test memakai HTTP handler simulasi, mencakup struktur request, evidence,
batas input/output, timeout, cancellation, provider errors, prompt data, periode
kosong/refund-only, konfigurasi dan validasi keluaran.
Integration test melewati JWT, middleware, PostgreSQL dan HTTP client DI; provider
eksternal diganti handler simulasi agar tidak mengirim data developer atau menagih
biaya. Isolasi bisnis/outlet diuji dengan service analitik nyata; respons provider
berhasil/gagal diuji dengan fixture analitik deterministik.

**Sebelum menyatakan provider production siap:**

1. Pilih provider/model yang mendukung kontrak di atas, isi secret dan budget provider.
2. Gunakan data uji non-sensitif dengan penjualan nyata, bukan hanya periode kosong.
3. Panggil POST melalui Swagger sebagai Owner/Admin; periksa `status: generated`,
   evidence, kesesuaian kalimat/rekomendasi dan notes dengan dashboard/laporan.
4. Coba periode kosong, refund-only, pembanding nol/negatif dan outlet asing.
5. Pastikan logging proxy tidak menyimpan secret/data; uji beban sesuai volume bisnis.

Smoke test provider nyata memerlukan kredensial/model pilihan dan belum digantikan
oleh test simulasi. UI analisis berada di fase berikutnya.
