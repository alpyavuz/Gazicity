using System.Globalization;
using Microsoft.Data.Sqlite;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace KoopTakip;

/// <summary>QuestPDF ile yapay zeka asistanı rapor çıktısının ve üye hesap ekstresinin PDF üretimi.</summary>
public static class Pdf
{
    private static byte[]? _logoBytes;

    /// <summary>Kooperatif logosunu (wwwroot/gazicity-logo.jpg) belleğe önceden okur.</summary>
    public static void Init(string wwwrootPath)
    {
        var path = Path.Combine(wwwrootPath, "gazicity-logo.jpg");
        if (File.Exists(path)) _logoBytes = File.ReadAllBytes(path);
    }

    private static string Money(double n) => n.ToString("#,##0.00", CultureInfo.GetCultureInfo("tr-TR")) + " ₺";

    /// <summary>Bir üyenin güncel borç/alacak durumunu gösteren hesap ekstresi PDF'i üretir.</summary>
    public static byte[] MemberStatement(SqliteConnection con, long userId, List<Ledger.RatePeriod> periods)
    {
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
        var L = Ledger.ForUser(con, userId, periods);
        string asOf = DateTime.Now.ToString("dd.MM.yyyy HH:mm");

        var doc = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(32);
                page.DefaultTextStyle(x => x.FontSize(9.5f));

                page.Header().Column(col =>
                {
                    col.Item().Row(row =>
                    {
                        if (_logoBytes != null) row.ConstantItem(90).Height(46).Image(_logoBytes).FitArea();
                        row.RelativeItem().AlignRight().Column(c =>
                        {
                            c.Item().Text("HESAP EKSTRESİ").FontSize(15).Bold();
                            c.Item().Text("Gazi City Kooperatifi").FontSize(9).FontColor(Colors.Grey.Darken1);
                        });
                    });
                    col.Item().PaddingTop(6).Text($"Bu ekstre {asOf} tarihi itibariyle düzenlenmiştir.").FontSize(9).Italic().FontColor(Colors.Grey.Darken2);
                    col.Item().PaddingTop(8).LineHorizontal(1).LineColor(Colors.Grey.Lighten2);
                });

                page.Content().PaddingTop(12).Column(col =>
                {
                    col.Spacing(10);
                    col.Item().Background(Colors.Grey.Lighten4).Padding(8).Row(row =>
                    {
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Text("Ad Soyad: " + name);
                            c.Item().Text("Üye Kodu: " + (string.IsNullOrEmpty(kod) ? "—" : kod));
                        });
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Text("E-posta: " + (string.IsNullOrEmpty(email) ? "—" : email));
                            c.Item().Text("Telefon: " + (string.IsNullOrEmpty(phone) ? "—" : phone));
                        });
                    });

                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cd =>
                        {
                            cd.RelativeColumn(1.3f); cd.RelativeColumn(1.5f); cd.RelativeColumn(2.6f);
                            cd.RelativeColumn(1.2f); cd.RelativeColumn(1.2f); cd.RelativeColumn(1.1f); cd.RelativeColumn(1.3f);
                        });
                        table.Header(h =>
                        {
                            foreach (var t in new[] { "Tarih", "İşlem", "Açıklama", "Borç", "Ödeme", "Faiz", "Bakiye" })
                                h.Cell().Background(Colors.Blue.Darken1).Padding(5).Text(t).FontColor(Colors.White).Bold().FontSize(8.5f);
                        });
                        bool zebra = false;
                        foreach (var row in L.Rows)
                        {
                            var bg = zebra ? Colors.Grey.Lighten4 : Colors.White; zebra = !zebra;
                            string islem = row.Kind == "borc" ? "Borç" : row.Kind == "odeme" ? "Ödeme" : "Faiz";
                            var p = row.Date.Split('-');
                            string dateTr = p.Length == 3 ? $"{p[2]}.{p[1]}.{p[0]}" : row.Date;
                            foreach (var text in new[] { dateTr, islem, row.Type, row.Borc > 0 ? Money(row.Borc) : "—",
                                row.Odeme > 0 ? Money(row.Odeme) : "—", row.Faiz > 0 ? Money(row.Faiz) : "—", Money(row.Bal) })
                                table.Cell().Background(bg).BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(5).Text(text).FontSize(8.5f);
                        }
                    });

                    col.Item().Background(Colors.Grey.Lighten4).Padding(8).Column(c =>
                    {
                        c.Spacing(4);
                        c.Item().Text("Toplam Borç: " + Money(L.TBorc)).FontSize(10);
                        c.Item().Text("Toplam Ödeme: " + Money(L.TOdeme)).FontSize(10);
                        c.Item().Text("Toplam Faiz: " + Money(L.TFaiz)).FontSize(10);
                        c.Item().Text("Kalan Bakiye: " + Money(L.Bal)).FontSize(11).Bold();
                    });
                });

                page.Footer().Column(col =>
                {
                    col.Item().LineHorizontal(1).LineColor(Colors.Grey.Lighten2);
                    col.Item().PaddingTop(4).AlignCenter().Text(x =>
                    {
                        x.Span("Bu belge elektronik ortamda oluşturulmuştur. Oluşturulma: ").FontSize(8).FontColor(Colors.Grey.Darken1);
                        x.Span(asOf).FontSize(8).FontColor(Colors.Grey.Darken1);
                        x.Span("   Sayfa ").FontSize(8).FontColor(Colors.Grey.Darken1);
                        x.CurrentPageNumber().FontSize(8).FontColor(Colors.Grey.Darken1);
                        x.Span(" / ").FontSize(8).FontColor(Colors.Grey.Darken1);
                        x.TotalPages().FontSize(8).FontColor(Colors.Grey.Darken1);
                    });
                });
            });
        });
        return doc.GeneratePdf();
    }

    public static byte[] GenericReport(string title, string answer, List<string>? columns, List<Dictionary<string, object?>>? rows)
    {
        var doc = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(32);
                page.DefaultTextStyle(x => x.FontSize(10.5f));

                page.Header().Column(col =>
                {
                    col.Item().Text(title).FontSize(16).Bold();
                    col.Item().PaddingTop(2).Text("Kooperatif Aidat Takip — Yapay Zeka Muhasebe Asistanı Raporu").FontSize(9).FontColor(Colors.Grey.Darken1);
                    col.Item().PaddingTop(6).LineHorizontal(1).LineColor(Colors.Grey.Lighten2);
                });

                page.Content().PaddingTop(14).Column(col =>
                {
                    col.Spacing(12);
                    if (!string.IsNullOrWhiteSpace(answer))
                        col.Item().Text(answer).LineHeight(1.35f);

                    if (columns != null && rows != null && columns.Count > 0)
                    {
                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(cd =>
                            {
                                foreach (var _ in columns) cd.RelativeColumn();
                            });
                            table.Header(header =>
                            {
                                foreach (var c in columns)
                                    header.Cell().Background(Colors.Blue.Darken1).Padding(5).Text(c).FontColor(Colors.White).Bold().FontSize(9.5f);
                            });
                            bool zebra = false;
                            foreach (var r in rows)
                            {
                                var bg = zebra ? Colors.Grey.Lighten4 : Colors.White;
                                zebra = !zebra;
                                foreach (var c in columns)
                                {
                                    var val = r.TryGetValue(c, out var v) ? v : null;
                                    string text = val switch
                                    {
                                        double dv => dv.ToString("#,##0.00"),
                                        bool bv => bv ? "Evet" : "Hayır",
                                        null => "",
                                        _ => val.ToString() ?? ""
                                    };
                                    table.Cell().Background(bg).BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2)
                                        .Padding(5).Text(text).FontSize(9.5f);
                                }
                            }
                        });
                    }
                });

                page.Footer().AlignCenter().Text(x =>
                {
                    x.Span("Oluşturulma: ").FontSize(8.5f).FontColor(Colors.Grey.Darken1);
                    x.Span(DateTime.Now.ToString("dd.MM.yyyy HH:mm")).FontSize(8.5f).FontColor(Colors.Grey.Darken1);
                });
            });
        });
        return doc.GeneratePdf();
    }
}
