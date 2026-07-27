using ClosedXML.Excel;
using Microsoft.Data.Sqlite;

namespace KoopTakip;

/// <summary>ClosedXML ile .xlsx üretimi.</summary>
public static class Excel
{
    private static readonly string DateFmt = "dd.MM.yyyy";
    private static readonly string MoneyFmt = "#,##0.00 ₺";

    /// <summary>Tek bir üyenin ayrıntılı defteri.</summary>
    public static byte[] MemberLedger(SqliteConnection con, long userId, List<Ledger.RatePeriod> periods)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT kod,name FROM users WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", userId);
        string kod = "", name = "";
        using (var r = cmd.ExecuteReader())
            if (r.Read()) { kod = r.IsDBNull(0) ? "" : r.GetString(0); name = r.GetString(1); }

        var L = Ledger.ForUser(con, userId, periods);

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Defter");
        ws.Cell(1, 1).Value = $"Üye: {name}  (Kod: {kod})";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Range(1, 1, 1, 8).Merge();

        var head = new[] { "Tarih", "İşlem", "Tip", "Açıklama", "Borç", "Ödeme", "Faiz", "Bakiye" };
        int hr = 3;
        for (int i = 0; i < head.Length; i++)
        {
            var c = ws.Cell(hr, i + 1);
            c.Value = head[i];
            c.Style.Font.Bold = true;
            c.Style.Fill.BackgroundColor = XLColor.FromHtml("#2563eb");
            c.Style.Font.FontColor = XLColor.White;
        }

        int row = hr + 1;
        foreach (var x in L.Rows)
        {
            ws.Cell(row, 1).Value = DateTime.Parse(x.Date);
            ws.Cell(row, 1).Style.DateFormat.Format = DateFmt;
            ws.Cell(row, 2).Value = x.Kind == "borc" ? "Borç" : x.Kind == "odeme" ? "Ödeme" : "Faiz";
            ws.Cell(row, 3).Value = x.Type;
            ws.Cell(row, 4).Value = x.Desc;
            if (x.Borc != 0) ws.Cell(row, 5).Value = x.Borc;
            if (x.Odeme != 0) ws.Cell(row, 6).Value = x.Odeme;
            if (x.Faiz != 0) ws.Cell(row, 7).Value = x.Faiz;
            ws.Cell(row, 8).Value = x.Bal;
            for (int c = 5; c <= 8; c++) ws.Cell(row, c).Style.NumberFormat.Format = MoneyFmt;
            row++;
        }

        // Toplamlar
        row++;
        void Total(string label, double val, string color)
        {
            ws.Cell(row, 7).Value = label;
            ws.Cell(row, 7).Style.Font.Bold = true;
            ws.Cell(row, 8).Value = val;
            ws.Cell(row, 8).Style.NumberFormat.Format = MoneyFmt;
            ws.Cell(row, 8).Style.Font.Bold = true;
            ws.Cell(row, 8).Style.Font.FontColor = XLColor.FromHtml(color);
            row++;
        }
        Total("Toplam Borç", L.TBorc, "#b91c1c");
        Total("Toplam Ödeme", L.TOdeme, "#15803d");
        Total("Toplam Faiz", L.TFaiz, "#b45309");
        Total("Kalan Bakiye", L.Bal, L.Bal > 0.005 ? "#b91c1c" : "#15803d");

        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    /// <summary>Tüm üyelerin özet tablosu.</summary>
    public static byte[] Summary(SqliteConnection con, List<Ledger.RatePeriod> periods)
    {
        var members = new List<(long id, string kod, string name, string email)>();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "SELECT id,kod,name,email FROM users WHERE is_admin=0 ORDER BY kod,name";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                members.Add((r.GetInt64(0), r.IsDBNull(1) ? "" : r.GetString(1), r.GetString(2), r.IsDBNull(3) ? "" : r.GetString(3)));
        }

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Özet");
        var head = new[] { "Kod", "Ad Soyad", "E-posta", "Toplam Borç", "Toplam Ödeme", "Toplam Faiz", "Kalan Bakiye" };
        for (int i = 0; i < head.Length; i++)
        {
            var c = ws.Cell(1, i + 1);
            c.Value = head[i];
            c.Style.Font.Bold = true;
            c.Style.Fill.BackgroundColor = XLColor.FromHtml("#2563eb");
            c.Style.Font.FontColor = XLColor.White;
        }

        int row = 2;
        double gB = 0, gO = 0, gF = 0, gK = 0;
        foreach (var m in members)
        {
            var L = Ledger.ForUser(con, m.id, periods);
            ws.Cell(row, 1).Value = m.kod;
            ws.Cell(row, 2).Value = m.name;
            ws.Cell(row, 3).Value = m.email;
            ws.Cell(row, 4).Value = L.TBorc;
            ws.Cell(row, 5).Value = L.TOdeme;
            ws.Cell(row, 6).Value = L.TFaiz;
            ws.Cell(row, 7).Value = L.Bal;
            for (int c = 4; c <= 7; c++) ws.Cell(row, c).Style.NumberFormat.Format = MoneyFmt;
            gB += L.TBorc; gO += L.TOdeme; gF += L.TFaiz; gK += L.Bal;
            row++;
        }
        ws.Cell(row, 2).Value = "GENEL TOPLAM";
        ws.Cell(row, 2).Style.Font.Bold = true;
        ws.Cell(row, 4).Value = gB; ws.Cell(row, 5).Value = gO; ws.Cell(row, 6).Value = gF; ws.Cell(row, 7).Value = gK;
        for (int c = 4; c <= 7; c++) { ws.Cell(row, c).Style.NumberFormat.Format = MoneyFmt; ws.Cell(row, c).Style.Font.Bold = true; }

        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    /// <summary>Toplu ödeme yüklemesi için, mevcut bir üyeden alınan örnek satırla birlikte boş şablon üretir.</summary>
    public static byte[] BulkPaymentTemplate(SqliteConnection con)
    {
        string exKod = "A-101", exName = "Örnek Üye";
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "SELECT kod,name FROM users WHERE is_admin=0 AND kod IS NOT NULL AND kod<>'' ORDER BY kod LIMIT 1";
            using var r = cmd.ExecuteReader();
            if (r.Read()) { exKod = r.GetString(0); exName = r.GetString(1); }
        }

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Toplu Ödeme");
        var head = new[] { "Üye Kodu", "Tarih", "Tutar", "Tip", "Açıklama" };
        for (int i = 0; i < head.Length; i++)
        {
            var c = ws.Cell(1, i + 1);
            c.Value = head[i];
            c.Style.Font.Bold = true;
            c.Style.Fill.BackgroundColor = XLColor.FromHtml("#2563eb");
            c.Style.Font.FontColor = XLColor.White;
        }

        ws.Cell(2, 1).Value = exKod;
        ws.Cell(2, 2).Value = DateTime.Now.Date;
        ws.Cell(2, 2).Style.DateFormat.Format = DateFmt;
        ws.Cell(2, 3).Value = 1000;
        ws.Cell(2, 3).Style.NumberFormat.Format = "#,##0.00";
        ws.Cell(2, 4).Value = "ÖDEME";
        ws.Cell(2, 5).Value = $"Örnek satır — {exName} ({exKod}) için ödeme kaydı. Bu satırı silip kendi verilerinizi girin.";
        var exRange = ws.Range(2, 1, 2, 5);
        exRange.Style.Font.FontColor = XLColor.FromHtml("#888888");
        exRange.Style.Font.Italic = true;

        ws.Columns().AdjustToContents();
        ws.Column(5).Width = 55;
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public record BulkPayRow(int RowNum, string? Kod, string? DateRaw, string? AmountRaw, string? Type, string? Desc);

    /// <summary>Yüklenen toplu ödeme dosyasındaki satırları ham metin olarak okur (2. satırdan itibaren; başlık atlanır).</summary>
    public static List<BulkPayRow> ParseBulkPaymentSheet(Stream fileStream)
    {
        var rows = new List<BulkPayRow>();
        using var wb = new XLWorkbook(fileStream);
        var ws = wb.Worksheets.First();
        var used = ws.RangeUsed();
        if (used == null) return rows;
        int lastRow = used.LastRow().RowNumber();
        for (int r = 2; r <= lastRow; r++)
        {
            var kod = ws.Cell(r, 1).GetString().Trim();
            var dateCellStr = ws.Cell(r, 2).GetString().Trim();
            var amountCellStr = ws.Cell(r, 3).GetString().Trim();
            var type = ws.Cell(r, 4).GetString().Trim();
            var desc = ws.Cell(r, 5).GetString().Trim();
            if (string.IsNullOrWhiteSpace(kod) && string.IsNullOrWhiteSpace(dateCellStr) && string.IsNullOrWhiteSpace(amountCellStr))
                continue; // tamamen boş satır

            string dateRaw = dateCellStr;
            var dateCell = ws.Cell(r, 2);
            if (dateCell.DataType == XLDataType.DateTime) dateRaw = dateCell.GetDateTime().ToString("yyyy-MM-dd");

            string amountRaw = amountCellStr;
            var amountCell = ws.Cell(r, 3);
            if (amountCell.DataType == XLDataType.Number) amountRaw = amountCell.GetDouble().ToString(System.Globalization.CultureInfo.InvariantCulture);

            rows.Add(new BulkPayRow(r, kod, dateRaw, amountRaw, type, desc));
        }
        return rows;
    }

    public record BankStmtRow(int RowNum, string? DateRaw, string? Description, double? Amount);

    /// <summary>Banka ekstresi (İşlem Tarihi, Açıklama, İşlem Tutarı) satırlarını ham olarak okur.</summary>
    public static List<BankStmtRow> ParseBankStatementSheet(Stream fileStream)
    {
        var rows = new List<BankStmtRow>();
        using var wb = new XLWorkbook(fileStream);
        var ws = wb.Worksheets.First();
        var used = ws.RangeUsed();
        if (used == null) return rows;
        int lastRow = used.LastRow().RowNumber();
        for (int r = 2; r <= lastRow; r++)
        {
            var dateCell = ws.Cell(r, 1);
            var descCell = ws.Cell(r, 2);
            var amountCell = ws.Cell(r, 3);

            string dateRaw = dateCell.DataType == XLDataType.DateTime
                ? dateCell.GetDateTime().ToString("dd.MM.yyyy")
                : dateCell.GetString().Trim();
            string? desc = descCell.GetString().Trim();
            double? amount = amountCell.DataType == XLDataType.Number ? amountCell.GetDouble()
                : double.TryParse(amountCell.GetString().Trim().Replace(",", "."), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var av) ? av : (double?)null;

            if (string.IsNullOrWhiteSpace(dateRaw) && string.IsNullOrWhiteSpace(desc) && amount == null)
                continue; // tamamen boş satır

            rows.Add(new BankStmtRow(r, dateRaw, desc, amount));
        }
        return rows;
    }

    /// <summary>Yapay zeka asistanının ürettiği rastgele sütun/satır yapısındaki bir raporu .xlsx olarak üretir.</summary>
    public static byte[] GenericReport(string title, List<string> columns, List<Dictionary<string, object?>> rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Rapor");
        ws.Cell(1, 1).Value = title;
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 13;
        if (columns.Count > 0) ws.Range(1, 1, 1, columns.Count).Merge();

        int hr = 3;
        for (int i = 0; i < columns.Count; i++)
        {
            var c = ws.Cell(hr, i + 1);
            c.Value = columns[i];
            c.Style.Font.Bold = true;
            c.Style.Fill.BackgroundColor = XLColor.FromHtml("#2563eb");
            c.Style.Font.FontColor = XLColor.White;
        }

        int row = hr + 1;
        foreach (var r in rows)
        {
            for (int i = 0; i < columns.Count; i++)
            {
                var cell = ws.Cell(row, i + 1);
                var val = r.TryGetValue(columns[i], out var v) ? v : null;
                if (val is double dv) { cell.Value = dv; cell.Style.NumberFormat.Format = "#,##0.00"; }
                else if (val is bool bv) cell.Value = bv ? "Evet" : "Hayır";
                else cell.Value = val?.ToString() ?? "";
            }
            row++;
        }

        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }
}
