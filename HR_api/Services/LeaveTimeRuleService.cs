using HR_api.Data;
using Oracle.ManagedDataAccess.Client;

namespace HR_api.Services;

// Thời hạn đăng ký đơn nghỉ phép theo từng loại — HR tự cài (yêu cầu 2026-12-01: "HR muốn chủ động set thời gian
// giới hạn đăng ký đơn nghỉ thay vì nhờ IT chỉnh chương trình"). Bảng HRMS.HR_LEAVE_TIME_RULE
// (Scripts/create_leave_time_rule.sql); chưa có bảng -> dùng Defaults (= luật viết cứng trước đây).
// Áp dụng chung mọi người, ngay lập tức (cache 60 giây, lưu xong xoá cache). Phiếu ra cổng: chưa làm.
public class LeaveTimeRuleService
{
    public const string DaysBefore = "DAYS_BEFORE", HoursBeforeShift = "HOURS_BEFORE_SHIFT",
                        UntilShiftStart = "UNTIL_SHIFT_START", UntilShiftEnd = "UNTIL_SHIFT_END";
    public static readonly string[] Modes = { DaysBefore, HoursBeforeShift, UntilShiftStart, UntilShiftEnd };

    public sealed record Rule(string LeaveType, string Mode, decimal Value, int BackDays, string? UpdtId = null, DateTime? UpdtDt = null);

    // Luật cũ: AL trước giờ vào ca 6h; DC/DS trước 3 ngày; DT/VS/KT tới hết ca hôm nay; NL/SI tới giờ vào ca hôm nay;
    // CT và loại khác: chỉ cấm ngày quá khứ.
    public static readonly IReadOnlyDictionary<string, Rule> Defaults = new Dictionary<string, Rule>
    {
        ["AL"] = new("AL", HoursBeforeShift, 6, 0),
        ["DC"] = new("DC", DaysBefore, 3, 0),
        ["DS"] = new("DS", DaysBefore, 3, 0),
        ["DT"] = new("DT", UntilShiftEnd, 0, 0),
        ["VS"] = new("VS", UntilShiftEnd, 0, 0),
        ["KT"] = new("KT", UntilShiftEnd, 0, 0),
        ["NL"] = new("NL", UntilShiftStart, 0, 0),
        ["SI"] = new("SI", UntilShiftStart, 0, 0),
        ["CT"] = new("CT", DaysBefore, 0, 0),
    };

    private readonly OracleService _db;
    public LeaveTimeRuleService(OracleService db) => _db = db;

    private static Dictionary<string, Rule>? _cache;
    private static DateTime _cacheAt = DateTime.MinValue;
    private static readonly object _lock = new();

    public async Task<bool> TableReadyAsync()
    {
        try
        {
            return (await _db.ExecuteQueryAsync(
                "SELECT COUNT(*) C FROM ALL_TABLES WHERE OWNER = 'HRMS' AND TABLE_NAME = 'HR_LEAVE_TIME_RULE'",
                r => Convert.ToInt32(r["C"]))).FirstOrDefault() > 0;
        }
        catch { return false; }
    }

    public async Task<Dictionary<string, Rule>> GetAllAsync()
    {
        lock (_lock) { if (_cache != null && DateTime.UtcNow - _cacheAt < TimeSpan.FromSeconds(60)) return _cache; }
        var map = Defaults.ToDictionary(x => x.Key, x => x.Value);
        try
        {
            if (await TableReadyAsync())
            {
                var rows = await _db.ExecuteQueryAsync(
                    "SELECT LEAVE_TYPE, RULE_MODE, RULE_VALUE, BACK_DAYS, UPDT_ID, UPDT_DT FROM HRMS.HR_LEAVE_TIME_RULE",
                    r => new Rule(r["LEAVE_TYPE"].ToString()!, r["RULE_MODE"].ToString()!, Convert.ToDecimal(r["RULE_VALUE"]),
                                  Convert.ToInt32(r["BACK_DAYS"]), r["UPDT_ID"] == DBNull.Value ? null : r["UPDT_ID"].ToString(),
                                  r["UPDT_DT"] == DBNull.Value ? null : Convert.ToDateTime(r["UPDT_DT"])));
                foreach (var x in rows.Where(x => Modes.Contains(x.Mode))) map[x.LeaveType] = x;
            }
        }
        catch { /* DB lỗi -> dùng mặc định, không chặn NV đăng ký */ }
        lock (_lock) { _cache = map; _cacheAt = DateTime.UtcNow; }
        return map;
    }

    public async Task<Rule> GetAsync(string leaveType) =>
        (await GetAllAsync()).TryGetValue(leaveType ?? "", out var r) ? r : new Rule(leaveType ?? "", DaysBefore, 0, 0);

    public static string? Validate(Rule r)
    {
        if (string.IsNullOrWhiteSpace(r.LeaveType) || r.LeaveType.Length > 10) return "Loại nghỉ không hợp lệ";
        if (!Modes.Contains(r.Mode)) return $"{r.LeaveType}: kiểu luật không hợp lệ";
        if (r.Mode == DaysBefore && (r.Value < 0 || r.Value > 365 || r.Value != Math.Floor(r.Value))) return $"{r.LeaveType}: số ngày báo trước phải là số nguyên 0–365";
        if (r.Mode == HoursBeforeShift && (r.Value < 0 || r.Value > 720)) return $"{r.LeaveType}: số giờ trước giờ vào ca phải từ 0 đến 720";
        if (r.Mode == UntilShiftStart && (r.Value < 0 || r.Value > 24)) return $"{r.LeaveType}: số giờ sau giờ vào ca phải từ 0 đến 24";
        if (r.BackDays < 0 || r.BackDays > 60) return $"{r.LeaveType}: số ngày khai lùi phải từ 0 đến 60";
        return null;
    }

    // Lưu (MERGE từng loại) + ghi log thay đổi. Trả lỗi đầu tiên nếu dữ liệu sai.
    public async Task<string?> SaveAsync(List<Rule> rules, string actor)
    {
        if (!await TableReadyAsync()) return "Chưa tạo bảng cấu hình (Scripts/create_leave_time_rule.sql)";
        foreach (var r in rules) { var e = Validate(r); if (e != null) return e; }
        var cur = await GetAllAsync();

        await using var tx = await _db.BeginTransactionAsync();
        foreach (var r in rules)
        {
            decimal val = r.Mode == UntilShiftEnd ? 0 : r.Value;   // UNTIL_SHIFT_START: VALUE = số giờ cho thêm sau giờ vào ca
            var old = cur.TryGetValue(r.LeaveType, out var o) ? o : null;
            if (old != null && old.Mode == r.Mode && old.Value == val && old.BackDays == r.BackDays) continue;   // không đổi

            await _db.ExecuteNonQueryAsync(tx, @"
                MERGE INTO HRMS.HR_LEAVE_TIME_RULE T
                USING (SELECT :LT AS LEAVE_TYPE FROM DUAL) S ON (T.LEAVE_TYPE = S.LEAVE_TYPE)
                WHEN MATCHED THEN UPDATE SET RULE_MODE = :MD, RULE_VALUE = :VL, BACK_DAYS = :BD, UPDT_ID = :U, UPDT_DT = SYSDATE
                WHEN NOT MATCHED THEN INSERT (LEAVE_TYPE, RULE_MODE, RULE_VALUE, BACK_DAYS, UPDT_ID, UPDT_DT)
                                      VALUES (:LT2, :MD2, :VL2, :BD2, :U2, SYSDATE)",
                new OracleParameter("LT", r.LeaveType), new OracleParameter("MD", r.Mode),
                new OracleParameter("VL", OracleDbType.Decimal) { Value = val }, new OracleParameter("BD", r.BackDays),
                new OracleParameter("U", actor),
                new OracleParameter("LT2", r.LeaveType), new OracleParameter("MD2", r.Mode),
                new OracleParameter("VL2", OracleDbType.Decimal) { Value = val }, new OracleParameter("BD2", r.BackDays),
                new OracleParameter("U2", actor));

            await _db.ExecuteNonQueryAsync(tx,
                "INSERT INTO HRMS.HR_LEAVE_TIME_RULE_LOG (LEAVE_TYPE, DETAIL, ACTOR) VALUES (:LT, :D, :A)",
                new OracleParameter("LT", r.LeaveType),
                new OracleParameter("D", OracleDbType.NVarchar2) { Value = $"{(old == null ? "(mặc định)" : Describe(old))} → {Describe(r with { Value = val })}" },
                new OracleParameter("A", actor));
        }
        await tx.CommitAsync();
        lock (_lock) { _cache = null; }
        return null;
    }

    public async Task<List<object>> LogAsync(int top = 100)
    {
        if (!await TableReadyAsync()) return new();
        return (await _db.ExecuteQueryAsync($@"
            SELECT * FROM (SELECT LEAVE_TYPE, DETAIL, ACTOR, INST_DT FROM HRMS.HR_LEAVE_TIME_RULE_LOG ORDER BY ID DESC) WHERE ROWNUM <= {Math.Clamp(top, 1, 500)}",
            r => (object)new
            {
                leaveType = r["LEAVE_TYPE"].ToString(), detail = r["DETAIL"]?.ToString(), actor = r["ACTOR"]?.ToString(),
                instDt = r["INST_DT"] == DBNull.Value ? null : Convert.ToDateTime(r["INST_DT"]).ToString("dd/MM/yyyy HH:mm")
            })).ToList();
    }

    // Mô tả ngắn 1 luật (dùng cho log + hiển thị)
    public static string Describe(Rule r)
    {
        string main = r.Mode switch
        {
            DaysBefore       => r.Value == 0 ? "được đăng ký trong ngày" : $"trước ít nhất {r.Value:0.#} ngày",
            HoursBeforeShift => $"trước giờ vào ca {r.Value:0.#} giờ",
            UntilShiftStart  => r.Value > 0 ? $"trong ngày, tới {r.Value:0.##} giờ sau giờ vào ca" : "trong ngày, trước giờ vào ca",
            UntilShiftEnd    => "trong ngày, trước giờ hết ca",
            _                => r.Mode
        };
        return main + (r.BackDays > 0 ? $", khai lùi tối đa {r.BackDays} ngày" : "");
    }
}
