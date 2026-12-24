using System.Data;
using HR_api.Data;
using HR_api.Models.EmpEval;
using Oracle.ManagedDataAccess.Client;
using Oracle.ManagedDataAccess.Types;

namespace HR_api.Services;

// Bộ quy tắc đánh giá tái ký / thử việc — HR tự chỉnh, có PHIÊN BẢN (yêu cầu 2026-11-25/28).
// Lưu = tạo phiên bản mới; hồ sơ đã tạo giữ RULESET_ID cũ nên không bị đổi điểm giữa chừng.
// Bảng chưa tạo (Scripts/create_emp_eval_rules.sql) -> trả Defaults (ID = 0) để vẫn tính thử được.
public class EmpEvalRuleService
{
    private readonly OracleService _db;
    public EmpEvalRuleService(OracleService db) => _db = db;

    public static readonly string[] FormTypes = { "RENEW", "PROBATION" };
    public static readonly string[] ItemCodes = { "KP", "DISCIPLINE", "LATE_EARLY", "ATTENDANCE", "EARLY_LUNCH", "MISS_PUNCH", OtItem };

    // Quên xác nhận tăng ca (05/12/2026): HR phải gửi "ký bổ sung" (HR_OT_REQUEST.SUPP_REQUESTED_DATE).
    // Cần đổi CHECK của HR_EVAL_RULE_ITEM (CHK_EVRI_ITEM -> CHK_EVRI_ITEM2, note.txt) — chưa đổi thì ẩn mục này.
    public const string OtItem = "OT_UNCONFIRMED";

    public static string ItemName(string cd) => cd switch
    {
        "KP"          => "Vắng không phép",
        "DISCIPLINE"  => "Vi phạm kỷ luật",
        "LATE_EARLY"  => "Đi trễ / về sớm",
        "ATTENDANCE"  => "Tỷ lệ chuyên cần",
        "EARLY_LUNCH" => "Ăn cơm sớm",
        "MISS_PUNCH"  => "Quên chấm công",
        OtItem        => "Quên xác nhận tăng ca",
        BonusItem     => "Điểm cộng",
        _ => cd
    };

    // Tái ký: quản lý chỉ được "Đồng ý ký HĐ" khi điểm tiêu chí của chính mình >= ngưỡng này. Bug 02/12/2026:
    // Supervisor chấm 2/5 "Có" vẫn bấm Đồng ý -> lọt qua chốt hàng loạt.
    public const decimal RenewAgreeDefault = 80;

    // Điểm cộng (05/12/2026): dòng ITEM_CD = BONUS trong HR_EVAL_CASE_ITEM / _DAY (VAL = số điểm; KIND TRAIN:<khoá> | HR).
    // Không phải chỉ số trừ — không tính vào trung bình, cộng sau: điểm NS = min(100, TB các mục + min(BONUS_MAX, tổng)).
    public const string  BonusItem = "BONUS";
    public const decimal BonusMaxDefault = 10;

    // ── Kiểu chấm THEO TỪNG CÂU (24/12/2026, cả tái ký lẫn thử việc) ──
    //   YESNO = Có/Không (Có được trọn điểm câu) · L4 / L5 = thang 4 / 5 mức (điểm câu × % của mức) · POINT = nhập 0..điểm câu.
    //   Câu chưa có kiểu (phiên bản cũ): tái ký = YESNO, thử việc = POINT. % mỗi mức cài chung ở phiên bản (SCALE_PCTS
    //   "L4=0,40,75,100;L5=0,25,50,75,100"). Điểm quản lý = tổng điểm các câu (tái ký: tổng tối đa ≤ 100; thử việc: = 100).
    //   Bộ quy tắc tái ký cũ chưa có tỉ trọng (toàn 0) -> chia đều 100 / số câu như trước.
    public static readonly string[] CritTypes = { "YESNO", "L4", "L5", "POINT" };
    public static int ScaleLevels(string? t) => t == "L4" ? 4 : t == "L5" ? 5 : 0;
    private static readonly Dictionary<string, decimal[]> PctDefaults = new()
    {
        ["L4"] = new decimal[] { 0, 40, 75, 100 },
        ["L5"] = new decimal[] { 0, 25, 50, 75, 100 },
    };
    private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

    // Đọc SCALE_PCTS -> {L4: [...], L5: [...]}; dạng cũ trong ngày 24/12 ("0,40,75,100" + SCALE_TYPE) vẫn hiểu
    public static Dictionary<string, List<decimal>> ParsePctsMap(string? raw, string? legacyType = null)
    {
        var map = new Dictionary<string, List<decimal>>();
        foreach (var part in (raw ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var kv = part.Split('=', 2);
            string key = kv.Length == 2 ? kv[0].Trim().ToUpperInvariant() : (legacyType ?? "");
            string csv = kv.Length == 2 ? kv[1] : kv[0];
            if (!PctDefaults.ContainsKey(key)) continue;
            map[key] = csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                          .Select(x => decimal.TryParse(x, System.Globalization.NumberStyles.Number, Inv, out var d) ? d : -1).ToList();
        }
        return map;
    }
    public static List<decimal> PctsFor(EvalRuleset r, string type)
    {
        var l = ParsePctsMap(r.SCALE_PCTS, r.SCALE_TYPE).GetValueOrDefault(type);
        return l != null && l.Count == ScaleLevels(type) && l.All(x => x >= 0) ? l : PctDefaults[type].ToList();
    }
    public static string FormatPcts(Dictionary<string, List<decimal>> m) =>
        string.Join(";", m.OrderBy(k => k.Key).Select(k => k.Key + "=" + string.Join(",", k.Value.Select(d => d.ToString(Inv)))));

    public static string DefaultCritType(string formType) => formType == "PROBATION" ? "POINT" : "YESNO";
    public static string CritType(EvalRuleset r, EvalCriterion c)
    {
        var t = c.SCALE_TYPE?.Trim().ToUpperInvariant();
        if (t != null && CritTypes.Contains(t)) return t;
        if (r.FORM_TYPE == "RENEW" && ScaleLevels(r.SCALE_TYPE) > 0) return r.SCALE_TYPE!;   // bản trong ngày: kiểu chung cả phiên bản
        return DefaultCritType(r.FORM_TYPE);
    }

    private static decimal CritMax(EvalRuleset r, IReadOnlyList<EvalCriterion> crit, EvalCriterion c) =>
        r.FORM_TYPE == "RENEW" && crit.All(x => x.WEIGHT <= 0) ? 100m / crit.Count : c.WEIGHT;

    // Điểm 1 câu theo kiểu chấm của câu đó
    public static decimal CritPoints(EvalRuleset r, IReadOnlyList<EvalCriterion> crit, EvalCriterion c, decimal? val)
    {
        if (val is null) return 0;
        decimal w = CritMax(r, crit, c);
        var t = CritType(r, c);
        int n = ScaleLevels(t);
        if (n > 0) return val >= 1 && val <= n && val == Math.Floor(val.Value) ? w * PctsFor(r, t)[(int)val.Value - 1] / 100m : 0;
        if (t == "POINT") return Math.Max(0, Math.Min(w, val.Value));
        return val >= 1 ? w : 0;   // YESNO
    }
    public static decimal ManagerScore(EvalRuleset r, IReadOnlyList<EvalCriterion> crit, Func<int, decimal?> valOf) =>
        crit.Count == 0 ? 0 : Math.Round(crit.Sum(c => CritPoints(r, crit, c, valOf(c.SEQ))), 2);

    // Giá trị chấm có hợp lệ với kiểu của câu không (null = hợp lệ)
    public static string? AnswerError(EvalRuleset r, IReadOnlyList<EvalCriterion> crit, EvalCriterion c, decimal val)
    {
        var t = CritType(r, c);
        int n = ScaleLevels(t);
        if (n > 0) return val < 1 || val > n || val != Math.Floor(val) ? $"Tiêu chí {c.SEQ}: chọn mức từ 1 đến {n}" : null;
        if (t == "POINT") { var w = CritMax(r, crit, c); return val < 0 || val > w ? $"Tiêu chí {c.SEQ}: điểm từ 0 đến {w:0.##}" : null; }
        return val is not (0 or 1) ? $"Tiêu chí {c.SEQ}: chỉ chọn Có / Không" : null;
    }

    public static decimal RenewScore(IReadOnlyList<EvalCriterion> crit, Func<int, bool> isYes)
    {
        if (crit.Count == 0) return 0;
        bool noWeight = crit.All(c => c.WEIGHT <= 0);
        return Math.Round(crit.Where(c => isYes(c.SEQ)).Sum(c => noWeight ? 100m / crit.Count : c.WEIGHT), 2);
    }

    // Mô tả mức: mỗi dòng = 1 mức theo VỊ TRÍ — giữ dòng trống ở giữa / đầu (mức chưa mô tả), chỉ bỏ dòng trống
    // cuối (Enter thừa). Trước 24/12/2026 Trim() cả chuỗi làm mất dòng trống đầu -> mô tả bị lệch lên 1 mức.
    public static string? NormAnchors(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        var lines = v.Replace("\r", "").Split('\n').Select(x => x.Trim()).ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }


    // Giá trị mặc định = bảng chỉ số HR 28/11/2026 + mẫu Word tái ký (3 thứ tiếng) / thử việc
    public static EvalRuleset Defaults(string formType) => formType == "PROBATION"
        ? new EvalRuleset
        {
            FORM_TYPE = "PROBATION", VERSION_NO = 1, DAYS_BEFORE = 30, DAYS_PER_LEVEL = 3, PASS_MANAGER = 80,
            NEXT_TERM_1 = "1Y", LONG_LEAVE_DAYS = 10, LONG_LEAVE_WINDOW = 14, PROB_DEFAULT_DAYS = 59, STAFF_DEPTS = "A01001",
            NOTE = "Bản đầu theo mẫu đánh giá sau thử việc",
            CRITERIA = new()
            {
                C(1, "Độ phức tạp",          "Complexity",                  "복잡성",   "POINT", 15),
                C(2, "Khối lượng công việc", "Workload",                    "추진력",   "POINT", 15),
                C(3, "Sáng tạo",             "Creativity",                  "창의성",   "POINT", 10),
                C(4, "Phối hợp - Tổ chức",   "Coordination - Organization", "조직력",   "POINT", 15),
                C(5, "Tinh thần trách nhiệm", "Responsibility",             "책임감",   "POINT", 10),
                C(6, "Kỷ luật",              "Discipline",                  "규정/방침", "POINT", 15),
                C(7, "Kỹ năng chuyên môn",   "Professional skills",         "전문성",   "POINT", 10),
                C(8, "Khả năng quản lý",     "Management ability",          "관리력",   "POINT", 10),
            }
        }
        : new EvalRuleset
        {
            FORM_TYPE = "RENEW", VERSION_NO = 1, DAYS_BEFORE = 30, DAYS_PER_LEVEL = 3, PASS_WORKER = 60, PASS_STAFF = 70,
            PASS_MANAGER = RenewAgreeDefault, BONUS_MAX = BonusMaxDefault,
            NEXT_TERM_1 = "3Y", NEXT_TERM_2 = "KXD", LONG_LEAVE_DAYS = 10, LONG_LEAVE_WINDOW = 14, STAFF_DEPTS = "A01001",
            NOTE = "Bản đầu theo bảng chỉ số HR 28/11/2026",
            ITEMS = new()
            {
                I("KP",          true,  1, 180, 20,  3,    null),
                I("DISCIPLINE",  true,  2, 365, 20,  50,   6, "20.3.68,%.2.4,%.3.6"),
                I("LATE_EARLY",  true,  3, 180, 5,   10,   20),
                I("ATTENDANCE",  true,  4, 365, 312, null, null, "CP,KP"),
                I("EARLY_LUNCH", false, 5, 180, 15,  20,   null),
                I("MISS_PUNCH",  false, 6, 180, null, 20,  null),
                I(OtItem,        false, 7, 180, null, 10,  null),
            },
            CRITERIA = new()
            {
                C(1, "Thực hiện công việc theo sự chỉ đạo của trưởng bộ phận", "Carry out the work under the direction of Manager", "상관의 지시에 따라 업무를 정확히 수행한다", "YESNO", 20),
                C(2, "Hoàn thành công việc đúng thời hạn yêu cầu",            "Complete the work on time as required",             "정해진 기간안에 업무를 완벽히 수행한다", "YESNO", 20),
                C(3, "Hài lòng với kết quả công việc đạt được",               "Satisfied with the results of the work as achieved", "업무성과에 만족한다", "YESNO", 20),
                C(4, "Có tính kỷ luật, đam mê trong công việc",               "Disciplined, passionate about the job",             "규정방침을 준수하고, 업무에 대한 열정이 있다", "YESNO", 20),
                C(5, "Phù hợp với văn hóa công ty",                           "Consistent with company culture",                   "조직문화에 부합한다", "YESNO", 20),
            }
        };

    private static EvalRuleItem I(string cd, bool on, int sort, int win, decimal? p1, decimal? p2, decimal? p3, string? codes = null)
        => new() { ITEM_CD = cd, IS_ACTIVE = on, SORT_ORDER = sort, WINDOW_DAYS = win, P1 = p1, P2 = p2, P3 = p3, CODES = codes };

    // Danh sách mã / phòng từ chuỗi "A, B,C" (bỏ trống, viết hoa, không trùng)
    public static List<string> SplitCodes(string? s) =>
        (s ?? "").Split(new[] { ',', ';', ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                 .Select(x => x.ToUpperInvariant()).Distinct().ToList();

    public static bool IsStaffDept(EvalRuleset r, string? dept) => dept != null && SplitCodes(r.STAFF_DEPTS).Contains(dept.ToUpperInvariant());

    public static readonly string[] TermCodes = { "1Y", "2Y", "3Y", "4Y", "5Y", "KXD" };
    private static EvalCriterion C(int seq, string vi, string en, string ko, string type, decimal w)
        => new() { SEQ = seq, NAME_VI = vi, NAME_EN = en, NAME_KO = ko, SCORE_TYPE = type, WEIGHT = w };

    // ── Bảng đã tạo chưa ────────────────────────────────────────────────────
    private static volatile bool _ready;
    private static DateTime _nextProbeUtc = DateTime.MinValue;

    public async Task<bool> TablesReadyAsync()
    {
        if (_ready) return true;
        if (DateTime.UtcNow < _nextProbeUtc) return false;
        bool ok;
        try
        {
            var n = (await _db.ExecuteQueryAsync(@"
                SELECT COUNT(*) AS C FROM ALL_TABLES WHERE OWNER = 'HRMS'
                   AND TABLE_NAME IN ('HR_EVAL_RULESET', 'HR_EVAL_RULE_ITEM', 'HR_EVAL_CRITERIA')",
                r => Convert.ToInt32(r["C"]))).FirstOrDefault();
            ok = n == 3;
        }
        catch { ok = false; }
        _ready = ok;
        _nextProbeUtc = ok ? DateTime.MaxValue : DateTime.UtcNow.AddSeconds(60);
        return ok;
    }

    // Cột cấu hình "hệ thống quyết định" (Scripts/alter_emp_eval_decision.sql) đã thêm chưa — chưa thì dùng mặc định
    private static volatile bool _decReady;
    private static DateTime _decProbeUtc = DateTime.MinValue;
    public async Task<bool> DecisionColsReadyAsync()
    {
        if (_decReady) return true;
        if (DateTime.UtcNow < _decProbeUtc) return false;
        bool ok;
        try
        {
            ok = (await _db.ExecuteQueryAsync(@"
                SELECT COUNT(*) AS C FROM ALL_TAB_COLUMNS WHERE OWNER = 'HRMS' AND TABLE_NAME = 'HR_EVAL_RULESET' AND COLUMN_NAME = 'AUTO_FINAL'",
                r => Convert.ToInt32(r["C"]))).FirstOrDefault() > 0;
        }
        catch { ok = false; }
        _decReady = ok;
        _decProbeUtc = ok ? DateTime.MaxValue : DateTime.UtcNow.AddSeconds(60);
        return ok;
    }

    // Cột kiểu chấm (SCALE_TYPE/SCALE_PCTS + ANCHORS_* — note.txt 24/12/2026) đã thêm chưa — chưa thì chỉ Có/Không như cũ
    private static volatile bool _scaleReady;
    private static DateTime _scaleProbeUtc = DateTime.MinValue;
    public async Task<bool> ScaleColsReadyAsync()
    {
        if (_scaleReady) return true;
        if (DateTime.UtcNow < _scaleProbeUtc) return false;
        bool ok;
        try
        {
            ok = (await _db.ExecuteQueryAsync(@"
                SELECT COUNT(*) AS C FROM ALL_TAB_COLUMNS WHERE OWNER = 'HRMS'
                   AND ((TABLE_NAME = 'HR_EVAL_RULESET' AND COLUMN_NAME = 'SCALE_TYPE') OR (TABLE_NAME = 'HR_EVAL_CRITERIA' AND COLUMN_NAME = 'ANCHORS_VI'))",
                r => Convert.ToInt32(r["C"]))).FirstOrDefault() >= 2;
        }
        catch { ok = false; }
        _scaleReady = ok;
        _scaleProbeUtc = ok ? DateTime.MaxValue : DateTime.UtcNow.AddSeconds(60);
        return ok;
    }

    // Cột kiểu chấm THEO CÂU (HR_EVAL_CRITERIA.SCALE_TYPE — note.txt 24/12/2026) đã thêm chưa
    private static volatile bool _critScaleReady;
    private static DateTime _critScaleProbeUtc = DateTime.MinValue;
    public async Task<bool> CritScaleReadyAsync()
    {
        if (_critScaleReady) return true;
        if (DateTime.UtcNow < _critScaleProbeUtc) return false;
        bool ok;
        try
        {
            ok = (await _db.ExecuteQueryAsync(@"
                SELECT COUNT(*) AS C FROM ALL_TAB_COLUMNS WHERE OWNER = 'HRMS' AND TABLE_NAME = 'HR_EVAL_CRITERIA' AND COLUMN_NAME = 'SCALE_TYPE'",
                r => Convert.ToInt32(r["C"]))).FirstOrDefault() > 0;
        }
        catch { ok = false; }
        _critScaleReady = ok;
        _critScaleProbeUtc = ok ? DateTime.MaxValue : DateTime.UtcNow.AddSeconds(60);
        return ok;
    }
    public async Task<bool> AllScaleReadyAsync() => await ScaleColsReadyAsync() && await CritScaleReadyAsync();

    // Cột điểm cộng (BONUS_MAX, BONUS_COURSES — note.txt 05/12/2026) đã thêm chưa — chưa thì trần mặc định, không khoá học nào
    private static volatile bool _bonusReady;
    private static DateTime _bonusProbeUtc = DateTime.MinValue;
    public async Task<bool> BonusColsReadyAsync()
    {
        if (_bonusReady) return true;
        if (DateTime.UtcNow < _bonusProbeUtc) return false;
        bool ok;
        try
        {
            ok = (await _db.ExecuteQueryAsync(@"
                SELECT COUNT(*) AS C FROM ALL_TAB_COLUMNS WHERE OWNER = 'HRMS' AND TABLE_NAME = 'HR_EVAL_RULESET' AND COLUMN_NAME = 'BONUS_COURSES'",
                r => Convert.ToInt32(r["C"]))).FirstOrDefault() > 0;
        }
        catch { ok = false; }
        _bonusReady = ok;
        _bonusProbeUtc = ok ? DateTime.MaxValue : DateTime.UtcNow.AddSeconds(60);
        return ok;
    }

    // CHECK mã chỉ số đã gồm OT_UNCONFIRMED chưa (DDL tạo constraint tên mới CHK_EVRI_ITEM2)
    private static volatile bool _otReady;
    private static DateTime _otProbeUtc = DateTime.MinValue;
    public async Task<bool> OtItemReadyAsync()
    {
        if (_otReady) return true;
        if (DateTime.UtcNow < _otProbeUtc) return false;
        bool ok;
        try
        {
            ok = (await _db.ExecuteQueryAsync(@"
                SELECT COUNT(*) AS C FROM ALL_CONSTRAINTS WHERE OWNER = 'HRMS' AND TABLE_NAME = 'HR_EVAL_RULE_ITEM' AND CONSTRAINT_NAME = 'CHK_EVRI_ITEM2'",
                r => Convert.ToInt32(r["C"]))).FirstOrDefault() > 0;
        }
        catch { ok = false; }
        _otReady = ok;
        _otProbeUtc = ok ? DateTime.MaxValue : DateTime.UtcNow.AddSeconds(60);
        return ok;
    }

    // "9:5,19:2.5" <-> danh sách khoá + điểm
    private static List<EvalBonusCourse> ParseBonusCourses(string? s) =>
        (s ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                 .Select(x => x.Split(':'))
                 .Where(p => p.Length == 2 && int.TryParse(p[0], out _) && decimal.TryParse(p[1], System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out _))
                 .Select(p => new EvalBonusCourse { COURSE_ID = int.Parse(p[0]), POINTS = decimal.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture) })
                 .ToList();
    private static string? JoinBonusCourses(List<EvalBonusCourse> l) =>
        l.Count == 0 ? null : string.Join(",", l.Select(c => $"{c.COURSE_ID}:{c.POINTS.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}"));

    // Khoá học để HR chọn cộng điểm (đang mở trước) + số lượt đã hoàn thành
    public async Task<List<object>> BonusCourseOptionsAsync()
    {
        return (await _db.ExecuteQueryAsync(@"
            SELECT C.ID, C.TITLE, C.IS_ACTIVE,
                   (SELECT COUNT(*) FROM HRMS.HR_TRAINING_CLASS CL, HRMS.HR_TRAINING_ENROLLMENT E
                     WHERE CL.COURSE_ID = C.ID AND E.CLASS_ID = CL.ID AND E.STATUS = 'COMPLETED') DONE_CNT
              FROM HRMS.HR_TRAINING_COURSE C ORDER BY C.IS_ACTIVE DESC, C.ID DESC",
            r => (object)new
            {
                ID = Convert.ToInt32(r["ID"]), TITLE = r["TITLE"].ToString(),
                IS_ACTIVE = Convert.ToInt32(r["IS_ACTIVE"]) == 1, DONE_CNT = Convert.ToInt32(r["DONE_CNT"])
            })).ToList();
    }

    // ── Đọc ─────────────────────────────────────────────────────────────────

    public async Task<EvalRuleset> GetCurrentAsync(string formType)
    {
        if (!await TablesReadyAsync()) return Defaults(formType);
        await EnsureSeedAsync(formType);
        var id = (await _db.ExecuteQueryAsync(
            "SELECT ID FROM HRMS.HR_EVAL_RULESET WHERE FORM_TYPE = :F AND IS_CURRENT = 'Y'",
            r => Convert.ToInt32(r["ID"]),
            new OracleParameter("F", formType))).FirstOrDefault();
        return id > 0 ? (await GetByIdAsync(id))! : Defaults(formType);
    }

    // Bộ quy tắc dùng để QUYẾT ĐỊNH kết quả 1 hồ sơ (user chốt 02/12/2026): ngưỡng điểm + tỉ trọng theo phiên bản
    // lúc tạo hồ sơ (điểm đã tính theo đó), còn CÁCH quyết định (bảng quyết định, lấy kết luận các cấp, không ai
    // chấm, tự chốt) luôn theo phiên bản HIỆN HÀNH -> HR đổi là áp ngay cho cả hồ sơ đang chờ chốt.
    public async Task<EvalRuleset?> GetForDecisionAsync(int caseRulesetId, string formType, EvalRuleset? current = null)
    {
        var rs = await GetByIdAsync(caseRulesetId);
        if (rs == null) return null;
        var cur = current ?? await GetCurrentAsync(formType);
        rs.DEC_MODE = cur.DEC_MODE; rs.MIX_HR_PCT = cur.MIX_HR_PCT; rs.DEC_PASS_NO = cur.DEC_PASS_NO; rs.DEC_FAIL_YES = cur.DEC_FAIL_YES;
        rs.MGR_AGG = cur.MGR_AGG; rs.NO_RESPONSE = cur.NO_RESPONSE; rs.AUTO_FINAL = cur.AUTO_FINAL;
        return rs;
    }

    public async Task<EvalRuleset?> GetByIdAsync(int id)
    {
        var head = (await _db.ExecuteQueryAsync(@"
            SELECT ID, FORM_TYPE, VERSION_NO, DAYS_BEFORE, DAYS_PER_LEVEL, PASS_WORKER, PASS_STAFF, PASS_MANAGER,
                   NEXT_TERM_1, NEXT_TERM_2, LONG_LEAVE_DAYS, LONG_LEAVE_WINDOW, PROB_DEFAULT_DAYS, STAFF_DEPTS,
                   NOTE, INST_ID, TO_CHAR(INST_DT, 'DD/MM/YYYY HH24:MI') INST_DT
              FROM HRMS.HR_EVAL_RULESET WHERE ID = :ID",
            r => new EvalRuleset
            {
                ID             = Convert.ToInt32(r["ID"]),
                FORM_TYPE      = r["FORM_TYPE"].ToString()!,
                VERSION_NO     = Convert.ToInt32(r["VERSION_NO"]),
                DAYS_BEFORE    = Convert.ToInt32(r["DAYS_BEFORE"]),
                DAYS_PER_LEVEL = Convert.ToInt32(r["DAYS_PER_LEVEL"]),
                PASS_WORKER    = Dec(r["PASS_WORKER"]),
                PASS_STAFF     = Dec(r["PASS_STAFF"]),
                // tái ký: phiên bản lưu trước 02/12/2026 chưa có ngưỡng này -> mặc định 80
                PASS_MANAGER   = Dec(r["PASS_MANAGER"]) ?? (r["FORM_TYPE"].ToString() == "RENEW" ? RenewAgreeDefault : null),
                NEXT_TERM_1       = Txt(r["NEXT_TERM_1"]),
                NEXT_TERM_2       = Txt(r["NEXT_TERM_2"]),
                LONG_LEAVE_DAYS   = Int(r["LONG_LEAVE_DAYS"]),
                LONG_LEAVE_WINDOW = Int(r["LONG_LEAVE_WINDOW"]),
                PROB_DEFAULT_DAYS = Int(r["PROB_DEFAULT_DAYS"]),
                STAFF_DEPTS       = Txt(r["STAFF_DEPTS"]),
                NOTE           = r["NOTE"] == DBNull.Value ? null : r["NOTE"].ToString(),
                INST_ID        = r["INST_ID"] == DBNull.Value ? null : r["INST_ID"].ToString(),
                INST_DT        = r["INST_DT"] == DBNull.Value ? null : r["INST_DT"].ToString()
            },
            new OracleParameter("ID", id))).FirstOrDefault();
        if (head == null) return null;
        // Cột chính sách trống (phiên bản tạo trước 01/12) -> giá trị mặc định = cách tính cũ
        var def = Defaults(head.FORM_TYPE);
        head.NEXT_TERM_1       ??= def.NEXT_TERM_1;
        head.NEXT_TERM_2       ??= def.NEXT_TERM_2;
        head.LONG_LEAVE_DAYS   ??= def.LONG_LEAVE_DAYS;
        head.LONG_LEAVE_WINDOW ??= def.LONG_LEAVE_WINDOW;
        head.PROB_DEFAULT_DAYS ??= def.PROB_DEFAULT_DAYS;
        head.STAFF_DEPTS       ??= def.STAFF_DEPTS;
        if (await DecisionColsReadyAsync())
        {
            var dec = (await _db.ExecuteQueryAsync(@"
                SELECT DEC_MODE, MIX_HR_PCT, DEC_PASS_NO, DEC_FAIL_YES, MGR_AGG, NO_RESPONSE, AUTO_FINAL FROM HRMS.HR_EVAL_RULESET WHERE ID = :ID",
                r => (Mode: Txt(r["DEC_MODE"]), Pct: Dec(r["MIX_HR_PCT"]), PassNo: Txt(r["DEC_PASS_NO"]), FailYes: Txt(r["DEC_FAIL_YES"]),
                      Agg: Txt(r["MGR_AGG"]), NoResp: Txt(r["NO_RESPONSE"]), Auto: Txt(r["AUTO_FINAL"])),
                new OracleParameter("ID", id))).First();
            head.DEC_MODE = dec.Mode; head.MIX_HR_PCT = dec.Pct; head.DEC_PASS_NO = dec.PassNo; head.DEC_FAIL_YES = dec.FailYes;
            head.MGR_AGG = dec.Agg; head.NO_RESPONSE = dec.NoResp; head.AUTO_FINAL = dec.Auto;
        }
        EmpEvalDecision.ApplyDefaults(head);

        head.BONUS_MAX = head.FORM_TYPE == "RENEW" ? BonusMaxDefault : null;
        if (head.FORM_TYPE == "RENEW" && await BonusColsReadyAsync())
        {
            var b = (await _db.ExecuteQueryAsync("SELECT BONUS_MAX, BONUS_COURSES FROM HRMS.HR_EVAL_RULESET WHERE ID = :ID",
                r => (Max: Dec(r["BONUS_MAX"]), Courses: Txt(r["BONUS_COURSES"])), new OracleParameter("ID", id))).First();
            head.BONUS_MAX = b.Max ?? BonusMaxDefault;
            head.BONUS_COURSES = ParseBonusCourses(b.Courses);
            if (head.BONUS_COURSES.Count > 0)
            {
                var titles = (await _db.ExecuteQueryAsync("SELECT ID, TITLE FROM HRMS.HR_TRAINING_COURSE",
                    r => (Id: Convert.ToInt32(r["ID"]), Title: r["TITLE"].ToString()))).ToDictionary(x => x.Id, x => x.Title);
                foreach (var c in head.BONUS_COURSES) c.TITLE = titles.GetValueOrDefault(c.COURSE_ID) ?? $"Khoá #{c.COURSE_ID} (đã xoá)";
            }
        }

        bool scaleReady = await ScaleColsReadyAsync(), critReady = await CritScaleReadyAsync();
        head.SCALE_TYPE = null;
        if (scaleReady)
        {
            var sc = (await _db.ExecuteQueryAsync("SELECT SCALE_TYPE, SCALE_PCTS FROM HRMS.HR_EVAL_RULESET WHERE ID = :ID",
                r => (T: Txt(r["SCALE_TYPE"]), P: Txt(r["SCALE_PCTS"])), new OracleParameter("ID", id))).First();
            head.SCALE_TYPE = ScaleLevels(sc.T) > 0 ? sc.T : null;   // chỉ bản lưu trong ngày 24/12 mới có (kiểu chung)
            head.SCALE_PCTS = sc.P;
        }

        head.ITEMS = await _db.ExecuteQueryAsync(@"
            SELECT ITEM_CD, IS_ACTIVE, SORT_ORDER, WINDOW_DAYS, P1, P2, P3, CODES
              FROM HRMS.HR_EVAL_RULE_ITEM WHERE RULESET_ID = :ID ORDER BY SORT_ORDER, ITEM_CD",
            r => new EvalRuleItem
            {
                ITEM_CD     = r["ITEM_CD"].ToString()!,
                IS_ACTIVE   = r["IS_ACTIVE"].ToString() == "Y",
                SORT_ORDER  = Convert.ToInt32(r["SORT_ORDER"]),
                WINDOW_DAYS = Convert.ToInt32(r["WINDOW_DAYS"]),
                P1 = Dec(r["P1"]), P2 = Dec(r["P2"]), P3 = Dec(r["P3"]), CODES = Txt(r["CODES"])
            },
            new OracleParameter("ID", id));
        // Chỉ số thêm sau (phiên bản cũ chưa có) -> hiện TẮT với thông số mặc định để HR bật rồi lưu phiên bản mới;
        // tắt nên hồ sơ của phiên bản cũ không bị tính thêm
        if (head.FORM_TYPE == "RENEW" && await OtItemReadyAsync() && head.ITEMS.All(i => i.ITEM_CD != OtItem))
        {
            var d = def.ITEMS.First(x => x.ITEM_CD == OtItem);
            head.ITEMS.Add(I(d.ITEM_CD, false, d.SORT_ORDER, d.WINDOW_DAYS, d.P1, d.P2, d.P3));
        }
        foreach (var it in head.ITEMS)
        {
            var d = def.ITEMS.FirstOrDefault(x => x.ITEM_CD == it.ITEM_CD);
            it.CODES ??= d?.CODES;
            if (it.ITEM_CD == "DISCIPLINE") it.P3 ??= d?.P3;
        }

        head.CRITERIA = await _db.ExecuteQueryAsync(@"
            SELECT SEQ, NAME_VI, NAME_EN, NAME_KO, SCORE_TYPE, WEIGHT
              FROM HRMS.HR_EVAL_CRITERIA WHERE RULESET_ID = :ID ORDER BY SEQ",
            r => new EvalCriterion
            {
                SEQ        = Convert.ToInt32(r["SEQ"]),
                NAME_VI    = r["NAME_VI"].ToString()!,
                NAME_EN    = r["NAME_EN"] == DBNull.Value ? null : r["NAME_EN"].ToString(),
                NAME_KO    = r["NAME_KO"] == DBNull.Value ? null : r["NAME_KO"].ToString(),
                SCORE_TYPE = r["SCORE_TYPE"].ToString()!,
                WEIGHT     = Dec(r["WEIGHT"]) ?? 0
            },
            new OracleParameter("ID", id));
        if (scaleReady && head.CRITERIA.Count > 0)
        {
            var anc = (await _db.ExecuteQueryAsync(
                $"SELECT SEQ, ANCHORS_VI, ANCHORS_EN, ANCHORS_KO{(critReady ? ", SCALE_TYPE" : ", NULL SCALE_TYPE")} FROM HRMS.HR_EVAL_CRITERIA WHERE RULESET_ID = :ID",
                r => (S: Convert.ToInt32(r["SEQ"]), Vi: Txt(r["ANCHORS_VI"]), En: Txt(r["ANCHORS_EN"]), Ko: Txt(r["ANCHORS_KO"]), T: Txt(r["SCALE_TYPE"])),
                new OracleParameter("ID", id))).ToDictionary(a => a.S);
            foreach (var c in head.CRITERIA)
                if (anc.TryGetValue(c.SEQ, out var a)) { c.ANCHORS_VI = a.Vi; c.ANCHORS_EN = a.En; c.ANCHORS_KO = a.Ko; c.SCALE_TYPE = a.T; }
        }
        // Luôn trả kiểu chấm đã quy đổi cho từng câu (câu cũ chưa có kiểu -> mặc định) + bảng % đủ L4/L5
        foreach (var c in head.CRITERIA) c.SCALE_TYPE = CritType(head, c);
        head.SCALE_PCTS = FormatPcts(new() { ["L4"] = PctsFor(head, "L4"), ["L5"] = PctsFor(head, "L5") });
        head.SCALE_TYPE = null;
        return head;
    }

    public async Task<List<object>> ListVersionsAsync(string formType)
    {
        if (!await TablesReadyAsync()) return new();
        return (await _db.ExecuteQueryAsync(@"
            SELECT ID, VERSION_NO, IS_CURRENT, NOTE, INST_ID, TO_CHAR(INST_DT, 'DD/MM/YYYY HH24:MI') INST_DT
              FROM HRMS.HR_EVAL_RULESET WHERE FORM_TYPE = :F ORDER BY VERSION_NO DESC",
            r => (object)new
            {
                ID         = Convert.ToInt32(r["ID"]),
                VERSION_NO = Convert.ToInt32(r["VERSION_NO"]),
                IS_CURRENT = r["IS_CURRENT"].ToString() == "Y",
                NOTE       = r["NOTE"] == DBNull.Value ? null : r["NOTE"].ToString(),
                INST_ID    = r["INST_ID"] == DBNull.Value ? null : r["INST_ID"].ToString(),
                INST_DT    = r["INST_DT"] == DBNull.Value ? null : r["INST_DT"].ToString()
            },
            new OracleParameter("F", formType))).ToList();
    }

    // ── Ghi ─────────────────────────────────────────────────────────────────

    // Chưa có phiên bản nào -> tạo phiên bản 1 từ Defaults (chữ Việt/Hàn qua tham số NVarchar2)
    private async Task EnsureSeedAsync(string formType)
    {
        var n = (await _db.ExecuteQueryAsync(
            "SELECT COUNT(*) C FROM HRMS.HR_EVAL_RULESET WHERE FORM_TYPE = :F",
            r => Convert.ToInt32(r["C"]), new OracleParameter("F", formType))).FirstOrDefault();
        if (n > 0) return;
        try { await SaveNewVersionAsync(Defaults(formType), "SEED"); }
        catch (OracleException ex) when (ex.Number == 1) { /* 2 request cùng seed — bản kia đã tạo */ }
    }

    public static string? Validate(EvalRuleset r)
    {
        if (!FormTypes.Contains(r.FORM_TYPE)) return "Loại đánh giá không hợp lệ";
        if (r.DAYS_BEFORE < 1 || r.DAYS_BEFORE > 120) return "Số ngày tạo danh sách trước khi hết hạn phải từ 1 đến 120";
        if (r.DAYS_PER_LEVEL < 1 || r.DAYS_PER_LEVEL > 30) return "Số ngày mỗi cấp phải từ 1 đến 30";
        if (r.CRITERIA.Count == 0) return "Cần ít nhất 1 tiêu chí cho quản lý";
        if (r.CRITERIA.Any(c => string.IsNullOrWhiteSpace(c.NAME_VI))) return "Tiêu chí phải có tên tiếng Việt";
        if (r.CRITERIA.Any(c => (c.NAME_VI?.Length ?? 0) > 300 || (c.NAME_EN?.Length ?? 0) > 300 || (c.NAME_KO?.Length ?? 0) > 300))
            return "Tên tiêu chí tối đa 300 ký tự";

        var scaleErr = ValidateScales(r);
        if (scaleErr != null) return scaleErr;

        if (r.NEXT_TERM_1 is not null && !TermCodes.Contains(r.NEXT_TERM_1)) return "Loại HĐ tiếp theo không hợp lệ";
        if (r.NEXT_TERM_2 is not null && !TermCodes.Contains(r.NEXT_TERM_2)) return "Loại HĐ tiếp theo không hợp lệ";
        if (r.LONG_LEAVE_WINDOW is < 1 or > 365) return "Cờ nghỉ dài: số ngày xét phải từ 1 đến 365";
        if (r.LONG_LEAVE_DAYS is < 1 || r.LONG_LEAVE_DAYS > (r.LONG_LEAVE_WINDOW ?? 365)) return "Cờ nghỉ dài: số ngày nghỉ phải từ 1 đến số ngày xét";
        var depts = SplitCodes(r.STAFF_DEPTS);
        if (depts.Count == 0) return "Nhập ít nhất 1 phòng văn phòng (vd A01001)";
        if (depts.Count > 20 || depts.Any(d => !System.Text.RegularExpressions.Regex.IsMatch(d, "^[A-Z0-9]{1,10}$")))
            return "Mã phòng không hợp lệ (chỉ chữ / số, tối đa 20 phòng)";
        if ((r.STAFF_DEPTS?.Length ?? 0) > 200) return "Danh sách phòng quá dài";

        if (r.FORM_TYPE == "RENEW")
        {
            if (r.PASS_WORKER is null or < 0 or > 100 || r.PASS_STAFF is null or < 0 or > 100)
                return "Ngưỡng điểm công nhân / nhân viên phải từ 0 đến 100";
            if (r.PASS_MANAGER is null or < 0 or > 100) return "Điểm tối thiểu để quản lý được đồng ý tái ký phải từ 0 đến 100";
            if (r.CRITERIA.Any(c => c.WEIGHT < 0)) return "Tỉ trọng tiêu chí không được âm";

            // HR 02/12: tỉ trọng đặt tự do, chỉ cần tổng không vượt 100 và ngưỡng Đồng ý không cao hơn tổng (không ai đạt nổi)
            decimal sumW = r.CRITERIA.Sum(c => c.WEIGHT);
            if (sumW <= 0 || sumW > 100) return $"Tổng tỉ trọng các tiêu chí tái ký phải lớn hơn 0 và không vượt quá 100 (hiện {sumW:0.##})";
            if (r.PASS_MANAGER > sumW) return $"Điểm tối thiểu để đồng ý tái ký ({r.PASS_MANAGER:0.##}) cao hơn tổng tỉ trọng ({sumW:0.##}) — không ai đạt được";
            if (!r.ITEMS.Any(i => i.IS_ACTIVE)) return "Cần bật ít nhất 1 chỉ số nhân sự";
            foreach (var i in r.ITEMS)
            {
                if (!ItemCodes.Contains(i.ITEM_CD)) return $"Chỉ số không hợp lệ: {i.ITEM_CD}";
                if (i.WINDOW_DAYS < 1 || i.WINDOW_DAYS > 3650) return $"{ItemName(i.ITEM_CD)}: số ngày lấy dữ liệu phải từ 1 đến 3650";
                if (i.P1 < 0 || i.P2 < 0 || i.P3 < 0) return $"{ItemName(i.ITEM_CD)}: thông số không được âm";
                if (i.ITEM_CD == "ATTENDANCE" && i.IS_ACTIVE && (i.P1 ?? 0) <= 0) return "Tỷ lệ chuyên cần: số ngày công chuẩn phải > 0";
                if ((i.CODES?.Length ?? 0) > 200) return $"{ItemName(i.ITEM_CD)}: danh sách mã quá dài";
                if (SplitCodes(i.CODES).Any(c => !System.Text.RegularExpressions.Regex.IsMatch(c, "^[A-Z0-9.%_]{1,30}$")))
                    return $"{ItemName(i.ITEM_CD)}: mã chỉ gồm chữ, số, dấu chấm và % (cách nhau dấu phẩy)";
                if (i.ITEM_CD == "ATTENDANCE" && i.IS_ACTIVE && SplitCodes(i.CODES).Count == 0) return "Tỷ lệ chuyên cần: nhập ít nhất 1 mã nghỉ (vd CP,KP)";
                if (i.ITEM_CD == "DISCIPLINE" && i.IS_ACTIVE && (i.P3 ?? 0) <= 0) return "Vi phạm kỷ luật: số tháng tính KL nặng phải > 0";
            }
            if (r.ITEMS.Select(i => i.ITEM_CD).Distinct().Count() != r.ITEMS.Count) return "Chỉ số bị lặp";
            r.BONUS_MAX ??= BonusMaxDefault;
            if (r.BONUS_MAX is < 0 or > 100) return "Điểm cộng tối đa phải từ 0 đến 100";
            if (r.BONUS_COURSES.Count > 50) return "Tối đa 50 khoá học được cộng điểm";
            if (r.BONUS_COURSES.Any(c => c.COURSE_ID <= 0)) return "Chọn khoá học cho mỗi dòng điểm cộng";
            if (r.BONUS_COURSES.Any(c => c.POINTS is <= 0 or > 100)) return "Điểm cộng mỗi khoá phải lớn hơn 0 và không quá 100";
            if (r.BONUS_COURSES.Select(c => c.COURSE_ID).Distinct().Count() != r.BONUS_COURSES.Count) return "Khoá học được cộng điểm bị lặp";
        }
        else
        {
            if (r.PASS_MANAGER is null or < 0 or > 100) return "Ngưỡng điểm thử việc phải từ 0 đến 100";
            if (r.PROB_DEFAULT_DAYS is < 1 or > 365) return "Số ngày thử việc mặc định phải từ 1 đến 365";
            if (r.CRITERIA.Any(c => c.WEIGHT <= 0)) return "Tỉ trọng mỗi tiêu chí thử việc phải lớn hơn 0";   // trước 24/12/2026 nhận cả số âm miễn tổng = 100
            if (r.CRITERIA.Sum(c => c.WEIGHT) != 100) return $"Tổng tỉ trọng các tiêu chí thử việc phải bằng 100 (hiện {r.CRITERIA.Sum(c => c.WEIGHT)})";
        }
        var decErr = EmpEvalDecision.Validate(r);   // kiểm giá trị gốc trước, rồi mới điền mặc định cho ô trống
        if (decErr != null) return decErr;
        EmpEvalDecision.ApplyDefaults(r);
        return null;
    }

    // Kiểu chấm từng câu + % mỗi mức (chỉ kiểm thang đang có câu dùng) + mô tả mức; chuẩn hoá luôn giá trị để lưu
    private static string? ValidateScales(EvalRuleset r)
    {
        r.SCALE_TYPE = null;
        var given = ParsePctsMap(r.SCALE_PCTS);
        var used = new Dictionary<string, List<decimal>>();
        foreach (var c in r.CRITERIA)
        {
            c.SCALE_TYPE = string.IsNullOrWhiteSpace(c.SCALE_TYPE) ? DefaultCritType(r.FORM_TYPE) : c.SCALE_TYPE.Trim().ToUpperInvariant();
            if (!CritTypes.Contains(c.SCALE_TYPE)) return $"Tiêu chí {c.SEQ}: kiểu chấm không hợp lệ";
            int n = ScaleLevels(c.SCALE_TYPE);
            if (n == 0) { c.ANCHORS_VI = c.ANCHORS_EN = c.ANCHORS_KO = null; continue; }
            if (!used.ContainsKey(c.SCALE_TYPE))
            {
                var pc = given.GetValueOrDefault(c.SCALE_TYPE) ?? PctDefaults[c.SCALE_TYPE].ToList();
                string nm = n + " mức";
                if (pc.Count != n) return $"Thang {nm}: nhập % điểm cho đủ {n} mức";
                if (pc.Any(d => d < 0 || d > 100)) return $"Thang {nm}: % điểm mỗi mức phải từ 0 đến 100";
                for (int k = 1; k < pc.Count; k++) if (pc[k] <= pc[k - 1]) return $"Thang {nm}: % điểm phải tăng dần (mức sau cao hơn mức trước)";
                if (pc[^1] != 100) return $"Thang {nm}: mức cao nhất phải được 100%";
                used[c.SCALE_TYPE] = pc;
            }
            c.ANCHORS_VI = NormAnchors(c.ANCHORS_VI); c.ANCHORS_EN = NormAnchors(c.ANCHORS_EN); c.ANCHORS_KO = NormAnchors(c.ANCHORS_KO);
            foreach (var a in new[] { c.ANCHORS_VI, c.ANCHORS_EN, c.ANCHORS_KO })
            {
                if ((a?.Length ?? 0) > 1000) return $"Tiêu chí {c.SEQ}: mô tả các mức tối đa 1000 ký tự";
                if (a != null && a.Split('\n').Length > n) return $"Tiêu chí {c.SEQ}: mô tả nhiều hơn {n} mức (mỗi dòng 1 mức)";
            }
        }
        r.SCALE_PCTS = used.Count == 0 ? null : FormatPcts(used);
        return null;
    }

    // Lưu = phiên bản mới, tắt phiên bản cũ — cùng 1 transaction
    public async Task<int> SaveNewVersionAsync(EvalRuleset r, string actor)
    {
        var err = Validate(r);
        if (err != null) throw new InvalidOperationException(err);
        bool decReady = await DecisionColsReadyAsync();
        if (!decReady && !EmpEvalDecision.IsDefault(r))
            throw new InvalidOperationException("Chưa thêm cột cài đặt quyết định trên DB (Scripts/alter_emp_eval_decision.sql) — để mặc định hoặc nhờ IT chạy script");
        bool bonusReady = await BonusColsReadyAsync();
        bool scaleReady = await ScaleColsReadyAsync(), critReady = await CritScaleReadyAsync();
        if (!(scaleReady && critReady) && r.CRITERIA.Any(c => c.SCALE_TYPE != DefaultCritType(r.FORM_TYPE)))
            throw new InvalidOperationException("Chưa thêm cột kiểu chấm theo câu trên DB (note.txt 24/12/2026) — để kiểu mặc định hoặc nhờ IT chạy ALTER");
        if (!await OtItemReadyAsync())
        {
            if (r.ITEMS.Any(i => i.ITEM_CD == OtItem && i.IS_ACTIVE))
                throw new InvalidOperationException("Chưa cập nhật DB cho mục \"Quên xác nhận tăng ca\" — tắt mục này hoặc nhờ IT chạy script (note.txt 05/12/2026)");
            r.ITEMS = r.ITEMS.Where(i => i.ITEM_CD != OtItem).ToList();   // CHECK cũ không nhận mã mới
        }
        if (r.FORM_TYPE != "RENEW") { r.BONUS_MAX = null; r.BONUS_COURSES = new(); }
        else if (!bonusReady && (r.BONUS_COURSES.Count > 0 || r.BONUS_MAX != BonusMaxDefault))
            throw new InvalidOperationException("Chưa thêm cột điểm cộng trên DB — để mặc định hoặc nhờ IT chạy ALTER (note.txt 05/12/2026)");

        await using var tx = await _db.BeginTransactionAsync();
        // Khoá các phiên bản của loại này -> 2 HR lưu cùng lúc không ra 2 bản "hiện hành"
        var maxVer = (await _db.ExecuteQueryAsync(tx,
            "SELECT VERSION_NO FROM HRMS.HR_EVAL_RULESET WHERE FORM_TYPE = :F FOR UPDATE",
            rd => Convert.ToInt32(rd["VERSION_NO"]), new OracleParameter("F", r.FORM_TYPE))).DefaultIfEmpty(0).Max();

        await _db.ExecuteNonQueryAsync(tx,
            "UPDATE HRMS.HR_EVAL_RULESET SET IS_CURRENT = 'N' WHERE FORM_TYPE = :F AND IS_CURRENT = 'Y'",
            new OracleParameter("F", r.FORM_TYPE));

        var outId = new OracleParameter("OUT_ID", OracleDbType.Decimal, ParameterDirection.Output);
        await _db.ExecuteNonQueryAsync(tx, @"
            INSERT INTO HRMS.HR_EVAL_RULESET
                (FORM_TYPE, VERSION_NO, IS_CURRENT, DAYS_BEFORE, DAYS_PER_LEVEL, PASS_WORKER, PASS_STAFF, PASS_MANAGER,
                 NEXT_TERM_1, NEXT_TERM_2, LONG_LEAVE_DAYS, LONG_LEAVE_WINDOW, PROB_DEFAULT_DAYS, STAFF_DEPTS, NOTE, INST_ID)
            VALUES (:F, :VER, 'Y', :DB, :DPL, :PW, :PS, :PM, :NT1, :NT2, :LLD, :LLW, :PDD, :SDP, :NOTE, :ACTOR)
            RETURNING ID INTO :OUT_ID",
            new OracleParameter("F",     r.FORM_TYPE),
            new OracleParameter("VER",   maxVer + 1),
            new OracleParameter("DB",    r.DAYS_BEFORE),
            new OracleParameter("DPL",   r.DAYS_PER_LEVEL),
            new OracleParameter("PW",    OracleDbType.Decimal) { Value = (object?)r.PASS_WORKER ?? DBNull.Value },
            new OracleParameter("PS",    OracleDbType.Decimal) { Value = (object?)r.PASS_STAFF ?? DBNull.Value },
            new OracleParameter("PM",    OracleDbType.Decimal) { Value = (object?)r.PASS_MANAGER ?? DBNull.Value },
            new OracleParameter("NT1",   (object?)r.NEXT_TERM_1 ?? DBNull.Value),
            new OracleParameter("NT2",   (object?)r.NEXT_TERM_2 ?? DBNull.Value),
            new OracleParameter("LLD",   (object?)r.LONG_LEAVE_DAYS ?? DBNull.Value),
            new OracleParameter("LLW",   (object?)r.LONG_LEAVE_WINDOW ?? DBNull.Value),
            new OracleParameter("PDD",   (object?)r.PROB_DEFAULT_DAYS ?? DBNull.Value),
            new OracleParameter("SDP",   string.Join(",", SplitCodes(r.STAFF_DEPTS))),
            new OracleParameter("NOTE",  OracleDbType.NVarchar2) { Value = string.IsNullOrWhiteSpace(r.NOTE) ? DBNull.Value : (r.NOTE.Length > 500 ? r.NOTE[..500] : r.NOTE) },
            new OracleParameter("ACTOR", actor),
            outId);
        int id = outId.Value is OracleDecimal od && !od.IsNull ? (int)od.Value : 0;
        if (decReady)
            await _db.ExecuteNonQueryAsync(tx, @"
                UPDATE HRMS.HR_EVAL_RULESET SET DEC_MODE = :M, MIX_HR_PCT = :P, DEC_PASS_NO = :PN, DEC_FAIL_YES = :FY,
                       MGR_AGG = :AG, NO_RESPONSE = :NR, AUTO_FINAL = :AF WHERE ID = :ID",
                new OracleParameter("M", r.DEC_MODE), new OracleParameter("P", OracleDbType.Decimal) { Value = (object?)r.MIX_HR_PCT ?? DBNull.Value },
                new OracleParameter("PN", r.DEC_PASS_NO), new OracleParameter("FY", r.DEC_FAIL_YES),
                new OracleParameter("AG", r.MGR_AGG), new OracleParameter("NR", r.NO_RESPONSE),
                new OracleParameter("AF", r.AUTO_FINAL == "Y" ? "Y" : "N"), new OracleParameter("ID", id));
        if (bonusReady && r.FORM_TYPE == "RENEW")
            await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_EVAL_RULESET SET BONUS_MAX = :M, BONUS_COURSES = :C WHERE ID = :ID",
                new OracleParameter("M", OracleDbType.Decimal) { Value = r.BONUS_MAX ?? BonusMaxDefault },
                new OracleParameter("C", (object?)JoinBonusCourses(r.BONUS_COURSES) ?? DBNull.Value), new OracleParameter("ID", id));

        if (scaleReady)
            await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_EVAL_RULESET SET SCALE_TYPE = NULL, SCALE_PCTS = :P WHERE ID = :ID",
                new OracleParameter("P", (object?)r.SCALE_PCTS ?? DBNull.Value), new OracleParameter("ID", id));

        foreach (var i in r.ITEMS)
            await _db.ExecuteNonQueryAsync(tx, @"
                INSERT INTO HRMS.HR_EVAL_RULE_ITEM (RULESET_ID, ITEM_CD, IS_ACTIVE, SORT_ORDER, WINDOW_DAYS, P1, P2, P3, CODES)
                VALUES (:RID, :CD, :ACT, :SO, :WIN, :P1, :P2, :P3, :CODES)",
                new OracleParameter("RID", id),
                new OracleParameter("CD",  i.ITEM_CD),
                new OracleParameter("ACT", i.IS_ACTIVE ? "Y" : "N"),
                new OracleParameter("SO",  i.SORT_ORDER),
                new OracleParameter("WIN", i.WINDOW_DAYS),
                new OracleParameter("P1",  OracleDbType.Decimal) { Value = (object?)i.P1 ?? DBNull.Value },
                new OracleParameter("P2",  OracleDbType.Decimal) { Value = (object?)i.P2 ?? DBNull.Value },
                new OracleParameter("P3",  OracleDbType.Decimal) { Value = (object?)i.P3 ?? DBNull.Value },
                new OracleParameter("CODES", SplitCodes(i.CODES) is { Count: > 0 } cl ? string.Join(",", cl) : DBNull.Value));

        int seq = 0;
        foreach (var c in r.CRITERIA.OrderBy(c => c.SEQ))
            await _db.ExecuteNonQueryAsync(tx, @"
                INSERT INTO HRMS.HR_EVAL_CRITERIA (RULESET_ID, SEQ, NAME_VI, NAME_EN, NAME_KO, SCORE_TYPE, WEIGHT)
                VALUES (:RID, :SEQ, :VI, :EN, :KO, :TYPE, :W)",
                new OracleParameter("RID",  id),
                new OracleParameter("SEQ",  ++seq),
                new OracleParameter("VI",   OracleDbType.NVarchar2) { Value = c.NAME_VI.Trim() },
                new OracleParameter("EN",   OracleDbType.NVarchar2) { Value = string.IsNullOrWhiteSpace(c.NAME_EN) ? DBNull.Value : c.NAME_EN.Trim() },
                new OracleParameter("KO",   OracleDbType.NVarchar2) { Value = string.IsNullOrWhiteSpace(c.NAME_KO) ? DBNull.Value : c.NAME_KO.Trim() },
                new OracleParameter("TYPE", r.FORM_TYPE == "PROBATION" ? "POINT" : "YESNO"),
                new OracleParameter("W",    OracleDbType.Decimal) { Value = c.WEIGHT });

        // Kiểu chấm + mô tả từng mức của từng câu (SEQ đã đánh lại 1..n theo thứ tự ở vòng trên)
        if (scaleReady && critReady)
        {
            int s2 = 0;
            static object A(string? v) => (object?)NormAnchors(v) ?? DBNull.Value;
            foreach (var c in r.CRITERIA.OrderBy(c => c.SEQ))
                await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_EVAL_CRITERIA SET SCALE_TYPE = :T, ANCHORS_VI = :VI, ANCHORS_EN = :EN, ANCHORS_KO = :KO WHERE RULESET_ID = :RID AND SEQ = :SEQ",
                    new OracleParameter("T", c.SCALE_TYPE ?? DefaultCritType(r.FORM_TYPE)),
                    new OracleParameter("VI", OracleDbType.NVarchar2) { Value = A(c.ANCHORS_VI) },
                    new OracleParameter("EN", OracleDbType.NVarchar2) { Value = A(c.ANCHORS_EN) },
                    new OracleParameter("KO", OracleDbType.NVarchar2) { Value = A(c.ANCHORS_KO) },
                    new OracleParameter("RID", id), new OracleParameter("SEQ", ++s2));
        }

        await tx.CommitAsync();
        return id;
    }

    private static decimal? Dec(object v) => v == DBNull.Value ? null : Convert.ToDecimal(v);
    private static int? Int(object v) => v == DBNull.Value ? null : Convert.ToInt32(v);
    private static string? Txt(object v) => v == DBNull.Value || string.IsNullOrWhiteSpace(v.ToString()) ? null : v.ToString()!.Trim();
}
