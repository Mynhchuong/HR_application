using System.Text.RegularExpressions;
using ClosedXML.Excel;

namespace HR_web.Helpers;

// Nhập Excel Sơ đồ tổ chức theo DANH SÁCH NGƯỜI (viết lại 25/12/2026). Bản 24/12 dùng STT dòng + "Mã hộp" — HR không hiểu,
// dán danh sách đè cột, để trống cấp trên -> lưu là phẳng cả sơ đồ. Giờ HR chỉ cần các cột tự hiểu:
//   Mã NV · Mã NV cấp trên (tuỳ chọn) · Cấp bậc · Chức năng · Xoá (ghi X)
// Ô trống = giữ như cũ. Người mới không ghi cấp trên -> nhóm "Chưa xếp chỗ" để HR kéo thả trên sơ đồ. Không tự xoá ai.
// 26/12/2026 thêm cột "Nhóm / Division": ghi tên nhóm -> người vào hộp Nhóm tên đó ngay dưới cấp trên; chưa có thì TẠO MỚI.
// Đọc theo TÊN cột (đổi thứ tự cột vẫn được); file mẫu cũ (có STT / Loại / Mã hộp) cũng đọc được — chỉ lấy các cột trên.
public static class OrgChartImport
{
    public record Row(int RowNo, string? Empcd, string? Boss, string? Level, string? Title, bool Delete, string? Group = null);

    const int HeaderRow = 5;
    const string UnplacedTitle = "Chưa xếp chỗ";   // trùng HR_api OrgChartController.UnplacedTitle
    static readonly string[] Headers =
    {
        "Mã NV", "Họ tên (tự tra, không cần nhập)", "Mã NV cấp trên", "Tên cấp trên (tự tra)",
        "Nhóm / Division", "Cấp bậc", "Chức năng / khu vực", "Xoá (ghi X)"
    };

    public static byte[] BuildTemplate(int chartId, string chartName, int revision, List<OrgChartExcel.Node> nodes, DateTime now)
    {
        using var wb = new XLWorkbook();
        wb.Style.Font.FontName = "Arial"; wb.Style.Font.FontSize = 10;
        var ws = wb.Worksheets.Add("Danh sach");
        ws.Cell(1, 1).Value = $"NHẬP SƠ ĐỒ — {chartName}";
        ws.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(13);
        ws.Cell(2, 1).Value = $"Mã sơ đồ: {chartId}  ·  lần sửa {revision}  ·  tải lúc {now:dd/MM/yyyy HH:mm}  (đừng sửa dòng này)";
        ws.Cell(2, 1).Style.Font.SetFontColor(XLColor.Gray);
        ws.Cell(3, 1).Value = "Mỗi người 1 dòng. Ô để trống = giữ như cũ. Đổi cấp trên: ghi Mã NV của cấp trên mới. "
                            + "Thêm người: thêm dòng (không ghi cấp trên thì vào nhóm “Chưa xếp chỗ”, kéo vào đúng chỗ trên sơ đồ). "
                            + "Bỏ người: ghi X ở cột Xoá. Người không có trong file vẫn giữ nguyên. "
                            + "Nhóm / Division: ghi tên nhóm (vd C&B) → người vào nhóm đó dưới cấp trên, chưa có nhóm thì tự tạo.";
        ws.Cell(3, 1).Style.Font.SetFontColor(XLColor.FromHtml("#BE185D"));

        for (int i = 0; i < Headers.Length; i++) ws.Cell(HeaderRow, i + 1).Value = Headers[i];
        var hdr = ws.Range(HeaderRow, 1, HeaderRow, Headers.Length);
        hdr.Style.Font.SetBold().Font.SetFontColor(XLColor.White).Fill.SetBackgroundColor(XLColor.FromHtml("#334155"));
        hdr.Style.Alignment.WrapText = true;

        // người theo thứ tự cây; cấp trên = người gần nhất phía trên (bỏ qua hộp Trống / Nhóm)
        var byId = nodes.ToDictionary(n => n.Id);
        OrgChartExcel.Node? Boss(OrgChartExcel.Node n)
        {
            var p = n.ParentId; int guard = 0;
            while (p is int pid && byId.TryGetValue(pid, out var pn) && guard++ < 200)
            {
                if (pn.Type == "PERSON" && !string.IsNullOrEmpty(pn.Empcd)) return pn;
                p = pn.ParentId;
            }
            return null;
        }
        // nhóm của người = hộp Nhóm gần nhất phía trên, trước khi gặp cấp trên (bỏ nhóm "Chưa xếp chỗ")
        string? Group(OrgChartExcel.Node n)
        {
            var p = n.ParentId; int guard = 0;
            while (p is int pid && byId.TryGetValue(pid, out var pn) && guard++ < 200)
            {
                if (pn.Type == "PERSON" && !string.IsNullOrEmpty(pn.Empcd)) return null;
                if (pn.Type == "GROUP") { var g = pn.Title ?? pn.Level; return g == UnplacedTitle ? null : g; }
                p = pn.ParentId;
            }
            return null;
        }
        int r = HeaderRow + 1;
        foreach (var n in OrgChartExcel.Ordered(nodes).Where(n => n.Type == "PERSON" && !string.IsNullOrEmpty(n.Empcd)))
        {
            var bs = Boss(n);
            ws.Cell(r, 1).SetValue(n.Empcd ?? "");
            ws.Cell(r, 2).Value = n.Name ?? "";
            if (n.Resigned) ws.Cell(r, 2).Style.Font.SetFontColor(XLColor.Red);
            ws.Cell(r, 3).SetValue(bs?.Empcd ?? "");
            ws.Cell(r, 4).Value = bs?.Name ?? "";
            ws.Cell(r, 5).Value = Group(n) ?? "";
            ws.Cell(r, 6).Value = n.Level ?? "";
            ws.Cell(r, 7).Value = n.Title ?? "";
            r++;
        }
        int last = Math.Max(r + 500, 2000);
        ws.Range(HeaderRow + 1, 1, last, 1).Style.NumberFormat.Format = "@";   // mã NV giữ số 0 đầu
        ws.Range(HeaderRow + 1, 3, last, 3).Style.NumberFormat.Format = "@";
        ws.Range(HeaderRow + 1, 2, last, 2).Style.Font.SetFontColor(XLColor.FromHtml("#475569"));
        ws.Range(HeaderRow + 1, 4, last, 4).Style.Font.SetFontColor(XLColor.FromHtml("#475569"));
        ws.Range(HeaderRow + 1, 8, last, 8).CreateDataValidation().List("\"X\"", true);
        ws.Column(1).Width = 12; ws.Column(2).Width = 30; ws.Column(3).Width = 14; ws.Column(4).Width = 28;
        ws.Column(5).Width = 22; ws.Column(6).Width = 18; ws.Column(7).Width = 32; ws.Column(8).Width = 10;
        ws.Row(HeaderRow).Height = 30;
        ws.SheetView.FreezeRows(HeaderRow);
        ws.Range(HeaderRow, 1, Math.Max(r - 1, HeaderRow), Headers.Length).SetAutoFilter();

        var g = wb.Worksheets.Add("Huong dan");
        string[] lines =
        {
            "CÁCH NHẬP SƠ ĐỒ BẰNG EXCEL",
            "",
            "1. Trên trang Sơ đồ tổ chức, mở đúng sơ đồ → Quản trị → Tải file mẫu (có sẵn danh sách người hiện tại).",
            "2. Sửa trong sheet “Danh sach”, mỗi người 1 dòng. Cột Họ tên / Tên cấp trên chỉ để xem, không cần nhập.",
            "   • Ô để TRỐNG = giữ như cũ (không đổi gì).",
            "   • Đổi cấp trên: ghi Mã NV của cấp trên mới vào cột “Mã NV cấp trên”.",
            "   • Đổi cấp bậc / chức năng: sửa ô tương ứng.",
            "   • Thêm người: thêm 1 dòng với Mã NV. Có ghi cấp trên thì vào dưới người đó; không ghi thì vào nhóm “Chưa xếp chỗ”.",
            "   • Bỏ người khỏi sơ đồ: ghi X ở cột “Xoá”. Cấp dưới của người đó được đưa lên cấp trên kế tiếp.",
            "   • Nhóm / Division (vd C&B, Insurance): ghi tên nhóm → người vào hộp nhóm đó ngay dưới cấp trên.",
            "     Cấp trên chưa có nhóm tên đó thì TỰ TẠO nhóm mới. Ô trống = giữ như cũ. Người mới dùng nhóm thì phải ghi Mã NV cấp trên.",
            "   • Người không có trong file: GIỮ NGUYÊN (không bị xoá). Vị trí trống / nhóm: chỉnh trực tiếp trên sơ đồ.",
            "   • Sắp xếp, lọc, đổi thứ tự dòng thoải mái — hệ thống khớp theo Mã NV.",
            "3. Quản trị → Nhập Excel → chọn file → xem trước (thêm / chuyển / sửa / ẩn, dòng lỗi tô đỏ) → Lưu.",
            "4. Người ở nhóm “Chưa xếp chỗ”: kéo thả vào đúng cấp trên ngay trên sơ đồ.",
            "",
            "Ví dụ:",
        };
        for (int i = 0; i < lines.Length; i++) g.Cell(i + 1, 1).Value = lines[i];
        g.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(13);
        string[,] ex =
        {
            { "Mã NV", "Mã NV cấp trên", "Nhóm / Division", "Cấp bậc", "Chức năng / khu vực", "Xoá", "Ý nghĩa" },
            { "12345678", "", "", "", "", "", "Giữ nguyên" },
            { "23456789", "34567890", "", "", "", "", "Chuyển xuống dưới 34567890" },
            { "45678901", "", "", "SUPERVISOR", "", "", "Đổi cấp bậc" },
            { "56789012", "", "", "", "", "", "Người mới → nhóm “Chưa xếp chỗ”" },
            { "78901234", "34567890", "C&B", "", "", "", "Vào nhóm C&B dưới 34567890 (chưa có nhóm thì tự tạo)" },
            { "67890123", "", "", "", "", "X", "Bỏ khỏi sơ đồ" },
        };
        int er = lines.Length + 1;
        for (int i = 0; i < ex.GetLength(0); i++)
            for (int j = 0; j < ex.GetLength(1); j++)
                g.Cell(er + i, j + 1).SetValue(ex[i, j]);
        g.Range(er, 1, er, 7).Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#E2E8F0"));
        g.Column(1).Width = 12; g.Column(2).Width = 16; g.Column(3).Width = 16; g.Column(4).Width = 14; g.Column(5).Width = 22; g.Column(6).Width = 8; g.Column(7).Width = 44;

        ws.SetTabActive();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    // Đọc file: tìm dòng tiêu đề có "Mã NV" ở 15 dòng đầu của sheet đầu tiên có tiêu đề đó; cột nhận theo tên.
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
                    for (int c = 1; c <= 25; c++)
                    {
                        var t = ws.Cell(r, c).GetFormattedString().Trim();
                        var m = Regex.Match(t, @"Mã sơ đồ:\s*(\d+)");
                        if (m.Success) chartId = int.Parse(m.Groups[1].Value);
                        var k = Key(t);
                        if (k != null && !col.ContainsKey(k)) col[k] = c;
                    }
                    if (col.ContainsKey("empcd")) hRow = r; else col.Clear();
                }
                if (hRow == 0) continue;
                var rows = new List<Row>();
                int lastRow = ws.LastRowUsed()?.RowNumber() ?? hRow;
                string? Get(int r, string k) => col.TryGetValue(k, out var c) ? NullIfEmpty(ws.Cell(r, c).GetFormattedString()) : null;
                for (int r = hRow + 1; r <= lastRow; r++)
                {
                    var emp = Get(r, "empcd");
                    if (emp == null) continue;   // dòng vị trí trống / nhóm của file mẫu cũ, dòng trống
                    var del = Get(r, "delete");
                    rows.Add(new Row(r, emp, Get(r, "boss"), Get(r, "level"), Get(r, "title"),
                        del != null && (del.Equals("x", StringComparison.OrdinalIgnoreCase) || del.Equals("xoá", StringComparison.OrdinalIgnoreCase)
                                        || del.Equals("xóa", StringComparison.OrdinalIgnoreCase) || del == "1"), Get(r, "group")));
                }
                return (rows, chartId, rows.Count == 0 ? "File không có dòng nào có Mã NV dưới tiêu đề" : null);
            }
            return (new(), null, "Không thấy dòng tiêu đề có cột “Mã NV” — hãy dùng file mẫu tải từ trang");
        }
    }

    static string? NullIfEmpty(string? s) { s = s?.Trim(); return string.IsNullOrEmpty(s) ? null : s; }

    static string? Key(string header)
    {
        var h = header.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormC);
        // thứ tự quan trọng: "mã nv cấp trên" phải bắt TRƯỚC "mã nv"
        if (h.StartsWith("mã nv cấp trên") || h.StartsWith("ma nv cap tren") || h.StartsWith("cấp trên (mã") || h == "cấp trên") return "boss";
        if (h.StartsWith("mã nv") || h.StartsWith("ma nv")) return "empcd";
        if (h.StartsWith("cấp bậc") || h.StartsWith("cap bac")) return "level";
        if (h.StartsWith("chức năng") || h.StartsWith("chuc nang")) return "title";
        if (h.StartsWith("nhóm") || h.StartsWith("nhom") || h.StartsWith("division")) return "group";
        if (h.StartsWith("xoá") || h.StartsWith("xóa") || h.StartsWith("xoa")) return "delete";
        return null;   // STT, STT cấp trên, Loại, Họ tên, Mã hộp (file mẫu cũ) -> bỏ qua
    }
}
