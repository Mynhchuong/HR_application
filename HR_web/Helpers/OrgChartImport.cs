using System.Text.RegularExpressions;
using ClosedXML.Excel;

namespace HR_web.Helpers;

// Nhập Excel Sơ đồ tổ chức (24/12/2026, HR yêu cầu). HR tải file mẫu của sơ đồ đang mở -> sửa -> nhập lại; HR_api (node-import)
// kiểm tra + so sánh + ghi. Mỗi hộp 1 dòng, cấp trên ghi bằng STT dòng; cột "Mã hộp" giữ hộp cũ; file = toàn bộ sơ đồ.
public static class OrgChartImport
{
    public record Row(int RowNo, string? Stt, string? ParentStt, string? Type, string? Empcd, string? Level, string? Title, int? NodeId);

    const int HeaderRow = 5;
    static readonly string[] Headers = { "STT", "STT cấp trên", "Loại", "Mã NV", "Họ tên (tự tra, không cần nhập)", "Cấp bậc", "Chức năng / khu vực", "Mã hộp (đừng sửa)" };

    public static byte[] BuildTemplate(int chartId, string chartName, int revision, List<OrgChartExcel.Node> nodes, DateTime now)
    {
        using var wb = new XLWorkbook();
        wb.Style.Font.FontName = "Arial"; wb.Style.Font.FontSize = 10;
        var ws = wb.Worksheets.Add("So do");
        ws.Cell(1, 1).Value = $"NHẬP SƠ ĐỒ — {chartName}";
        ws.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(13);
        ws.Cell(2, 1).Value = $"Mã sơ đồ: {chartId}  ·  lần sửa {revision}  ·  tải lúc {now:dd/MM/yyyy HH:mm}  (đừng sửa dòng này)";
        ws.Cell(2, 1).Style.Font.SetFontColor(XLColor.Gray);
        ws.Cell(3, 1).Value = "Mỗi hộp 1 dòng. Cấp trên = STT của dòng cấp trên (để trống = hộp trên cùng). Thêm hộp: thêm dòng, để trống Mã hộp. "
                            + "Xoá dòng = bỏ hộp khỏi sơ đồ. Thứ tự dòng = thứ tự trái → phải. Xem sheet Hướng dẫn.";
        ws.Cell(3, 1).Style.Font.SetFontColor(XLColor.FromHtml("#BE185D"));

        for (int i = 0; i < Headers.Length; i++) ws.Cell(HeaderRow, i + 1).Value = Headers[i];
        var hdr = ws.Range(HeaderRow, 1, HeaderRow, Headers.Length);
        hdr.Style.Font.SetBold().Font.SetFontColor(XLColor.White).Fill.SetBackgroundColor(XLColor.FromHtml("#334155"));
        hdr.Style.Alignment.WrapText = true;

        // thứ tự cây (cha trước con, anh em theo thứ tự trên sơ đồ); STT = số dòng 1..N
        var ordered = OrgChartExcel.Ordered(nodes);
        var stt = ordered.Select((n, i) => (n.Id, i + 1)).ToDictionary(x => x.Id, x => x.Item2);
        var byId = nodes.ToDictionary(n => n.Id);
        int Depth(OrgChartExcel.Node n) { int d = 0; var p = n.ParentId; while (p is int pid && byId.TryGetValue(pid, out var pn) && d < 30) { d++; p = pn.ParentId; } return d; }
        int r = HeaderRow + 1;
        foreach (var n in ordered)
        {
            ws.Cell(r, 1).Value = stt[n.Id];
            if (n.ParentId is int pid && stt.TryGetValue(pid, out var ps)) ws.Cell(r, 2).Value = ps;
            ws.Cell(r, 3).Value = n.Type == "GROUP" ? "Nhóm" : n.Type == "VACANT" ? "Trống" : "Người";
            ws.Cell(r, 4).SetValue(n.Empcd ?? "");
            ws.Cell(r, 5).Value = n.Type == "GROUP" ? (n.Title ?? "") : n.Type == "VACANT" ? "(vị trí trống)" : (n.Name ?? "");
            ws.Cell(r, 5).Style.Alignment.Indent = Math.Min(Depth(n), 15);
            if (n.Resigned) ws.Cell(r, 5).Style.Font.SetFontColor(XLColor.Red);
            ws.Cell(r, 6).Value = n.Level ?? "";
            ws.Cell(r, 7).Value = n.Title ?? "";
            ws.Cell(r, 8).Value = n.Id;
            r++;
        }
        int last = Math.Max(r + 500, 2000);
        ws.Range(HeaderRow + 1, 4, last, 4).Style.NumberFormat.Format = "@";                  // mã NV giữ số 0 đầu
        ws.Range(HeaderRow + 1, 5, last, 5).Style.Font.SetFontColor(XLColor.FromHtml("#475569"));
        ws.Range(HeaderRow + 1, 8, last, 8).Style.Font.SetFontColor(XLColor.Gray);
        ws.Range(HeaderRow + 1, 3, last, 3).CreateDataValidation().List("\"Người,Trống,Nhóm\"", true);
        ws.Column(1).Width = 7; ws.Column(2).Width = 9; ws.Column(3).Width = 9; ws.Column(4).Width = 12;
        ws.Column(5).Width = 36; ws.Column(6).Width = 18; ws.Column(7).Width = 34; ws.Column(8).Width = 11;
        ws.Row(HeaderRow).Height = 30;
        ws.SheetView.FreezeRows(HeaderRow);
        ws.Range(HeaderRow, 1, Math.Max(r - 1, HeaderRow), Headers.Length).SetAutoFilter();

        var g = wb.Worksheets.Add("Huong dan");
        string[] lines =
        {
            "CÁCH NHẬP SƠ ĐỒ BẰNG EXCEL",
            "",
            "1. Trên trang Sơ đồ tổ chức, mở đúng sơ đồ → Quản trị → Tải file mẫu (file có sẵn sơ đồ hiện tại).",
            "2. Sửa trong sheet “So do”, mỗi hộp 1 dòng:",
            "   • STT: số dòng, không được trùng.",
            "   • STT cấp trên: STT của hộp cấp trên. Để trống = hộp trên cùng của sơ đồ.",
            "   • Loại: Người (có mã NV) / Trống (vị trí chưa có người) / Nhóm (khối, phòng, khu vực — không có mã NV).",
            "   • Mã NV: chỉ với Loại = Người. Họ tên tự lấy từ hồ sơ, cột Họ tên chỉ để xem.",
            "   • Cấp bậc, Chức năng / khu vực: không bắt buộc.",
            "   • Mã hộp: ĐỪNG sửa. Hộp mới thì để trống. Chép dòng thì xoá Mã hộp ở dòng chép.",
            "3. Đổi cấp trên: sửa cột STT cấp trên. Đổi người: sửa Mã NV. Bỏ hộp: xoá cả dòng.",
            "4. Thứ tự các hộp cùng cấp trên (trái → phải) = thứ tự dòng trong file.",
            "5. Quản trị → Nhập Excel → chọn file → xem trước (thêm / sửa / chuyển / ẩn, dòng lỗi tô đỏ) → Lưu.",
            "   Còn dòng lỗi thì không lưu được. Hộp không còn trong file sẽ bị ẩn khỏi sơ đồ.",
            "",
            "Ví dụ:",
        };
        for (int i = 0; i < lines.Length; i++) g.Cell(i + 1, 1).Value = lines[i];
        g.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(13);
        string[,] ex =
        {
            { "STT", "STT cấp trên", "Loại", "Mã NV", "Cấp bậc", "Chức năng / khu vực" },
            { "1", "", "Người", "12345678", "MANAGER", "Phòng Nhân sự" },
            { "2", "1", "Nhóm", "", "", "Tuyển dụng" },
            { "3", "2", "Người", "23456789", "STAFF", "Tuyển dụng" },
            { "4", "2", "Trống", "", "STAFF", "Tuyển dụng" },
            { "5", "1", "Người", "34567890", "SUPERVISOR", "Lương" },
        };
        int er = lines.Length + 1;
        for (int i = 0; i < ex.GetLength(0); i++)
            for (int j = 0; j < ex.GetLength(1); j++)
                g.Cell(er + i, j + 1).SetValue(ex[i, j]);
        g.Range(er, 1, er, 6).Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#E2E8F0"));
        g.Column(1).Width = 9; g.Column(2).Width = 13; g.Column(3).Width = 9; g.Column(4).Width = 12; g.Column(5).Width = 14; g.Column(6).Width = 24;

        ws.SetTabActive();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    // Đọc file: tìm dòng tiêu đề có "STT" ở 15 dòng đầu của sheet đầu tiên có tiêu đề đó; cột nhận theo tên tiêu đề (đổi thứ tự cột vẫn được).
    public static (List<Row> Rows, int? ChartId, string? Error) Parse(Stream file)
    {
        XLWorkbook wb;
        try { wb = new XLWorkbook(file); }
        catch { return (new(), null, "Không đọc được file — cần file .xlsx (lưu lại bằng Excel nếu đang là .xls)"); }
        using (wb)
        {
            foreach (var ws in wb.Worksheets)
            {
                int? chartId = null; int hRow = 0;
                var col = new Dictionary<string, int>();
                for (int r = 1; r <= 15 && hRow == 0; r++)
                {
                    for (int c = 1; c <= 20; c++)
                    {
                        var t = ws.Cell(r, c).GetFormattedString().Trim();
                        var m = Regex.Match(t, @"Mã sơ đồ:\s*(\d+)");
                        if (m.Success) chartId = int.Parse(m.Groups[1].Value);
                        var k = Key(t);
                        if (k != null && !col.ContainsKey(k)) col[k] = c;
                    }
                    if (col.ContainsKey("stt") && col.ContainsKey("parent")) hRow = r; else col.Clear();
                }
                if (hRow == 0) continue;
                var rows = new List<Row>();
                int lastRow = ws.LastRowUsed()?.RowNumber() ?? hRow;
                string? Get(int r, string k) => col.TryGetValue(k, out var c) ? NullIfEmpty(ws.Cell(r, c).GetFormattedString()) : null;
                for (int r = hRow + 1; r <= lastRow; r++)
                {
                    var row = new Row(r, Get(r, "stt"), Get(r, "parent"), Get(r, "type"), Get(r, "empcd"), Get(r, "level"), Get(r, "title"),
                        int.TryParse(Get(r, "node"), out var nid) ? nid : null);
                    if (row.Stt == null && row.ParentStt == null && row.Type == null && row.Empcd == null && row.Level == null && row.Title == null && row.NodeId == null) continue;
                    rows.Add(row);
                }
                return (rows, chartId, rows.Count == 0 ? "File không có dòng hộp nào dưới tiêu đề" : null);
            }
            return (new(), null, "Không thấy dòng tiêu đề (STT, STT cấp trên, Loại, Mã NV...) — hãy dùng file mẫu tải từ trang");
        }
    }

    static string? NullIfEmpty(string? s) { s = s?.Trim(); return string.IsNullOrEmpty(s) ? null : s; }

    static string? Key(string header)
    {
        var h = header.ToLowerInvariant();
        if (h.StartsWith("stt cấp trên") || h.StartsWith("stt cap tren")) return "parent";
        if (h == "stt") return "stt";
        if (h.StartsWith("loại") || h.StartsWith("loai")) return "type";
        if (h.StartsWith("mã nv") || h.StartsWith("ma nv")) return "empcd";
        if (h.StartsWith("cấp bậc") || h.StartsWith("cap bac")) return "level";
        if (h.StartsWith("chức năng") || h.StartsWith("chuc nang")) return "title";
        if (h.StartsWith("mã hộp") || h.StartsWith("ma hop")) return "node";
        return null;
    }
}
