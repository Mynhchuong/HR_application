using HR_api.Data;
using Oracle.ManagedDataAccess.Client;
using HR_api.Helpers;

namespace HR_api.Services;

// Giao diện theo mùa (09/12/2026, GM yêu cầu) — HR / CSR đặt lịch theme trong trang Cấu hình Trang chủ.
// HR_UI_THEME: mỗi dòng = 1 theme + khoảng ngày. YEARLY = 'Y' lặp mỗi năm:
//   - lễ dương lịch (30/4, 2/9, Giáng sinh, 27/7, 24/11...) lặp theo ngày/tháng dương;
//   - lễ ÂM LỊCH (Tết 1/1, Giỗ Tổ 10/3, Trung thu 15/8 — LunarAnchor) lặp theo âm lịch từ 14/12/2026: giữ nguyên số ngày
//     trước / sau ngày lễ mà HR đặt ở năm gốc (vd Tết 2027 đặt 25/1–14/2 = 12 ngày trước mùng 1 tới 8 ngày sau ->
//     Tết 2028 tự chạy 14/1–3/2). Hàm âm lịch ở Helpers/LunarCalendar.cs (bản sao giống HR_web).
// Nhiều dòng trùng ngày (user chốt 14/12/2026 "lễ nào trước hiện trước, nào sau hiện sau"): theme mùa (Mùa đông —
// không có ngày lễ) luôn nhường lễ; 2 lễ trùng -> lễ có NGÀY CHÍNH sắp tới gần nhất hiện, qua ngày chính thì sang lễ sau.
// Còn bằng nhau: dòng ngắn hơn, dòng không lặp, bắt đầu muộn hơn, ID lớn hơn.
public class UiThemeService
{
    private readonly OracleService _db;
    public UiThemeService(OracleService db) => _db = db;

    // 30/12/2026 thêm 6 dịp (VALENTINE…TEACHER) — thiếu ở đây thì HR lưu lịch bị "Theme không hợp lệ". Mã phải khớp HR_web UiThemes.Preset.All
    public static readonly string[] Codes = { "WINTER", "XMAS", "NEWYEAR", "TET", "WOMEN", "HUNGVUONG", "REUNIFY", "MARTYRS", "NATIONAL", "MIDAUTUMN", "CULTURE",
                                              "VALENTINE", "APPDAY", "UNION", "VNWOMEN", "MEN", "TEACHER", "CHILDREN" };

    // Ngày chính của lễ. Âm lịch: (ngày, tháng âm). Dương lịch: (ngày, tháng). Mùa đông không có -> theme mùa.
    private static readonly Dictionary<string, (int Day, int Month)> LunarAnchor = new()
        { ["TET"] = (1, 1), ["HUNGVUONG"] = (10, 3), ["MIDAUTUMN"] = (15, 8) };
    private static readonly Dictionary<string, (int Day, int Month)> SolarAnchor = new()
    {
        ["XMAS"] = (25, 12), ["NEWYEAR"] = (1, 1), ["WOMEN"] = (8, 3), ["REUNIFY"] = (30, 4),
        ["MARTYRS"] = (27, 7), ["NATIONAL"] = (2, 9), ["CULTURE"] = (24, 11),
        ["VALENTINE"] = (14, 2), ["APPDAY"] = (16, 4), ["UNION"] = (28, 7), ["VNWOMEN"] = (20, 10), ["MEN"] = (19, 11), ["TEACHER"] = (20, 11), ["CHILDREN"] = (1, 6)
    };
    // Lễ quốc gia: thắng dịp vui (Valentine, sinh nhật app…) cho tới HẾT ngày chính; qua ngày chính thì dịp vui được hiện.
    // Vd 2027 Giỗ Tổ = 16/4 = sinh nhật app (lịch 15–18/4): 15–16/4 Giỗ Tổ, 17–18/4 sinh nhật app (user chốt 30/12/2026).
    private static readonly HashSet<string> National = new() { "HUNGVUONG", "REUNIFY", "NATIONAL", "MARTYRS" };
    public static bool IsLunar(string code) => LunarAnchor.ContainsKey(code);

    // Ngày lễ (dương) của theme trong năm dương / năm âm y
    private static DateTime? AnchorIn(string code, int y)
    {
        if (LunarAnchor.TryGetValue(code, out var l)) return LunarCalendar.ToSolar(l.Day, l.Month, y);
        if (SolarAnchor.TryGetValue(code, out var s)) return new DateTime(y, s.Month, s.Day);
        return null;
    }

    // Ngày chính nằm trong khoảng [st, en] (null = theme mùa / khoảng HR đặt không chứa ngày lễ -> lấy ngày cuối)
    private static DateTime? MainDay(string code, DateTime st, DateTime en)
    {
        if (!LunarAnchor.ContainsKey(code) && !SolarAnchor.ContainsKey(code)) return null;
        for (int y = st.Year - 1; y <= en.Year + 1; y++)
            if (AnchorIn(code, y) is DateTime a && a >= st && a <= en) return a;
        return en;
    }

    public class Row
    {
        public int ID { get; set; }
        public string THEME_CD { get; set; } = "";
        public DateTime FROM_DT { get; set; }
        public DateTime TO_DT { get; set; }
        public bool YEARLY { get; set; }
        public bool EFFECT { get; set; }
        public bool IS_ACTIVE { get; set; }
        public string? GREET_VI { get; set; }
        public string? GREET_EN { get; set; }
        public string? GREET_KO { get; set; }
        public string? UPDT_ID { get; set; }
        public DateTime? UPDT_DT { get; set; }
        public int? FX_SECONDS { get; set; }
    }

    public class SaveReq
    {
        public int? ID { get; set; }
        public string? THEME_CD { get; set; }
        public string? FROM_DT { get; set; }
        public string? TO_DT { get; set; }
        public bool YEARLY { get; set; }
        public bool EFFECT { get; set; } = true;
        public bool IS_ACTIVE { get; set; } = true;
        public string? GREET_VI { get; set; }
        public string? GREET_EN { get; set; }
        public string? GREET_KO { get; set; }
        public string? ACTOR_EMPCD { get; set; }
    }

    private static string? S(OracleDataReader r, string k) => r[k] == DBNull.Value ? null : r[k].ToString();

    public async Task<List<Row>> ListAsync()
    {
        try { return await ListAsync(true); }
        catch (OracleException ex) when (ex.Number == 904) { return await ListAsync(false); }   // chưa ALTER thêm FX_SECONDS
    }

    private async Task<List<Row>> ListAsync(bool withFx)
        => await _db.ExecuteQueryAsync($@"SELECT ID, THEME_CD, FROM_DT, TO_DT, YEARLY, EFFECT, IS_ACTIVE, GREET_VI, GREET_EN, GREET_KO, UPDT_ID, UPDT_DT{(withFx ? ", FX_SECONDS" : "")}
                                           FROM HRMS.HR_UI_THEME ORDER BY TO_CHAR(FROM_DT, 'MMDD'), ID"   /* thứ tự trong năm (T1 -> T12) cho bảng ở trang HR; Pick tự so từng cặp, không phụ thuộc thứ tự */,
            r => new Row
            {
                FX_SECONDS = withFx && r["FX_SECONDS"] != DBNull.Value ? Convert.ToInt32(r["FX_SECONDS"]) : null,
                ID = Convert.ToInt32(r["ID"]), THEME_CD = r["THEME_CD"].ToString()!,
                FROM_DT = Convert.ToDateTime(r["FROM_DT"]), TO_DT = Convert.ToDateTime(r["TO_DT"]),
                YEARLY = S(r, "YEARLY") == "Y", EFFECT = S(r, "EFFECT") != "N", IS_ACTIVE = S(r, "IS_ACTIVE") != "N",
                GREET_VI = S(r, "GREET_VI"), GREET_EN = S(r, "GREET_EN"), GREET_KO = S(r, "GREET_KO"),
                UPDT_ID = S(r, "UPDT_ID"), UPDT_DT = r["UPDT_DT"] == DBNull.Value ? null : Convert.ToDateTime(r["UPDT_DT"])
            });

    // Thời gian hạt rơi mỗi lần mở trang (giây, 0 = rơi liên tục) — 1 giá trị chung cho MỌI theme (09/12/2026, user:
    // "set được thời gian rơi, set cho all"). Lưu vào cột FX_SECONDS của mọi dòng; dòng thêm sau chưa có giá trị thì lấy dòng khác.
    public static int FxSeconds(IEnumerable<Row> rows) => rows.Max(r => r.FX_SECONDS) ?? 0;
    public const int FxMaxSeconds = 600;

    public async Task<(bool ok, string msg)> SaveFxSecondsAsync(int seconds, string? actor)
    {
        if (seconds < 0 || seconds > FxMaxSeconds) return (false, $"Thời gian rơi từ 0 đến {FxMaxSeconds} giây (0 = rơi liên tục)");
        try
        {
            // Chỉ đổi FX_SECONDS — không đụng UPDT_ID/UPDT_DT, để giữ đúng ai sửa từng lịch
            int n = await _db.ExecuteNonQueryAsync("UPDATE HRMS.HR_UI_THEME SET FX_SECONDS = :S", new OracleParameter("S", seconds));
            if (n == 0) return (false, "Chưa có lịch theme nào — thêm lịch trước rồi đặt thời gian rơi");
            return (true, seconds == 0 ? "Đã đặt: hạt rơi liên tục" : $"Đã đặt: hạt rơi {seconds} giây mỗi lần mở trang");
        }
        catch (OracleException ex) when (ex.Number == 904) { return (false, NoFxColumn); }
        catch (OracleException ex) when (ex.Number == 942) { return (false, NoTable); }
    }

    public const string NoFxColumn = "Chưa thêm cột thời gian rơi — nhờ IT chạy: ALTER TABLE HRMS.HR_UI_THEME ADD FX_SECONDS NUMBER(4)";

    // Theme áp dụng ngày `day` (null = không có). Bảng chưa tạo -> null.
    public async Task<((Row Row, DateTime Start, DateTime End)? Cur, int FxSeconds)> CurrentAsync(DateTime day)
    {
        List<Row> rows;
        try { rows = await ListAsync(); }
        catch (OracleException ex) when (ex.Number == 942) { return (null, 0); }
        return (Pick(rows, day.Date), FxSeconds(rows));
    }

    public static (Row Row, DateTime Start, DateTime End)? Pick(IEnumerable<Row> rows, DateTime day)
    {
        (Row Row, DateTime Start, DateTime End)? best = null;
        foreach (var r in rows.Where(x => x.IS_ACTIVE))
        {
            int yearsSpan = r.TO_DT.Year - r.FROM_DT.Year;   // 26/12/2026–03/01/2027 -> 1
            // Lặp mỗi năm: thử năm nay và năm trước (khoảng vắt qua năm mới); không chạy những năm trước năm HR đặt
            IEnumerable<(DateTime St, DateTime En)> ranges;
            if (r.YEARLY && IsLunar(r.THEME_CD))
            {
                // Lễ âm lịch: ngày lễ năm gốc (năm âm chứa / gần khoảng HR đặt) -> số ngày trước / sau, áp cho các năm âm khác
                var baseAnchor = Enumerable.Range(r.FROM_DT.Year - 1, 3).Select(y => AnchorIn(r.THEME_CD, y)!.Value)
                    .OrderBy(a => a < r.FROM_DT ? (r.FROM_DT - a).Days : a > r.TO_DT ? (a - r.TO_DT).Days : 0).First();
                int offS = (r.FROM_DT.Date - baseAnchor).Days, offE = (r.TO_DT.Date - baseAnchor).Days;
                ranges = new[] { day.Year - 1, day.Year, day.Year + 1 }.Where(y => y >= baseAnchor.Year)
                    .Select(y => AnchorIn(r.THEME_CD, y)!.Value).Select(a => (a.AddDays(offS), a.AddDays(offE)));
            }
            else ranges = r.YEARLY
                ? new[] { day.Year - 1, day.Year }.Where(y => y >= r.FROM_DT.Year)
                      .Select(y => (St: SameDay(r.FROM_DT.Date, y), En: SameDay(r.TO_DT.Date, y + yearsSpan)))
                : new[] { (St: r.FROM_DT.Date, En: r.TO_DT.Date) };
            foreach (var (st, en) in ranges)
            {
                if (day < st || day > en) continue;
                if (best == null || Better((r, st, en), best.Value, day)) best = (r, st, en);
            }
        }
        return best;
    }

    private static bool Better((Row Row, DateTime Start, DateTime End) a, (Row Row, DateTime Start, DateTime End) b, DateTime day)
    {
        var ma = MainDay(a.Row.THEME_CD, a.Start, a.End); var mb = MainDay(b.Row.THEME_CD, b.Start, b.End);
        if ((ma == null) != (mb == null)) return ma != null;          // lễ thắng theme mùa (Mùa đông)
        // Tết luôn thắng (2027 Valentine 13–14/2 rơi vào cuối đợt Tết -> giữ Tết, user chốt 30/12/2026)
        bool ta = a.Row.THEME_CD == "TET", tb = b.Row.THEME_CD == "TET";
        if (ta != tb) return ta;
        bool na = National.Contains(a.Row.THEME_CD) && ma != null && day <= ma, nb = National.Contains(b.Row.THEME_CD) && mb != null && day <= mb;
        if (na != nb) return na;
        if (ma != null && mb != null && ma != mb)
        {
            bool pa = day > ma, pb = day > mb;                         // đã qua ngày chính?
            if (pa != pb) return !pa;                                  // lễ chưa qua thắng lễ đã qua
            return pa ? ma > mb : ma < mb;                             // cùng chưa qua: lễ gần hơn trước; cùng qua: lễ vừa qua
        }
        int la = (a.End - a.Start).Days, lb = (b.End - b.Start).Days;
        if (la != lb) return la < lb;                              // ngắn hơn = cụ thể hơn
        if (a.Row.YEARLY != b.Row.YEARLY) return !a.Row.YEARLY;    // đặt riêng năm đó thắng lịch lặp
        if (a.Start != b.Start) return a.Start > b.Start;
        return a.Row.ID > b.Row.ID;
    }

    // Cùng ngày/tháng ở năm khác (29/02 năm không nhuận -> 28/02)
    private static DateTime SameDay(DateTime d, int year) => new(year, d.Month, Math.Min(d.Day, DateTime.DaysInMonth(year, d.Month)));

    public async Task<(bool ok, string msg)> SaveAsync(SaveReq b)
    {
        if (!Codes.Contains(b.THEME_CD)) return (false, "Theme không hợp lệ");
        if (!DateTime.TryParse(b.FROM_DT, out var from) || !DateTime.TryParse(b.TO_DT, out var to)) return (false, "Chọn ngày bắt đầu và kết thúc");
        from = from.Date; to = to.Date;
        if (to < from) return (false, "Ngày kết thúc phải từ ngày bắt đầu trở đi");
        if ((to - from).Days > 120) return (false, "Mỗi lịch tối đa 120 ngày");
        string? G(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length > 200 ? s.Trim()[..200] : s.Trim();
        OracleParameter[] Ps() => new[]
        {
            new OracleParameter("C", b.THEME_CD), new OracleParameter("F", from), new OracleParameter("T", to),
            new OracleParameter("Y", b.YEARLY ? "Y" : "N"), new OracleParameter("E", b.EFFECT ? "Y" : "N"), new OracleParameter("A", b.IS_ACTIVE ? "Y" : "N"),
            new OracleParameter("GV", OracleDbType.NVarchar2) { Value = (object?)G(b.GREET_VI) ?? DBNull.Value },
            new OracleParameter("GE", OracleDbType.NVarchar2) { Value = (object?)G(b.GREET_EN) ?? DBNull.Value },
            new OracleParameter("GK", OracleDbType.NVarchar2) { Value = (object?)G(b.GREET_KO) ?? DBNull.Value },
            new OracleParameter("U", b.ACTOR_EMPCD ?? "SYSTEM")
        };
        try
        {
            if (b.ID is > 0)
            {
                var ps = Ps().Append(new OracleParameter("ID", b.ID)).ToArray();
                int n = await _db.ExecuteNonQueryAsync(@"UPDATE HRMS.HR_UI_THEME SET THEME_CD = :C, FROM_DT = :F, TO_DT = :T, YEARLY = :Y, EFFECT = :E, IS_ACTIVE = :A,
                        GREET_VI = :GV, GREET_EN = :GE, GREET_KO = :GK, UPDT_ID = :U, UPDT_DT = SYSDATE WHERE ID = :ID", ps);
                return n > 0 ? (true, "Đã lưu") : (false, "Không tìm thấy lịch này");
            }
            await _db.ExecuteNonQueryAsync(@"INSERT INTO HRMS.HR_UI_THEME (ID, THEME_CD, FROM_DT, TO_DT, YEARLY, EFFECT, IS_ACTIVE, GREET_VI, GREET_EN, GREET_KO, UPDT_ID, UPDT_DT)
                    VALUES (HRMS.HR_UI_THEME_SEQ.NEXTVAL, :C, :F, :T, :Y, :E, :A, :GV, :GE, :GK, :U, SYSDATE)", Ps());
            return (true, "Đã thêm lịch");
        }
        catch (OracleException ex) when (ex.Number is 942 or 2289) { return (false, NoTable); }
    }

    public async Task<(bool ok, string msg)> DeleteAsync(int id)
    {
        try
        {
            int n = await _db.ExecuteNonQueryAsync("DELETE FROM HRMS.HR_UI_THEME WHERE ID = :ID", new OracleParameter("ID", id));
            return n > 0 ? (true, "Đã xoá") : (false, "Không tìm thấy lịch này");
        }
        catch (OracleException ex) when (ex.Number == 942) { return (false, NoTable); }
    }

    public const string NoTable = "Chưa tạo bảng giao diện theo mùa — nhờ IT chạy HR_api/Scripts/create_ui_theme.sql";
}
