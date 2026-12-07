using Microsoft.AspNetCore.Mvc;
using HR_api.Services;

namespace HR_api.Controllers;

// Theo dõi nghỉ hưu — phân quyền (HR xem danh sách, NV chỉ xem của mình) nằm ở HR_web như các module khác.
[ApiController]
[Route("apiHR/[controller]")]
public class RetirementController : ControllerBase
{
    private readonly RetirementService _svc;
    public RetirementController(RetirementService svc) => _svc = svc;

    // Chưa chạy Scripts/create_retirement.sql -> câu dễ hiểu thay ORA-00942
    private static string Msg(Exception ex) => ex is Oracle.ManagedDataAccess.Client.OracleException { Number: 942 }
        ? "Chưa tạo bảng nghỉ hưu trên DB — nhờ IT chạy HR_api/Scripts/create_retirement.sql" : ex.Message;

    public class UpdateBody
    {
        public string  EMPCD       { get; set; } = "";
        public bool    CONTINUE    { get; set; }
        public bool    LETTER      { get; set; }
        public string? LETTER_DATE { get; set; }
        public string? REMARK      { get; set; }
        public string? BIRTH_FIX   { get; set; }   // ngày sinh HR sửa (trống = dùng ERP)
        public string? FILE_BIRTH  { get; set; }   // nhập file: ngày sinh trong file HR — khác ERP mới lưu thành BIRTH_FIX
        public string? ACTOR_EMPCD { get; set; }
    }
    public class ConfigBody { public int NOTICE_DAYS { get; set; } public string? ACTOR_EMPCD { get; set; } }
    public class ProfileConfigBody { public bool SHOW { get; set; } public int MONTHS { get; set; } public string? FIELDS { get; set; } public string? ACTOR_EMPCD { get; set; } }

    // GET /apiHR/Retirement/list — NV đang làm + ngày nghỉ hưu tính sẵn
    [HttpGet("list")]
    public async Task<IActionResult> List()
    {
        try { return Ok(new { success = true, noticeDays = await _svc.NoticeDaysAsync(), profileCfg = await _svc.ProfileCfgAsync(), data = await _svc.ListAsync() }); }
        catch (Exception ex) { return Ok(new { success = false, message = Msg(ex) }); }
    }

    // GET /apiHR/Retirement/me?empcd= — thẻ "Tuổi nghỉ hưu" trên trang Hồ sơ của chính NV
    [HttpGet("me")]
    public async Task<IActionResult> Me(string empcd)
    {
        try
        {
            var row = (await _svc.ListAsync(empcd)).FirstOrDefault();
            // HR tắt thẻ / NV chưa tới khoảng HR cài -> không trả dữ liệu (trang Hồ sơ không hiện thẻ)
            var cfg = await _svc.ProfileCfgAsync();
            if (row != null && !RetirementService.ProfileVisible(cfg, row)) row = null;
            return Ok(new { success = row != null, noticeDays = await _svc.NoticeDaysAsync(), fields = cfg.Fields, data = row });
        }
        catch (Exception ex) { return Ok(new { success = false, message = Msg(ex) }); }
    }

    // POST /apiHR/Retirement/update — HR ghi tiếp tục làm sau tuổi hưu / đơn nghỉ hưu / ghi chú
    [HttpPost("update")]
    public async Task<IActionResult> Update([FromBody] UpdateBody b)
    {
        try
        {
            var (ok, msg) = await _svc.UpdateAsync(b.EMPCD, b.CONTINUE, b.LETTER, b.LETTER_DATE, b.REMARK, b.ACTOR_EMPCD ?? "SYSTEM", birthFix: b.BIRTH_FIX);
            return Ok(new { success = ok, message = msg });
        }
        catch (Exception ex) { return Ok(new { success = false, message = Msg(ex) }); }
    }

    // POST /apiHR/Retirement/import — nhiều dòng một lần (HR_web đọc file Excel theo dõi của HR)
    [HttpPost("import")]
    public async Task<IActionResult> Import([FromBody] List<UpdateBody> rows)
    {
        try
        {
            int n = 0, nFix = 0; var errs = new List<string>();
            var erp = (await _svc.ListAsync()).ToDictionary(r => r["EMPCD"]!.ToString()!, r => r["BIRTHDAT"]?.ToString());
            foreach (var b in rows ?? new())
            {
                // Ngày sinh file HR khác ERP -> HR đã sửa tay ("birth day fix") -> lưu; NV đã nghỉ (không có trong ERP đang làm) bỏ qua
                if (!erp.TryGetValue(b.EMPCD, out var eb)) continue;
                b.BIRTH_FIX = DateTime.TryParse(b.FILE_BIRTH, out var fb) && fb.ToString("yyyyMMdd") != eb ? fb.ToString("yyyy-MM-dd") : null;
                if (!b.CONTINUE && !b.LETTER && b.BIRTH_FIX == null) continue;
                if (b.BIRTH_FIX != null) nFix++;
                var (ok, msg) = await _svc.UpdateAsync(b.EMPCD, b.CONTINUE, b.LETTER, b.LETTER_DATE, b.REMARK, b.ACTOR_EMPCD ?? "SYSTEM", keepRemark: true, birthFix: b.BIRTH_FIX);
                if (ok) n++; else errs.Add($"{b.EMPCD}: {msg}");
            }
            return Ok(new { success = n > 0 || errs.Count == 0, message = $"Đã cập nhật {n} NV (trong đó {nFix} NV ngày sinh HR sửa khác ERP)" + (errs.Count > 0 ? $", {errs.Count} lỗi" : ""), errors = errs.Take(20) });
        }
        catch (Exception ex) { return Ok(new { success = false, message = Msg(ex) }); }
    }

    // GET /apiHR/Retirement/rules — lộ trình tuổi nghỉ hưu (fromDb = false: đang dùng mặc định NĐ 135, chưa lưu lần nào)
    [HttpGet("rules")]
    public async Task<IActionResult> Rules()
    {
        try
        {
            var (r, fromDb) = await _svc.RulesAsync();
            object Rows(HR_api.Helpers.RetirementCalc.Roadmap m) => m.Rows.Select(x => new { YEAR_NO = x.Key, AGE_MONTHS = x.Value });
            return Ok(new { success = true, fromDb, male = Rows(r.Male), female = Rows(r.Female) });
        }
        catch (Exception ex) { return Ok(new { success = false, message = Msg(ex) }); }
    }

    public class RulesBody { public List<RetirementService.RuleRow>? ROWS { get; set; } public string? ACTOR_EMPCD { get; set; } }

    // POST /apiHR/Retirement/rules — HR lưu lộ trình (thay toàn bộ)
    [HttpPost("rules")]
    public async Task<IActionResult> SaveRules([FromBody] RulesBody b)
    {
        try
        {
            var (ok, msg) = await _svc.SaveRulesAsync(b.ROWS, b.ACTOR_EMPCD ?? "SYSTEM");
            return Ok(new { success = ok, message = msg });
        }
        catch (Exception ex) { return Ok(new { success = false, message = Msg(ex) }); }
    }

    // POST /apiHR/Retirement/profile-config — HR cài thẻ nghỉ hưu trên Hồ sơ NV (hiện / ẩn, ai thấy, dòng nào)
    [HttpPost("profile-config")]
    public async Task<IActionResult> ProfileConfig([FromBody] ProfileConfigBody b)
    {
        try
        {
            var (ok, msg) = await _svc.SetProfileCfgAsync(b.SHOW, b.MONTHS, b.FIELDS, b.ACTOR_EMPCD ?? "SYSTEM");
            return Ok(new { success = ok, message = msg });
        }
        catch (Exception ex) { return Ok(new { success = false, message = Msg(ex) }); }
    }

    // POST /apiHR/Retirement/config — HR cài số ngày mời trao đổi trước ngày đủ tuổi
    [HttpPost("config")]
    public async Task<IActionResult> Config([FromBody] ConfigBody b)
    {
        try
        {
            var (ok, msg) = await _svc.SetNoticeDaysAsync(b.NOTICE_DAYS, b.ACTOR_EMPCD ?? "SYSTEM");
            return Ok(new { success = ok, message = msg });
        }
        catch (Exception ex) { return Ok(new { success = false, message = Msg(ex) }); }
    }
}
