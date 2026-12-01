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
    private static readonly (string Code, string Header)[] LevelCols =
    {
        ("TEAMLEAD", "TEAMLEAD"), ("SUP", "SUP"), ("DEPUTY", "DEPUTY"), ("MANAGER", "MANAGER"), ("EXPAT", "EXPAT")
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

        // Mỗi mã đi kèm cột tên ngay bên cạnh để HR dễ đọc (yêu cầu 2026-11-26). Cột mã (xanh) = hệ thống đọc khi
        // import; cột tên (xám) chỉ để xem, đổi mã thì cột tên không tự cập nhật — không sao, import bỏ qua cột tên.
        var cols = new List<(string Header, bool Editable)>
        {
            ("DEPTCD", true), ("TÊN BỘ PHẬN", false),
            ("LINECD", true), ("TÊN LINE", false),
            ("WORKCD", true), ("TÊN TỔ", false),
            ("SỐ NV", false)
        };
        foreach (var lv in LevelCols) { cols.Add((lv.Header, true)); cols.Add(($"TÊN {lv.Header}", false)); }

        for (int i = 0; i < cols.Count; i++)
        {
            var c = ws.Cell(1, i + 1);
            c.Value = cols[i].Header;
            c.Style.Font.Bold = true;
            c.Style.Font.FontColor = XLColor.White;
            c.Style.Fill.BackgroundColor = cols[i].Editable ? XLColor.FromHtml("#217346") : XLColor.FromHtml("#8c8c8c");
        }

        // Mọi cột để dạng Text — tránh Excel làm mất số 0 đầu (mã NV 0xxxxxxx, LINECD 0907)
        ws.Range(1, 1, Math.Max(2, data.Count + 1), cols.Count).Style.NumberFormat.Format = "@";

        // Tên trong ERP là font VNI -> đổi sang Unicode để Excel hiện đúng dấu (không cần cài font VNI)
        static string Uni(JToken? t) => VniConverter.ToUnicode(t?.ToString()) ?? "";
        var grey = XLColor.FromHtml("#f2f2f2");

        int row = 2;
        foreach (var item in data)
        {
            bool isExpatDept = expatDepts.Contains(item["DEPTCD"]?.ToString() ?? "");
            ws.Cell(row, 1).SetValue(item["DEPTCD"]?.ToString() ?? "");
            ws.Cell(row, 2).SetValue(Uni(item["DEPT_NAME"]));
            ws.Cell(row, 3).SetValue(item["LINECD"]?.ToString() ?? "");
            ws.Cell(row, 4).SetValue(Uni(item["LINE_NAME"]));
            ws.Cell(row, 5).SetValue(item["WORKCD"]?.ToString() ?? "");
            ws.Cell(row, 6).SetValue(Uni(item["WORK_NAME"]));
            ws.Cell(row, 7).SetValue(item["EMP_CNT"]?.ToObject<int>() ?? 0);
            foreach (int c in new[] { 2, 4, 6, 7, 9, 11, 13, 15, 17 })   // cột chỉ để xem
                ws.Cell(row, c).Style.Fill.BackgroundColor = grey;
            for (int i = 0; i < LevelCols.Length; i++)
            {
                var cell = item[LevelCols[i].Code] as JObject;
                int c = 8 + i * 2;
                ws.Cell(row, c).SetValue(cell?["EMPCD"]?.ToString() ?? "");
                var name = Uni(cell?["NAME"]);
                if (cell?["RESIGNED"]?.ToObject<bool>() == true) name += " (ĐÃ NGHỈ)";
                else if (cell?["NOT_MANAGER"]?.ToObject<bool>() == true) name += " (KHÔNG CÒN ROLE QUẢN LÝ)";
                ws.Cell(row, c + 1).SetValue(name);
                if (LevelCols[i].Code == "EXPAT" && !isExpatDept)   // tổ ngoài văn phòng không có cấp Expat
                    ws.Range(row, c, row, c + 1).Style.Fill.BackgroundColor = XLColor.FromHtml("#d9d9d9");
            }
            row++;
        }

        ws.SheetView.FreezeRows(1);
        ws.SheetView.FreezeColumns(6);
        ws.Range(1, 1, Math.Max(1, row - 1), cols.Count).SetAutoFilter();
        ws.Columns().AdjustToContents();
        foreach (int c in new[] { 2, 4, 6, 9, 11, 13, 15, 17 })
            if (ws.Column(c).Width > 32) ws.Column(c).Width = 32;

        var guide = wb.Worksheets.Add("HuongDan");
        string[] lines =
        {
            "HƯỚNG DẪN NHẬP PHÂN CÔNG NGƯỜI ĐÁNH GIÁ HỢP ĐỒNG",
            "",
            "- Mỗi dòng = 1 tổ (DEPTCD + LINECD + WORKCD). Không sửa 3 cột mã tổ.",
            "- Cột XANH (mã) là cột hệ thống đọc. Cột XÁM (tên bộ phận / line / tổ / tên người, số NV) chỉ để xem.",
            "- Nhập MÃ NHÂN VIÊN (8 số) vào các cột TEAMLEAD, SUP, DEPUTY, MANAGER, EXPAT.",
            "- Chỉ được nhập người có role QUẢN LÝ trên My Samho: Supervisor, DeputyManager, Manager, Expat (người thường không vào được trang đánh giá).",
            "- Ô ĐỂ TRỐNG = XOÁ người đang được gán ở cấp đó.",
            "- Tổ không có trong file: giữ nguyên, không bị thay đổi.",
            $"- Cột EXPAT chỉ nhập cho tổ thuộc phòng văn phòng ({string.Join(", ", expatDepts)}).",
            "- Đổi mã người thì cột tên bên cạnh không tự đổi theo — không sao, khi import hệ thống tự tra tên mới.",
            "- Thứ tự đánh giá: Team Lead -> Supervisor -> Deputy -> Manager (-> Expat). Cấp nào trống thì bỏ qua.",
            "- Sau khi Import, hệ thống hiện bảng xem trước (thêm / đổi / xoá / lỗi). Bấm Lưu mới ghi vào hệ thống."
        };
        for (int i = 0; i < lines.Length; i++) guide.Cell(i + 1, 1).Value = lines[i];
        guide.Cell(1, 1).Style.Font.Bold = true;
        guide.Column(1).Width = 110;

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

        var col = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var headerRow = ws.Row(1);
        int lastCol = ws.LastColumnUsed()?.ColumnNumber() ?? 0;
        for (int c = 1; c <= lastCol; c++)
        {
            var h = headerRow.Cell(c).GetString().Trim().ToUpper();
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
        for (int r = 2; r <= lastRow; r++)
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
