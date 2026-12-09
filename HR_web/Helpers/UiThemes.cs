using HR_web.API;
using HR_web.Models.Account;
using Microsoft.Extensions.Caching.Memory;
using Newtonsoft.Json.Linq;

namespace HR_web.Helpers;

// Giao diện theo mùa (09/12/2026, GM yêu cầu). Theme nào đang áp dụng do HR / CSR đặt lịch (HR_UI_THEME, trang
// HomeAdmin/Theme); màu + dây trang trí header ở wwwroot/css/themes.css, hiệu ứng ở wwwroot/js/theme-fx.js.
// Màu header / thanh dưới: mọi trang + 2 trang Đăng nhập; lời chúc + hiệu ứng: chỉ Home.
public static class UiThemes
{
    public record Preset(string Code, string Name, string Icon, string GreetVi, string GreetEn, string GreetKo)
    {
        // Màu thẻ ở trang cài đặt — khớp --theme-grad trong themes.css
        public string Grad => Code switch
        {
            "WINTER" => "linear-gradient(135deg,#60a5fa,#1d4ed8)", "XMAS" => "linear-gradient(135deg,#dc2626,#166534)",
            "NEWYEAR" => "linear-gradient(135deg,#1e1b4b,#b45309)", "TET" => "linear-gradient(135deg,#c8102e,#e8a317)",
            "WOMEN" => "linear-gradient(135deg,#ec4899,#9333ea)", "MIDAUTUMN" => "linear-gradient(135deg,#1e1b4b,#ea580c)",
            _ => "linear-gradient(135deg,#da251d,#b91c1c)"
        };
    }

    // {year} = năm mới (tháng 12 thì là năm sau)
    public static readonly Preset[] All =
    {
        new("WINTER",    "Mùa đông (tuyết)",    "❄️", "Mùa đông ấm áp — giữ gìn sức khoẻ nhé!",           "Stay warm and healthy this winter!",          "따뜻한 겨울 보내세요!"),
        new("XMAS",      "Giáng sinh",          "🎄", "Giáng sinh an lành, hạnh phúc!",                    "Merry Christmas!",                            "메리 크리스마스!"),
        new("NEWYEAR",   "Năm mới",             "🎆", "Chúc mừng năm mới {year}!",                         "Happy New Year {year}!",                      "{year} 새해 복 많이 받으세요!"),
        new("TET",       "Tết Nguyên đán",      "🧧", "Chúc mừng năm mới — An khang thịnh vượng!",         "Happy Lunar New Year!",                       "즐거운 설날 보내세요!"),
        new("WOMEN",     "8/3 Quốc tế Phụ nữ",  "💐", "Chúc mừng Ngày Quốc tế Phụ nữ 8/3!",                "Happy International Women's Day!",            "세계 여성의 날을 축하합니다!"),
        new("REUNIFY",   "30/4 – 1/5",          "⭐", "Chào mừng ngày Thống nhất 30/4 & Quốc tế Lao động 1/5!", "Happy Reunification Day & Labour Day!", "통일의 날(4/30)과 노동절(5/1)을 축하합니다!"),
        new("MIDAUTUMN", "Trung thu",           "🏮", "Trung thu vui vẻ, đoàn viên ấm áp!",                "Happy Mid-Autumn Festival!",                  "즐거운 중추절 보내세요!"),
        new("NATIONAL",  "2/9 Quốc khánh",      "⭐", "Chào mừng Quốc khánh 2/9!",                         "Happy Vietnam National Day!",                 "베트남 국경일을 축하합니다!"),
    };

    public static Preset? Get(string? code) => All.FirstOrDefault(p => p.Code == code);

    public record Current(string Code, bool Effect, string Greeting, string Icon);

    // Lời chúc theo ngôn ngữ (lang vi / en / ko): HR gõ riêng thì dùng, không thì câu mặc định của theme
    public static Current? Build(JObject? d, string lang)
    {
        var p = Get(d?["THEME_CD"]?.ToString());
        if (d == null || p == null) return null;
        string? custom = lang == "ko" ? d["GREET_KO"]?.ToString() : lang == "en" ? d["GREET_EN"]?.ToString() : d["GREET_VI"]?.ToString();
        string g = !string.IsNullOrWhiteSpace(custom) ? custom! : lang == "ko" ? p.GreetKo : lang == "en" ? p.GreetEn : p.GreetVi;
        var today = DateTime.Today;
        g = g.Replace("{year}", (today.Month == 12 ? today.Year + 1 : today.Year).ToString());
        return new Current(p.Code, d["EFFECT"]?.ToObject<bool>() != false, g, p.Icon);
    }
}

// Đọc theme hôm nay từ HR_api, nhớ 5 phút (mọi trang đều gọi). HR lưu lịch -> Clear() để thấy ngay.
public class UiThemeService
{
    private readonly ApiService _api;
    private readonly IMemoryCache _cache;
    private const string Key = "ui:theme:current";
    private static readonly SemaphoreSlim _gate = new(1, 1);   // hết cache: chỉ 1 request gọi API, các request khác chờ kết quả
    public UiThemeService(ApiService api, IMemoryCache cache) { _api = api; _cache = cache; }

    public void Clear() => _cache.Remove(Key);

    private async Task<JObject?> TodayAsync()
    {
        if (_cache.TryGetValue(Key, out JObject? hit)) return hit;
        // Nằm trên đường render MỌI trang (kể cả Đăng nhập): API treo thì chờ tối đa 2s rồi coi như không có theme
        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(3))) return null;
        try
        {
            if (_cache.TryGetValue(Key, out hit)) return hit;
            return await FetchAsync();
        }
        finally { _gate.Release(); }
    }

    private async Task<JObject?> FetchAsync()
    {
        JObject? d = null;
        bool ok = false;
        try
        {
            var res = await _api.GetAsync_Raw("Home/theme/current", "", TimeSpan.FromSeconds(2));
            if (res != null && res.IsSuccessStatusCode)
            {
                var o = JObject.Parse(await res.Content.ReadAsStringAsync());
                ok = o["success"]?.ToObject<bool>() == true;
                d = o["data"] as JObject;
            }
        }
        catch { /* API lỗi -> giao diện thường */ }
        _cache.Set(Key, d, TimeSpan.FromMinutes(ok ? 5 : 1));
        return d;
    }

    // Theme cho request này (view Home chạy TRƯỚC layout nên nhớ theo request, không hỏi 2 lần).
    // Xem thử: HR / CSR / Admin mở trang với ?theme=TET (chỉ người đó thấy). ?theme=OFF = xem giao diện thường.
    public async Task<UiThemes.Current?> ForRequestAsync(HttpContext ctx, string lang)
    {
        var key = "ui:theme:" + lang;
        if (ctx.Items.TryGetValue(key, out var v)) return v as UiThemes.Current;
        UiThemes.Current? cur;
        var q = ctx.Request.Query["theme"].ToString().ToUpperInvariant();
        bool canPreview = q != "" && AuthHelper.GetCurrentUser(ctx.User).HasAnyRole("HR", "CSR", "Admin");
        if (canPreview && q == "OFF") cur = null;
        else if (canPreview && UiThemes.Get(q) != null) cur = UiThemes.Build(new JObject { ["THEME_CD"] = q, ["EFFECT"] = true }, lang);
        else cur = UiThemes.Build(await TodayAsync(), lang);
        ctx.Items[key] = cur;
        return cur;
    }
}
