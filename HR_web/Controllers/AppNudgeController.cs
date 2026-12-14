using HR_web.API.Service;
using HR_web.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HR_web.Controllers;

// Nhắc cài app khi NV dùng web trên điện thoại (yêu cầu 2026-12-11). Popup gắn ở _Layout (Views/Shared/_AppNudge.cshtml)
// cho NV mở bằng Safari / Chrome điện thoại (trừ Admin / Expat — AppNudgeHelper). Mọi lựa chọn trừ
// "Nhắn Nhân sự" đều đăng xuất ngay trên server (thấy phiền thì tải app). Lấy link iPhone dùng đúng mã thẻ của phiên
// đăng nhập (AppLinkService.RequestLinkAsync — đã có link thì trả lại link cũ, không tốn thêm lượt).
[Authorize]
public class AppNudgeController : BaseController
{
    private const string PlayUrl = "https://play.google.com/store/apps/details?id=com.samho.mysamho";
    private readonly AppNudgeService _nudge;
    private readonly AppLinkService _appLink;

    public AppNudgeController(AppNudgeService nudge, AppLinkService appLink) { _nudge = nudge; _appLink = appLink; }

    private string? Ua => Request.Headers.UserAgent.ToString();
    // Nghỉ nhắc bao lâu sau khi NV bấm 1 lựa chọn (appsettings AppNudge:CooldownHours, mặc định 4 tiếng)
    private double CooldownHours => Math.Clamp(HttpContext.RequestServices.GetRequiredService<IConfiguration>().GetValue<double?>("AppNudge:CooldownHours") ?? 4, 0.05, 24);

    // GET /AppNudge/State — popup có hiện không (công tắc HR theo nền tảng); hiện thì ghi SHOW (API tự chặn 1 lần / ngày)
    [HttpGet]
    public async Task<IActionResult> State()
    {
        var user = CurrentUser;
        var pf = AppNudgeHelper.Platform(Ua);
        if (user == null || pf == null || AppNudgeHelper.Exempt(user)) return Json(new { show = false });
        var cfg = await _nudge.GetConfigCachedAsync();
        bool on = pf == "IOS" ? cfg.Ios : cfg.Android;
        if (!on) return Json(new { show = false });
        // Vừa chọn (bị đăng xuất) trong CooldownHours tiếng qua -> cho dùng web, hết giờ nhắc lại (2-3 lần / ngày)
        if (await _nudge.InCooldownAsync(user.EmpCd, CooldownHours)) return Json(new { show = false });
        await _nudge.LogAsync(user.EmpCd, pf, "SHOW");
        return Json(new { show = true, platform = pf, inApp = AppNudgeHelper.InApp(Ua) });
    }

    // POST /AppNudge/Act  action = INSTALL | OLD_LINK | HAVE_APP | SKIP | MSG_HR
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Act(string? action)
    {
        var user = CurrentUser;
        var pf = AppNudgeHelper.Platform(Ua);
        if (user == null || pf == null) return Json(new { success = false, message = "Không áp dụng" });
        var emp = user.EmpCd;
        string login = Url.Action("Login", "Account") ?? "/";

        switch ((action ?? "").ToUpperInvariant())
        {
            case "INSTALL":
                if (pf == "ANDROID")
                {
                    await _nudge.LogAsync(emp, pf, "INSTALL");
                    await SignOutAsync();
                    return Json(new { success = true, url = PlayUrl });
                }
                var r = await _appLink.RequestLinkAsync(emp);
                if (r.success && !string.IsNullOrEmpty(r.linkUrl))
                {
                    await _nudge.LogAsync(emp, pf, "INSTALL");
                    await SignOutAsync();
                    return Json(new { success = true, url = r.linkUrl });
                }
                if (r.limitReached)
                {
                    // Hết lượt: cho thử link cũ / vào "Đã mua" / nhắn Nhân sự — CHƯA đăng xuất để NV còn chọn
                    await _nudge.LogAsync(emp, pf, "NO_LINK");
                    var old = (r.previousLinks ?? new()).Select(l => l.LINK_URL).Where(u => !string.IsNullOrEmpty(u)).Distinct().ToList();
                    return Json(new { success = false, limitReached = true, oldLinks = old, message = r.message });
                }
                return Json(new { success = false, message = r.message ?? "Không lấy được link cài app, vui lòng thử lại" });

            case "OLD_LINK":
                await _nudge.LogAsync(emp, pf, "OLD_LINK");
                await SignOutAsync();
                return Json(new { success = true });

            case "HAVE_APP":
            case "SKIP":
                await _nudge.LogAsync(emp, pf, action!.ToUpperInvariant());
                await SignOutAsync();
                return Json(new { success = true, redirect = login });

            case "MSG_HR":
                await _nudge.LogAsync(emp, pf, "MSG_HR");
                return Json(new { success = true, redirect = Url.Action("Create", "EmployeeInquiry") });
        }
        return Json(new { success = false, message = "Thao tác không hợp lệ" });
    }

    // Giống AccountController.Logout (cookie đăng nhập + session + mã NV nhớ sẵn)
    private async Task SignOutAsync()
    {
        await AuthHelper.SignOutAsync(HttpContext);
        try { HttpContext.Session?.Clear(); } catch { }
        Response.Cookies.Delete("EMP_CD");
    }
}
