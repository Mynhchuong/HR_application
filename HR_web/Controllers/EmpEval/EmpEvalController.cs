using ClosedXML.Excel;
using HR_web.API.Service;
using HR_web.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json.Linq;

namespace HR_web.Controllers.EmpEval;

// Đánh giá tái ký HĐ / thử việc — bước 1: trang HR cài đặt bộ quy tắc (có phiên bản) + tính thử điểm nhân sự.
// Mọi role HR được cài quy tắc (HR chốt 2026-11-28, câu 18).
[Authorize(Roles = "Admin,HR")]
public class EmpEvalController : BaseController
{
    private readonly EmpEvalService _service;
    public EmpEvalController(EmpEvalService service) => _service = service;

    public IActionResult Rules() => View();

    [HttpGet]
    public async Task<IActionResult> GetRules(string form = "RENEW")
        => Content(await _service.RulesRawAsync(form), "application/json");

    [HttpGet]
    public async Task<IActionResult> GetVersions(string form = "RENEW")
        => Content(await _service.VersionsRawAsync(form), "application/json");

    [HttpGet]
    public async Task<IActionResult> GetRuleset(int id)
        => Content(await _service.RulesetRawAsync(id), "application/json");

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveRules([FromBody] JObject ruleset)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
            return Json(new { success = false, message = "Phiên đăng nhập hết hạn" });
        return Content(await _service.SaveRulesRawAsync(new { RULESET = ruleset, ACTOR_EMPCD = CurrentUser.EmpCd }), "application/json");
    }

    public class PreviewBody
    {
        public JObject?      Ruleset { get; set; }
        public List<string>  Empcds  { get; set; } = new();
        public string        Window  { get; set; } = "RULE";
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Preview([FromBody] PreviewBody body)
        => Content(await _service.PreviewRawAsync(new { RULESET = body.Ruleset, EMPCDS = body.Empcds, WINDOW = body.Window }), "application/json");

    // ════════════════════════════════════════════════════════════════════
    //  HỒ SƠ ĐÁNH GIÁ (bước 2) — HR xem danh sách theo tháng, chọn + gửi, tính lại điểm, huỷ
    // ════════════════════════════════════════════════════════════════════

    public IActionResult Cases() => View();

    // Xem trước + in / lưu PDF phiếu đánh giá các hồ sơ HR tick (?ids=1,2,3) — dữ liệu lấy qua GetCase như popup chi tiết
    public IActionResult PrintForms() => View();

    [HttpGet]
    public async Task<IActionResult> GetCases(string? month, string form = "RENEW", string? group = null, string? status = null,
                                              string? deptcd = null, string? search = null, int page = 1, int page_size = 50, string? wk = null,
                                              string? linecd = null, string? workcd = null)
    {
        var q = new List<string> { $"form={Uri.EscapeDataString(form)}", $"page={page}", $"page_size={page_size}" };
        void Add(string k, string? v) { if (!string.IsNullOrWhiteSpace(v)) q.Add($"{k}={Uri.EscapeDataString(v)}"); }
        Add("month", month); Add("group", group); Add("status", status); Add("deptcd", deptcd); Add("search", search);
        Add("linecd", linecd); Add("workcd", workcd);   // lọc Phòng / Tổ / Công việc (11/12/2026)
        Add("wk", wk);   // lọc NV xác nhận tái ký (10/12/2026)
        return Content(await _service.CasesRawAsync(string.Join("&", q)), "application/json");
    }

    [HttpGet]
    public async Task<IActionResult> GetMonths(string form = "RENEW") => Content(await _service.MonthsRawAsync(form), "application/json");

    [HttpGet]
    public async Task<IActionResult> GetCase(int id) => Content(await _service.CaseRawAsync(id), "application/json");

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Generate(string? month = null)
    {
        if (!string.IsNullOrEmpty(month) && !System.Text.RegularExpressions.Regex.IsMatch(month, "^[0-9]{6}$"))
            return Json(new { success = false, message = "Tháng không hợp lệ" });
        return Content(await _service.GenerateRawAsync(month), "application/json");
    }

    public class IdsBody { public List<int> Ids { get; set; } = new(); public string? Reason { get; set; } }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Send([FromBody] IdsBody body)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd)) return Json(new { success = false, message = "Phiên đăng nhập hết hạn" });
        return Content(await _service.SendRawAsync(new { IDS = body.Ids, ACTOR_EMPCD = CurrentUser.EmpCd }), "application/json");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel([FromBody] IdsBody body)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd)) return Json(new { success = false, message = "Phiên đăng nhập hết hạn" });
        return Content(await _service.CancelRawAsync(new { IDS = body.Ids, REASON = body.Reason, ACTOR_EMPCD = CurrentUser.EmpCd }), "application/json");
    }

    public class RecalcBody { public int Id { get; set; } public string? Window { get; set; } }   // Window trống = giữ kỳ đã lưu

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Recalc([FromBody] RecalcBody body)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd)) return Json(new { success = false, message = "Phiên đăng nhập hết hạn" });
        return Content(await _service.RecalcRawAsync(body.Id, new { WINDOW = body.Window, ACTOR_EMPCD = CurrentUser.EmpCd }), "application/json");
    }

    // ════════════════════════════════════════════════════════════════════
    //  HR XỬ LÝ CUỐI (bước 4): sửa vi phạm, yêu cầu làm lại, chốt, Excel
    // ════════════════════════════════════════════════════════════════════

    private string Actor => CurrentUser?.EmpCd ?? "";
    private const string NoSession = "{\"success\":false,\"message\":\"Phiên đăng nhập hết hạn\"}";

    public class DayBody
    {
        public int Id { get; set; } public int DayId { get; set; } public bool Excluded { get; set; }
        public string? ItemCd { get; set; } public string? Dat { get; set; } public decimal? Val { get; set; } public string? Note { get; set; }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DayToggle([FromBody] DayBody b)
        => Actor == "" ? Content(NoSession, "application/json")
           : Content(await _service.DayToggleRawAsync(b.Id, new { DAY_ID = b.DayId, EXCLUDED = b.Excluded, NOTE = b.Note, ACTOR_EMPCD = Actor }), "application/json");

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DayAdd([FromBody] DayBody b)
        => Actor == "" ? Content(NoSession, "application/json")
           : Content(await _service.DayAddRawAsync(b.Id, new { ITEM_CD = b.ItemCd, DAT = b.Dat, VAL = b.Val, NOTE = b.Note, ACTOR_EMPCD = Actor }), "application/json");

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DayDelete([FromBody] DayBody b)
        => Actor == "" ? Content(NoSession, "application/json")
           : Content(await _service.DayDeleteRawAsync(b.Id, new { DAY_ID = b.DayId, ACTOR_EMPCD = Actor }), "application/json");

    public class RedoBody { public int Id { get; set; } public int LevelSeq { get; set; } public string Due { get; set; } = ""; public string? Note { get; set; } }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Redo([FromBody] RedoBody b)
        => Actor == "" ? Content(NoSession, "application/json")
           : Content(await _service.RedoRawAsync(b.Id, new { LEVEL_SEQ = b.LevelSeq, DUE = b.Due, NOTE = b.Note, ACTOR_EMPCD = Actor }), "application/json");

    public class FinalizeBody { public List<int> Ids { get; set; } = new(); public string? Result { get; set; } public string? Note { get; set; } }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Finalize([FromBody] FinalizeBody b)
        => Actor == "" ? Content(NoSession, "application/json")
           : Content(await _service.FinalizeRawAsync(new { IDS = b.Ids, RESULT = b.Result, NOTE = b.Note, ACTOR_EMPCD = Actor }), "application/json");

    // NV xác nhận tái ký (10/12/2026): HR "Gửi lại" thông báo + mở hạn mới (Due yyyy-MM-dd) cho từng người / chọn nhiều
    public class WkResendBody { public List<int> Ids { get; set; } = new(); public string Due { get; set; } = ""; }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> WorkerResend([FromBody] WkResendBody b)
        => Actor == "" ? Content(NoSession, "application/json")
           : Content(await _service.WorkerResendRawAsync(new { IDS = b.Ids, DUE = b.Due, ACTOR_EMPCD = Actor }), "application/json");

    // Excel tháng: tái ký tách sheet Công nhân / Nhân viên; thử việc 1 sheet. Tên ERP (VNI) đổi sang Unicode.
    [HttpGet]
    public async Task<IActionResult> ExportExcel(string month, string form = "RENEW")
    {
        var root = JObject.Parse(await _service.ExportRawAsync(month ?? "", form));
        if (root["success"]?.ToObject<bool>() != true) return BadRequest(root["message"]?.ToString() ?? "Lỗi");
        var cases  = root["cases"]  as JArray ?? new JArray();
        var items  = (root["items"]  as JArray ?? new JArray()).ToList();
        var levels = (root["levels"] as JArray ?? new JArray()).ToList();
        bool renew = form.ToUpper() == "RENEW";
        // 3 cột NV xác nhận tái ký (10/12/2026) — API chỉ trả khi đã bật + có cột WK_*
        bool wk = renew && root["wkReady"]?.ToObject<bool>() == true;
        string[] levelCodes = { "TEAMLEAD", "SUP", "DEPUTY", "MANAGER", "EXPAT" };
        string[] levelNames = { "Team Lead", "Sup", "Deputy", "Manager", "Expat" };
        string[] itemCodes  = { "KP", "DISCIPLINE", "LATE_EARLY", "ATTENDANCE", "EARLY_LUNCH", "MISS_PUNCH", "OT_UNCONFIRMED" };
        string[] itemNames  = { "Vắng KP", "Kỷ luật", "Trễ / sớm", "Chuyên cần", "Ăn sớm", "Quên chấm công", "Quên xác nhận TC" };
        // Chỉ xuất các chỉ số thực sự có trong tháng (quy tắc có thể tắt bớt)
        var usedItems = itemCodes.Select((c, i) => (c, n: itemNames[i])).Where(x => items.Any(it => it["ITEM_CD"]?.ToString() == x.c)).ToList();
        // Điểm cộng (khoá học + HR cộng tay) cột riêng — điểm NS = TB các mục trên + điểm cộng (tối đa 100)
        bool hasBonus = items.Any(it => it["ITEM_CD"]?.ToString() == "BONUS");

        static string U(JToken? t) => VniConverter.ToUnicode(t?.ToString()) ?? "";
        static string D(JToken? t) { var s = t?.ToString(); return string.IsNullOrEmpty(s) ? "" : DateTime.TryParse(s, out var d) ? d.ToString("dd/MM/yyyy") : s; }
        string LevelText(JToken l) => l["STATUS"]?.ToString() switch
        {
            "DONE"    => renew ? (l["AGREE"]?.ToString() == "Y" ? "Đồng ý" : "Không đồng ý") : $"{l["MGR_SCORE"]} ({(l["AGREE"]?.ToString() == "Y" ? "Đạt" : "Không đạt")})",
            "TIMEOUT" => "Quá hạn",
            "ACTIVE"  => "Đang chấm",
            _         => "Chờ"
        };
        // Ký hiệu loại HĐ như file Excel HR (3 năm = "3NL2"); nY khác -> "n năm"
        string Term(string? t) => t switch
        {
            "3Y" => "3NL2", "KXD" => "KXD",
            { Length: 2 } when t[1] == 'Y' && char.IsDigit(t[0]) => $"{t[0]} năm",
            _ => t ?? ""
        };
        string Final(string? r) => r switch { "RENEW" => "Tái ký", "NOT_RENEW" => "Không tái ký", "PASS" => "Đạt", "FAIL" => "Không đạt", _ => "" };
        string Status(string? s) => s switch { "LISTED" => "Chờ HR gửi", "IN_PROGRESS" => "Đang đánh giá", "WAITING_HR" => "Chờ HR chốt", "FINAL" => "Đã chốt", _ => s ?? "" };
        string WkText(string? s) => s switch { "AGREE" => "Đồng ý", "DISAGREE" => "Không đồng ý", "NORESP" => "Không phản hồi", "PENDING" => "Chưa xác nhận", _ => "Chưa gửi" };
        // Chuỗi có giờ "yyyy-MM-dd HH:mm" — không dùng DateTime.TryParse theo culture máy chủ
        static string DT(JToken? t, string fmt)
        {
            var s = t?.Type == JTokenType.Null ? null : t?.ToString();
            if (string.IsNullOrEmpty(s)) return "";
            return DateTime.TryParseExact(s.Length >= 16 ? s[..16] : s[..Math.Min(10, s.Length)], new[] { "yyyy-MM-dd HH:mm", "yyyy-MM-dd" },
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
                ? d.ToString(fmt, System.Globalization.CultureInfo.InvariantCulture) : s;
        }

        using var wb = new XLWorkbook();
        void Sheet(string name, IEnumerable<JToken> rows)
        {
            var ws = wb.Worksheets.Add(name);
            var hdr = new List<string> { "STT", renew ? "Loại HĐ tiếp" : "HĐ tiếp (nếu đạt)", "Số thẻ", "Họ và tên", "Ngày vào làm", "Bộ phận", "Tổ",
                                         renew ? "Hết HĐ" : "Hết thử việc", "HĐ tiếp từ", "HĐ tiếp đến" };
            if (renew)
            {
                foreach (var (c, n) in usedItems) { hdr.Add($"{n} (lần)"); hdr.Add($"Điểm {n}"); }
                if (hasBonus) hdr.Add("Điểm cộng");
                hdr.Add(hasBonus ? "Điểm NS (TB + cộng)" : "Điểm NS TB"); hdr.Add("NS đạt");
            }
            hdr.AddRange(levelNames);
            if (wk) hdr.AddRange(new[] { "NV xác nhận", "Lúc NV xác nhận", "Hạn NV xác nhận" });
            hdr.AddRange(new[] { renew ? "Quản lý kết luận" : "Điểm quản lý", "Kết quả HR chốt", "Ghi chú HR", "Trạng thái", "Nghỉ dài" });
            for (int i = 0; i < hdr.Count; i++)
            {
                var c = ws.Cell(1, i + 1); c.Value = hdr[i];
                c.Style.Font.Bold = true; c.Style.Font.FontColor = XLColor.White; c.Style.Fill.BackgroundColor = XLColor.FromHtml("#217346");
                c.Style.Alignment.WrapText = true;
            }
            int r = 2;
            foreach (var k in rows)
            {
                int id = k["ID"]!.ToObject<int>(), col = 1;
                ws.Cell(r, col++).Value = r - 1;
                ws.Cell(r, col++).Value = Term(k["NEXT_TERM"]?.ToString());
                ws.Cell(r, col++).SetValue(k["EMPCD"]?.ToString() ?? "");
                ws.Cell(r, col++).Value = U(k["CNAME"]);
                var ig = k["IGENTDAT"]?.ToString() ?? "";
                ws.Cell(r, col++).Value = ig.Length == 8 ? $"{ig[6..8]}/{ig[4..6]}/{ig[..4]}" : ig;
                ws.Cell(r, col++).Value = U(k["DEPTNM"]) is { Length: > 0 } dn ? dn : k["DEPTCD"]?.ToString() ?? "";
                ws.Cell(r, col++).Value = U(k["WORKNM"]) is { Length: > 0 } wn ? wn : $"{k["LINECD"]}·{k["WORKCD"]}";
                ws.Cell(r, col++).Value = D(k["END_DATE"]);
                ws.Cell(r, col++).Value = D(k["NEXT_FROM"]);
                ws.Cell(r, col++).Value = k["NEXT_TO"] is { Type: not JTokenType.Null } nt && nt.ToString() != "" ? D(nt) : (k["NEXT_TERM"]?.ToString() == "KXD" ? "Không thời hạn" : "");
                if (renew)
                {
                    foreach (var (c, _) in usedItems)
                    {
                        var it = items.FirstOrDefault(x => x["CASE_ID"]!.ToObject<int>() == id && x["ITEM_CD"]?.ToString() == c);
                        ws.Cell(r, col++).Value = it?["CNT"]?.ToObject<decimal>() ?? 0;
                        ws.Cell(r, col++).Value = it?["SCORE"]?.ToObject<decimal>() ?? 0;
                    }
                    if (hasBonus)
                    {
                        var b = items.FirstOrDefault(x => x["CASE_ID"]!.ToObject<int>() == id && x["ITEM_CD"]?.ToString() == "BONUS");
                        ws.Cell(r, col++).Value = b?["SCORE"]?.ToObject<decimal>() ?? 0;
                    }
                    ws.Cell(r, col++).Value = k["HR_SCORE"]?.Type == JTokenType.Null ? "" : k["HR_SCORE"]!.ToObject<decimal>().ToString("0.##");
                    var pass = k["HR_PASS"]?.ToString();
                    ws.Cell(r, col).Value = pass == "Y" ? "Đạt" : pass == "N" ? "Không đủ ĐK" : "";
                    if (pass == "N") ws.Cell(r, col).Style.Font.FontColor = XLColor.Red;
                    col++;
                }
                foreach (var lc in levelCodes)
                {
                    var l = levels.FirstOrDefault(x => x["CASE_ID"]!.ToObject<int>() == id && x["LEVEL_CD"]?.ToString() == lc);
                    var cell = ws.Cell(r, col++);
                    if (l == null) { cell.Value = "—"; continue; }
                    cell.Value = LevelText(l) + (string.IsNullOrWhiteSpace(l["REMARK"]?.ToString()) ? "" : $" — {l["REMARK"]}");
                    if (l["STATUS"]?.ToString() == "DONE")
                        cell.Style.Font.FontColor = l["AGREE"]?.ToString() == "Y" ? XLColor.FromHtml("#15803d") : XLColor.Red;
                }
                if (wk)
                {
                    var ws0 = k["WK_STATUS"]?.Type == JTokenType.Null ? null : k["WK_STATUS"]?.ToString();
                    var wc = ws.Cell(r, col++);
                    wc.Value = WkText(ws0);
                    if (ws0 == "DISAGREE") wc.Style.Font.FontColor = XLColor.Red;
                    else if (ws0 == "NORESP") wc.Style.Font.FontColor = XLColor.FromHtml("#c2410c");
                    ws.Cell(r, col++).Value = DT(k["WK_ANSWER_DT"], "dd/MM/yyyy HH:mm");
                    ws.Cell(r, col++).Value = DT(k["WK_DUE"], "dd/MM/yyyy");
                }
                ws.Cell(r, col++).Value = renew
                    ? (k["MGR_AGREE"]?.ToString() == "Y" ? "Đồng ý ký" : k["MGR_AGREE"]?.ToString() == "N" ? "Không đồng ý" : "")
                    : (k["MGR_SCORE"]?.Type == JTokenType.Null ? "" : k["MGR_SCORE"]!.ToString());
                ws.Cell(r, col++).Value = Final(k["FINAL_RESULT"]?.ToString());
                ws.Cell(r, col++).Value = k["FINAL_NOTE"]?.ToString() ?? "";
                ws.Cell(r, col++).Value = Status(k["STATUS"]?.ToString());
                ws.Cell(r, col++).Value = k["LONG_LEAVE"]?.ToString() == "Y" ? "Có" : "";
                r++;
            }
            ws.SheetView.FreezeRows(1);
            ws.Range(1, 1, Math.Max(1, r - 1), hdr.Count).SetAutoFilter();
            ws.Columns().AdjustToContents();
            ws.Row(1).Height = 32;
        }

        if (renew)
        {
            Sheet("Công nhân", cases.Where(k => k["IS_STAFF"]?.ToString() != "Y"));
            Sheet("Nhân viên", cases.Where(k => k["IS_STAFF"]?.ToString() == "Y"));
        }
        else Sheet("Thử việc", cases);

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return File(ms.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"DanhGia{(renew ? "TaiKy" : "ThuViec")}_{month}.xlsx");
    }
}
