using ClosedXML.Excel;
using HR_web.API.Service;
using HR_web.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json.Linq;

namespace HR_web.Controllers.EvalAssign;

// Phân công người đánh giá hợp đồng theo tổ (yêu cầu 2026-11-26) — HR tự gán Team Lead / Sup / Deputy /
// Manager / Expat cho từng dept-line-work, nhập tay hoặc qua Excel. Bảng riêng, KHÔNG đụng UserDept
// (phạm vi duyệt phép/OT). Ô trống trong Excel = xoá người ở cấp đó (user chốt 2026-11-26).
[Authorize(Roles = "Admin,HR")]
public class EvalAssignController : BaseController
{
    private readonly EvalAssignService _service;

    public EvalAssignController(EvalAssignService service) => _service = service;

    // Thứ tự cột cấp trong Excel + trên trang — khớp chuỗi đánh giá
    // Header = tên cột cũ (file mẫu trước 05/12/2026); Label = tên hiển thị mới ("MÃ <LABEL>" / "HỌ TÊN <LABEL>")
    private static readonly (string Code, string Header, string Label)[] LevelCols =
    {
        ("TEAMLEAD", "TEAMLEAD", "Team Lead"), ("SUP", "SUP", "Supervisor"), ("DEPUTY", "DEPUTY", "Deputy"),
        ("MANAGER", "MANAGER", "Manager"), ("EXPAT", "EXPAT", "Expat")
    };


    public IActionResult Index() => View();

    [HttpGet]
    public async Task<IActionResult> GetList(string? deptcd, string? linecd, string? workcd, string? empcd,
                                             string? missing, string? only_with_emp, int page = 1, int page_size = 50)
        => Content(await _service.ListRawAsync(deptcd, linecd, workcd, empcd, missing, only_with_emp, page, page_size),
                   "application/json");

    // Ô chọn người: chỉ NV có role quản lý (Supervisor / DeputyManager / Manager / Expat) — người thường không vào
    // được trang đánh giá nên không cho gán (yêu cầu 2026-11-26)
    [HttpGet]
    public async Task<IActionResult> SearchEmp(string? term)
        => Content(await _service.EmpSearchRawAsync(term), "application/json");

    [HttpGet]
    public async Task<IActionResult> GetLog(string deptcd, string linecd, string workcd)
        => Content(await _service.LogRawAsync(deptcd, linecd, workcd), "application/json");

    public class SetBody
    {
        public string? DeptCd  { get; set; }
        public string? LineCd  { get; set; }
        public string? WorkCd  { get; set; }
        public string? LevelCd { get; set; }
        public string? EmpCd   { get; set; }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Set([FromBody] SetBody body)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
            return Json(new { success = false, message = "Phiên đăng nhập hết hạn" });
        return Content(await _service.SetRawAsync(new
        {
            body.DeptCd, body.LineCd, body.WorkCd, body.LevelCd, body.EmpCd,
            ActorEmpCd = CurrentUser.EmpCd
        }), "application/json");
    }

    // Mẫu Excel = dữ liệu HIỆN TẠI theo bộ lọc đang chọn (HR sửa thẳng trên file rồi import lại)
    [HttpGet]
    public async Task<IActionResult> DownloadTemplate(string? deptcd, string? linecd, string? workcd, string? empcd,
                                                      string? missing, string? only_with_emp)
    {
        var root = JObject.Parse(await _service.ListRawAsync(deptcd, linecd, workcd, empcd, missing, only_with_emp, 1, 5000));
        var data = root["data"] as JArray ?? new JArray();
        // Phòng có cấp Expat = phòng văn phòng trong quy tắc tái ký (API trả kèm danh sách)
        var expatDepts = (root["expat_depts"] as JArray)?.Select(x => x.ToString()).ToHashSet() ?? new HashSet<string> { "A01001" };

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("PhanCong");
        wb.Style.Font.FontName = "Calibri";
        wb.Style.Font.FontSize = 11;

        // Làm lại cho dễ nhìn (05/12/2026, HR chê khó nhìn): dòng tiêu đề + dải nhóm theo cấp + tên cột dễ hiểu,
        // kẻ viền, dòng xen màu. Dòng tên cột nằm ở HEADER_ROW; ReadRows tự tìm dòng này (đọc được cả file mẫu cũ).
        const int HEADER_ROW = 3;
        var cols = new List<(string Header, bool Code, double Width)>
        {
            ("MÃ BỘ PHẬN", true, 11), ("TÊN BỘ PHẬN", false, 24),
            ("MÃ LINE", true, 9),     ("TÊN LINE", false, 24),
            ("MÃ TỔ", true, 8),       ("TÊN TỔ", false, 28),
            ("SỐ NV", false, 7)
        };
        foreach (var lv in LevelCols) { cols.Add(($"MÃ {lv.Label.ToUpper()}", true, 12)); cols.Add(($"HỌ TÊN {lv.Label.ToUpper()}", false, 26)); }
        int nCols = cols.Count, lastRow = HEADER_ROW + Math.Max(1, data.Count);

        // Dòng 1: tiêu đề
        var title = ws.Range(1, 1, 1, nCols).Merge();
        title.Value = $"PHÂN CÔNG NGƯỜI ĐÁNH GIÁ HỢP ĐỒNG  ·  xuất ngày {DateTime.Now:dd/MM/yyyy HH:mm}  ·  {data.Count} tổ";
        title.Style.Font.Bold = true; title.Style.Font.FontSize = 14; title.Style.Font.FontColor = XLColor.FromHtml("#1B5E20");
        title.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        ws.Row(1).Height = 28;

        // Dòng 2: dải nhóm (Tổ + từng cấp, mỗi cấp 1 màu)
        void Band(int c1, int c2, string text, string bg)
        {
            var r = ws.Range(2, c1, 2, c2).Merge();
            r.Value = text;
            r.Style.Font.Bold = true; r.Style.Font.FontColor = XLColor.White;
            r.Style.Fill.BackgroundColor = XLColor.FromHtml(bg);
            r.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            r.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        }
        Band(1, 7, "TỔ", "#37474F");
        string[] bandColors = { "#1565C0", "#00838F", "#6A1B9A", "#2E7D32", "#EF6C00" };
        for (int i = 0; i < LevelCols.Length; i++)
            Band(8 + i * 2, 9 + i * 2, $"{i + 1}. {LevelCols[i].Label.ToUpper()}" + (LevelCols[i].Code == "EXPAT" ? $" (phòng {string.Join(", ", expatDepts)})" : ""), bandColors[i]);
        ws.Row(2).Height = 22;

        // Dòng 3: tên cột
        for (int i = 0; i < nCols; i++)
        {
            var c = ws.Cell(HEADER_ROW, i + 1);
            c.Value = cols[i].Header;
            c.Style.Font.Bold = true; c.Style.Font.FontSize = 10;
            c.Style.Font.FontColor = XLColor.FromHtml("#263238");
            c.Style.Fill.BackgroundColor = XLColor.FromHtml(cols[i].Code ? "#E3F2FD" : "#ECEFF1");
            c.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            c.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            c.Style.Alignment.WrapText = true;
            ws.Column(i + 1).Width = cols[i].Width;
        }
        ws.Row(HEADER_ROW).Height = 30;

        // Mọi ô dữ liệu dạng Text — tránh Excel làm mất số 0 đầu (mã NV 0xxxxxxx, LINECD 0907)
        ws.Range(HEADER_ROW + 1, 1, lastRow, nCols).Style.NumberFormat.Format = "@";

        // Tên trong ERP là font VNI -> đổi sang Unicode để Excel hiện đúng dấu (không cần cài font VNI)
        static string Uni(JToken? t) => VniConverter.ToUnicode(t?.ToString()) ?? "";
        var zebra = XLColor.FromHtml("#F7F9FC");
        var naFill = XLColor.FromHtml("#E0E0E0");
        var red = XLColor.FromHtml("#C62828");

        int row = HEADER_ROW + 1;
        foreach (var item in data)
        {
            bool isExpatDept = expatDepts.Contains(item["DEPTCD"]?.ToString() ?? "");
            if ((row - HEADER_ROW) % 2 == 0) ws.Range(row, 1, row, nCols).Style.Fill.BackgroundColor = zebra;
            ws.Cell(row, 1).SetValue(item["DEPTCD"]?.ToString() ?? "");
            ws.Cell(row, 2).SetValue(Uni(item["DEPT_NAME"]));
            ws.Cell(row, 3).SetValue(item["LINECD"]?.ToString() ?? "");
            ws.Cell(row, 4).SetValue(Uni(item["LINE_NAME"]));
            ws.Cell(row, 5).SetValue(item["WORKCD"]?.ToString() ?? "");
            ws.Cell(row, 6).SetValue(Uni(item["WORK_NAME"]));
            ws.Cell(row, 7).SetValue((item["EMP_CNT"]?.ToObject<int>() ?? 0).ToString());
            ws.Cell(row, 7).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            for (int i = 0; i < LevelCols.Length; i++)
            {
                var cell = item[LevelCols[i].Code] as JObject;
                int c = 8 + i * 2;
                ws.Cell(row, c).SetValue(cell?["EMPCD"]?.ToString() ?? "");
                var name = Uni(cell?["NAME"]);
                bool warn = false;
                if (cell?["RESIGNED"]?.ToObject<bool>() == true) { name += " (ĐÃ NGHỈ)"; warn = true; }
                else if (cell?["NOT_MANAGER"]?.ToObject<bool>() == true) { name += " (KHÔNG CÒN ROLE QUẢN LÝ)"; warn = true; }
                ws.Cell(row, c + 1).SetValue(name);
                if (warn) ws.Range(row, c, row, c + 1).Style.Font.FontColor = red;
                if (LevelCols[i].Code == "EXPAT" && !isExpatDept)   // tổ ngoài văn phòng không có cấp Expat
                    ws.Range(row, c, row, c + 1).Style.Fill.BackgroundColor = naFill;
            }
            row++;
        }

        // Cột mã: đậm, căn giữa; cột tên: chữ xám đậm
        for (int i = 0; i < nCols; i++)
        {
            var colRange = ws.Range(HEADER_ROW + 1, i + 1, lastRow, i + 1);
            if (cols[i].Code) { colRange.Style.Font.Bold = true; colRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center; }
            else colRange.Style.Font.FontColor = XLColor.FromHtml("#455A64");
        }
        var table = ws.Range(2, 1, lastRow, nCols);
        table.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        table.Style.Border.InsideBorderColor = XLColor.FromHtml("#CFD8DC");
        table.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        table.Style.Border.OutsideBorderColor = XLColor.FromHtml("#90A4AE");
        ws.Range(HEADER_ROW + 1, 1, lastRow, nCols).Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        // Vạch đậm ngăn giữa các nhóm cấp
        for (int i = 0; i <= LevelCols.Length; i++)
            ws.Range(2, 8 + i * 2 - 1, lastRow, 8 + i * 2 - 1).Style.Border.RightBorder = XLBorderStyleValues.Medium;

        ws.SheetView.FreezeRows(HEADER_ROW);
        ws.SheetView.FreezeColumns(6);
        ws.Range(HEADER_ROW, 1, lastRow, nCols).SetAutoFilter();
        ws.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        ws.PageSetup.FitToPages(1, 0);
        ws.PageSetup.SetRowsToRepeatAtTop(1, HEADER_ROW);

        // ── Sheet hướng dẫn ──
        var guide = wb.Worksheets.Add("HuongDan");
        guide.Column(1).Width = 4; guide.Column(2).Width = 105;
        var g1 = guide.Range(1, 1, 1, 2).Merge();
        g1.Value = "HƯỚNG DẪN NHẬP PHÂN CÔNG NGƯỜI ĐÁNH GIÁ HỢP ĐỒNG";
        g1.Style.Font.Bold = true; g1.Style.Font.FontSize = 14; g1.Style.Font.FontColor = XLColor.FromHtml("#1B5E20");
        guide.Row(1).Height = 26;
        string[] lines =
        {
            "Mỗi dòng = 1 tổ (Mã bộ phận + Mã line + Mã tổ). Không sửa 3 cột mã tổ.",
            "Cột nền XANH NHẠT (mã) là cột hệ thống đọc. Cột nền XÁM (tên, số NV) chỉ để xem.",
            "Nhập MÃ NHÂN VIÊN (8 số) vào cột Mã Team Lead / Supervisor / Deputy / Manager / Expat.",
            "Chỉ nhập người có role QUẢN LÝ trên My Samho: Supervisor, DeputyManager, Manager, Expat.",
            "Ô mã ĐỂ TRỐNG = XOÁ người đang gán ở cấp đó. Tổ không có trong file: giữ nguyên.",
            $"Cột Expat chỉ nhập cho tổ thuộc phòng văn phòng ({string.Join(", ", expatDepts)}) — ô tô xám là không áp dụng.",
            "Tên chữ ĐỎ: người đã nghỉ hoặc không còn role quản lý — nên đổi người khác.",
            "Đổi mã người thì cột họ tên không tự đổi — không sao, khi nhập hệ thống tự tra tên mới.",
            "Thứ tự chấm: Team Lead → Supervisor → Deputy → Manager (→ Expat). Cấp trống thì bỏ qua.",
            "Nhập file xong hệ thống hiện bảng xem trước (thêm / đổi / xoá / lỗi). Bấm Lưu mới ghi vào hệ thống."
        };
        for (int i = 0; i < lines.Length; i++)
        {
            guide.Cell(i + 3, 1).Value = (i + 1).ToString();
            guide.Cell(i + 3, 1).Style.Font.Bold = true; guide.Cell(i + 3, 1).Style.Font.FontColor = XLColor.FromHtml("#2E7D32");
            guide.Cell(i + 3, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            guide.Cell(i + 3, 2).Value = lines[i];
            guide.Cell(i + 3, 2).Style.Alignment.WrapText = true;
            guide.Row(i + 3).Height = 20;
        }

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return File(ms.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"PhanCongDanhGiaHD_{DateTime.Now:yyyyMMdd}.xlsx");
    }

    // Bước 1: đọc file -> HR_api kiểm tra (Commit=false) -> trả bảng xem trước + các dòng đã đọc (để bước 2 gửi lại)
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Import(IFormFile? file)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
            return Json(new { success = false, message = "Phiên đăng nhập hết hạn" });
        if (file == null || file.Length == 0)
            return Json(new { success = false, message = "Chưa chọn file" });
        if (!file.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            return Json(new { success = false, message = "Chỉ hỗ trợ file .xlsx" });

        List<Dictionary<string, object?>> rows;
        try { rows = ReadRows(file); }
        catch (InvalidDataException ex) { return Json(new { success = false, message = ex.Message }); }
        catch (Exception) { return Json(new { success = false, message = "Không đọc được file Excel" }); }

        if (rows.Count == 0)
            return Json(new { success = false, message = "File không có dữ liệu" });

        var raw = await _service.ImportRawAsync(new { ActorEmpCd = CurrentUser.EmpCd, Commit = false, Rows = rows });
        var res = JObject.Parse(raw);
        res["rows"] = JArray.FromObject(rows);
        return Content(res.ToString(Newtonsoft.Json.Formatting.None), "application/json");
    }

    public class CommitBody
    {
        public List<Dictionary<string, object?>> Rows { get; set; } = new();
    }

    // Bước 2: HR bấm Lưu sau khi xem trước — HR_api kiểm tra lại toàn bộ rồi mới ghi
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ImportCommit([FromBody] CommitBody body)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
            return Json(new { success = false, message = "Phiên đăng nhập hết hạn" });
        return Content(await _service.ImportRawAsync(new { ActorEmpCd = CurrentUser.EmpCd, Commit = true, Rows = body.Rows }),
                       "application/json");
    }

    // Đọc theo TÊN cột ở dòng 1 (không theo vị trí) — HR có chèn/xoá cột phụ vẫn đọc đúng
    private static List<Dictionary<string, object?>> ReadRows(IFormFile file)
    {
        using var stream = file.OpenReadStream();
        using var wb = new XLWorkbook(stream);
        var ws = wb.Worksheets.FirstOrDefault(w => w.Name.Equals("PhanCong", StringComparison.OrdinalIgnoreCase))
                 ?? wb.Worksheets.First();

        // Tên cột mới (file xuất từ 05/12/2026) -> khoá cũ. File mẫu cũ (tên cột DEPTCD... ở dòng 1) vẫn đọc được.
        var alias = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["MÃ BỘ PHẬN"] = "DEPTCD", ["MÃ LINE"] = "LINECD", ["MÃ TỔ"] = "WORKCD"
        };
        foreach (var lv in LevelCols) alias[$"MÃ {lv.Label.ToUpper()}"] = lv.Header;
        string Key(string h) { h = h.Trim().ToUpper(); return alias.TryGetValue(h, out var k) ? k : h; }

        // Dòng tên cột = dòng đầu tiên (trong 10 dòng đầu) có ô "DEPTCD" / "MÃ BỘ PHẬN" — file mới có tiêu đề + dải nhóm ở trên
        int lastCol = ws.LastColumnUsed()?.ColumnNumber() ?? 0;
        int hdr = 1;
        for (int r = 1; r <= 10; r++)
            if (Enumerable.Range(1, Math.Max(1, lastCol)).Any(c => Key(ws.Cell(r, c).GetString()) == "DEPTCD")) { hdr = r; break; }

        var col = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int c = 1; c <= lastCol; c++)
        {
            var h = Key(ws.Cell(hdr, c).GetString());
            if (h != "" && !col.ContainsKey(h)) col[h] = c;
        }

        var required = new[] { "DEPTCD", "LINECD", "WORKCD" }.Concat(LevelCols.Select(l => l.Header));
        var missing = required.Where(h => !col.ContainsKey(h)).ToList();
        if (missing.Count > 0)
            throw new InvalidDataException($"File thiếu cột: {string.Join(", ", missing)}. Hãy dùng file Tải mẫu.");

        string Code(IXLCell cell, int padTo)
        {
            string s = cell.Value.IsNumber ? ((long)cell.Value.GetNumber()).ToString() : cell.GetString().Trim();
            // HR có thể dán kiểu "0901 - GENERAL AFFAIR" -> chỉ lấy phần mã trước dấu " - "
            int dash = s.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0) s = s[..dash].Trim();
            // Excel tự đổi "0907" thành số 907 -> bù lại số 0 đầu cho đủ độ dài chuẩn của mã
            if (s.Length > 0 && s.Length < padTo && s.All(char.IsDigit)) s = s.PadLeft(padTo, '0');
            return s;
        }

        var rows = new List<Dictionary<string, object?>>();
        int lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
        for (int r = hdr + 1; r <= lastRow; r++)
        {
            var x = ws.Row(r);
            string dept = Code(x.Cell(col["DEPTCD"]), 0);
            string line = Code(x.Cell(col["LINECD"]), 4);
            string work = Code(x.Cell(col["WORKCD"]), 4);
            if (dept == "" && line == "" && work == "") continue;   // dòng trống

            rows.Add(new Dictionary<string, object?>
            {
                ["RowNo"]    = r,
                ["DeptCd"]   = dept,
                ["LineCd"]   = line,
                ["WorkCd"]   = work,
                ["TeamLead"] = Code(x.Cell(col["TEAMLEAD"]), 8),
                ["Sup"]      = Code(x.Cell(col["SUP"]), 8),
                ["Deputy"]   = Code(x.Cell(col["DEPUTY"]), 8),
                ["Manager"]  = Code(x.Cell(col["MANAGER"]), 8),
                ["Expat"]    = Code(x.Cell(col["EXPAT"]), 8)
            });
        }
        return rows;
    }
}
