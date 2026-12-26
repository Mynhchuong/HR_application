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

    [HttpGet]
    public async Task<IActionResult> Retired(string from, string to)
        => Content(Unicode(await _svc.RetiredRawAsync(Ymd(from), Ymd(to))).ToString(Newtonsoft.Json.Formatting.None), "application/json");

    // In Quyết định nghỉ việc: empcds = các NV HR đã tick (giữ thứ tự HR chọn), gm = họ tên Tổng Giám Đốc in dưới chỗ ký
    [HttpGet]
    public async Task<IActionResult> Print(string empcds, string? gm)
    {
        var o = Unicode(await _svc.RetiredByEmpAsync(empcds ?? ""));
        var byEmp = (o["data"] as JArray ?? new JArray()).OfType<JObject>().GroupBy(r => r["EMPCD"]?.ToString() ?? "").ToDictionary(g => g.Key, g => g.First());
        var list = (empcds ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                 .Distinct().Where(byEmp.ContainsKey).Select(e => byEmp[e]).ToList();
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
    public async Task<IActionResult> Export(string tab, string from, string to)
    {
        bool retired = tab == "retired";
        var o = Unicode(retired ? await _svc.RetiredRawAsync(Ymd(from), Ymd(to)) : await _svc.ListRawAsync(Ymd(from), Ymd(to)));
        var rows = (o["data"] as JArray ?? new JArray()).OfType<JObject>().ToList();
        // chỉ cột NGÀY (yyyyMMdd) mới đổi dd/MM/yyyy — mã NV / người in cũng 8 chữ số, trước đổi nhầm thành "01/11/2307"
        string[] dateKeys = { "INPUT_DAT", "RESG_DAT", "RETDAT", "IGENTDAT", "BIRTHDAT" };
        string D(JObject r, string k) { var s = r[k]?.ToString() ?? ""; return s.Length == 8 && dateKeys.Contains(k) ? $"{s[6..]}/{s[4..6]}/{s[..4]}" : s; }
        var cols = retired
            ? new (string H, Func<JObject, string> V)[] {
                ("Mã NV", r => D(r, "EMPCD")), ("Họ tên", r => D(r, "CNAME")), ("Giới tính", r => D(r, "SEXGB") == "F" ? "Nữ" : "Nam"),
                ("Bộ phận", r => D(r, "DEPTNM")), ("Line", r => D(r, "TEAMNM")), ("Work", r => D(r, "WORKNM")),
                ("Ngày vào", r => D(r, "IGENTDAT")), ("Ngày nghỉ", r => D(r, "RETDAT")), ("Thâm niên", r => D(r, "SENIORITY")),
                ("Lý do (ERP)", r => D(r, "RET_NEW")), ("Lý do (đơn)", r => D(r, "RESG_REASON")), ("Ngày sinh", r => D(r, "BIRTHDAT")),
                ("Số CCCD / định danh", r => D(r, "JUMINNO")), ("Số sổ BHXH", r => D(r, "OLDAGE_NO")), ("SĐT", r => D(r, "HOMETEL")),
                ("Nơi cư trú (đơn)", r => D(r, "RESG_ADDR")), ("Hộ khẩu", r => string.Join(", ", new[] { D(r, "ADDRESS_ETC"), D(r, "WARD"), D(r, "PROVINCE") }.Where(x => x != ""))),
                ("Số đơn (STT)", r => D(r, "STT")), ("Số lần in QĐ", r => D(r, "PRINT_COUNT")), ("In lần cuối", r => D(r, "LAST_PRINT_DT")), ("Người in", r => D(r, "LAST_PRINT_BY")) }
            : new (string H, Func<JObject, string> V)[] {
                ("Số đơn (STT)", r => D(r, "STT")), ("Mã NV", r => D(r, "EMPCD")), ("Họ tên", r => D(r, "CNAME")),
                ("Bộ phận", r => D(r, "DEPTNM")), ("Line", r => D(r, "TEAMNM")), ("Work", r => D(r, "WORKNM")),
                ("Ngày nhập", r => D(r, "INPUT_DAT")), ("Ngày xin nghỉ", r => D(r, "RESG_DAT")), ("Lý do", r => D(r, "REASON")),
                ("SĐT", r => D(r, "TELEPHONE")), ("Địa chỉ", r => D(r, "ADDR")), ("Email", r => D(r, "EMAIL_VS")),
                ("Duyệt", r => D(r, "APPROVAL")), ("Huỷ", r => D(r, "INVALID")), ("Cam kết thuế", r => D(r, "TAX_COMMIT")),
                ("Ngày nghỉ (ERP)", r => D(r, "RETDAT")), ("Số lần in QĐ", r => D(r, "PRINT_COUNT")), ("In lần cuối", r => D(r, "LAST_PRINT_DT")), ("Người in", r => D(r, "LAST_PRINT_BY")) };
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(retired ? "Da nghi viec" : "Don xin nghi viec");
        for (int c = 0; c < cols.Length; c++) ws.Cell(1, c + 1).Value = cols[c].H;
        ws.Row(1).Style.Font.Bold = true; ws.Row(1).Style.Fill.BackgroundColor = XLColor.FromHtml("#e2e8f0");
        for (int i = 0; i < rows.Count; i++)
            for (int c = 0; c < cols.Length; c++) ws.Cell(i + 2, c + 1).SetValue(cols[c].V(rows[i]));   // chuỗi: giữ số 0 đầu mã NV / CCCD
        ws.SheetView.FreezeRows(1); ws.Columns().AdjustToContents(8, 60);
        using var ms = new MemoryStream(); wb.SaveAs(ms);
        return File(ms.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    $"{(retired ? "DaNghiViec" : "DonXinNghiViec")}_{Ymd(from)}_{Ymd(to)}.xlsx");
    }
}
