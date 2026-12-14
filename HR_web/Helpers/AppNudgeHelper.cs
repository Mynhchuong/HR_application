using HR_web.Models.Account;

namespace HR_web.Helpers;

// Nhắc cài app khi NV dùng web trên điện thoại (2026-12-11). Chỉ quyết định "trang này có cần gắn popup không";
// popup có thật sự hiện hay không còn tuỳ công tắc HR (AppNudgeController.State đọc config).
public static class AppNudgeHelper
{
    // Trang không gắn popup: đăng nhập / đổi mật khẩu, Hộp thư (người không cài được vẫn nhắn Nhân sự), chính popup
    private static readonly HashSet<string> ExemptControllers = new(StringComparer.OrdinalIgnoreCase)
        { "Account", "EmployeeInquiry", "AppNudge", "Error" };

    // "IOS" | "ANDROID" khi mở bằng trình duyệt trên điện thoại; null khi là app My Samho hoặc máy tính
    public static string? Platform(string? ua)
    {
        if (DeviceDetector.Classify(ua) != DeviceDetector.WebMobile) return null;
        // Lớp chắn (test 11/12/2026): WebView nằm TRONG một app (app My Samho bản cũ chưa gửi "MySamhoMobile/...",
        // hoặc app khác) không phải trình duyệt — hiện popup ở đó = đăng xuất NV ngay trong app. Trình duyệt thật trên
        // iPhone (Safari / Chrome / Edge / Firefox) luôn có "Safari/"; WebView Android luôn có "; wv)". Zalo / Facebook
        // vẫn giữ (InApp) để popup hướng dẫn mở bằng Safari / Chrome.
        bool inApp = InApp(ua);
        if (ua!.Contains("iPhone", StringComparison.OrdinalIgnoreCase) || ua.Contains("iPad", StringComparison.OrdinalIgnoreCase)
            || ua.Contains("iPod", StringComparison.OrdinalIgnoreCase))
        {
            // App iOS cần iOS 16 trở lên (IPHONEOS_DEPLOYMENT_TARGET 16.0) — máy cũ hơn không cài được, nhắc chỉ khoá NV
            if (IosMajor(ua) is int v && v < MinIos) return null;
            return inApp || ua.Contains("Safari", StringComparison.OrdinalIgnoreCase) ? "IOS" : null;
        }
        if (ua.Contains("Android", StringComparison.OrdinalIgnoreCase))
            return inApp || !ua.Contains("; wv)", StringComparison.OrdinalIgnoreCase) ? "ANDROID" : null;
        return null;
    }

    private const int MinIos = 16;
    private static readonly System.Text.RegularExpressions.Regex IosVer =
        new(@"(?:iPhone|CPU) OS (\d+)_", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    // "… (iPhone; CPU iPhone OS 15_7 like Mac OS X) …" -> 15; không đọc được -> null (coi như đủ mới)
    public static int? IosMajor(string? ua)
    {
        var m = IosVer.Match(ua ?? "");
        return m.Success && int.TryParse(m.Groups[1].Value, out var v) ? v : null;
    }

    // Trình duyệt nhúng trong Zalo / Facebook / Messenger / Instagram / TikTok / LINE — link App Store, CH Play
    // thường không mở được từ đây, phải chuyển sang Safari / Chrome
    public static bool InApp(string? ua) =>
        !string.IsNullOrEmpty(ua) && new[] { "Zalo", "FBAN", "FBAV", "FB_IAB", "Instagram", "Messenger", "musical_ly", "BytedanceWebview", " Line/" }
            .Any(k => ua.Contains(k, StringComparison.OrdinalIgnoreCase));

    // Miễn CHỈ Admin (role chính hoặc role phòng) và Expat — user chốt 11/12/2026 "nhắc hết, chừa admin với expat"
    // (HR / CSR / GA / quản lý dùng web điện thoại cũng bị nhắc cài app)
    public static bool Exempt(UserInfoModel? user) =>
        user == null || user.HasAnyRole("Admin")
        || string.Equals(user.RoleName, "Expat", StringComparison.OrdinalIgnoreCase);

    public static bool ShouldRender(UserInfoModel? user, string? ua, string? controller) =>
        !Exempt(user) && Platform(ua) != null && !ExemptControllers.Contains(controller ?? "");
}
