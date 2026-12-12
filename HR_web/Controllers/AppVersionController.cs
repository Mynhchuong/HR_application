using HR_web.API;
using HR_web.API.Service;
using Microsoft.AspNetCore.Authorization;
using Newtonsoft.Json.Linq;
using Microsoft.AspNetCore.Mvc;

namespace HR_web.Controllers;

// GET /AppVersion/Check?platform=ios&version=1.2 — app Android/iOS hỏi có phải ép cập nhật không.
//
// Bảo mật 2026-11-21: trước đây app gọi THẲNG HR_api kèm API key gắn cứng trong bản cài → ai giải nén
// APK/IPA là có key gọi được toàn bộ HR_api. Bản app mới gọi endpoint này thay thế, KHÔNG cần key: HR_web
// tự gọi HR_api bằng key nằm trên server. Mã NV lấy từ cookie phiên (app gửi kèm cookie của WebView), không
// nhận từ tham số — nên chỉ ra đúng link cập nhật iOS riêng của người đang đăng nhập. iOS chưa đăng nhập: không ép
// (xem ghi chú trong Check).
[AllowAnonymous]
public class AppVersionController : BaseController
{
    private readonly ApiService _api;
    private readonly AppLinkService _appLink;
    public AppVersionController(ApiService api, AppLinkService appLink) { _api = api; _appLink = appLink; }

    [HttpGet]
    public async Task<IActionResult> Check(string platform = "android", string? version = null)
    {
        var q = $"platform={Uri.EscapeDataString(platform ?? "android")}&version={Uri.EscapeDataString(version ?? "")}";
        var empcd = User.Identity?.IsAuthenticated == true ? CurrentUser?.EmpCd : null;
        if (!string.IsNullOrEmpty(empcd)) q += "&empcd=" + Uri.EscapeDataString(empcd);

        var res = await _api.GetAsync_Raw("AppVersion/check", q);
        if (res == null || !res.IsSuccessStatusCode)
            return Json(new { success = false });
        var raw = await res.Content.ReadAsStringAsync();
        if (!string.Equals(platform, "ios", StringComparison.OrdinalIgnoreCase)) return Content(raw, "application/json");

        // iOS (12/12/2026: NV bấm "Cập nhật ngay" bị App Store báo "ứng dụng không tồn tại"): app là Custom App
        // (Apple Business Manager), KHÔNG có trang công khai -> link chung apps.apple.com/app/id... luôn hỏng; chỉ link
        // redeem riêng của từng NV mới mở được. App hỏi lúc vừa khởi động (chưa đăng nhập) và chỉ hiện popup 1 lần
        // mỗi phiên, nên trước đây popup đầu tiên luôn mang link chung. Giờ:
        //   - chưa đăng nhập -> báo KHÔNG ép (popup chờ tới khi đăng nhập; web gọi setEmpcd -> app hỏi lại kèm cookie);
        //   - đã đăng nhập mà chưa có link riêng -> phát 1 link từ kho (như nút lấy link ở trang Hướng dẫn).
        try
        {
            var o = JObject.Parse(raw);
            if (o["success"]?.Value<bool>() != true || o["forceUpdate"]?.Value<bool>() != true) return Content(raw, "application/json");
            if (string.IsNullOrEmpty(empcd)) { o["forceUpdate"] = false; return Content(o.ToString(Newtonsoft.Json.Formatting.None), "application/json"); }
            var url = o["updateUrl"]?.ToString() ?? "";
            if (!url.Contains("/redeem", StringComparison.OrdinalIgnoreCase))
            {
                var r = await _appLink.RequestLinkAsync(empcd);
                if (r.success && !string.IsNullOrEmpty(r.linkUrl)) o["updateUrl"] = r.linkUrl;
            }
            return Content(o.ToString(Newtonsoft.Json.Formatting.None), "application/json");
        }
        catch { return Content(raw, "application/json"); }
    }

    // GET /AppVersion/IosLink — trang trung gian cho app iOS BẢN CŨ (trước 21/11/2026 app hỏi thẳng HR_api, không xác thực
    // được NV nên trước đây nhận link chung apps.apple.com/app/id... -> "not available in your country or region").
    // HR_api giờ trả link trang này: mở bằng Safari -> chưa đăng nhập thì ra màn đăng nhập (AccountController nhớ để quay
    // lại đúng trang này) -> chuyển thẳng tới link redeem của NV, cùng quy tắc với popup ép cập nhật (link đang giữ cũ hơn
    // FreshLinkDays ngày thì phát link chưa dùng). Lỗi / hết kho -> trang Hướng dẫn để tự lấy link.
    public const string IosLinkPath = "/AppVersion/IosLink";

    [HttpGet]
    public async Task<IActionResult> IosLink()
    {
        if (User.Identity?.IsAuthenticated != true || string.IsNullOrEmpty(CurrentUser?.EmpCd))
            return Challenge();   // controller [AllowAnonymous] -> tự đẩy sang đăng nhập (kèm ReturnUrl)
        try
        {
            // version=0 -> API coi là đang bị ép cập nhật -> trả / phát link redeem của đúng NV này
            var res = await _api.GetAsync_Raw("AppVersion/check", "platform=ios&version=0&empcd=" + Uri.EscapeDataString(CurrentUser.EmpCd));
            if (res?.IsSuccessStatusCode == true)
            {
                var url = JObject.Parse(await res.Content.ReadAsStringAsync())["updateUrl"]?.ToString() ?? "";
                if (url.StartsWith("https://apps.apple.com/redeem", StringComparison.OrdinalIgnoreCase)) return Redirect(url);
            }
        }
        catch { }
        return RedirectToAction("Index", "Guide");
    }
}
