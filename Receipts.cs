using System.Globalization;
using Microsoft.Data.Sqlite;
using QRCoder;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace KoopTakip;

/// <summary>Ödemeler için dijital makbuz numarası atama ve PDF üretimi.</summary>
public static class Receipts
{
    public record ReceiptRow(long TxId, string ReceiptNo, string Date, double Amount, string Type, string Desc,
        long UserId, string UserKod, string UserName, string UserEmail);

    private static byte[]? _logoBytes;

    /// <summary>Kooperatif logosunu (wwwroot/gazicity-logo.jpg) belleğe önceden okur.</summary>
    public static void Init(string wwwrootPath)
    {
        var path = Path.Combine(wwwrootPath, "gazicity-logo.jpg");
        if (File.Exists(path)) _logoBytes = File.ReadAllBytes(path);
    }

    private static string Money(double n) => n.ToString("#,##0.00", CultureInfo.GetCultureInfo("tr-TR")) + " ₺";

    /// <summary>Verilen ödeme hareketi için makbuz numarası döner; yoksa yeni bir tane atar.</summary>
    public static string EnsureReceiptNo(SqliteConnection con, long txId)
    {
        var existing = Db.Scalar(con, $"SELECT receipt_no FROM receipts WHERE tx_id={txId}") as string;
        if (!string.IsNullOrEmpty(existing)) return existing;

        using var tx = con.BeginTransaction();
        int seq;
        using (var cmd = con.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE receipt_settings SET next_seq=next_seq+1 WHERE id=1 RETURNING next_seq-1";
            seq = Convert.ToInt32(cmd.ExecuteScalar());
        }
        string no = "DKN-" + seq.ToString("D6");
        using (var cmd = con.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO receipts(tx_id,receipt_no,seq,created_at) VALUES($t,$n,$s,$c)";
            cmd.Parameters.AddWithValue("$t", txId);
            cmd.Parameters.AddWithValue("$n", no);
            cmd.Parameters.AddWithValue("$s", seq);
            cmd.Parameters.AddWithValue("$c", DateTime.UtcNow.ToString("o"));
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return no;
    }

    /// <summary>Belirtilen tarih aralığında yapılan ödemeleri, makbuz no ve üye e-postası ile birlikte listeler.</summary>
    public static List<ReceiptRow> ListByDateRange(SqliteConnection con, string from, string to)
    {
        var list = new List<ReceiptRow>();
        using var cmd = con.CreateCommand();
        cmd.CommandText = @"SELECT t.id,t.date,t.amount,t.type,t.description,u.id,u.kod,u.name,u.email
                             FROM transactions t JOIN users u ON u.id=t.user_id
                             WHERE t.kind='odeme' AND t.date>=$f AND t.date<=$to
                             ORDER BY t.date, t.id";
        cmd.Parameters.AddWithValue("$f", from);
        cmd.Parameters.AddWithValue("$to", to);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            long txId = r.GetInt64(0);
            string no = EnsureReceiptNo(con, txId);
            list.Add(new ReceiptRow(txId, no, r.GetString(1), r.GetDouble(2),
                r.IsDBNull(3) ? "" : r.GetString(3), r.IsDBNull(4) ? "" : r.GetString(4),
                r.GetInt64(5), r.IsDBNull(6) ? "" : r.GetString(6), r.GetString(7),
                r.IsDBNull(8) ? "" : r.GetString(8)));
        }
        return list;
    }

    /// <summary>Bir ödeme hareketi için dijital makbuz PDF'i üretir. Hareket bulunamaz/borç ise null döner.</summary>
    public static byte[]? GeneratePdf(SqliteConnection con, long txId, List<Ledger.RatePeriod> periods)
    {
        string? date = null, type = null, desc = null; double amount = 0; long userId = 0;
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "SELECT user_id,date,amount,type,description FROM transactions WHERE id=$id AND kind='odeme'";
            cmd.Parameters.AddWithValue("$id", txId);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            userId = r.GetInt64(0); date = r.GetString(1); amount = r.GetDouble(2);
            type = r.IsDBNull(3) ? "" : r.GetString(3); desc = r.IsDBNull(4) ? "" : r.GetString(4);
        }

        string kod = "", name = "", email = "", phone = "";
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "SELECT kod,name,email,phone FROM users WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", userId);
            using var r = cmd.ExecuteReader();
            if (r.Read())
            {
                kod = r.IsDBNull(0) ? "" : r.GetString(0); name = r.GetString(1);
                email = r.IsDBNull(2) ? "" : r.GetString(2); phone = r.IsDBNull(3) ? "" : r.GetString(3);
            }
        }

        string receiptNo = EnsureReceiptNo(con, txId);

        var L = Ledger.ForUser(con, userId, periods);
        var row = L.Rows.FirstOrDefault(x => x.TxId == txId);
        double balAfter = row?.Bal ?? L.Bal;
        double borcToDate = 0, faizToDate = 0;
        foreach (var r in L.Rows)
        {
            borcToDate += r.Borc; faizToDate += r.Faiz;
            if (r.TxId == txId) break;
        }

        string qrText = $"Gazi City Kooperatifi Dijital Makbuz\nMakbuz No: {receiptNo}\nÜye: {name} (Kod: {kod})\nTutar: {Money(amount)}\nTarih: {FormatTr(date)}";
        using var qrGen = new QRCodeGenerator();
        var qrData = qrGen.CreateQrCode(qrText, QRCodeGenerator.ECCLevel.M);
        var qrPng = new PngByteQRCode(qrData).GetGraphic(4);

        var doc = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A5);
                page.Margin(22);
                page.DefaultTextStyle(x => x.FontSize(9.5f));

                page.Header().Row(row =>
                {
                    if (_logoBytes != null) row.ConstantItem(90).Height(48).Image(_logoBytes).FitArea();
                    row.RelativeItem().AlignRight().Column(col =>
                    {
                        col.Item().Text("DİJİTAL ÖDEME MAKBUZU").FontSize(14).Bold();
                        col.Item().Text("Gazi City Kooperatifi").FontSize(9).FontColor(Colors.Grey.Darken1);
                        col.Item().PaddingTop(2).Text(receiptNo).FontSize(11).Bold().FontColor(Colors.Blue.Darken2);
                    });
                });

                page.Content().PaddingTop(10).Column(col =>
                {
                    col.Spacing(8);
                    col.Item().LineHorizontal(1).LineColor(Colors.Grey.Lighten2);

                    col.Item().Background(Colors.Grey.Lighten4).Padding(8).Column(c =>
                    {
                        c.Item().Text("Üye Bilgileri").Bold().FontSize(10.5f);
                        c.Item().PaddingTop(4).Text($"Ad Soyad: {name}");
                        c.Item().Text($"Üye Kodu: {(string.IsNullOrEmpty(kod) ? "—" : kod)}");
                        c.Item().Text($"E-posta: {(string.IsNullOrEmpty(email) ? "—" : email)}");
                        c.Item().Text($"Telefon: {(string.IsNullOrEmpty(phone) ? "—" : phone)}");
                    });

                    col.Item().Background(Colors.Grey.Lighten4).Padding(8).Column(c =>
                    {
                        c.Item().Text("Ödeme Bilgileri").Bold().FontSize(10.5f);
                        c.Item().PaddingTop(4).Text($"Tarih: {FormatTr(date)}");
                        c.Item().Text($"Tip: {(string.IsNullOrEmpty(type) ? "—" : type)}");
                        c.Item().Text($"Açıklama: {(string.IsNullOrEmpty(desc) ? "—" : desc)}");
                        c.Item().PaddingTop(4).Text($"Tutar: {Money(amount)}").Bold().FontSize(12).FontColor(Colors.Green.Darken2);
                    });

                    col.Item().Background(Colors.Grey.Lighten4).Padding(8).Column(c =>
                    {
                        c.Item().Text("Güncel Durum (bu ödeme sonrası)").Bold().FontSize(10.5f);
                        c.Item().PaddingTop(4).Text($"Toplam Borç: {Money(borcToDate)}");
                        c.Item().Text($"Toplam Faiz: {Money(faizToDate)}");
                        c.Item().Text($"Kalan Bakiye: {Money(balAfter)}").Bold();
                    });

                    col.Item().PaddingTop(4).AlignCenter().Width(100).Height(100).Image(qrPng).FitArea();
                    col.Item().AlignCenter().Text(receiptNo).FontSize(9).FontColor(Colors.Grey.Darken1);
                });

                page.Footer().Column(col =>
                {
                    col.Item().LineHorizontal(1).LineColor(Colors.Grey.Lighten2);
                    col.Item().PaddingTop(4).AlignCenter().Text(x =>
                    {
                        x.Span("Bu belge elektronik ortamda oluşturulmuştur. Oluşturulma: ").FontSize(8).FontColor(Colors.Grey.Darken1);
                        x.Span(DateTime.Now.ToString("dd.MM.yyyy HH:mm")).FontSize(8).FontColor(Colors.Grey.Darken1);
                    });
                });
            });
        });
        return doc.GeneratePdf();
    }

    private static string FormatTr(string? ymd)
    {
        if (string.IsNullOrEmpty(ymd)) return "—";
        var p = ymd.Split('-');
        return p.Length == 3 ? $"{p[2]}.{p[1]}.{p[0]}" : ymd;
    }
}
