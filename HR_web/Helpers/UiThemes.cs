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
            "HUNGVUONG" => "linear-gradient(135deg,#7c2d12,#d4a24c)", "MARTYRS" => "linear-gradient(135deg,#0b1220,#b91c1c)",
            "CULTURE" => "linear-gradient(135deg,#0f5f59,#f472b6)",
            // 6 dịp thêm 30/12/2026 (skill seasonal-theme: tools/themes.json)
            "VALENTINE" => "linear-gradient(135deg,#e11d48,#f9a8d4)", "APPDAY" => "linear-gradient(135deg,#c8102e,#1e3a8a)",
            "UNION" => "linear-gradient(135deg,#1d4ed8,#dc2626)", "VNWOMEN" => "linear-gradient(135deg,#be185d,#f59e0b)",
            "MEN" => "linear-gradient(135deg,#1e3a5f,#0ea5e9)", "TEACHER" => "linear-gradient(135deg,#065f46,#facc15)",
            "CHILDREN" => "linear-gradient(135deg,#f59e0b,#38bdf8)",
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
        // 3 lễ nhỏ (14/12/2026) — mỗi lễ 7 ngày: 3 ngày trước, ngày lễ, 3 ngày sau. Giỗ Tổ theo âm lịch (10/3), tự lặp mỗi năm
        new("HUNGVUONG", "Giỗ Tổ Hùng Vương (10/3 âm)", "🥁", "Uống nước nhớ nguồn — tưởng nhớ các Vua Hùng!", "Remembering the Hung Kings, founders of Vietnam.", "베트남 건국 시조 훙왕을 기립니다."),
        new("MARTYRS",   "27/7 Thương binh – Liệt sĩ", "🕯️", "Đời đời nhớ ơn các anh hùng liệt sĩ.",         "Honouring Vietnam's war invalids and martyrs.", "나라를 위해 희생한 영웅들을 기억합니다."),
        new("CULTURE",   "24/11 Ngày Văn hoá Việt Nam", "🪷", "Tự hào văn hoá Việt — đậm đà bản sắc dân tộc!", "Celebrating the rich culture of Vietnam!",   "베트남 문화의 날을 축하합니다!"),
        // 6 dịp thêm 30/12/2026 — hình theme làm bằng skill seasonal-theme (prompt.py <MÃ>), chưa có hình thì đừng đặt lịch
        new("VALENTINE", "14/2 Valentine",                "💝", "Valentine ngọt ngào — yêu thương lan toả!",           "Happy Valentine's Day!",                      "해피 발렌타인데이!"),
        new("APPDAY",    "16/4 Sinh nhật app My Samho",   "🎂", "Mừng sinh nhật My Samho — cảm ơn bạn đã đồng hành!", "Happy birthday, My Samho! Thanks for being with us.", "My Samho 생일을 축하합니다!"),
        new("CHILDREN",  "1/6 Quốc tế Thiếu nhi",        "🎈", "Chúc các bé ngày Quốc tế Thiếu nhi 1/6 thật vui!",   "Happy International Children's Day!",         "세계 어린이날을 축하합니다!"),
        new("UNION",     "28/7 Thành lập Công đoàn VN",   "🤝", "Chào mừng ngày thành lập Công đoàn Việt Nam 28/7!",   "Happy Vietnam Trade Union Day!",              "베트남 노동조합 창립일을 축하합니다!"),
        new("VNWOMEN",   "20/10 Phụ nữ Việt Nam",         "🌹", "Chúc mừng ngày Phụ nữ Việt Nam 20/10!",               "Happy Vietnamese Women's Day!",               "베트남 여성의 날을 축하합니다!"),
        new("MEN",       "19/11 Quốc tế Đàn ông",         "👔", "Chúc mừng ngày Quốc tế Đàn ông 19/11!",               "Happy International Men's Day!",              "세계 남성의 날을 축하합니다!"),
        new("TEACHER",   "20/11 Nhà giáo Việt Nam",       "📚", "Tri ân thầy cô — ngày Nhà giáo Việt Nam 20/11!",      "Happy Vietnamese Teachers' Day!",             "베트남 스승의 날을 축하합니다!"),
    };

    public static Preset? Get(string? code) => All.FirstOrDefault(p => p.Code == code);

    // Câu chúc "viết tay" đặt trên cảnh trang trí (14/12/2026, user: khung lời chào + menu trái + bảng Menu điện thoại),
    // theo ngôn ngữ người xem vi / en / ko. Big = dòng chữ viết tay to, Sub = dòng chữ in hoa nhỏ bên dưới.
    // Mùa đông không phải ngày lễ -> không có. {year} = năm mới (tháng 12 là năm sau), {canchi} = năm âm lịch.
    // Chữ Hàn dòng to dùng phông Nanum Pen Script đã cắt sẵn đúng các chữ bên dưới (assets/fonts/nanum-pen-script-wish.woff2)
    // -> đổi câu Hàn dòng to phải tải lại phông với text= mới, không thì chữ mới hiện phông thường.
    private static readonly Dictionary<string, (string Big, string Sub)[]> Wishes = new()
    {   //                 vi                                                         en                                                     ko
        ["XMAS"]      = new[] { ("Merry Christmas", "GIÁNG SINH AN LÀNH"),               ("Merry Christmas", "SEASON'S GREETINGS"),             ("메리 크리스마스", "즐거운 성탄절 보내세요") },
        ["NEWYEAR"]   = new[] { ("Happy New Year {year}", "CHÚC MỪNG NĂM MỚI"),          ("Happy New Year", "{year}"),                          ("새해 복 많이 받으세요", "HAPPY NEW YEAR {year}") },
        ["TET"]       = new[] { ("Chúc Mừng Năm Mới", "XUÂN {canchi} {year}"),           ("Happy Lunar New Year", "YEAR OF THE {animal} {year}"), ("즐거운 설 보내세요", "{ganji}년 · {year}") },
        ["WOMEN"]     = new[] { ("Happy Women's Day", "MỪNG NGÀY QUỐC TẾ PHỤ NỮ 8/3"),   ("Happy Women's Day", "MARCH 8"),                      ("세계 여성의 날", "3월 8일") },
        ["REUNIFY"]   = new[] { ("Mừng Đại Lễ 30/4", "THỐNG NHẤT ĐẤT NƯỚC · 1/5"),       ("Happy Reunification Day", "APRIL 30 · LABOUR DAY MAY 1"), ("통일의 날", "4월 30일 · 노동절 5월 1일") },
        ["NATIONAL"]  = new[] { ("Mừng Quốc Khánh", "VIỆT NAM 2/9"),                     ("Happy National Day", "VIETNAM · SEPTEMBER 2"),       ("베트남 국경일", "9월 2일") },
        ["MIDAUTUMN"] = new[] { ("Trung Thu Vui Vẻ", "RẰM THÁNG TÁM"),                   ("Happy Mid-Autumn", "FULL MOON FESTIVAL"),            ("즐거운 중추절", "한가위") },
        ["HUNGVUONG"] = new[] { ("Giỗ Tổ Hùng Vương", "MÙNG 10 THÁNG 3 ÂM LỊCH"),       ("Hung Kings' Festival", "10TH DAY OF THE 3RD LUNAR MONTH"), ("훙왕 기념일", "음력 3월 10일") },
        ["MARTYRS"]   = new[] { ("Tri Ân Anh Hùng Liệt Sĩ", "27/7 · NGÀY THƯƠNG BINH LIỆT SĨ"), ("Remembrance Day", "JULY 27 · WAR INVALIDS & MARTYRS"), ("보훈의 날", "7월 27일 · 상이군인·열사의 날") },
        ["CULTURE"]   = new[] { ("Ngày Văn Hoá Việt Nam", "24/11"),                      ("Vietnam Culture Day", "NOVEMBER 24"),                ("베트남 문화의 날", "11월 24일") },
        ["VALENTINE"] = new[] { ("Happy Valentine", "14/2 · NGÀY LỄ TÌNH NHÂN"),          ("Happy Valentine's Day", "FEBRUARY 14"),              ("해피 발렌타인", "2월 14일") },
        ["APPDAY"]    = new[] { ("Chúc Mừng Sinh Nhật", "MY SAMHO · 16/4"),  ("Happy Birthday My Samho", "APRIL 16"),               ("My Samho 생일", "4월 16일") },
        ["CHILDREN"]  = new[] { ("Mừng Ngày 1/6", "QUỐC TẾ THIẾU NHI"),                  ("Happy Children's Day", "JUNE 1"),                    ("어린이날", "6월 1일") },
        ["UNION"]     = new[] { ("Mừng Ngày Công Đoàn", "28/7 · CÔNG ĐOÀN VIỆT NAM"),      ("Trade Union Day", "JULY 28 · VIETNAM"),              ("노동조합 창립일", "7월 28일") },
        ["VNWOMEN"]   = new[] { ("Mừng Ngày 20/10", "NGÀY PHỤ NỮ VIỆT NAM"),               ("Vietnamese Women's Day", "OCTOBER 20"),              ("베트남 여성의 날", "10월 20일") },
        ["MEN"]       = new[] { ("Happy Men's Day", "19/11 · QUỐC TẾ ĐÀN ÔNG"),            ("Happy Men's Day", "NOVEMBER 19"),                    ("세계 남성의 날", "11월 19일") },
        ["TEACHER"]   = new[] { ("Tri Ân Thầy Cô", "20/11 · NGÀY NHÀ GIÁO VIỆT NAM"),      ("Teachers' Day", "NOVEMBER 20 · VIETNAM"),            ("스승의 날", "11월 20일") },
    };

    // Năm âm lịch theo can chi (năm dương của Tết): 2027 -> Đinh Mùi / 정미 / Goat
    private static readonly string[] CanVi = { "CANH", "TÂN", "NHÂM", "QUÝ", "GIÁP", "ẤT", "BÍNH", "ĐINH", "MẬU", "KỶ" };
    private static readonly string[] ChiVi = { "THÂN", "DẬU", "TUẤT", "HỢI", "TÝ", "SỬU", "DẦN", "MÃO", "THÌN", "TỴ", "NGỌ", "MÙI" };
    private static readonly string[] CanKo = { "경", "신", "임", "계", "갑", "을", "병", "정", "무", "기" };
    private static readonly string[] ChiKo = { "신", "유", "술", "해", "자", "축", "인", "묘", "진", "사", "오", "미" };
    private static readonly string[] AnimalEn = { "MONKEY", "ROOSTER", "DOG", "PIG", "RAT", "OX", "TIGER", "CAT", "DRAGON", "SNAKE", "HORSE", "GOAT" };

    private static (string Big, string Sub)? Wish(string code, string lang, int year)
    {
        if (!Wishes.TryGetValue(code, out var w)) return null;
        var (big, sub) = w[lang == "ko" ? 2 : lang == "en" ? 1 : 0];
        string F(string t) => t.Replace("{year}", year.ToString())
            .Replace("{canchi}", CanVi[year % 10] + " " + ChiVi[year % 12])
            .Replace("{ganji}", CanKo[year % 10] + ChiKo[year % 12])
            .Replace("{animal}", AnimalEn[year % 12]);
        return (F(big), F(sub));
    }

    // FxSeconds: hạt rơi bao nhiêu giây mỗi lần mở trang rồi dừng (0 = liên tục) — HR đặt chung cho mọi theme
    // WishBig / WishSub: câu chúc viết tay trên cảnh (null = theme không có, vd Mùa đông); Lang để chọn phông chữ Hàn
    public record Current(string Code, bool Effect, string Greeting, string Icon, int FxSeconds = 0,
                          string? WishBig = null, string? WishSub = null, string Lang = "vi");

    // Lời chúc theo ngôn ngữ (lang vi / en / ko): HR gõ riêng thì dùng, không thì câu mặc định của theme
    public static Current? Build(JObject? d, string lang)
    {
        var p = Get(d?["THEME_CD"]?.ToString());
        if (d == null || p == null) return null;
        string? custom = lang == "ko" ? d["GREET_KO"]?.ToString() : lang == "en" ? d["GREET_EN"]?.ToString() : d["GREET_VI"]?.ToString();
        string g = !string.IsNullOrWhiteSpace(custom) ? custom! : lang == "ko" ? p.GreetKo : lang == "en" ? p.GreetEn : p.GreetVi;
        var today = DateTime.Today;
        int year = today.Month == 12 ? today.Year + 1 : today.Year;
        g = g.Replace("{year}", year.ToString());
        int fx = d["FX_SECONDS"]?.Type == JTokenType.Integer ? d["FX_SECONDS"]!.ToObject<int>() : 0;
        var w = Wish(p.Code, lang, year);
        return new Current(p.Code, d["EFFECT"]?.ToObject<bool>() != false, g, p.Icon, Math.Max(0, fx),
                           w?.Big, w?.Sub, lang is "en" or "ko" ? lang : "vi");
    }
}

// Đọc theme hôm nay từ HR_api, nhớ 5 phút (mọi trang đều gọi). HR lưu lịch -> Clear() để thấy ngay.
public class UiThemeService
{
    private readonly ApiService _api;
    private readonly IMemoryCache _cache;
    // Khoá theo ngày: qua 0h là đọc lại ngay, không giữ theme hôm trước thêm tới 5 phút
    private static string Key => "ui:theme:current:" + DateTime.Today.ToString("yyyyMMdd");
    private static readonly SemaphoreSlim _gate = new(1, 1);   // hết cache: chỉ 1 request gọi API, các request khác chờ kết quả
    private static int _ver;                                   // tăng mỗi lần Clear -> lần gọi API đang dở không ghi đè dữ liệu cũ vào cache
    public UiThemeService(ApiService api, IMemoryCache cache) { _api = api; _cache = cache; }

    public void Clear() { Interlocked.Increment(ref _ver); _cache.Remove(Key); }

    // Trả nguyên phản hồi API: data = theme hôm nay (null = không có), fxSeconds = thời gian rơi chung
    private async Task<JObject?> TodayAsync()
    {
        if (_cache.TryGetValue(Key, out JObject? hit)) return hit;
        // Nằm trên đường render MỌI trang (kể cả Đăng nhập): chờ lượt tối đa 2s, API thêm tối đa 2s, quá thì coi như không có theme
        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(2))) return null;
        try
        {
            if (_cache.TryGetValue(Key, out hit)) return hit;
            return await FetchAsync();
        }
        finally { _gate.Release(); }
    }

    private async Task<JObject?> FetchAsync()
    {
        int ver = Volatile.Read(ref _ver);
        string key = Key;
        JObject? o = null;
        bool ok = false;
        try
        {
            var res = await _api.GetAsync_Raw("Home/theme/current", "", TimeSpan.FromSeconds(2));
            if (res != null && res.IsSuccessStatusCode)
            {
                o = JObject.Parse(await res.Content.ReadAsStringAsync());
                ok = o["success"]?.ToObject<bool>() == true;
                if (!ok) o = null;
            }
        }
        catch { /* API lỗi -> giao diện thường */ }
        if (ver == Volatile.Read(ref _ver))
        {
            var ttl = TimeSpan.FromMinutes(ok ? 5 : 1);
            var toMidnight = DateTime.Today.AddDays(1) - DateTime.Now;
            _cache.Set(key, o, toMidnight < ttl ? toMidnight + TimeSpan.FromSeconds(1) : ttl);
        }
        return o;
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
        else if (canPreview && UiThemes.Get(q) != null)   // xem thử theo đúng thời gian rơi HR đang đặt
            cur = UiThemes.Build(new JObject { ["THEME_CD"] = q, ["EFFECT"] = true, ["FX_SECONDS"] = (await TodayAsync())?["fxSeconds"]?.DeepClone() }, lang);
        else cur = UiThemes.Build((await TodayAsync())?["data"] as JObject, lang);
        ctx.Items[key] = cur;
        return cur;
    }

    // Tông màu theo vai trò cho <html data-tone> (xem UserRoleExtensions.UiTone). Xem thử: HR / CSR / Admin thêm ?tone=hr|expat|mgr|off.
    public static string ToneFor(HttpContext ctx)
    {
        var user = AuthHelper.GetCurrentUser(ctx.User);
        var q = ctx.Request.Query["tone"].ToString().ToLowerInvariant();
        if (q is "hr" or "expat" or "mgr" or "off" && user.HasAnyRole("HR", "CSR", "Admin")) return q == "off" ? "" : q;
        return user.UiTone();
    }
}
