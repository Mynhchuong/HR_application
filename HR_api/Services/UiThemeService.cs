using HR_api.Data;
using Oracle.ManagedDataAccess.Client;

namespace HR_api.Services;

// Giao diện theo mùa (09/12/2026, GM yêu cầu) — HR / CSR đặt lịch theme trong trang Cấu hình Trang chủ.
// HR_UI_THEME: mỗi dòng = 1 theme + khoảng ngày. YEARLY = 'Y' lặp mỗi năm theo ngày/tháng (30/4, 2/9, Giáng sinh...);
// Tết / Trung thu theo âm lịch -> YEARLY = 'N', HR đặt ngày từng năm. Nhiều dòng trùng ngày: dòng NGẮN hơn thắng
// (cụ thể hơn — vd Giáng sinh 15–25/12 nằm trong "Mùa đông" 01/12–31/01 thì hiện Giáng sinh), rồi dòng không lặp,
// rồi dòng bắt đầu muộn hơn, rồi ID lớn hơn.
public class UiThemeService
{
    private readonly OracleService _db;
    public UiThemeService(OracleService db) => _db = db;

    public static readonly string[] Codes = { "WINTER", "XMAS", "NEWYEAR", "TET", "WOMEN", "REUNIFY", "MIDAUTUMN", "NATIONAL" };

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
        => await _db.ExecuteQueryAsync(@"SELECT ID, THEME_CD, FROM_DT, TO_DT, YEARLY, EFFECT, IS_ACTIVE, GREET_VI, GREET_EN, GREET_KO, UPDT_ID, UPDT_DT
                                           FROM HRMS.HR_UI_THEME ORDER BY FROM_DT DESC, ID DESC",
            r => new Row
            {
                ID = Convert.ToInt32(r["ID"]), THEME_CD = r["THEME_CD"].ToString()!,
                FROM_DT = Convert.ToDateTime(r["FROM_DT"]), TO_DT = Convert.ToDateTime(r["TO_DT"]),
                YEARLY = S(r, "YEARLY") == "Y", EFFECT = S(r, "EFFECT") != "N", IS_ACTIVE = S(r, "IS_ACTIVE") != "N",
                GREET_VI = S(r, "GREET_VI"), GREET_EN = S(r, "GREET_EN"), GREET_KO = S(r, "GREET_KO"),
                UPDT_ID = S(r, "UPDT_ID"), UPDT_DT = r["UPDT_DT"] == DBNull.Value ? null : Convert.ToDateTime(r["UPDT_DT"])
            });

    // Theme áp dụng ngày `day` (null = không có). Bảng chưa tạo -> null.
    public async Task<(Row Row, DateTime Start, DateTime End)?> CurrentAsync(DateTime day)
    {
        List<Row> rows;
        try { rows = await ListAsync(); }
        catch (OracleException ex) when (ex.Number == 942) { return null; }
        return Pick(rows, day.Date);
    }

    public static (Row Row, DateTime Start, DateTime End)? Pick(IEnumerable<Row> rows, DateTime day)
    {
        (Row Row, DateTime Start, DateTime End)? best = null;
        foreach (var r in rows.Where(x => x.IS_ACTIVE))
        {
            int yearsSpan = r.TO_DT.Year - r.FROM_DT.Year;   // 26/12/2026–03/01/2027 -> 1
            // Lặp mỗi năm: thử năm nay và năm trước (khoảng vắt qua năm mới); không chạy những năm trước năm HR đặt
            var ranges = r.YEARLY
                ? new[] { day.Year - 1, day.Year }.Where(y => y >= r.FROM_DT.Year)
                      .Select(y => (St: SameDay(r.FROM_DT.Date, y), En: SameDay(r.TO_DT.Date, y + yearsSpan)))
                : new[] { (St: r.FROM_DT.Date, En: r.TO_DT.Date) };
            foreach (var (st, en) in ranges)
            {
                if (day < st || day > en) continue;
                if (best == null || Better((r, st, en), best.Value)) best = (r, st, en);
            }
        }
        return best;
    }

    private static bool Better((Row Row, DateTime Start, DateTime End) a, (Row Row, DateTime Start, DateTime End) b)
    {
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
            new OracleParameter("GV", G(b.GREET_VI)), new OracleParameter("GE", G(b.GREET_EN)), new OracleParameter("GK", G(b.GREET_KO)),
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
