using ClosedXML.Excel;
using HR_web.API.Service;
using HR_web.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json.Linq;

namespace HR_web.Controllers.HR;

// Theo dõi nghỉ hưu (07/12/2026) — trang HR (desktop). NV xem của chính mình trên trang Hồ sơ (ProfileController).
[Authorize(Roles = "Admin,HR")]
public class RetirementController : BaseController
{
    private readonly RetirementService _svc;
    public RetirementController(RetirementService svc) => _svc = svc;

    private string Actor => CurrentUser?.EmpCd ?? "";
    private const string NoSession = "{\"success\":false,\"message\":\"Phiên đăng nhập hết hạn\"}";

    // Chưa triển khai: tắt cấu hình thì cả trang lẫn API của trang trả 404 (gõ thẳng URL cũng không vào được)
    public override void OnActionExecuting(Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext context)
    {
        if (!SideMenuBuilder.RetirementOn) { context.Result = NotFound(); return; }
        base.OnActionExecuting(context);
    }

    public IActionResult Index() => View();

    // Tên NV / bộ phận trong ERP là font VNI -> đổi Unicode để tìm kiếm + hiển thị
    [HttpGet]
    public async Task<IActionResult> List()
    {
        var o = JObject.Parse(await _svc.ListRawAsync());
        if (o["data"] is JArray arr)
            foreach (var r in arr.OfType<JObject>())
                foreach (var k in new[] { "CNAME", "DEPTNM", "TEAMNM", "WORKNM" })
                    if (r[k]?.Type == JTokenType.String) r[k] = VniConverter.ToUnicode(r[k]!.ToString());
        return Content(o.ToString(Newtonsoft.Json.Formatting.None), "application/json");
    }

    public class UpdateBody
    {
        public string Empcd { get; set; } = ""; public bool Continue { get; set; } public bool Letter { get; set; }
        public string? LetterDate { get; set; } public string? Remark { get; set; } public string? BirthFix { get; set; }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Update([FromBody] UpdateBody b)
        => Actor == "" ? Content(NoSession, "application/json")
           : Content(await _svc.UpdateRawAsync(new { EMPCD = b.Empcd, CONTINUE = b.Continue, LETTER = b.Letter, LETTER_DATE = b.LetterDate, REMARK = b.Remark, BIRTH_FIX = b.BirthFix, ACTOR_EMPCD = Actor }), "application/json");

    public class ConfigBody { public int NoticeDays { get; set; } }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Config([FromBody] ConfigBody b)
        => Actor == "" ? Content(NoSession, "application/json")
           : Content(await _svc.ConfigRawAsync(new { NOTICE_DAYS = b.NoticeDays, ACTOR_EMPCD = Actor }), "application/json");

    public class ProfileConfigBody { public bool Show { get; set; } public int Months { get; set; } public string? Fields { get; set; } }

    // HR cài thẻ "Tuổi nghỉ hưu" trên Hồ sơ NV: hiện / ẩn, ai thấy, hiện những dòng nào
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ProfileConfig([FromBody] ProfileConfigBody b)
        => Actor == "" ? Content(NoSession, "application/json")
           : Content(await _svc.ProfileConfigRawAsync(new { SHOW = b.Show, MONTHS = b.Months, FIELDS = b.Fields, ACTOR_EMPCD = Actor }), "application/json");

    // Lộ trình tuổi nghỉ hưu (năm đủ tuổi -> tuổi) — luật đổi thì HR sửa ở đây, không phải sửa code
    [HttpGet]
    public async Task<IActionResult> Rules() => Content(await _svc.RulesRawAsync(), "application/json");

    public class RuleRowBody { public string Sex { get; set; } = ""; public int Year { get; set; } public int AgeMonths { get; set; } }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveRules([FromBody] List<RuleRowBody>? rows)
        => Actor == "" ? Content(NoSession, "application/json")
           : Content(await _svc.SaveRulesRawAsync(new { ROWS = (rows ?? new()).Select(r => new { SEX = r.Sex, YEAR_NO = r.Year, AGE_MONTHS = r.AgeMonths }), ACTOR_EMPCD = Actor }), "application/json");

    // Nhập file theo dõi của HR (sheet "list detail"): cột "x" = "continue to work after retirement age" -> tiếp tục làm;
    // cột "ressignation letter" là ngày -> đã nộp đơn; cột "birth day fix" khác ERP -> ngày sinh HR sửa. Không đụng ghi chú HR đã gõ.
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Import(IFormFile? file)
    {
        if (Actor == "") return Content(NoSession, "application/json");
        if (file == null || file.Length == 0) return Json(new { success = false, message = "Chọn file Excel" });
        var rows = new List<object>();
        try
        {
            using var wb = new XLWorkbook(file.OpenReadStream());
            var ws = wb.Worksheets.FirstOrDefault(w => w.Name.Trim().Equals("list detail", StringComparison.OrdinalIgnoreCase)) ?? wb.Worksheet(1);
            // Tìm dòng tiêu đề (có ô "Empcd") trong 10 dòng đầu
            IXLRow? hdr = ws.RowsUsed().Take(10).FirstOrDefault(r => r.CellsUsed().Any(c => c.GetString().Trim().Equals("Empcd", StringComparison.OrdinalIgnoreCase)));
            if (hdr == null) return Json(new { success = false, message = "Không thấy cột \"Empcd\" (dùng sheet \"list detail\" của file theo dõi nghỉ hưu)" });
            int Col(params string[] names) => hdr.CellsUsed().FirstOrDefault(c => names.Any(n => c.GetString().Trim().Equals(n, StringComparison.OrdinalIgnoreCase)))?.Address.ColumnNumber ?? 0;
            int cEmp = Col("Empcd"), cX = Col("x"), cLetter = Col("ressignation letter", "resignation letter"), cBirth = Col("birth day fix", "birth day", "DateOfBirth");
            foreach (var r in ws.RowsUsed().Where(r => r.RowNumber() > hdr.RowNumber()))
            {
                var emp = r.Cell(cEmp).GetString().Trim();
                if (emp == "") continue;
                bool cont = cX > 0 && r.Cell(cX).GetString().Contains("continue", StringComparison.OrdinalIgnoreCase);
                DateTime? ld = null;
                if (cLetter > 0 && r.Cell(cLetter).TryGetValue<DateTime>(out var d) && d.Year > 2000) ld = d;
                DateTime? bd = cBirth > 0 && r.Cell(cBirth).TryGetValue<DateTime>(out var b) && b.Year > 1900 ? b : null;
                if (!cont && ld == null && bd == null) continue;
                // API chỉ lưu ngày sinh khi khác ERP (HR sửa tay) — dòng không có gì khác thì bỏ qua
                rows.Add(new { EMPCD = emp, CONTINUE = cont, LETTER = ld != null, LETTER_DATE = ld?.ToString("yyyy-MM-dd"), FILE_BIRTH = bd?.ToString("yyyy-MM-dd"), ACTOR_EMPCD = Actor });
            }
        }
        catch (Exception ex) { return Json(new { success = false, message = "Không đọc được file: " + ex.Message }); }
        if (rows.Count == 0) return Json(new { success = false, message = "File không có dữ liệu (cần sheet \"list detail\" của file theo dõi nghỉ hưu)" });
        return Content(await _svc.ImportRawAsync(rows), "application/json");
    }
}
