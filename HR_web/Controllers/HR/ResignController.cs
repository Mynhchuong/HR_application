using ClosedXML.Excel;
using HR_web.API.Service;
using HR_web.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json.Linq;

namespace HR_web.Controllers.HR;

// Nghỉ việc (26/12/2026) — trang HR (desktop): tab Đơn xin nghỉ việc (ERP EBM311) + tab Đã nghỉ việc để IN QUYẾT ĐỊNH NGHỈ VIỆC
// (in nhiều người 1 lần, mỗi người 1 trang A4 theo mẫu "QUYẾT ĐỊNH THÔI VIỆC.docx" của HR) cho công nhân ký. Chỉ đọc ERP.
[Authorize(Roles = "Admin,HR")]
public class ResignController : BaseController
{
    private readonly ResignService _svc;
    public ResignController(ResignService svc) => _svc = svc;

    // Chữ trong ERP là font VNI -> Unicode (hiển thị, tìm không dấu, in)
    private static readonly string[] VniKeys = { "CNAME", "DEPTNM", "TEAMNM", "WORKNM", "ADDR", "REASON", "ADDRESS_ETC", "WARD", "PROVINCE", "RET_NEW", "RESG_ADDR", "RESG_REASON" };
    private static JObject Unicode(string raw)
    {
        var o = JObject.Parse(raw);
        if (o["data"] is JArray arr)
            foreach (var r in arr.OfType<JObject>())
                foreach (var k in VniKeys)
                    if (r[k]?.Type == JTokenType.String) r[k] = VniConverter.ToUnicode(r[k]!.ToString())?.Trim();
        return o;
    }
    private static string Ymd(string? d) => (d ?? "").Replace("-", "");

    public IActionResult Index() => View();

    [HttpGet]
    public async Task<IActionResult> List(string from, string to)
        => Content(Unicode(await _svc.ListRawAsync(Ymd(from), Ymd(to))).ToString(Newtonsoft.Json.Formatting.None), "application/json");

    // bhxh = yyyyMM: lọc theo tháng báo giảm BHXH (bỏ qua ngày nghỉ)
    [HttpGet]
    public async Task<IActionResult> Retired(string from, string to, string? bhxh)
        => Content(Unicode(IsMonth(bhxh) ? await _svc.RetiredByBhxhMonthAsync(bhxh!) : await _svc.RetiredRawAsync(Ymd(from), Ymd(to)))
                   .ToString(Newtonsoft.Json.Formatting.None), "application/json");
    private static bool IsMonth(string? m) => m is { Length: 6 } && m.All(char.IsDigit);

    [HttpGet]
    public async Task<IActionResult> BhxhMonths() => Content(await _svc.BhxhMonthsRawAsync(), "application/json");

    // ── Nhập Excel báo giảm BHXH (HR 29/12/2026): Số thẻ + Ngày báo giảm (dd/mm/yyyy) + Số quyết định ──
    // Số QĐ in trên giấy lấy từ đây; ngày báo giảm KHÔNG in, chỉ để lọc in theo đợt. Không có trong Excel -> không in.
    [HttpGet]
    public IActionResult BhxhTemplate()
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Bao giam BHXH");
        string[] h = { "Số thẻ", "Ngày báo giảm BHXH (dd/mm/yyyy)", "Số quyết định" };
        for (int c = 0; c < h.Length; c++) ws.Cell(1, c + 1).Value = h[c];
        ws.Row(1).Style.Font.Bold = true; ws.Row(1).Style.Fill.BackgroundColor = XLColor.FromHtml("#e2e8f0");
        ws.Column(1).Style.NumberFormat.Format = "@"; ws.Column(2).Style.NumberFormat.Format = "@";   // giữ số 0 đầu mã NV, ngày đúng dd/mm
        ws.Cell(2, 1).SetValue("00063008"); ws.Cell(2, 2).SetValue("01/01/2027"); ws.Cell(2, 3).SetValue("125/QĐNV");
        ws.Range(2, 1, 2, 3).Style.Font.FontColor = XLColor.Gray;
        ws.Cell(4, 1).Value = "Dòng 2 là ví dụ — xoá đi rồi nhập. Số quyết định ghi 125 hoặc 125/QĐNV đều được.";
        ws.Cell(4, 1).Style.Font.Italic = true;
        ws.Columns(1, 3).Width = 30;
        using var ms = new MemoryStream(); wb.SaveAs(ms);
        return File(ms.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Mau_BaoGiam_BHXH.xlsx");
    }

    // 125 / 125 QĐNV / 125-qdnv -> "125/QĐNV"; kiểu khác (vd 12/2027/QĐ-SH) giữ nguyên như HR ghi
    private static string NormDecisionNo(string s)
    {
        s = System.Text.RegularExpressions.Regex.Replace((s ?? "").Trim(), @"\s+", " ");
        if (s.Length > 0 && s.All(char.IsDigit)) return s + "/QĐNV";
        var m = System.Text.RegularExpressions.Regex.Match(s, @"^(\d+)\s*[/\-]?\s*(QĐNV|QDNV)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value + "/QĐNV" : s;
    }

    // Ô ngày: kiểu ngày của Excel, số serial, hoặc chữ dd/mm/yyyy (d/m/yyyy, dấu - . cũng được) -> yyyyMMdd
    private static string? CellYmd(IXLCell c)
    {
        try
        {
            if (c.DataType == XLDataType.DateTime) return c.GetDateTime().ToString("yyyyMMdd");
            if (c.DataType == XLDataType.Number) { var d = c.GetDouble(); if (d > 30000 && d < 80000) return DateTime.FromOADate(d).ToString("yyyyMMdd"); }
        }
        catch { }
        var t = c.GetFormattedString().Trim().Replace('-', '/').Replace('.', '/');
        return DateTime.TryParseExact(t, new[] { "d/M/yyyy", "dd/MM/yyyy", "d/M/yyyy H:mm", "d/M/yyyy H:mm:ss" },
                   System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var v)
            ? v.ToString("yyyyMMdd") : null;
    }

    // save = false: xem trước (không ghi gì) · save = true: lưu. Trả từng dòng: ok / ghi đè / không có NV / lỗi / trùng
    [HttpPost, ValidateAntiForgeryToken, RequestSizeLimit(5_000_000)]
    public async Task<IActionResult> ImportBhxh(IFormFile? file, bool save)
    {
        if (file == null || file.Length == 0) return Json(new { success = false, message = "Chưa chọn file Excel" });
        if (save && string.IsNullOrEmpty(CurrentUser?.EmpCd)) return Json(new { success = false, message = "Phiên đăng nhập hết hạn" });
        var items = new List<Dictionary<string, object?>>();
        try
        {
            using var st = file.OpenReadStream();
            using var wb = new XLWorkbook(st);
            var ws = wb.Worksheets.First();
            // tìm dòng tiêu đề trong 5 dòng đầu theo chữ (không dấu); không thấy -> dòng 1 là tiêu đề, cột A/B/C
            int hdr = 1, cE = 1, cD = 2, cN = 3;
            for (int r = 1; r <= 5; r++)
            {
                int e = 0, d = 0, n = 0;
                foreach (var cell in ws.Row(r).CellsUsed())
                {
                    var t = Fold(cell.GetString());
                    if (e == 0 && (t.Contains("so the") || t.Contains("ma nv") || t.Contains("empcd") || t == "the")) e = cell.Address.ColumnNumber;
                    else if (d == 0 && (t.Contains("giam") || t.Contains("ngay") || t.Contains("thang"))) d = cell.Address.ColumnNumber;
                    else if (n == 0 && (t.Contains("quyet dinh") || t.Contains("so qd") || t.Contains("qdnv") || t == "qd")) n = cell.Address.ColumnNumber;
                }
                if (e > 0 && d > 0 && n > 0) { hdr = r; cE = e; cD = d; cN = n; break; }
            }
            int last = ws.LastRowUsed()?.RowNumber() ?? hdr;
            var seen = new Dictionary<string, int>();
            for (int r = hdr + 1; r <= last; r++)
            {
                var emp = ws.Cell(r, cE).GetFormattedString().Trim();
                var noRaw = ws.Cell(r, cN).GetFormattedString().Trim();
                var dRaw = ws.Cell(r, cD).GetFormattedString().Trim();
                if (emp == "" && noRaw == "" && dRaw == "") continue;
                if (emp.All(char.IsDigit) && emp.Length is > 0 and < 8) emp = emp.PadLeft(8, '0');   // Excel kiểu số làm rớt số 0 đầu
                var ymd = CellYmd(ws.Cell(r, cD));
                var no = NormDecisionNo(noRaw);
                string? err = emp == "" || !emp.All(char.IsLetterOrDigit) ? "Số thẻ không hợp lệ"
                            : ymd == null ? $"Ngày báo giảm không đọc được ({dRaw})"
                            : no == "" ? "Thiếu số quyết định" : no.Length > 40 ? "Số quyết định quá dài" : null;
                var it = new Dictionary<string, object?> { ["ROW"] = r, ["EMPCD"] = emp, ["BHXH_DAT"] = ymd, ["DECISION_NO"] = no, ["STATUS"] = err == null ? "ok" : "error", ["NOTE"] = err };
                if (err == null && seen.TryGetValue(emp, out var prev))   // 1 người 2 dòng: lấy dòng dưới cùng
                { items[prev]["STATUS"] = "dup"; items[prev]["NOTE"] = $"Trùng số thẻ ở dòng {r} — lấy dòng {r}"; }
                if (err == null) seen[emp] = items.Count;
                items.Add(it);
            }
        }
        catch (Exception ex) { return Json(new { success = false, message = "Không đọc được file Excel: " + ex.Message }); }

        var good = items.Where(i => (string)i["STATUS"]! == "ok").ToList();
        if (items.Count == 0) return Json(new { success = false, message = "File không có dòng dữ liệu nào" });
        // số QĐ trùng giữa 2 người trong file -> cảnh báo (vẫn cho lưu)
        foreach (var g in good.GroupBy(i => (string)i["DECISION_NO"]!).Where(g => g.Count() > 1))
            foreach (var i in g) i["WARN"] = $"Số QĐ {g.Key} trùng {g.Count()} người";
        int saved = 0;
        if (good.Count > 0)
        {
            var o = JObject.Parse(await _svc.BhxhImportRawAsync(new
            {
                ROWS = good.Select(i => new { EMPCD = i["EMPCD"], BHXH_DAT = i["BHXH_DAT"], DECISION_NO = i["DECISION_NO"] }),
                DRY_RUN = !save, ACTOR_EMPCD = CurrentUser?.EmpCd
            }));
            if (o["success"]?.Value<bool>() != true) return Json(new { success = false, message = o["message"]?.ToString() ?? "Lỗi máy chủ" });
            saved = o["saved"]?.Value<int>() ?? 0;
            var byEmp = (o["data"] as JArray ?? new JArray()).OfType<JObject>().GroupBy(x => x["EMPCD"]?.ToString() ?? "").ToDictionary(g => g.Key, g => g.Last());
            foreach (var i in good)
            {
                if (!byEmp.TryGetValue((string)i["EMPCD"]!, out var x) || x["FOUND"]?.Value<bool>() != true)
                { i["STATUS"] = "notfound"; i["NOTE"] = "Không có số thẻ này trên ERP"; continue; }
                i["CNAME"] = VniConverter.ToUnicode(x["CNAME"]?.ToString() ?? "")?.Trim();
                i["RETDAT"] = x["RETDAT"]?.Type == JTokenType.Null ? null : x["RETDAT"]?.ToString();
                var oldNo = x["OLD_NO"]?.Type == JTokenType.Null ? null : x["OLD_NO"]?.ToString();
                if (!string.IsNullOrEmpty(oldNo) && !save) { i["STATUS"] = "overwrite"; i["NOTE"] = $"Đã có số {oldNo} — sẽ ghi đè"; }
                if (i["RETDAT"] == null) i["WARN"] = ((i.GetValueOrDefault("WARN") as string) is { } w ? w + " · " : "") + "ERP chưa có ngày nghỉ";
            }
        }
        return Json(new { success = true, saved, items });
    }
    private static string Fold(string s) =>
        new string((s ?? "").ToLowerInvariant().Replace('đ', 'd').Normalize(System.Text.NormalizationForm.FormD)
            .Where(ch => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray()).Trim();

    // In Quyết định nghỉ việc: empcds = các NV HR đã tick (giữ thứ tự HR chọn), gm = họ tên Tổng Giám Đốc in dưới chỗ ký
    [HttpGet]
    public async Task<IActionResult> Print(string empcds, string? gm)
    {
        var o = Unicode(await _svc.RetiredByEmpAsync(empcds ?? ""));
        var byEmp = (o["data"] as JArray ?? new JArray()).OfType<JObject>().GroupBy(r => r["EMPCD"]?.ToString() ?? "").ToDictionary(g => g.Key, g => g.First());
        var list = (empcds ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                 .Distinct().Where(byEmp.ContainsKey).Select(e => byEmp[e]).ToList();
        // Đã có bảng báo giảm BHXH: chỉ in người có số quyết định HR nhập (rút hồ sơ / nghỉ không báo đơn thì không in)
        bool bhxh = o["bhxh"]?.Value<bool>() == true;
        ViewBag.Bhxh = bhxh;
        if (bhxh)
        {
            ViewBag.Skipped = list.Where(r => string.IsNullOrWhiteSpace(r["DECISION_NO"]?.ToString())).Select(r => $"{r["CNAME"]} ({r["EMPCD"]})").ToList();
            list = list.Where(r => !string.IsNullOrWhiteSpace(r["DECISION_NO"]?.ToString())).ToList();
        }
        ViewBag.Gm = (gm ?? "").Trim();
        ViewBag.Error = o["success"]?.Value<bool>() == true ? null : o["message"]?.ToString();
        return View(list);
    }

    public class LogBody { public List<string> Empcds { get; set; } = new(); public string? Gm { get; set; } }

    // Trang in gọi sau khi hộp thoại in đóng (mỗi lần in / in lại = 1 dòng log / người)
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> LogPrint([FromBody] LogBody b)
        => string.IsNullOrEmpty(CurrentUser?.EmpCd) ? Json(new { success = false, message = "Phiên đăng nhập hết hạn" })
           : Content(await _svc.PrintLogRawAsync(new { EMPCDS = b.Empcds, GM_NAME = b.Gm, ACTOR_EMPCD = CurrentUser!.EmpCd }), "application/json");

    // Xuất Excel đúng tab đang xem (tab = list | retired) theo khoảng ngày
    [HttpGet]
    public async Task<IActionResult> Export(string tab, string from, string to, string? bhxh)
    {
        bool retired = tab == "retired";
        var o = Unicode(retired ? (IsMonth(bhxh) ? await _svc.RetiredByBhxhMonthAsync(bhxh!) : await _svc.RetiredRawAsync(Ymd(from), Ymd(to)))
                                : await _svc.ListRawAsync(Ymd(from), Ymd(to)));
        var rows = (o["data"] as JArray ?? new JArray()).OfType<JObject>().ToList();
        // chỉ cột NGÀY (yyyyMMdd) mới đổi dd/MM/yyyy — mã NV / người in cũng 8 chữ số, trước đổi nhầm thành "01/11/2307"
        string[] dateKeys = { "INPUT_DAT", "RESG_DAT", "RETDAT", "IGENTDAT", "BIRTHDAT", "BHXH_DAT" };
        string D(JObject r, string k) { var s = r[k]?.ToString() ?? ""; return s.Length == 8 && dateKeys.Contains(k) ? $"{s[6..]}/{s[4..6]}/{s[..4]}" : s; }
        var cols = retired
            ? new (string H, Func<JObject, string> V)[] {
                ("Mã NV", r => D(r, "EMPCD")), ("Họ tên", r => D(r, "CNAME")), ("Giới tính", r => D(r, "SEXGB") == "F" ? "Nữ" : "Nam"),
                ("Bộ phận", r => D(r, "DEPTNM")), ("Line", r => D(r, "TEAMNM")), ("Work", r => D(r, "WORKNM")),
                ("Ngày vào", r => D(r, "IGENTDAT")), ("Ngày nghỉ", r => D(r, "RETDAT")), ("Thâm niên", r => D(r, "SENIORITY")),
                ("Lý do (ERP)", r => D(r, "RET_NEW")), ("Lý do (đơn)", r => D(r, "RESG_REASON")), ("Ngày sinh", r => D(r, "BIRTHDAT")),
                ("Số CCCD / định danh", r => D(r, "JUMINNO")), ("Số sổ BHXH", r => D(r, "OLDAGE_NO")), ("SĐT", r => D(r, "HOMETEL")),
                ("Nơi cư trú (đơn)", r => D(r, "RESG_ADDR")), ("Hộ khẩu", r => string.Join(", ", new[] { D(r, "ADDRESS_ETC"), D(r, "WARD"), D(r, "PROVINCE") }.Where(x => x != ""))),
                ("Số đơn (STT)", r => D(r, "STT")), ("Ngày báo giảm BHXH", r => D(r, "BHXH_DAT")), ("Số quyết định", r => D(r, "DECISION_NO")),
                ("Số lần in QĐ", r => D(r, "PRINT_COUNT")), ("In lần cuối", r => D(r, "LAST_PRINT_DT")), ("Người in", r => D(r, "LAST_PRINT_BY")) }
            : new (string H, Func<JObject, string> V)[] {
                ("Số đơn (STT)", r => D(r, "STT")), ("Mã NV", r => D(r, "EMPCD")), ("Họ tên", r => D(r, "CNAME")),
                ("Bộ phận", r => D(r, "DEPTNM")), ("Line", r => D(r, "TEAMNM")), ("Work", r => D(r, "WORKNM")),
                ("Ngày nhập", r => D(r, "INPUT_DAT")), ("Ngày xin nghỉ", r => D(r, "RESG_DAT")), ("Lý do", r => D(r, "REASON")),
                ("SĐT", r => D(r, "TELEPHONE")), ("Địa chỉ", r => D(r, "ADDR")), ("Email", r => D(r, "EMAIL_VS")),
                ("Duyệt", r => D(r, "APPROVAL")), ("Huỷ", r => D(r, "INVALID")), ("Cam kết thuế", r => D(r, "TAX_COMMIT")),
                ("Ngày nghỉ (ERP)", r => D(r, "RETDAT")), ("Ngày báo giảm BHXH", r => D(r, "BHXH_DAT")), ("Số quyết định", r => D(r, "DECISION_NO")), ("Số lần in QĐ", r => D(r, "PRINT_COUNT")), ("In lần cuối", r => D(r, "LAST_PRINT_DT")), ("Người in", r => D(r, "LAST_PRINT_BY")) };
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(retired ? "Da nghi viec" : "Don xin nghi viec");
        for (int c = 0; c < cols.Length; c++) ws.Cell(1, c + 1).Value = cols[c].H;
        ws.Row(1).Style.Font.Bold = true; ws.Row(1).Style.Fill.BackgroundColor = XLColor.FromHtml("#e2e8f0");
        for (int i = 0; i < rows.Count; i++)
            for (int c = 0; c < cols.Length; c++) ws.Cell(i + 2, c + 1).SetValue(cols[c].V(rows[i]));   // chuỗi: giữ số 0 đầu mã NV / CCCD
        ws.SheetView.FreezeRows(1); ws.Columns().AdjustToContents(8, 60);
        using var ms = new MemoryStream(); wb.SaveAs(ms);
        return File(ms.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    IsMonth(bhxh) && retired ? $"DaNghiViec_BaoGiam_{bhxh}.xlsx" : $"{(retired ? "DaNghiViec" : "DonXinNghiViec")}_{Ymd(from)}_{Ymd(to)}.xlsx");
    }
}
