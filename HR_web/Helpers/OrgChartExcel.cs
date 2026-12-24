using ClosedXML.Excel;
using Newtonsoft.Json.Linq;

namespace HR_web.Helpers;

// Xuất Excel Sơ đồ tổ chức (12/12/2026) — HR xuất 1 file cho TẤT CẢ sơ đồ đang hiện, có ảnh, giống 3 file vẽ tay cũ:
//   - Sheet "Danh sách": mọi hộp của mọi sơ đồ (lọc / đối chiếu nhanh).
//   - Mỗi sơ đồ 1 sheet: cây từ trên xuống, hộp = 4 cột hẹp × 5 dòng (ảnh / tên / cấp bậc / chức năng / mã), đường nối bằng viền ô.
// Bố cục: lá xếp lần lượt cách nhau 5 cột; cấp trên đặt giữa con đầu và con cuối. Tâm hộp = mép trái cột P,
// nên đường dọc = viền phải cột P-1, thanh ngang = viền trên các ô từ tâm con đầu tới tâm con cuối.
public static class OrgChartExcel
{
    public record Node(int Id, int? ParentId, string Type, string? Level, string? Title, string? Empcd, string? Name,
                       string? Position, bool Resigned, int Sort);
    public record Chart(int Id, string Name, int Revision, DateTime? RevisedDt, List<Node> Nodes);

    public static List<Node> ParseNodes(JArray? arr) => (arr ?? new JArray()).Select(n => new Node(
        (int)n["id"]!, (int?)n["parentId"], (string?)n["type"] ?? "PERSON", (string?)n["level"], (string?)n["title"], (string?)n["empcd"],
        (string?)n["nameU"], (string?)n["position"], (bool?)n["resigned"] ?? false, (int?)n["sort"] ?? 0)).ToList();

    const int Step = 5, Half = 2, Band = 7, Top = 4;          // 5 cột / lá, hộp rộng 4 cột (P-2..P+1), 7 dòng / cấp
    const double ColW = 5.0;                                   // ~40px / cột -> hộp ~160px
    const int PhotoW = 54, PhotoH = 64, BoxPx = 160;
    static readonly XLColor Line = XLColor.FromHtml("#94A3B8"), Pink = XLColor.FromHtml("#BE185D");

    public static byte[] Build(List<Chart> charts, IReadOnlyDictionary<string, byte[]> photos, DateTime now)
    {
        using var wb = new XLWorkbook();
        wb.Style.Font.FontName = "Arial"; wb.Style.Font.FontSize = 9;
        BuildList(wb, charts, now);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Danh sách" };
        foreach (var c in charts) BuildTree(wb.Worksheets.Add(SheetName(c.Name, used)), c, photos, now);
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    static string Display(Node n) => n.Type == "GROUP" ? (n.Title ?? n.Level ?? "") : n.Type == "VACANT" ? "VACANT" : (n.Name ?? n.Title ?? n.Empcd ?? "");

    static void BuildList(XLWorkbook wb, List<Chart> charts, DateTime now)
    {
        var ws = wb.Worksheets.Add("Danh sách");
        string[] h = { "Sơ đồ", "Cấp trên", "Cấp bậc", "Chức năng / khu vực", "Mã NV", "Họ tên", "Chức vụ (hồ sơ)", "Trạng thái" };
        ws.Cell(1, 1).Value = $"SƠ ĐỒ TỔ CHỨC — xuất {now:dd/MM/yyyy HH:mm}";
        ws.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(12);
        for (int i = 0; i < h.Length; i++) ws.Cell(3, i + 1).Value = h[i];
        var hdr = ws.Range(3, 1, 3, h.Length);
        hdr.Style.Font.SetBold().Font.SetFontColor(XLColor.White).Fill.SetBackgroundColor(XLColor.FromHtml("#334155"));
        int r = 4;
        foreach (var c in charts)
        {
            var byId = c.Nodes.ToDictionary(n => n.Id);
            foreach (var n in Ordered(c.Nodes).Where(n => n.Type != "GROUP"))
            {
                var p = n.ParentId is int pid && byId.TryGetValue(pid, out var pn) ? pn : null;
                ws.Cell(r, 1).Value = c.Name;
                ws.Cell(r, 2).Value = p == null ? "" : Display(p);
                ws.Cell(r, 3).Value = n.Level ?? "";
                ws.Cell(r, 4).Value = n.Title ?? "";
                ws.Cell(r, 5).SetValue(n.Empcd ?? "");                                   // giữ số 0 đầu
                ws.Cell(r, 6).Value = n.Type == "VACANT" ? "" : n.Name ?? "";
                ws.Cell(r, 7).Value = n.Position ?? "";
                ws.Cell(r, 8).Value = n.Type == "VACANT" ? "Vị trí trống" : n.Resigned ? "Đã nghỉ / không có trong hồ sơ" : n.Empcd == null ? "Chưa gắn mã" : "Đang làm";
                if (n.Resigned) ws.Range(r, 1, r, h.Length).Style.Fill.SetBackgroundColor(XLColor.FromHtml("#FEF2F2")).Font.SetFontColor(XLColor.FromHtml("#B91C1C"));
                else if (n.Type == "VACANT") ws.Range(r, 1, r, h.Length).Style.Font.SetFontColor(XLColor.FromHtml("#64748B"));
                r++;
            }
        }
        if (r > 4) ws.Range(3, 1, r - 1, h.Length).SetAutoFilter();
        ws.SheetView.FreezeRows(3);
        ws.Columns(1, h.Length).AdjustToContents(3, Math.Min(r, 400), 8, 45);
    }

    // thứ tự duyệt cây (trên xuống, trái sang) — cùng thứ tự với trang web
    internal static List<Node> Ordered(List<Node> nodes)
    {
        var kids = nodes.GroupBy(n => n.ParentId ?? 0).ToDictionary(g => g.Key, g => g.OrderBy(x => x.Sort).ThenBy(x => x.Id).ToList());
        var ids = nodes.Select(n => n.Id).ToHashSet();
        var roots = nodes.Where(n => n.ParentId == null || !ids.Contains(n.ParentId.Value)).OrderBy(x => x.Sort).ThenBy(x => x.Id);
        var outL = new List<Node>(); var seen = new HashSet<int>();
        void Walk(Node n) { if (!seen.Add(n.Id)) return; outL.Add(n); if (kids.TryGetValue(n.Id, out var ch)) ch.ForEach(Walk); }
        foreach (var r in roots) Walk(r);
        return outL;
    }

    static void BuildTree(IXLWorksheet ws, Chart c, IReadOnlyDictionary<string, byte[]> photos, DateTime now)
    {
        ws.Style.Font.FontName = "Arial"; ws.Style.Font.FontSize = 8;
        ws.ShowGridLines = false;
        ws.Cell(1, 2).Value = c.Name.ToUpperInvariant();
        ws.Cell(1, 2).Style.Font.SetBold().Font.SetFontSize(14);
        ws.Cell(2, 2).Value = $"Lần sửa {c.Revision}" + (c.RevisedDt is DateTime d ? $" · {d:dd/MM/yyyy}" : "") + $" · xuất {now:dd/MM/yyyy HH:mm}";
        ws.Cell(2, 2).Style.Font.SetFontColor(XLColor.FromHtml("#64748B"));
        if (c.Nodes.Count == 0) { ws.Cell(Top, 2).Value = "(chưa có hộp nào)"; return; }

        var ids = c.Nodes.Select(n => n.Id).ToHashSet();
        var kids = c.Nodes.GroupBy(n => n.ParentId is int p && ids.Contains(p) ? p : 0)
                          .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Sort).ThenBy(x => x.Id).ToList());
        var pos = new Dictionary<int, int>(); var depth = new Dictionary<int, int>();
        int next = Half + 2, maxDepth = 0;                       // cột 1 chừa lề
        var guard = new HashSet<int>();
        int Place(Node n, int dp)
        {
            depth[n.Id] = dp; maxDepth = Math.Max(maxDepth, dp);
            var ch = guard.Add(n.Id) && kids.TryGetValue(n.Id, out var l) ? l : new List<Node>();
            if (ch.Count == 0) { pos[n.Id] = next; next += Step; return pos[n.Id]; }
            var xs = ch.Select(k => Place(k, dp + 1)).ToList();
            return pos[n.Id] = (xs.First() + xs.Last()) / 2;
        }
        foreach (var r in kids.GetValueOrDefault(0) ?? new()) Place(r, 0);

        int lastCol = next;
        ws.Columns(1, lastCol + 2).Width = ColW;
        for (int dp = 0; dp <= maxDepth; dp++)
        {
            int b = Top + dp * Band;
            ws.Row(b).Height = 9; ws.Row(b + 1).Height = 52; ws.Row(b + 2).Height = 24;
            ws.Row(b + 3).Height = 12; ws.Row(b + 4).Height = 22; ws.Row(b + 5).Height = 12; ws.Row(b + 6).Height = 9;
        }

        foreach (var n in c.Nodes.Where(n => pos.ContainsKey(n.Id)))
        {
            int p = pos[n.Id], b = Top + depth[n.Id] * Band, l = p - Half, rr = p + Half - 1;
            var box = ws.Range(b + 1, l, b + 5, rr);
            box.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center).Alignment.SetVertical(XLAlignmentVerticalValues.Center).Alignment.SetWrapText(true);
            if (n.Type == "GROUP")
            {
                box.Merge();
                box.FirstCell().Value = (n.Title ?? n.Level ?? "") + (n.Title != null && n.Level != null ? "\n" + n.Level : "");
                box.Style.Fill.SetBackgroundColor(XLColor.FromHtml("#334155")).Font.SetFontColor(XLColor.White).Font.SetBold().Font.SetFontSize(9);
            }
            else
            {
                for (int k = 1; k <= 5; k++) ws.Range(b + k, l, b + k, rr).Merge();
                bool vac = n.Type == "VACANT";
                ws.Cell(b + 2, l).Value = vac ? "VACANT" : (n.Name ?? n.Title ?? n.Empcd ?? "").ToUpperInvariant();
                ws.Cell(b + 2, l).Style.Font.SetBold().Font.SetFontSize(8.5);
                ws.Cell(b + 3, l).Value = n.Level ?? "";
                var fn = vac || n.Name != null ? n.Title : null;                              // hộp chưa gắn mã: tiêu đề đã ở dòng tên
                ws.Cell(b + 4, l).Value = fn ?? (vac ? "" : n.Position ?? "");
                ws.Cell(b + 4, l).Style.Font.SetFontColor(fn != null ? Pink : XLColor.FromHtml("#475569")).Font.SetBold(fn != null);
                ws.Cell(b + 5, l).SetValue(n.Empcd ?? "");
                ws.Cell(b + 5, l).Style.Font.SetFontColor(XLColor.FromHtml("#64748B"));
                box.Style.Fill.SetBackgroundColor(vac ? XLColor.FromHtml("#F8FAFC") : n.Resigned ? XLColor.FromHtml("#FEF2F2") : XLColor.White);
                if (vac) box.Style.Font.SetFontColor(XLColor.FromHtml("#94A3B8"));
                if (n.Resigned) ws.Cell(b + 2, l).Style.Font.SetFontColor(XLColor.FromHtml("#B91C1C"));
                if (!vac && n.Empcd != null && photos.TryGetValue(n.Empcd, out var img) && img.Length > 0)
                {
                    try
                    {
                        ws.AddPicture(new MemoryStream(img)).MoveTo(ws.Cell(b + 1, l), (BoxPx - PhotoW) / 2, 3).WithSize(PhotoW, PhotoH);
                    }
                    catch { }                                                                  // ảnh hỏng -> bỏ qua ảnh, hộp vẫn có
                }
            }
            var bc = n.Resigned ? XLColor.FromHtml("#EF4444") : n.Type == "VACANT" ? Line : XLColor.FromHtml("#CBD5E1");
            var bs = n.Type == "VACANT" ? XLBorderStyleValues.Dashed : n.Resigned ? XLBorderStyleValues.Medium : XLBorderStyleValues.Thin;
            box.Style.Border.SetOutsideBorder(bs).Border.SetOutsideBorderColor(bc);

            // đường nối: dọc lên từ hộp (trừ gốc), dọc xuống nếu có con, thanh ngang nối các con
            if (n.ParentId is int pp && pos.ContainsKey(pp))
                ws.Cell(b, p - 1).Style.Border.SetRightBorder(XLBorderStyleValues.Thin).Border.SetRightBorderColor(Line);
            if (kids.TryGetValue(n.Id, out var ch) && ch.Count > 0 && ch.All(k => pos.ContainsKey(k.Id)))
            {
                ws.Cell(b + 6, p - 1).Style.Border.SetRightBorder(XLBorderStyleValues.Thin).Border.SetRightBorderColor(Line);
                int a = ch.Min(k => pos[k.Id]), z = ch.Max(k => pos[k.Id]);
                if (z > a)
                    ws.Range(b + Band, a, b + Band, z - 1).Style.Border.SetTopBorder(XLBorderStyleValues.Thin).Border.SetTopBorderColor(Line);
            }
        }
        ws.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        ws.PageSetup.PaperSize = XLPaperSize.A3Paper;
        ws.PageSetup.FitToPages(1, 1);
        ws.SheetView.ZoomScale = lastCol > 120 ? 60 : 85;
    }

    static string SheetName(string name, HashSet<string> used)
    {
        var s = new string(name.Select(ch => "[]:*?/\\".Contains(ch) ? '-' : ch).ToArray()).Trim('\'', ' ');
        if (s.Length > 28) s = s[..28];
        if (s.Length == 0) s = "Sheet";
        var r = s; int i = 2;
        while (!used.Add(r)) r = $"{s[..Math.Min(s.Length, 25)]} {i++}";
        return r;
    }
}
