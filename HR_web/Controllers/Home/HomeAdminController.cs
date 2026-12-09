using HR_web.Models.Account;
using HR_web.API.Service;
using HR_web.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace HR_web.Controllers.Home;

// Admin panel /HomeAdmin — HR + CSR + Admin có quyền vào.
// HR/CSR chỉ thấy Banner + Greeting (bị giới hạn field), Admin thêm Rule + Audit.
[Authorize]
public class HomeAdminController : BaseController
{

    // API phân quyền banner theo LOGIN_ROLE gửi lên. Người của HR có thể mang role CHÍNH là Worker
    // và role phòng ban mới là HR — gửi thẳng RoleName thì họ bị xếp nhầm vào nhóm bị giới hạn.
    private string EffectiveRole =>
        CurrentUser.HasAnyRole("Admin") ? "Admin"
        : CurrentUser.HasAnyRole("HR")  ? "HR"
        : (CurrentUser?.RoleName ?? "");

    private readonly HomeAdminApiService _api;
    private readonly HR_web.Helpers.UiThemeService _theme;

    public HomeAdminController(HomeAdminApiService api, HR_web.Helpers.UiThemeService theme) { _api = api; _theme = theme; }

    private bool IsHrOrAdmin() => CurrentUser.HasAnyRole("HR", "Admin", "CSR");
    // HR đã có mục "Cấu hình Trang chủ" trong menu nhưng trước đây chỉ XEM được, mọi nút sửa
    // đều khoá vì cờ này chỉ nhận Admin (user yêu cầu mở hết quyền admin cho HR, 2026-11-16).
    private bool IsAdmin()     => CurrentUser.HasAnyRole("Admin", "HR");

    private IActionResult Forbid403() =>
        Json(new { success = false, message = "Bạn không có quyền sử dụng chức năng này" });

    // ═══════════════ PAGES ═══════════════════════════════════════
    public IActionResult Index()
    {
        if (!IsHrOrAdmin()) return RedirectToAction("Index", "Home");
        ViewBag.IsAdmin = IsAdmin();
        return View();
    }

    public IActionResult Banner()
    {
        if (!IsHrOrAdmin()) return RedirectToAction("Index", "Home");
        ViewBag.IsAdmin = IsAdmin();
        return View();
    }

    public IActionResult Greeting()
    {
        if (!IsHrOrAdmin()) return RedirectToAction("Index", "Home");
        ViewBag.IsAdmin = IsAdmin();
        return View();
    }

    // Giao diện theo mùa (09/12/2026) — HR / CSR / Admin đặt lịch theme
    public IActionResult Theme()
    {
        if (!IsHrOrAdmin()) return RedirectToAction("Index", "Home");
        return View();
    }

    [HttpGet]
    public async Task<IActionResult> ThemeList()
    {
        if (!IsHrOrAdmin()) return Forbid403();
        JObject list;
        try { list = JObject.Parse(await _api.ThemeListRawAsync()); }
        catch { return Json(new { success = false, message = "Không kết nối được máy chủ" }); }
        try { list["current"] = JObject.Parse(await _api.ThemeCurrentRawAsync())["data"]; } catch { /* chỉ để hiện "đang áp dụng" */ }
        return Content(list.ToString(Formatting.None), "application/json");
    }

    public class ThemeSaveBody
    {
        public int? Id { get; set; } public string? ThemeCd { get; set; } public string? FromDt { get; set; } public string? ToDt { get; set; }
        public bool Yearly { get; set; } public bool Effect { get; set; } = true; public bool IsActive { get; set; } = true;
        public string? GreetVi { get; set; } public string? GreetEn { get; set; } public string? GreetKo { get; set; }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ThemeSave([FromBody] ThemeSaveBody b)
    {
        if (!IsHrOrAdmin()) return Forbid403();
        if (b == null) return Json(new { success = false, message = "Thiếu dữ liệu" });
        var raw = await _api.ThemeSaveRawAsync(new { ID = b.Id, THEME_CD = b.ThemeCd, FROM_DT = b.FromDt, TO_DT = b.ToDt, YEARLY = b.Yearly, EFFECT = b.Effect,
                                                       IS_ACTIVE = b.IsActive, GREET_VI = b.GreetVi, GREET_EN = b.GreetEn, GREET_KO = b.GreetKo, ACTOR_EMPCD = CurrentUser?.EmpCd });
        _theme.Clear();   // mọi người thấy theme mới ngay ở lần tải trang kế tiếp (máy chủ này)
        return Content(raw, "application/json");
    }

    public class ThemeFxBody { public int Seconds { get; set; } }

    // Thời gian hạt rơi mỗi lần mở trang — 1 giá trị chung cho mọi theme (0 = rơi liên tục)
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ThemeFx([FromBody] ThemeFxBody b)
    {
        if (!IsHrOrAdmin()) return Forbid403();
        var raw = await _api.ThemeFxRawAsync(new { SECONDS = b?.Seconds ?? 0, ACTOR_EMPCD = CurrentUser?.EmpCd });
        _theme.Clear();
        return Content(raw, "application/json");
    }

    public class ThemeIdBody { public int Id { get; set; } }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ThemeDelete([FromBody] ThemeIdBody b)
    {
        if (!IsHrOrAdmin()) return Forbid403();
        var raw = await _api.ThemeDeleteRawAsync(new { ID = b?.Id ?? 0 });
        _theme.Clear();
        return Content(raw, "application/json");
    }

    public IActionResult Audit()
    {
        if (!IsAdmin()) return RedirectToAction("Index", "Home");
        return View();
    }

    // ═══════════════ BANNER AJAX ═════════════════════════════════
    [HttpGet]
    public async Task<IActionResult> BannerList()
    {
        if (!IsHrOrAdmin()) return Forbid403();
        var raw = await _api.BannerListRawAsync();
        return Content(raw, "application/json");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> BannerSave([FromBody] BannerSaveRequest req)
    {
        if (!IsHrOrAdmin()) return Forbid403();
        if (req == null) return Json(new { success = false, message = "Thiếu dữ liệu" });

        // Ảnh/video cũ (nếu đang sửa) — để dọn file rác trên share khi thay media
        string? oldImageFile = null;
        if (req.Id is int rid && rid > 0)
        {
            try
            {
                var arr = JObject.Parse(await _api.BannerListRawAsync())["data"] as JArray;
                oldImageFile = arr?.FirstOrDefault(b => (int?)b["ID"] == rid)?["IMAGE_FILE"]?.ToString();
            }
            catch { /* không lấy được thì thôi, không chặn save */ }
        }

        var payload = new
        {
            ID              = req.Id,
            IMAGE_FILE      = req.ImageFile,
            OVERLAY_TEXT_VI = req.OverlayTextVi,
            OVERLAY_TEXT_EN = req.OverlayTextEn,
            OVERLAY_POS     = req.OverlayPos ?? "BL",
            LINK_URL        = req.LinkUrl,
            LINK_TARGET     = req.LinkTarget ?? "_self",
            TARGET_ROLES    = req.TargetRoles,
            IS_DISMISSIBLE  = req.IsDismissible,
            PUBLISH_FROM    = req.PublishFrom,
            PUBLISH_TO      = req.PublishTo,
            RECUR_TYPE      = req.RecurType,
            RECUR_MONTH     = req.RecurMonth,
            RECUR_DAY       = req.RecurDay,
            LOGIN_USER      = CurrentUser?.EmpCd,
            LOGIN_NAME      = CurrentUser?.FullName,
            LOGIN_ROLE      = EffectiveRole
        };
        var raw = await _api.BannerSaveRawAsync(payload);

        // Dọn file media cũ trên share nếu save OK và media đã bị thay
        if (!string.IsNullOrEmpty(oldImageFile) &&
            !string.Equals(oldImageFile, req.ImageFile, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if ((bool?)JObject.Parse(raw)["success"] == true)
                    ImageController.TryDeleteHomeBannerFile(oldImageFile);
            }
            catch { /* best-effort */ }
        }

        return Content(raw, "application/json");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> BannerDelete([FromBody] IdRequest req)
    {
        if (!IsAdmin()) return Forbid403(); // Chỉ Admin được xoá banner
        if (req == null || req.Id <= 0) return Json(new { success = false, message = "Thiếu ID" });

        var raw = await _api.BannerDeleteRawAsync(new
        {
            ID         = req.Id,
            LOGIN_USER = CurrentUser?.EmpCd,
            LOGIN_NAME = CurrentUser?.FullName,
            LOGIN_ROLE = EffectiveRole
        });
        return Content(raw, "application/json");
    }

    // ═══════════════ GREETING AJAX ═══════════════════════════════
    [HttpGet]
    public async Task<IActionResult> GreetingList(string? slot = null)
    {
        if (!IsHrOrAdmin()) return Forbid403();
        var raw = await _api.GreetingListRawAsync(slot);
        return Content(raw, "application/json");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> GreetingSave([FromBody] GreetingSaveRequest req)
    {
        if (!IsHrOrAdmin()) return Forbid403();
        if (req == null) return Json(new { success = false, message = "Thiếu dữ liệu" });

        var raw = await _api.GreetingSaveRawAsync(new
        {
            ID         = req.Id,
            TIME_SLOT  = req.TimeSlot,
            MESSAGE_VI = req.MessageVi,
            MESSAGE_EN = req.MessageEn,
            EMOJI      = req.Emoji,
            IS_ACTIVE  = req.IsActive,
            LOGIN_USER = CurrentUser?.EmpCd,
            LOGIN_NAME = CurrentUser?.FullName,
            LOGIN_ROLE = EffectiveRole
        });
        return Content(raw, "application/json");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> GreetingDelete([FromBody] IdRequest req)
    {
        if (!IsHrOrAdmin()) return Forbid403();
        if (req == null || req.Id <= 0) return Json(new { success = false, message = "Thiếu ID" });

        var raw = await _api.GreetingDeleteRawAsync(new
        {
            ID         = req.Id,
            LOGIN_USER = CurrentUser?.EmpCd,
            LOGIN_NAME = CurrentUser?.FullName,
            LOGIN_ROLE = EffectiveRole
        });
        return Content(raw, "application/json");
    }

    // ═══════════════ RULE AJAX ═══════════════════════════════════
    [HttpGet]
    public async Task<IActionResult> RuleList()
    {
        if (!IsAdmin()) return Forbid403();
        var raw = await _api.RuleListRawAsync();
        return Content(raw, "application/json");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RuleSave([FromBody] RuleSaveRequest req)
    {
        if (!IsAdmin()) return Forbid403();
        if (req == null) return Json(new { success = false, message = "Thiếu dữ liệu" });

        var raw = await _api.RuleSaveRawAsync(new
        {
            TIME_SLOT  = req.TimeSlot,
            FROM_HOUR  = req.FromHour,
            TO_HOUR    = req.ToHour,
            LOGIN_USER = CurrentUser?.EmpCd,
            LOGIN_NAME = CurrentUser?.FullName
        });
        return Content(raw, "application/json");
    }

    // ═══════════════ AUDIT AJAX ══════════════════════════════════
    [HttpGet]
    public async Task<IActionResult> AuditList(
        int page = 1, int pageSize = 30,
        string? entity = null, string? actor = null,
        string? dateFrom = null, string? dateTo = null)
    {
        if (!IsAdmin()) return Forbid403();
        var raw = await _api.AuditRawAsync(page, pageSize, entity, actor, dateFrom, dateTo);
        return Content(raw, "application/json");
    }

    // ═══════════════ REQUEST BODIES ══════════════════════════════
    public class IdRequest { public int Id { get; set; } }

    public class BannerSaveRequest
    {
        public int?      Id            { get; set; }
        public string    ImageFile     { get; set; } = "";
        public string?   OverlayTextVi { get; set; }
        public string?   OverlayTextEn { get; set; }
        public string?   OverlayPos    { get; set; }
        public string?   LinkUrl       { get; set; }
        public string?   LinkTarget    { get; set; }
        public string?   TargetRoles   { get; set; }
        public bool      IsDismissible { get; set; } = true;
        public DateTime  PublishFrom   { get; set; }
        public DateTime? PublishTo     { get; set; }        // null khi banner lặp mãi mãi
        public string?   RecurType     { get; set; }        // null | "MONTHLY" | "YEARLY" | "BIRTHDAY"
        public int?      RecurMonth    { get; set; }
        public int?      RecurDay      { get; set; }
    }

    public class GreetingSaveRequest
    {
        public int?    Id        { get; set; }
        public string  TimeSlot  { get; set; } = "";
        public string  MessageVi { get; set; } = "";
        public string? MessageEn { get; set; }
        public string? Emoji     { get; set; }
        public bool    IsActive  { get; set; } = true;
    }

    public class RuleSaveRequest
    {
        public string TimeSlot { get; set; } = "";
        public int    FromHour { get; set; }
        public int    ToHour   { get; set; }
    }
}
