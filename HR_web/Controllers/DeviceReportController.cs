using HR_web.API;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HR_web.Controllers;

// Trang báo cáo "ai đã cài app My Samho, ai còn dùng web" — dựa vào HR_USERS.LAST_DEVICE_TYPE (tự ghi
// mỗi lần đăng nhập, xem DeviceDetector.cs + HR_api/Controllers/DeviceReportController.cs). Mục đích:
// tìm NV còn dùng web mobile (chưa cài app) để HR chủ động nhắc tải (yêu cầu 2026-10-26).
// 2026-10-28 từng thu về chỉ Admin (HR bị gỡ quyền). 2026-11-16 user yêu cầu mở lại toàn bộ
// quyền admin cho HR nên cho HR vào lại — nếu lần trước gỡ là có lý do nghiệp vụ thì cần hỏi lại
// người đã yêu cầu.
[Authorize(Roles = "Admin,HR")]
public class DeviceReportController : BaseController
{
    private readonly ApiService _api;
    private readonly HR_web.API.Service.AppNudgeService _nudge;

    public DeviceReportController(ApiService api, HR_web.API.Service.AppNudgeService nudge)
    {
        _api = api;
        _nudge = nudge;
    }

    // ── Popup nhắc cài app khi dùng web trên điện thoại (2026-12-11): công tắc + nhật ký ─────────────
    [HttpGet]
    public async Task<IActionResult> GetNudgeConfig() => Content(await _nudge.GetConfigRawAsync(), "application/json");

    public class NudgeConfigRequest { public bool IosOn { get; set; } public bool AndroidOn { get; set; } }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetNudgeConfig([FromBody] NudgeConfigRequest req)
    {
        var raw = await _nudge.SetConfigRawAsync(new { req.IosOn, req.AndroidOn, Actor = CurrentUser?.EmpCd });
        HR_web.API.Service.AppNudgeService.InvalidateConfig();   // bật / tắt có hiệu lực ngay trên server này
        return Content(raw, "application/json");
    }

    // GET /DeviceReport/GetNudgeReport?from=&to=&deptcd=&linecd=&workcd=&search=&act=&page=&page_size=
    // (tham số tên "act" — "action" sẽ bị route value {action}=GetNudgeReport chiếm mất)
    [HttpGet]
    public async Task<IActionResult> GetNudgeReport(string? from, string? to, string? deptcd, string? linecd, string? workcd,
                                                    string? search, string? act, int page = 1, int page_size = 50)
    {
        var qs = $"page={page}&page_size={page_size}" + OrgQs(deptcd, linecd, workcd);
        if (!string.IsNullOrEmpty(from)) qs += $"&from={Uri.EscapeDataString(from)}";
        if (!string.IsNullOrEmpty(to)) qs += $"&to={Uri.EscapeDataString(to)}";
        if (!string.IsNullOrEmpty(search)) qs += $"&search={Uri.EscapeDataString(search)}";
        if (!string.IsNullOrEmpty(act)) qs += $"&action={Uri.EscapeDataString(act)}";
        return Content(await _nudge.ReportRawAsync(qs), "application/json");
    }

    public IActionResult Index() => View();

    // Lọc bộ phận / line / nhóm việc (11/12/2026)
    private static string OrgQs(string? deptcd, string? linecd, string? workcd)
    {
        var qs = "";
        if (!string.IsNullOrEmpty(deptcd)) qs += $"&deptcd={Uri.EscapeDataString(deptcd)}";
        if (!string.IsNullOrEmpty(linecd)) qs += $"&linecd={Uri.EscapeDataString(linecd)}";
        if (!string.IsNullOrEmpty(workcd)) qs += $"&workcd={Uri.EscapeDataString(workcd)}";
        return qs;
    }

    // GET /DeviceReport/GetFilters — danh sách bộ phận / line / nhóm việc cho 3 ô lọc
    [HttpGet]
    public async Task<IActionResult> GetFilters()
    {
        var response = await _api.GetAsync_Raw("DeviceReport/filters");
        if (response == null) return Json(new { success = false, message = "Không kết nối được máy chủ" });
        return Content(await response.Content.ReadAsStringAsync(), "application/json");
    }

    // GET /DeviceReport/GetStats — passthrough nguyên JSON từ HR_api, JS đọc trực tiếp.
    [HttpGet]
    public async Task<IActionResult> GetStats(string? deptcd, string? linecd, string? workcd)
    {
        var response = await _api.GetAsync_Raw("DeviceReport/stats", OrgQs(deptcd, linecd, workcd).TrimStart('&'));
        if (response == null) return Json(new { success = false, message = "Không kết nối được máy chủ" });
        var json = await response.Content.ReadAsStringAsync();
        return Content(json, "application/json");
    }

    // GET /DeviceReport/GetList?deviceType=&search=&page=&page_size=
    [HttpGet]
    public async Task<IActionResult> GetList(string? deviceType, string? search, string? deptcd, string? linecd, string? workcd,
                                             int page = 1, int page_size = 50)
    {
        var qs = $"page={page}&page_size={page_size}" + OrgQs(deptcd, linecd, workcd);
        if (!string.IsNullOrEmpty(deviceType)) qs += $"&deviceType={Uri.EscapeDataString(deviceType)}";
        if (!string.IsNullOrEmpty(search)) qs += $"&search={Uri.EscapeDataString(search)}";

        var response = await _api.GetAsync_Raw("DeviceReport/list", qs);
        if (response == null) return Json(new { success = false, message = "Không kết nối được máy chủ" });
        var json = await response.Content.ReadAsStringAsync();
        return Content(json, "application/json");
    }
}
