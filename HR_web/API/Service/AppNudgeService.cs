using HR_web.API;
using Newtonsoft.Json.Linq;

namespace HR_web.API.Service;

// Nhắc cài app khi NV dùng web trên điện thoại (2026-12-11) — passthrough sang HR_api (apiHR/AppNudge/*).
// Config đọc ở MỌI lần mở trang của NV dùng trình duyệt điện thoại -> cache 60 giây (static, dùng chung mọi request).
public class AppNudgeService
{
    private readonly ApiService _api;
    public AppNudgeService(ApiService api) { _api = api; }

    private const string Err = "{\"success\":false,\"message\":\"Lỗi kết nối server\"}";
    private static async Task<string> ReadAsync(HttpResponseMessage? res)
        => res?.IsSuccessStatusCode == true ? await res.Content.ReadAsStringAsync() : Err;

    private static (bool Ios, bool Android) _cfg;
    private static DateTime _cfgAt = DateTime.MinValue;

    // Lỗi / chưa chạy DDL -> coi như TẮT (popup này đăng xuất NV, lỗi phải nghiêng về không làm phiền)
    public async Task<(bool Ios, bool Android)> GetConfigCachedAsync()
    {
        if (DateTime.UtcNow - _cfgAt < TimeSpan.FromSeconds(60)) return _cfg;
        (bool, bool) v = (false, false);
        try
        {
            var o = JObject.Parse(await GetConfigRawAsync());
            if (o["success"]?.Value<bool>() == true && o["ready"]?.Value<bool>() == true)
                v = (o["iosOn"]?.Value<bool>() == true, o["androidOn"]?.Value<bool>() == true);
        }
        catch { }
        _cfg = v; _cfgAt = DateTime.UtcNow;
        return v;
    }

    public static void InvalidateConfig() => _cfgAt = DateTime.MinValue;

    public async Task<string> GetConfigRawAsync() => await ReadAsync(await _api.GetAsync_Raw("AppNudge/config"));
    public async Task<string> SetConfigRawAsync(object payload) => await ReadAsync(await _api.PostAsync("AppNudge/set-config", payload));
    public async Task<string> ReportRawAsync(string qs) => await ReadAsync(await _api.GetAsync_Raw("AppNudge/report", qs));

    // SHOW: popup hiện ở mọi trang -> chỉ gọi API 1 lần / NV / ngày trên server này (API cũng tự chặn trùng trong ngày)
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _shownDay = new();

    // Bấm 1 lựa chọn có đăng xuất (cài / đã cài / bỏ qua) -> nghỉ nhắc CooldownHours tiếng rồi mới hiện lại (sửa 14/12/2026:
    // trước đây đăng nhập lại là hiện tiếp, NV không cài được app kẹt vòng lặp đăng xuất; user chốt "1 ngày 2-3 lần").
    // Mốc bấm nhớ trong RAM, app pool khởi động lại thì hỏi API (nhật ký trong DB). Lỗi API -> coi như vừa bấm
    // (nghiêng về không làm phiền / không khoá NV).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _lastAct = new();
    private static bool CountsAsActed(string action) => action is "INSTALL" or "OLD_LINK" or "HAVE_APP" or "SKIP";

    public async Task<bool> InCooldownAsync(string empcd, double hours)
    {
        var since = DateTime.Now.AddHours(-hours);
        if (_lastAct.TryGetValue(empcd, out var t) && t > since) return true;
        try
        {
            var o = JObject.Parse(await ReadAsync(await _api.GetAsync_Raw("AppNudge/last-act", $"empcd={Uri.EscapeDataString(empcd)}", TimeSpan.FromSeconds(5))));
            if (o["success"]?.Value<bool>() != true) return true;
            // API trả số phút đã qua (đồng hồ DB) -> quy về giờ máy web, tránh lệch đồng hồ giữa 2 máy
            var mins = o["minutesAgo"]?.Type is JTokenType.Float or JTokenType.Integer ? o["minutesAgo"]!.Value<double>() : (double?)null;
            if (mins == null) return false;
            var last = DateTime.Now.AddMinutes(-Math.Max(0, mins.Value));
            MarkActed(empcd, last);
            return last > since;
        }
        catch { return true; }
    }

    private static void MarkActed(string empcd, DateTime at)
    {
        if (_lastAct.Count > 20000) _lastAct.Clear();
        _lastAct[empcd] = at;
    }

    // Ghi nhật ký — lỗi không được chặn luồng của NV
    public async Task LogAsync(string empcd, string platform, string action)
    {
        var today = DateTime.Today;
        if (CountsAsActed(action)) MarkActed(empcd, DateTime.Now);
        if (action == "SHOW" && _shownDay.TryGetValue(empcd, out var d) && d == today) return;
        try
        {
            var res = await _api.PostAsync("AppNudge/log", new { Empcd = empcd, Platform = platform, Action = action });
            // Đánh dấu "đã ghi hôm nay" chỉ khi gọi được API — lỗi thì lần mở trang sau ghi lại
            if (action == "SHOW" && res?.IsSuccessStatusCode == true)
            {
                if (_shownDay.Count > 20000) _shownDay.Clear();   // không để phình mãi
                _shownDay[empcd] = today;
            }
        }
        catch { }
    }
}
