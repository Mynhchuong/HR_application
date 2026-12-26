using System.Data;
using HR_api.Data;
using HR_api.Helpers;
using HR_api.Models.EmpEval;
using HR_api.Models.Notification;
using Oracle.ManagedDataAccess.Client;
using Oracle.ManagedDataAccess.Types;

namespace HR_api.Services;

// Hồ sơ đánh giá tái ký HĐ / thử việc — bước 2 (DANH_GIA_NV_PHAN_TICH.txt mục 6–7, Scripts/create_emp_eval_cases.sql):
//   Generate      : tạo hồ sơ LISTED cho HĐ có thời hạn (EAM900 'T') / thử việc A01001 sắp hết trong N ngày
//   SendAsync     : HR chọn + gửi -> chép người chấm từ HR_EVAL_ASSIGN (cấp trống bỏ qua) -> cấp đầu ACTIVE
//   EscalateAsync : cấp quá hạn -> TIMEOUT, cấp kế ACTIVE + ghi chú "Cấp dưới chưa đánh giá"; hết cấp -> WAITING_HR
//   CancelResigned: NV nghỉ việc -> hồ sơ CANCELLED (danh sách không gồm người đã nghỉ)
// Thông báo đánh giá chỉ gửi QUẢN LÝ; ngoài Production chỉ gửi cho EmpEval:NotifyTestEmpCds.
// Từ 10/12/2026 NV được đánh giá nhận thông báo XÁC NHẬN TÁI KÝ (EmpEvalWorkerConfirmService) — vẫn KHÔNG bao giờ
// nhận điểm / kết luận quản lý / kết quả HR chốt.
public class EmpEvalCaseService
{
    public static readonly string[] LevelOrder = { "TEAMLEAD", "SUP", "DEPUTY", "MANAGER", "EXPAT" };

    private readonly OracleService _db;
    private readonly EmpEvalRuleService _rules;
    private readonly EmpEvalScoreService _score;
    private readonly NotificationHelper _noti;
    private readonly IWebHostEnvironment _env;
    private readonly IConfiguration _config;

    public EmpEvalCaseService(OracleService db, EmpEvalRuleService rules, EmpEvalScoreService score,
                              NotificationHelper noti, IWebHostEnvironment env, IConfiguration config)
    {
        _db = db; _rules = rules; _score = score; _noti = noti; _env = env; _config = config;
    }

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
                   AND TABLE_NAME IN ('HR_EVAL_CASE','HR_EVAL_CASE_LEVEL','HR_EVAL_CASE_ANSWER','HR_EVAL_CASE_TASK',
                                      'HR_EVAL_CASE_ITEM','HR_EVAL_CASE_DAY','HR_EVAL_CASE_LOG','HR_EVAL_ASSIGN')",
                r => Convert.ToInt32(r["C"]))).FirstOrDefault();
            ok = n == 8 && await _rules.TablesReadyAsync();
        }
        catch { ok = false; }
        _ready = ok;
        _nextProbeUtc = ok ? DateTime.MaxValue : DateTime.UtcNow.AddSeconds(60);
        return ok;
    }

    // ════════════════════════════════════════════════════════════════════
    //  TẠO DANH SÁCH
    // ════════════════════════════════════════════════════════════════════

    // month (yyyyMM, tuỳ chọn): HR chọn tháng ở trang Hồ sơ -> quét HĐ / thử việc hết hạn từ NGÀY 1 tới HẾT tháng đó
    // (05/12/2026 "chọn filter tự quét, bỏ nút quét"; 11/12/2026 từ ngày 1, không phải từ hôm nay). Chọn được tháng đã qua
    // (tối đa MonthBackMax tháng trước). Không truyền = job 10 phút: từ hôm nay tới + DAYS_BEFORE ngày, thử việc quét bù
    // ProbLookbackDays ngày qua. Ngày hết ĐÃ QUA: tái ký vẫn cần "chưa có HĐ mới nối tiếp"; thử việc cần "chưa có HĐ nào
    // từ ngày vào làm" (đã ký HĐ = đã xong thử việc). Điểm nhân sự tính lúc tạo; HR bấm Gửi sẽ tính lại (SendAsync).
    private const int ProbLookbackDays = 45;
    private const int MonthBackMax = 2;

    public async Task<(int renew, int probation)> GenerateAsync(string? month = null)
    {
        var renewRules = await _rules.GetCurrentAsync("RENEW");
        var probRules  = await _rules.GetCurrentAsync("PROBATION");
        if (renewRules.ID == 0 || probRules.ID == 0) return (0, 0);   // chưa có phiên bản quy tắc trên DB

        DateTime today = DateTime.Today;
        DateTime renewFrom = today, renewTo = today.AddDays(renewRules.DAYS_BEFORE + 1);
        DateTime probFrom  = today.AddDays(-ProbLookbackDays), probTo = today.AddDays(probRules.DAYS_BEFORE + 1);
        if (!string.IsNullOrEmpty(month))
        {
            if (!DateTime.TryParseExact(month, "yyyyMM", null, System.Globalization.DateTimeStyles.None, out var m1)) return (0, 0);
            var mEnd = m1.AddMonths(1);                       // loại trừ
            if (m1 < new DateTime(today.Year, today.Month, 1).AddMonths(-MonthBackMax)) return (0, 0);   // quá xa
            renewFrom = probFrom = m1;
            renewTo = probTo = mEnd;
        }

        // HĐ có thời hạn sắp hết, NV đang làm, chưa có HĐ mới nối tiếp, chưa có hồ sơ
        var renew = await _db.ExecuteQueryAsync(@"
            SELECT C.EMPCD, C.ST_DATE, C.ED_DATE, E.DEPTCD, E.LINECD, E.WORKCD,
                   (SELECT COUNT(*) FROM HRMS.EAM900 X
                     WHERE X.EMPCD = C.EMPCD AND X.DEFINITE = 'T' AND X.ST_DATE <= C.ST_DATE) SEQ_NO
              FROM HRMS.EAM900 C
              JOIN HRMS.ECM100 E ON E.EMPCD = C.EMPCD AND E.JEAJIKGB = 'Y'
             WHERE C.DEFINITE = 'T'
               AND C.ED_DATE >= :D_FROM AND C.ED_DATE < :D_TO
               AND NOT EXISTS (SELECT 1 FROM HRMS.EAM900 N
                                WHERE N.EMPCD = C.EMPCD AND N.DEFINITE IN ('T','F') AND N.ST_DATE > C.ST_DATE)
               AND NOT EXISTS (SELECT 1 FROM HRMS.HR_EVAL_CASE K
                                WHERE K.EMPCD = C.EMPCD AND K.FORM_TYPE = 'RENEW' AND K.END_DATE = C.ED_DATE)",
            r => new
            {
                Emp = r["EMPCD"].ToString()!, St = (DateTime)r["ST_DATE"], Ed = (DateTime)r["ED_DATE"],
                Dept = Str(r["DEPTCD"]), Line = Str(r["LINECD"]), Work = Str(r["WORKCD"]),
                Seq = Convert.ToInt32(r["SEQ_NO"])
            },
            new OracleParameter("D_FROM", OracleDbType.Date) { Value = renewFrom },
            new OracleParameter("D_TO", OracleDbType.Date) { Value = renewTo });

        int nRenew = 0;
        foreach (var c in renew)
        {
            // Chuỗi HĐ do HR đặt (mặc định: thử việc -> 1 năm -> 3 năm -> không thời hạn, HR 01/12):
            // sau HĐ có thời hạn lần 1 -> NEXT_TERM_1; từ lần 2 -> NEXT_TERM_2
            string next = (c.Seq <= 1 ? renewRules.NEXT_TERM_1 : renewRules.NEXT_TERM_2) ?? "KXD";
            var id = await InsertCaseAsync("RENEW", c.Emp, c.Dept, c.Line, c.Work, c.St, c.Ed, c.Seq, next, renewRules);
            if (id == 0) continue;
            nRenew++;
            // Lỗi tính điểm 1 NV không được chặn cả lượt tạo — hồ sơ vẫn có, HR bấm "Tính lại" sau
            try
            {
                var s = await _score.ComputeAsync(renewRules, c.Emp, c.Ed, "RULE", c.St);
                await SaveScoreAsync(id, s);
            }
            catch (Exception ex)
            {
                await LogAsync(null, id, "RECALC", null, "Lỗi tính điểm nhân sự lúc tạo: " + ex.Message, "SYSTEM");
            }
        }

        // Thử việc: chỉ các phòng HR đặt (mặc định A01001); ngày hết = END_PROBATION (YYYYMMDD).
        // HR chốt 10/12/2026: END_PROBATION TRỐNG = KHÔNG thử việc (người cũ quay lại ký HĐ luôn) -> không tạo phiếu.
        // Trước đây trống thì tự lấy ngày vào + PROB_DEFAULT_DAYS (59) nên tạo nhầm phiếu thử việc cho họ.
        var probDepts = EmpEvalRuleService.SplitCodes(probRules.STAFF_DEPTS);
        if (probDepts.Count == 0) return (nRenew, 0);
        var probPs = probDepts.Select((d, i) => new OracleParameter($"SD{i}", d)).ToList();
        probPs.Add(new OracleParameter("D_FROM", OracleDbType.Date) { Value = probFrom });
        probPs.Add(new OracleParameter("D_TO", OracleDbType.Date) { Value = probTo });
        // Hết thử việc đã qua (HR 11/12/2026: NV 26100201 hết 30/11 bị sót vì lượt tạo đầu chạy 01/12):
        // chỉ tạo khi CHƯA có HĐ nào từ ngày vào làm (EAM900) = còn chờ đánh giá.
        probPs.Add(new OracleParameter("D_TODAY", OracleDbType.Date) { Value = today });
        var prob = await _db.ExecuteQueryAsync($@"
            SELECT P.EMPCD, P.DEPTCD, P.LINECD, P.WORKCD, P.END_DT FROM (
                SELECT E.EMPCD, E.DEPTCD, E.LINECD, E.WORKCD,
                       TO_DATE(TRIM(E.END_PROBATION), 'YYYYMMDD') END_DT,  -- ERP có dòng toàn dấu cách -> TRIM
                       CASE WHEN REGEXP_LIKE(TRIM(E.IGENTDAT), '^[0-9]{{8}}$') THEN TO_DATE(TRIM(E.IGENTDAT), 'YYYYMMDD') END IN_DT
                  FROM HRMS.ECM100 E
                 WHERE E.JEAJIKGB = 'Y' AND E.DEPTCD IN ({string.Join(",", probDepts.Select((_, i) => ":SD" + i))})
                   AND REGEXP_LIKE(TRIM(E.END_PROBATION), '^[0-9]{{8}}$')     -- trống / sai định dạng = không thử việc
            ) P
             WHERE P.END_DT >= :D_FROM AND P.END_DT < :D_TO
               AND (P.END_DT >= :D_TODAY
                    OR NOT EXISTS (SELECT 1 FROM HRMS.EAM900 C
                                    WHERE C.EMPCD = P.EMPCD AND C.ST_DATE >= NVL(P.IN_DT, P.END_DT)))
               AND NOT EXISTS (SELECT 1 FROM HRMS.HR_EVAL_CASE K
                                WHERE K.EMPCD = P.EMPCD AND K.FORM_TYPE = 'PROBATION' AND K.END_DATE = P.END_DT)",
            r => new { Emp = r["EMPCD"].ToString()!, Dept = Str(r["DEPTCD"]), Line = Str(r["LINECD"]), Work = Str(r["WORKCD"]), Ed = (DateTime)r["END_DT"] },
            probPs.ToArray());

        int nProb = 0;
        foreach (var p in prob)
            if (await InsertCaseAsync("PROBATION", p.Emp, p.Dept, p.Line, p.Work, null, p.Ed, null, probRules.NEXT_TERM_1 ?? "1Y", probRules) > 0) nProb++;

        return (nRenew, nProb);
    }

    private async Task<int> InsertCaseAsync(string form, string emp, string? dept, string? line, string? work,
                                            DateTime? st, DateTime end, int? seq, string next, EvalRuleset rules)
    {
        // Cờ nghỉ dài: đang thai sản, hoặc nghỉ >= N trong M ngày gần nhất (HR đặt, mặc định 10 / 14) -> HR thấy cờ, vẫn đánh giá bình thường
        var longLeave = (await _db.ExecuteQueryAsync(@"
            SELECT CASE WHEN EXISTS (SELECT 1 FROM HRMS.MATERNITY_LIST M
                                      WHERE M.EMPCD = :E AND TRUNC(SYSDATE) BETWEEN M.LEAVE_DAT AND M.RETURN_DAT - 1)
                          OR (SELECT COUNT(DISTINCT TRUNC(L.FR_DAT)) FROM HRMS.EFM410 L
                               WHERE L.EMPCD = :E AND L.FR_DAT >= TRUNC(SYSDATE) - :LLW AND L.FR_DAT < TRUNC(SYSDATE)) >= :LLD
                        THEN 'Y' ELSE 'N' END F
              FROM DUAL",
            r => r["F"].ToString()!, new OracleParameter("E", emp),
            new OracleParameter("LLW", rules.LONG_LEAVE_WINDOW ?? 14), new OracleParameter("LLD", rules.LONG_LEAVE_DAYS ?? 10))).FirstOrDefault() ?? "N";

        var outId = new OracleParameter("OUT_ID", OracleDbType.Decimal, ParameterDirection.Output);
        try
        {
            await _db.ExecuteNonQueryAsync(@"
                INSERT INTO HRMS.HR_EVAL_CASE
                    (FORM_TYPE, EMPCD, DEPTCD, LINECD, WORKCD, IS_STAFF, CONTRACT_ST, END_DATE, CONTRACT_SEQ, NEXT_TERM,
                     PERIOD_MONTH, RULESET_ID, STATUS, LONG_LEAVE)
                VALUES (:F, :E, :D, :L, :W, :STAFF, :ST, :ED, :SEQ, :NXT, :PM, :RID, 'LISTED', :LL)
                RETURNING ID INTO :OUT_ID",
                new OracleParameter("F", form),
                new OracleParameter("E", emp),
                new OracleParameter("D", (object?)dept ?? DBNull.Value),
                new OracleParameter("L", (object?)line ?? DBNull.Value),
                new OracleParameter("W", (object?)work ?? DBNull.Value),
                new OracleParameter("STAFF", EmpEvalRuleService.IsStaffDept(rules, dept) ? "Y" : "N"),
                new OracleParameter("ST", OracleDbType.Date) { Value = (object?)st ?? DBNull.Value },
                new OracleParameter("ED", OracleDbType.Date) { Value = end },
                new OracleParameter("SEQ", (object?)seq ?? DBNull.Value),
                new OracleParameter("NXT", next),
                new OracleParameter("PM", (form == "PROBATION" && end < DateTime.Today ? DateTime.Today : end).ToString("yyyyMM")),   // thử việc quét bù (đã hết) -> tháng hiện tại (HR 11/12/2026)
                new OracleParameter("RID", rules.ID),
                new OracleParameter("LL", longLeave),
                outId);
        }
        catch (OracleException ex) when (ex.Number == 1) { return 0; }   // đã có hồ sơ (2 tiến trình cùng tạo)

        int id = outId.Value is OracleDecimal od && !od.IsNull ? (int)od.Value : 0;
        if (id > 0) await LogAsync(null, id, "CREATE", null, $"Tạo hồ sơ — hết hạn {end:dd/MM/yyyy}", "SYSTEM");
        return id;
    }

    // Khoá nhận lại dòng HR đã bỏ tính sau khi tính lại. Mặc định chỉ số + ngày + loại; riêng:
    //   OT_UNCONFIRMED: KIND đổi SUPP_PEND -> SUPP_DONE khi NV ký bổ sung -> chỉ khớp chỉ số + ngày
    //   BONUS khoá học: ngày = lần hoàn thành gần nhất, học lại thì đổi -> chỉ khớp chỉ số + mã khoá (TRAIN:x)
    // KIND rỗng = NULL (Oracle lưu "" thành NULL; mã KL trống đọc từ ERP ra "") -> cùng là "-"
    internal static string ExcludeKey(string item, string yyyymmdd, string? kind)
    {
        var k = string.IsNullOrEmpty(kind) ? "-" : kind;
        return item switch
        {
            EmpEvalRuleService.OtItem    => $"{item}|{yyyymmdd}",
            EmpEvalRuleService.BonusItem => $"{item}|{k}",
            _                            => $"{item}|{yyyymmdd}|{k}"
        };
    }

    // Khoá dòng hồ sơ trong tx (trước mọi ghi điểm / dòng chi tiết): HR khác hoặc job tự chốt đổi trạng thái cùng lúc
    // thì chờ nhau, và không ghi đè điểm hồ sơ đã chốt / huỷ. Khoá hồ sơ TRƯỚC dòng cấp — cùng thứ tự với chốt.
    internal async Task<string?> LockOpenStatusAsync(OracleTxScope tx, int caseId)
    {
        var st = (await _db.ExecuteQueryAsync(tx, "SELECT STATUS FROM HRMS.HR_EVAL_CASE WHERE ID = :C FOR UPDATE",
            r => r["STATUS"].ToString(), new OracleParameter("C", caseId))).FirstOrDefault();
        return st == null ? "Không tìm thấy hồ sơ" : st is "FINAL" or "CANCELLED" ? "Hồ sơ đã chốt / đã huỷ" : null;
    }

    // Lưu điểm nhân sự đã tính (snapshot) — thay toàn bộ dòng do hệ thống tính, giữ dòng HR thêm tay
    // và các ngày HR đã bỏ tính (khớp theo ExcludeKey).
    // windowMode: Tính lại đổi kỳ -> ghi kỳ trong CÙNG tx sau khi khoá (hồ sơ vừa bị chốt thì không đổi gì).
    // Trả null = hồ sơ không có điểm nhân sự (không còn chỉ số nào).
    public async Task<decimal?> SaveScoreAsync(int caseId, EvalHrScore s, string? windowMode = null, string? actor = null)
    {
        await using var tx = await _db.BeginTransactionAsync();
        var lockErr = await LockOpenStatusAsync(tx, caseId);
        if (lockErr != null) throw new InvalidOperationException(lockErr);
        // Lưu kỳ TRƯỚC khi tính lại — RescoreAsync đọc kỳ của hồ sơ để quy ngày công chuẩn chuyên cần
        if (windowMode != null)
            await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_EVAL_CASE SET WINDOW_MODE = :W, UPDT_ID = :A WHERE ID = :C",
                new OracleParameter("W", windowMode), new OracleParameter("A", actor ?? "SYSTEM"), new OracleParameter("C", caseId));
        var excluded = (await _db.ExecuteQueryAsync(tx, @"
            SELECT ITEM_CD, DAT, KIND FROM HRMS.HR_EVAL_CASE_DAY
             WHERE CASE_ID = :C AND EXCLUDED = 'Y' AND IS_MANUAL = 'N'",
            r => ExcludeKey(r["ITEM_CD"].ToString()!, ((DateTime)r["DAT"]).ToString("yyyyMMdd"), r["KIND"] == DBNull.Value ? null : r["KIND"].ToString()),
            new OracleParameter("C", caseId))).ToHashSet();

        await _db.ExecuteNonQueryAsync(tx, "DELETE FROM HRMS.HR_EVAL_CASE_DAY WHERE CASE_ID = :C AND IS_MANUAL = 'N'", new OracleParameter("C", caseId));
        await _db.ExecuteNonQueryAsync(tx, "DELETE FROM HRMS.HR_EVAL_CASE_ITEM WHERE CASE_ID = :C", new OracleParameter("C", caseId));

        foreach (var it in s.ITEMS)
        {
            await _db.ExecuteNonQueryAsync(tx, @"
                INSERT INTO HRMS.HR_EVAL_CASE_ITEM (CASE_ID, ITEM_CD, PERIOD_FROM, PERIOD_TO, CNT, SCORE, RULE_TEXT)
                VALUES (:C, :CD, TO_DATE(:PF, 'YYYY-MM-DD'), TO_DATE(:PT, 'YYYY-MM-DD'), :CNT, :SC, :RT)",
                new OracleParameter("C", caseId), new OracleParameter("CD", it.ITEM_CD),
                new OracleParameter("PF", it.PERIOD_FROM), new OracleParameter("PT", it.PERIOD_TO),
                new OracleParameter("CNT", OracleDbType.Decimal) { Value = it.COUNT },
                new OracleParameter("SC", OracleDbType.Decimal) { Value = it.SCORE },
                new OracleParameter("RT", OracleDbType.NVarchar2) { Value = it.RULE_TEXT });

            foreach (var d in it.DETAILS)
            {
                bool ex = excluded.Contains(ExcludeKey(it.ITEM_CD, d.DATE.Replace("-", ""), Cut(d.KIND, 30)));
                await _db.ExecuteNonQueryAsync(tx, @"
                    INSERT INTO HRMS.HR_EVAL_CASE_DAY (CASE_ID, ITEM_CD, DAT, KIND, VAL, MINUS_PT, NOTE, EXCLUDED)
                    VALUES (:C, :CD, TO_DATE(:DT, 'YYYY-MM-DD'), :K, :V, :M, :N, :EX)",
                    new OracleParameter("C", caseId), new OracleParameter("CD", it.ITEM_CD),
                    new OracleParameter("DT", d.DATE),
                    new OracleParameter("K", (object?)Cut(d.KIND, 30) ?? DBNull.Value),
                    new OracleParameter("V", OracleDbType.Decimal) { Value = (object?)d.VALUE ?? DBNull.Value },
                    new OracleParameter("M", OracleDbType.Decimal) { Value = d.MINUS },
                    new OracleParameter("N", OracleDbType.NVarchar2) { Value = (object?)Cut(d.NOTE, 500) ?? DBNull.Value },
                    new OracleParameter("EX", ex ? "Y" : "N"));
            }
        }

        // Điểm mục + điểm NS tính lại từ các dòng còn tính (giữ đúng phần HR đã bỏ tính / thêm tay)
        var hr = await RescoreAsync(tx, caseId);
        await tx.CommitAsync();
        return hr;
    }

    // Tính lại điểm từng mục từ các dòng vi phạm CÒN TÍNH (EXCLUDED = 'N', gồm dòng HR thêm tay) theo quy tắc
    // của hồ sơ — cùng công thức EmpEvalScoreService — rồi cập nhật điểm nhân sự + đạt/không đạt.
    // null = hồ sơ chưa có điểm nhân sự (lỗi tính lúc tạo) — khác 0 điểm thật
    internal async Task<decimal?> RescoreAsync(OracleTxScope tx, int caseId)
    {
        var h = (await _db.ExecuteQueryAsync(tx, "SELECT RULESET_ID, IS_STAFF, END_DATE, WINDOW_MODE FROM HRMS.HR_EVAL_CASE WHERE ID = :C",
            r => (Rid: Convert.ToInt32(r["RULESET_ID"]), Staff: r["IS_STAFF"].ToString() == "Y",
                  End: (DateTime)r["END_DATE"], Win: r["WINDOW_MODE"].ToString()),
            new OracleParameter("C", caseId))).First();
        var rules = await _rules.GetByIdAsync(h.Rid) ?? throw new InvalidOperationException("Không tìm thấy quy tắc của hồ sơ");
        var days = await _db.ExecuteQueryAsync(tx,
            "SELECT ITEM_CD, NVL(MINUS_PT, 0) MINUS_PT, NVL(VAL, 0) VAL FROM HRMS.HR_EVAL_CASE_DAY WHERE CASE_ID = :C AND EXCLUDED = 'N'",
            r => (Item: r["ITEM_CD"].ToString()!, Minus: Convert.ToDecimal(r["MINUS_PT"]), Val: Convert.ToDecimal(r["VAL"])), new OracleParameter("C", caseId));
        var items = await _db.ExecuteQueryAsync(tx, "SELECT ITEM_CD, PERIOD_FROM, PERIOD_TO FROM HRMS.HR_EVAL_CASE_ITEM WHERE CASE_ID = :C",
            // Dòng BONUS chỉ có HR cộng tay thì không có kỳ (NULL) — không ép kiểu thẳng
            r => (Cd: r["ITEM_CD"].ToString()!, From: r["PERIOD_FROM"] as DateTime? ?? DateTime.MinValue, To: r["PERIOD_TO"] as DateTime? ?? DateTime.MinValue),
            new OracleParameter("C", caseId));
        const string B = EmpEvalRuleService.BonusItem;
        if (!items.Any(i => i.Cd != B)) return null;   // chưa tính điểm được (lỗi lúc tạo) -> giữ trống, không ghi 0 điểm / rớt

        var scores = new List<decimal>();
        foreach (var (cd, pFrom, pTo) in items)
        {
            if (cd == B) continue;   // điểm cộng tính riêng bên dưới
            var it = rules.ITEMS.FirstOrDefault(i => i.ITEM_CD == cd);
            if (it == null) continue;
            var mine = days.Where(d => d.Item == cd).ToList();
            int n = mine.Count;
            decimal sc = cd switch
            {
                "KP"         => n > (it.P2 ?? 3) ? 0 : 100 - n * (it.P1 ?? 20),
                "ATTENDANCE" => 100 - n / EmpEvalScoreService.AttendanceBase(it.P1, pFrom, h.Win == "6M" ? pTo : h.End) * 100,
                _            => 100 - mine.Sum(d => d.Minus)
            };
            sc = Math.Round(Math.Clamp(sc, 0m, 100m), 2);
            scores.Add(sc);
            await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_EVAL_CASE_ITEM SET CNT = :N, SCORE = :S WHERE CASE_ID = :C AND ITEM_CD = :CD",
                new OracleParameter("N", n), new OracleParameter("S", OracleDbType.Decimal) { Value = sc },
                new OracleParameter("C", caseId), new OracleParameter("CD", cd));
        }
        decimal hr = scores.Count == 0 ? 0 : Math.Round(scores.Average(), 2);

        // Điểm cộng (khoá học + HR cộng tay) — tối đa BONUS_MAX, điểm NS không quá 100
        var bonusDays = days.Where(d => d.Item == B).ToList();
        decimal bonus = Math.Clamp(bonusDays.Sum(d => d.Val), 0m, rules.BONUS_MAX ?? EmpEvalRuleService.BonusMaxDefault);
        if (items.Any(i => i.Cd == B))
            await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_EVAL_CASE_ITEM SET CNT = :N, SCORE = :S WHERE CASE_ID = :C AND ITEM_CD = :CD",
                new OracleParameter("N", bonusDays.Count), new OracleParameter("S", OracleDbType.Decimal) { Value = bonus },
                new OracleParameter("C", caseId), new OracleParameter("CD", B));
        else if (bonusDays.Count > 0)   // chỉ có dòng HR cộng tay (quy tắc không chọn khoá nào)
            await _db.ExecuteNonQueryAsync(tx, @"
                INSERT INTO HRMS.HR_EVAL_CASE_ITEM (CASE_ID, ITEM_CD, CNT, SCORE, RULE_TEXT) VALUES (:C, :CD, :N, :S, :RT)",
                new OracleParameter("C", caseId), new OracleParameter("CD", B), new OracleParameter("N", bonusDays.Count),
                new OracleParameter("S", OracleDbType.Decimal) { Value = bonus },
                new OracleParameter("RT", OracleDbType.NVarchar2) { Value = $"HR cộng tay, tối đa +{rules.BONUS_MAX ?? EmpEvalRuleService.BonusMaxDefault:0.##}" });
        hr = Math.Min(100, hr + bonus);

        decimal? line = h.Staff ? rules.PASS_STAFF : rules.PASS_WORKER;
        await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_EVAL_CASE SET HR_SCORE = :S, HR_PASS = :P WHERE ID = :C",
            new OracleParameter("S", OracleDbType.Decimal) { Value = hr },
            new OracleParameter("P", line == null || hr >= line ? "Y" : "N"), new OracleParameter("C", caseId));
        return hr;
    }

    // HR cập nhật điểm nhân sự (HR 01/12: điểm tính tới lúc tạo hồ sơ, HR bấm cập nhật khi cần dữ liệu mới) —
    // windowMode trống = giữ kỳ đã lưu của hồ sơ; đổi kỳ: theo từng mục / toàn kỳ HĐ / 6 tháng
    public async Task<(bool ok, string? msg)> RecalcAsync(int caseId, string? windowMode, string actor)
    {
        var c = (await _db.ExecuteQueryAsync(@"
            SELECT EMPCD, FORM_TYPE, STATUS, RULESET_ID, CONTRACT_ST, END_DATE, WINDOW_MODE FROM HRMS.HR_EVAL_CASE WHERE ID = :C",
            r => new
            {
                Emp = r["EMPCD"].ToString()!, Form = r["FORM_TYPE"].ToString()!, Status = r["STATUS"].ToString()!,
                Rid = Convert.ToInt32(r["RULESET_ID"]),
                St = r["CONTRACT_ST"] == DBNull.Value ? (DateTime?)null : (DateTime)r["CONTRACT_ST"],
                Ed = (DateTime)r["END_DATE"], Win = Str(r["WINDOW_MODE"])
            },
            new OracleParameter("C", caseId))).FirstOrDefault();
        if (c == null) return (false, "Không tìm thấy hồ sơ");
        windowMode = (string.IsNullOrWhiteSpace(windowMode) ? c.Win ?? "RULE" : windowMode).Trim().ToUpper();
        if (windowMode is not ("RULE" or "CONTRACT" or "6M")) return (false, "Kỳ lấy dữ liệu không hợp lệ");
        if (c.Form != "RENEW") return (false, "Thử việc không có điểm nhân sự");
        if (c.Status is "FINAL" or "CANCELLED") return (false, "Hồ sơ đã chốt / đã huỷ");

        var rules = await _rules.GetByIdAsync(c.Rid);
        if (rules == null) return (false, "Không tìm thấy phiên bản quy tắc của hồ sơ");
        var s = await _score.ComputeAsync(rules, c.Emp, c.Ed, windowMode, c.St);
        decimal? hr;
        try { hr = await SaveScoreAsync(caseId, s, windowMode, actor); }
        catch (InvalidOperationException ex) { return (false, ex.Message); }   // vừa bị chốt / huỷ
        if (hr == null) return (false, "Quy tắc của hồ sơ không còn chỉ số nào để tính điểm nhân sự");
        await LogAsync(null, caseId, "RECALC", null, $"Tính lại điểm nhân sự ({windowMode}): {hr:0.##}", actor);
        return (true, $"Đã tính lại: {hr:0.##} điểm");
    }

    // ════════════════════════════════════════════════════════════════════
    //  HR GỬI ĐÁNH GIÁ
    // ════════════════════════════════════════════════════════════════════

    public async Task<(int sent, List<string> errors)> SendAsync(List<int> caseIds, string actor)
    {
        var errors = new List<string>();
        var notify = new Dictionary<string, (int Count, DateTime Due, string Form)>();
        int sent = 0;

        foreach (var id in caseIds.Distinct())
        {
            try
            {
                // Tính lại điểm nhân sự ngay trước khi gửi: hồ sơ có thể tạo sớm (HR quét tháng xa) — dữ liệu chuyên cần /
                // kỷ luật tới lúc gửi mới đủ. Giữ kỳ HR đã chọn + ngày HR sửa tay (RecalcAsync). Thử việc / đã gửi: bỏ qua.
                try { await RecalcIfListedAsync(id, actor); } catch { /* lỗi tính điểm không chặn gửi — vẫn giữ điểm cũ */ }
                var r = await SendOneAsync(id, actor);
                if (r.error != null) { errors.Add($"#{id}: {r.error}"); continue; }
                sent++;
                if (r.firstApprover != null) AddNotify(notify, r.firstApprover, r.due!.Value, r.form!);
            }
            catch (Exception ex) { errors.Add($"#{id}: {ex.Message}"); }
        }
        await NotifyTodoAsync(notify);
        return (sent, errors);
    }

    private async Task RecalcIfListedAsync(int caseId, string actor)
    {
        var st = (await _db.ExecuteQueryAsync("SELECT FORM_TYPE, STATUS FROM HRMS.HR_EVAL_CASE WHERE ID = :C",
            r => (Form: r["FORM_TYPE"].ToString(), Status: r["STATUS"].ToString()), new OracleParameter("C", caseId))).FirstOrDefault();
        if (st.Form == "RENEW" && st.Status == "LISTED") await RecalcAsync(caseId, null, actor);
    }

    private async Task<(string? error, string? firstApprover, DateTime? due, string? form)> SendOneAsync(int caseId, string actor)
    {
        await using var tx = await _db.BeginTransactionAsync();
        var c = (await _db.ExecuteQueryAsync(tx, @"
            SELECT K.EMPCD, K.FORM_TYPE, K.STATUS, K.RULESET_ID, K.IS_STAFF, E.DEPTCD, E.LINECD, E.WORKCD, E.JEAJIKGB, R.DAYS_PER_LEVEL
              FROM HRMS.HR_EVAL_CASE K
              JOIN HRMS.ECM100 E ON E.EMPCD = K.EMPCD
              JOIN HRMS.HR_EVAL_RULESET R ON R.ID = K.RULESET_ID
             WHERE K.ID = :C FOR UPDATE OF K.STATUS",
            r => new
            {
                Emp = r["EMPCD"].ToString()!, Form = r["FORM_TYPE"].ToString()!, Status = r["STATUS"].ToString()!,
                Dept = Str(r["DEPTCD"]), Line = Str(r["LINECD"]), Work = Str(r["WORKCD"]),
                Active = Str(r["JEAJIKGB"]) == "Y", Days = Convert.ToInt32(r["DAYS_PER_LEVEL"]), Rid = Convert.ToInt32(r["RULESET_ID"]),
                WasStaff = Str(r["IS_STAFF"]) == "Y"
            },
            new OracleParameter("C", caseId))).FirstOrDefault();
        if (c == null) return ("Không tìm thấy hồ sơ", null, null, null);
        if (c.Status != "LISTED") return ("Hồ sơ đã gửi rồi", null, null, null);
        if (!c.Active) return ("NV đã nghỉ việc", null, null, null);

        var rules = await _rules.GetByIdAsync(c.Rid) ?? throw new InvalidOperationException("Không tìm thấy quy tắc của hồ sơ");
        bool staff = EmpEvalRuleService.IsStaffDept(rules, c.Dept);   // phòng văn phòng theo phiên bản quy tắc của hồ sơ
        // Người chấm theo tổ HIỆN TẠI của NV (trang Phân công đánh giá HĐ); bỏ ô trống, bỏ chính NV đó,
        // bỏ người đã nghỉ việc / không còn role quản lý
        var assign = await _db.ExecuteQueryAsync(tx, @"
            SELECT A.LEVEL_CD, A.EMPCD FROM HRMS.HR_EVAL_ASSIGN A
              JOIN HRMS.ECM100 P ON P.EMPCD = A.EMPCD AND P.JEAJIKGB = 'Y'
             WHERE A.DEPTCD = :D AND A.LINECD = :L AND A.WORKCD = :W AND A.EMPCD <> :E
               -- người bị đổi sang role không được chấm (Clerk/HR/…) -> bỏ qua như ô trống; Worker được chấm từ 25/12/2026
               AND EXISTS (SELECT 1 FROM HRMS.HR_USERS U JOIN HRMS.HR_ROLES R ON R.ID = U.ROLE_ID
                            WHERE U.EMPCD = A.EMPCD AND U.IS_ACTIVE = 1
                              AND R.ROLE_NAME IN ('Supervisor','DeputyManager','Manager','Expat','Worker'))",
            r => (Lv: r["LEVEL_CD"].ToString()!, Emp: r["EMPCD"].ToString()!),
            new OracleParameter("D", (object?)c.Dept ?? DBNull.Value), new OracleParameter("L", (object?)c.Line ?? DBNull.Value),
            new OracleParameter("W", (object?)c.Work ?? DBNull.Value), new OracleParameter("E", c.Emp));
        // 24/12/2026: tổ nào có gán Expat thì có cấp Expat (trước chỉ phòng văn phòng)
        var levels = LevelOrder
                               .Select(lv => assign.FirstOrDefault(a => a.Lv == lv))
                               .Where(a => a.Emp != null)
                               // 1 người được gán nhiều cấp cùng tổ -> chỉ chấm 1 lần, ở cấp thấp nhất
                               .GroupBy(a => a.Emp).Select(g => g.First()).ToList();

        DateTime now = DateTime.Now;
        DateTime due = await DueDateAsync(tx, c.Days);
        int seq = 0;
        foreach (var lv in levels)
        {
            seq++;
            await _db.ExecuteNonQueryAsync(tx, @"
                INSERT INTO HRMS.HR_EVAL_CASE_LEVEL (CASE_ID, SEQ, LEVEL_CD, EMPCD, STATUS, START_DT, DUE_DT)
                VALUES (:C, :S, :LV, :E, :ST, :SD, :DD)",
                new OracleParameter("C", caseId), new OracleParameter("S", seq),
                new OracleParameter("LV", lv.Lv), new OracleParameter("E", lv.Emp),
                new OracleParameter("ST", seq == 1 ? "ACTIVE" : "WAITING"),
                new OracleParameter("SD", OracleDbType.Date) { Value = seq == 1 ? now : DBNull.Value },
                new OracleParameter("DD", OracleDbType.Date) { Value = seq == 1 ? due : DBNull.Value });
        }

        await _db.ExecuteNonQueryAsync(tx, @"
            UPDATE HRMS.HR_EVAL_CASE
               SET STATUS = :ST, DEPTCD = :D, LINECD = :L, WORKCD = :W, IS_STAFF = :STAFF,
                   SENT_BY = :A, SENT_DT = SYSDATE, UPDT_ID = :A2
             WHERE ID = :C",
            new OracleParameter("ST", levels.Count > 0 ? "IN_PROGRESS" : "WAITING_HR"),
            new OracleParameter("D", (object?)c.Dept ?? DBNull.Value), new OracleParameter("L", (object?)c.Line ?? DBNull.Value),
            new OracleParameter("W", (object?)c.Work ?? DBNull.Value), new OracleParameter("STAFF", staff ? "Y" : "N"),
            new OracleParameter("A", actor), new OracleParameter("A2", actor), new OracleParameter("C", caseId));
        // Tính lại điểm nhân sự LÚC GỬI (24/12/2026): hồ sơ có thể được lập trước cả tháng (HR lập sẵn nhiều tháng,
        // kỳ 180 ngày trước hết HĐ lúc đó phần lớn còn ở tương lai -> gần 100 điểm) — trước đây chỉ tính lại khi NV đổi
        // phòng nên quản lý chấm trên điểm cũ. Cũng bắt luôn trường hợp đổi phòng (ngưỡng 60 / 70).
        if (c.Form == "RENEW") await RescoreAsync(tx, caseId);

        await LogAsync(tx, caseId, "SEND", null,
            levels.Count == 0 ? "HR gửi — tổ không có người chấm, chuyển thẳng HR"
                              : "HR gửi — cấp chấm: " + string.Join(" → ", levels.Select(l => $"{l.Lv} {l.Emp}")),
            actor);
        await tx.CommitAsync();
        return (null, levels.Count > 0 ? levels[0].Emp : null, due, c.Form);
    }

    // ════════════════════════════════════════════════════════════════════
    //  JOB: QUÁ HẠN -> CHUYỂN CẤP / NV NGHỈ VIỆC -> HUỶ
    // ════════════════════════════════════════════════════════════════════

    public async Task<int> EscalateAsync()
    {
        var overdue = await _db.ExecuteQueryAsync(@"
            SELECT L.CASE_ID, L.SEQ, L.LEVEL_CD, L.EMPCD
              FROM HRMS.HR_EVAL_CASE_LEVEL L
              JOIN HRMS.HR_EVAL_CASE K ON K.ID = L.CASE_ID AND K.STATUS = 'IN_PROGRESS'
             WHERE L.STATUS = 'ACTIVE' AND L.DUE_DT < SYSDATE",
            r => new { Case = Convert.ToInt32(r["CASE_ID"]), Seq = Convert.ToInt32(r["SEQ"]), Lv = r["LEVEL_CD"].ToString()!, Emp = r["EMPCD"].ToString()! });

        var notify = new Dictionary<string, (int Count, DateTime Due, string Form)>();
        int n = 0;
        foreach (var o in overdue)
        {
            await using var tx = await _db.BeginTransactionAsync();
            // Khoá hồ sơ trước dòng cấp (cùng thứ tự với HR chốt); HR vừa chốt / thu hồi thì bỏ qua
            var cst = (await _db.ExecuteQueryAsync(tx, "SELECT STATUS FROM HRMS.HR_EVAL_CASE WHERE ID = :C FOR UPDATE",
                r => r["STATUS"].ToString(), new OracleParameter("C", o.Case))).FirstOrDefault();
            if (cst != "IN_PROGRESS") continue;
            // Chỉ xử lý nếu cấp đó VẪN đang ACTIVE (người chấm có thể vừa nộp)
            int upd = await _db.ExecuteNonQueryAsync(tx,
                "UPDATE HRMS.HR_EVAL_CASE_LEVEL SET STATUS = 'TIMEOUT', DONE_DT = SYSDATE WHERE CASE_ID = :C AND SEQ = :S AND STATUS = 'ACTIVE'",
                new OracleParameter("C", o.Case), new OracleParameter("S", o.Seq));
            if (upd == 0) continue;
            var next = await ActivateNextAsync(tx, o.Case, o.Seq, "Cấp dưới chưa đánh giá");
            await LogAsync(tx, o.Case, "TIMEOUT", o.Seq, $"{o.Lv} {o.Emp} quá hạn — tự chuyển cấp trên", "SYSTEM");
            await tx.CommitAsync();
            if (next != null) AddNotify(notify, next.Value.Emp, next.Value.Due, next.Value.Form);
            n++;
        }
        await NotifyTodoAsync(notify);
        return n;
    }

    // Bật cấp kế tiếp sau cấp fromSeq; hết cấp -> hồ sơ chờ HR chốt. Trả người chấm mới (để báo).
    internal async Task<(string Emp, DateTime Due, string Form)?> ActivateNextAsync(OracleTxScope tx, int caseId, int fromSeq, string? autoNote)
    {
        var info = (await _db.ExecuteQueryAsync(tx, @"
            SELECT K.FORM_TYPE, R.DAYS_PER_LEVEL FROM HRMS.HR_EVAL_CASE K JOIN HRMS.HR_EVAL_RULESET R ON R.ID = K.RULESET_ID WHERE K.ID = :C",
            r => (Form: r["FORM_TYPE"].ToString()!, Days: Convert.ToInt32(r["DAYS_PER_LEVEL"])),
            new OracleParameter("C", caseId))).First();
        var next = (await _db.ExecuteQueryAsync(tx, @"
            SELECT SEQ, EMPCD FROM HRMS.HR_EVAL_CASE_LEVEL
             WHERE CASE_ID = :C AND SEQ > :S AND STATUS = 'WAITING' ORDER BY SEQ",
            r => (Seq: Convert.ToInt32(r["SEQ"]), Emp: r["EMPCD"].ToString()!),
            new OracleParameter("C", caseId), new OracleParameter("S", fromSeq))).FirstOrDefault();

        if (next.Emp == null)
        {
            await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_EVAL_CASE SET STATUS = 'WAITING_HR' WHERE ID = :C AND STATUS = 'IN_PROGRESS'",
                new OracleParameter("C", caseId));
            return null;
        }
        DateTime due = await DueDateAsync(tx, info.Days);
        await _db.ExecuteNonQueryAsync(tx, @"
            UPDATE HRMS.HR_EVAL_CASE_LEVEL SET STATUS = 'ACTIVE', START_DT = SYSDATE, DUE_DT = :DD, AUTO_NOTE = :N
             WHERE CASE_ID = :C AND SEQ = :S",
            new OracleParameter("DD", OracleDbType.Date) { Value = due },
            new OracleParameter("N", OracleDbType.NVarchar2) { Value = (object?)autoNote ?? DBNull.Value },
            new OracleParameter("C", caseId), new OracleParameter("S", next.Seq));
        return (next.Emp, due, info.Form);
    }

    // Hạn chấm = hết ngày LÀM VIỆC thứ N kể từ ngày mai — bỏ Chủ nhật + ngày lễ ERP (EAM800, như căn tin) — HR 01/12
    private async Task<DateTime> DueDateAsync(OracleTxScope tx, int days)
    {
        var from = DateTime.Today.AddDays(1);
        var holidays = (await _db.ExecuteQueryAsync(tx,
            "SELECT DISTINCT TRUNC(HUILDAY) D FROM HRMS.EAM800 WHERE HUILDAY >= :F AND HUILDAY < :T",
            r => Convert.ToDateTime(r["D"]).Date,
            new OracleParameter("F", OracleDbType.Date) { Value = from },
            new OracleParameter("T", OracleDbType.Date) { Value = from.AddDays(days * 2 + 40) })).ToHashSet();
        var d = DateTime.Today;
        for (int n = 0; n < Math.Max(days, 1);)
        {
            d = d.AddDays(1);
            if (d.DayOfWeek != DayOfWeek.Sunday && !holidays.Contains(d)) n++;
        }
        return d.AddDays(1).AddSeconds(-1);
    }

    // Nhắc người chấm khi hạn còn < 24 giờ mà chưa chấm — 1 lần / lượt chấm (log REMIND sau START_DT của lượt đó,
    // nên HR yêu cầu làm lại thì lượt mới được nhắc lại). Gộp 1 tin / người, chỉ gửi 7h–20h.
    public async Task<int> RemindDueSoonAsync()
    {
        var hour = DateTime.Now.Hour;
        if (hour < 7 || hour >= 20) return 0;
        var due = await _db.ExecuteQueryAsync(@"
            SELECT L.CASE_ID, L.SEQ, L.EMPCD, L.DUE_DT, K.FORM_TYPE
              FROM HRMS.HR_EVAL_CASE_LEVEL L
              JOIN HRMS.HR_EVAL_CASE K ON K.ID = L.CASE_ID AND K.STATUS = 'IN_PROGRESS'
             WHERE L.STATUS = 'ACTIVE' AND L.DUE_DT >= SYSDATE AND L.DUE_DT < SYSDATE + 1
               AND NOT EXISTS (SELECT 1 FROM HRMS.HR_EVAL_CASE_LOG G
                                WHERE G.CASE_ID = L.CASE_ID AND G.LEVEL_SEQ = L.SEQ AND G.ACTION = 'REMIND'
                                  AND G.INST_DT >= NVL(L.START_DT, L.DUE_DT - 30))",
            r => new { Case = Convert.ToInt32(r["CASE_ID"]), Seq = Convert.ToInt32(r["SEQ"]), Emp = r["EMPCD"].ToString()!,
                       Due = (DateTime)r["DUE_DT"], Form = r["FORM_TYPE"].ToString()! });
        if (due.Count == 0) return 0;

        var notify = new Dictionary<string, (int Count, DateTime Due, string Form)>();
        foreach (var d in due)
        {
            await LogAsync(null, d.Case, "REMIND", d.Seq, $"Nhắc {d.Emp}: hạn chấm {d.Due:dd/MM/yyyy HH:mm}", "SYSTEM");
            AddNotify(notify, d.Emp, d.Due, d.Form);
        }
        await NotifyTodoAsync(notify);
        return due.Count;
    }

    public async Task<int> CancelResignedAsync()
    {
        var ids = await _db.ExecuteQueryAsync(@"
            SELECT K.ID, K.EMPCD FROM HRMS.HR_EVAL_CASE K
              JOIN HRMS.ECM100 E ON E.EMPCD = K.EMPCD
             WHERE K.STATUS IN ('LISTED','IN_PROGRESS','WAITING_HR') AND NVL(E.JEAJIKGB, 'N') <> 'Y'",
            r => (Id: Convert.ToInt32(r["ID"]), Emp: r["EMPCD"].ToString()!));
        foreach (var x in ids)
        {
            int n = await _db.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_EVAL_CASE SET STATUS = 'CANCELLED', CANCEL_REASON = :R, UPDT_ID = 'SYSTEM'
                 WHERE ID = :C AND STATUS IN ('LISTED','IN_PROGRESS','WAITING_HR')",
                new OracleParameter("R", OracleDbType.NVarchar2) { Value = "Nhân viên đã nghỉ việc" },
                new OracleParameter("C", x.Id));
            if (n > 0) await LogAsync(null, x.Id, "CANCEL", null, "Nhân viên đã nghỉ việc — hồ sơ tự kết thúc", "SYSTEM");
        }
        return ids.Count;
    }

    // HR loại hồ sơ khỏi danh sách (chỉ khi chưa chốt)
    public async Task<int> CancelAsync(List<int> ids, string reason, string actor)
    {
        int n = 0;
        foreach (var id in ids.Distinct())
        {
            int u = await _db.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_EVAL_CASE SET STATUS = 'CANCELLED', CANCEL_REASON = :R, UPDT_ID = :A
                 WHERE ID = :C AND STATUS IN ('LISTED','IN_PROGRESS','WAITING_HR')",
                new OracleParameter("R", OracleDbType.NVarchar2) { Value = Cut(reason, 500) ?? "HR huỷ" },
                new OracleParameter("A", actor), new OracleParameter("C", id));
            if (u > 0) { n++; await LogAsync(null, id, "CANCEL", null, "HR huỷ: " + reason, actor); }
        }
        return n;
    }

    // ════════════════════════════════════════════════════════════════════
    //  TRANG HR: DANH SÁCH + CHI TIẾT
    // ════════════════════════════════════════════════════════════════════

    // Các tháng hết hạn có hồ sơ + số việc HR còn phải làm (ô chọn tháng ở trang Hồ sơ đánh giá HĐ, 02/12/2026)
    public async Task<List<object>> MonthsAsync(string form)
        => (await _db.ExecuteQueryAsync(@"
            SELECT PERIOD_MONTH M, COUNT(*) N,
                   SUM(CASE WHEN STATUS = 'LISTED' THEN 1 ELSE 0 END) L,
                   SUM(CASE WHEN STATUS = 'IN_PROGRESS' THEN 1 ELSE 0 END) P,
                   SUM(CASE WHEN STATUS = 'WAITING_HR' THEN 1 ELSE 0 END) W
              FROM HRMS.HR_EVAL_CASE
             WHERE FORM_TYPE = :F AND STATUS <> 'CANCELLED' AND PERIOD_MONTH IS NOT NULL
             GROUP BY PERIOD_MONTH ORDER BY PERIOD_MONTH",
            r => (object)new
            {
                MONTH = r["M"].ToString(), N = Convert.ToInt32(r["N"]), LISTED = Convert.ToInt32(r["L"]),
                IN_PROGRESS = Convert.ToInt32(r["P"]), WAITING_HR = Convert.ToInt32(r["W"])
            }, new OracleParameter("F", form))).ToList();

    private record ListLevel(int CASE_ID, int SEQ, string? LEVEL_CD, string? EMPCD, string? STATUS, string? AGREE, string? DUE_DT, decimal? MGR_SCORE);

    public async Task<object> ListAsync(string? month, string form, string? group, string? status, string? deptcd, string? search, int page, int pageSize,
                                        string? wk = null, string? linecd = null, string? workcd = null)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 2000);
        // NV xác nhận tái ký (10/12/2026): chỉ tab Tái ký, chỉ khi bật cờ + đã có cột WK_* — chưa có thì KHÔNG nhắc tới cột WK_
        bool wkReady = form == "RENEW" && await EmpEvalWorkerConfirmService.ReadyAsync(_db, _config);
        wk = wkReady && !string.IsNullOrWhiteSpace(wk) ? wk.Trim().ToUpper() : null;
        if (wk != null && wk is not ("AGREE" or "DISAGREE" or "NORESP" or "PENDING" or "NONE")) wk = null;
        string wkWhere = wk == null ? "" : wk == "NONE" ? " AND K.WK_STATUS IS NULL" : " AND K.WK_STATUS = :WK_V";
        int wkAsk = EmpEvalWorkerConfirmService.AskDaysOf(_config), wkDue = EmpEvalWorkerConfirmService.DueDaysOf(_config);
        string where = @"
             WHERE K.FORM_TYPE = :F
               AND (:M_F IS NULL OR K.PERIOD_MONTH = :M_V)
               AND (:G_F IS NULL OR K.IS_STAFF = :G_V)
               AND (:S_F IS NULL OR K.STATUS = :S_V)
               AND (:D_F IS NULL OR K.DEPTCD = :D_V)
               AND (:L_F IS NULL OR K.LINECD = :L_V)
               AND (:W_F IS NULL OR K.WORKCD = :W_V)
               AND (:Q_F IS NULL OR K.EMPCD LIKE :Q_V)";
        List<OracleParameter> Ps() => new()
        {
            new("F", form),
            new("M_F", F(month)), new("M_V", V(month)),
            new("G_F", F(group)), new("G_V", group == "S" ? "Y" : "N"),
            new("S_F", F(status)), new("S_V", V(status)),
            new("D_F", F(deptcd)), new("D_V", V(deptcd)),
            new("L_F", F(linecd)), new("L_V", V(linecd)),
            new("W_F", F(workcd)), new("W_V", V(workcd)),
            new("Q_F", F(search)), new("Q_V", string.IsNullOrWhiteSpace(search) ? DBNull.Value : "%" + search.Trim() + "%")
        };

        // Lọc NV xác nhận chỉ thêm :WK_V khi câu SQL có dùng (BindByName: thừa tham số là lỗi ORA-01036)
        List<OracleParameter> PsW() { var l = Ps(); if (wkWhere.Contains(":WK_V")) l.Add(new("WK_V", wk)); return l; }

        var summary = await _db.ExecuteQueryAsync($@"
            SELECT K.STATUS, K.IS_STAFF, COUNT(*) N FROM HRMS.HR_EVAL_CASE K {where.Replace("AND (:S_F IS NULL OR K.STATUS = :S_V)", "").Replace("AND (:G_F IS NULL OR K.IS_STAFF = :G_V)", "")}{wkWhere}
             GROUP BY K.STATUS, K.IS_STAFF",
            r => new { STATUS = r["STATUS"].ToString(), IS_STAFF = r["IS_STAFF"].ToString() == "Y", N = Convert.ToInt32(r["N"]) },
            PsW().Where(p => p.ParameterName is not ("S_F" or "S_V" or "G_F" or "G_V")).ToArray());

        // Đếm theo trạng thái NV xác nhận — cùng bộ lọc, trừ chính ô lọc NV xác nhận
        var wkSummary = !wkReady ? null : await _db.ExecuteQueryAsync($@"
            SELECT NVL(K.WK_STATUS, 'NONE') WK, COUNT(*) N FROM HRMS.HR_EVAL_CASE K {where}
             GROUP BY NVL(K.WK_STATUS, 'NONE')",
            r => (object)new { WK = r["WK"].ToString(), N = Convert.ToInt32(r["N"]) }, Ps().ToArray());

        int total = (await _db.ExecuteQueryAsync($"SELECT COUNT(*) N FROM HRMS.HR_EVAL_CASE K {where}{wkWhere}",
            r => Convert.ToInt32(r["N"]), PsW().ToArray())).FirstOrDefault();

        // Cột NV xác nhận: WK_SEND_ON = ngày job gửi (END-ASK); WK_PAST = chưa gửi mà đã qua END-DUE (job không tự gửi nữa);
        // WK_CAN_RESEND = HR được bấm "Gửi lại" (đang chờ / không phản hồi / chưa gửi nhưng đã tới mốc)
        string wkCols = !wkReady ? "" : $@",
                           K.WK_STATUS, K.WK_DUE, K.WK_ANSWER_DT, K.WK_SENT_DT, K.WK_ROUND, K.END_DATE - :ASK WK_SEND_ON,
                           (SELECT COUNT(*) FROM HRMS.HR_EVAL_CASE_LOG G WHERE G.CASE_ID = K.ID AND G.ACTION IN ('WK_AGREE','WK_DISAGREE')) WK_ANSWERS,
                           CASE WHEN K.WK_STATUS IS NULL AND TRUNC(SYSDATE) > K.END_DATE - :DUE THEN 'Y' ELSE 'N' END WK_PAST,
                           CASE WHEN K.WK_STATUS IS NULL AND {EmpEvalWorkerConfirmService.HoldSql} THEN 'Y' ELSE 'N' END WK_HOLD,
                           CASE WHEN K.FORM_TYPE = 'RENEW' AND K.STATUS <> 'CANCELLED' AND {EmpEvalWorkerConfirmService.ActiveSql}
                                 AND (K.WK_STATUS IN ('PENDING','NORESP') OR (K.WK_STATUS IS NULL AND NVL(K.FINAL_RESULT, '-') <> 'NOT_RENEW'
                                      AND (TRUNC(SYSDATE) >= K.END_DATE - :ASK OR {EmpEvalWorkerConfirmService.HoldSql})))
                                THEN 'Y' ELSE 'N' END WK_CAN_RESEND";

        var ps = PsW();
        if (wkReady) { ps.Add(new OracleParameter("ASK", wkAsk)); ps.Add(new OracleParameter("DUE", wkDue)); }
        ps.Add(new OracleParameter("R_MIN", (page - 1) * pageSize));
        ps.Add(new OracleParameter("R_MAX", page * pageSize));
        var rows = await _db.ExecuteQueryAsync($@"
            SELECT * FROM (
                SELECT Q.*, ROW_NUMBER() OVER (ORDER BY Q.END_DATE, Q.DEPTCD, Q.LINECD, Q.WORKCD, Q.EMPCD) RN FROM (
                    SELECT K.ID, K.FORM_TYPE, K.EMPCD, E.CNAME, K.DEPTCD, K.LINECD, K.WORKCD, B.DEPTNM DEPT_NAME, B.TEAMNM LINE_NAME, B.WORKNM WORK_NAME,
                           K.IS_STAFF, K.CONTRACT_ST, K.END_DATE, K.CONTRACT_SEQ, K.NEXT_TERM, K.STATUS, K.HR_SCORE, K.HR_PASS,
                           K.LONG_LEAVE, K.MGR_AGREE, K.MGR_SCORE, K.FINAL_RESULT, K.SENT_DT, K.RULESET_ID,
                           -- có cấp Đồng ý tái ký dù điểm tiêu chí < ngưỡng (dữ liệu trước 02/12) -> HR chốt riêng
                           CASE WHEN K.FORM_TYPE = 'RENEW' AND EXISTS (
                               SELECT 1 FROM HRMS.HR_EVAL_CASE_LEVEL L2, HRMS.HR_EVAL_RULESET R2
                                WHERE L2.CASE_ID = K.ID AND R2.ID = K.RULESET_ID AND L2.STATUS = 'DONE' AND L2.AGREE = 'Y'
                                  AND L2.MGR_SCORE < NVL(R2.PASS_MANAGER, 80)) THEN 'Y' ELSE 'N' END MGR_BAD,
                           (SELECT COUNT(*) FROM HRMS.HR_EVAL_ASSIGN A JOIN HRMS.ECM100 P ON P.EMPCD = A.EMPCD AND P.JEAJIKGB = 'Y'
                             WHERE A.DEPTCD = K.DEPTCD AND A.LINECD = K.LINECD AND A.WORKCD = K.WORKCD
                               AND (A.LEVEL_CD <> 'EXPAT' OR K.IS_STAFF = 'Y')) ASSIGNED_LEVELS{wkCols}
                      FROM HRMS.HR_EVAL_CASE K
                      JOIN HRMS.ECM100 E ON E.EMPCD = K.EMPCD
                      LEFT JOIN (SELECT DEPTCD, LINECD, WORKCD, MAX(DEPTNM) DEPTNM, MAX(TEAMNM) TEAMNM, MAX(WORKNM) WORKNM FROM HRMS.EAM410
                                  GROUP BY DEPTCD, LINECD, WORKCD) B
                             ON B.DEPTCD = K.DEPTCD AND B.LINECD = K.LINECD AND B.WORKCD = K.WORKCD
                    {where}{wkWhere}
                ) Q
            ) WHERE RN > :R_MIN AND RN <= :R_MAX",
            r =>
            {
              var row = new Dictionary<string, object?>
              {
                ["ID"] = Convert.ToInt32(r["ID"]), ["FORM_TYPE"] = r["FORM_TYPE"].ToString(),
                ["EMPCD"] = r["EMPCD"].ToString(), ["CNAME"] = Str(r["CNAME"]),
                ["DEPTCD"] = Str(r["DEPTCD"]), ["LINECD"] = Str(r["LINECD"]), ["WORKCD"] = Str(r["WORKCD"]),
                ["DEPT_NAME"] = Str(r["DEPT_NAME"]), ["LINE_NAME"] = Str(r["LINE_NAME"]), ["WORK_NAME"] = Str(r["WORK_NAME"]),
                ["IS_STAFF"] = Str(r["IS_STAFF"]) == "Y",
                ["CONTRACT_ST"] = DateStr(r["CONTRACT_ST"]), ["END_DATE"] = DateStr(r["END_DATE"]),
                ["CONTRACT_SEQ"] = r["CONTRACT_SEQ"] == DBNull.Value ? null : Convert.ToInt32(r["CONTRACT_SEQ"]),
                ["NEXT_TERM"] = Str(r["NEXT_TERM"]), ["STATUS"] = r["STATUS"].ToString(),
                ["HR_SCORE"] = r["HR_SCORE"] == DBNull.Value ? null : Convert.ToDecimal(r["HR_SCORE"]),
                ["HR_PASS"] = Str(r["HR_PASS"]), ["LONG_LEAVE"] = Str(r["LONG_LEAVE"]) == "Y",
                ["MGR_AGREE"] = Str(r["MGR_AGREE"]),
                ["MGR_SCORE"] = r["MGR_SCORE"] == DBNull.Value ? null : Convert.ToDecimal(r["MGR_SCORE"]),
                ["FINAL_RESULT"] = Str(r["FINAL_RESULT"]), ["SENT_DT"] = DateStr(r["SENT_DT"]),
                ["ASSIGNED_LEVELS"] = Convert.ToInt32(r["ASSIGNED_LEVELS"]),
                ["MGR_BAD"] = r["MGR_BAD"].ToString() == "Y",
                ["RULESET_ID"] = Convert.ToInt32(r["RULESET_ID"])
              };
              if (wkReady)
              {
                  row["WK_STATUS"] = Str(r["WK_STATUS"]);
                  row["WK_DUE"] = DateTimeStr(r["WK_DUE"]);
                  row["WK_ANSWER_DT"] = DateTimeStr(r["WK_ANSWER_DT"]);
                  row["WK_SENT_DT"] = DateTimeStr(r["WK_SENT_DT"]);
                  row["WK_ROUND"] = r["WK_ROUND"] == DBNull.Value ? null : Convert.ToInt32(r["WK_ROUND"]);
                  row["WK_SEND_ON"] = DateStr(r["WK_SEND_ON"]);
                  row["WK_ANSWERS"] = Convert.ToInt32(r["WK_ANSWERS"]);
                  row["WK_PAST"] = r["WK_PAST"].ToString() == "Y";
                  row["WK_HOLD"] = r["WK_HOLD"].ToString() == "Y";
                  row["WK_CAN_RESEND"] = r["WK_CAN_RESEND"].ToString() == "Y";
              }
              return row;
            },
            ps.ToArray());

        foreach (var row in rows) AddNextPeriod(row);

        // Các cấp của hồ sơ trong trang (không dùng LISTAGG — Oracle 10g)
        if (rows.Count > 0)
        {
            var ids = rows.Select(r => (int)r["ID"]!).ToList();
            var levels = new List<ListLevel>();
            foreach (var chunk in ids.Chunk(500))   // Oracle: IN tối đa 1000 phần tử ("Chọn tất cả" lấy tới 2000 hồ sơ)
            {
                var lp = chunk.Select((id, i) => new OracleParameter($"I{i}", id)).ToArray();
                levels.AddRange(await _db.ExecuteQueryAsync($@"
                    SELECT CASE_ID, SEQ, LEVEL_CD, EMPCD, STATUS, AGREE, DUE_DT, MGR_SCORE FROM HRMS.HR_EVAL_CASE_LEVEL
                     WHERE CASE_ID IN ({string.Join(",", lp.Select(p => ":" + p.ParameterName))}) ORDER BY CASE_ID, SEQ",
                    r => new ListLevel(Convert.ToInt32(r["CASE_ID"]), Convert.ToInt32(r["SEQ"]), r["LEVEL_CD"].ToString(),
                        r["EMPCD"].ToString(), r["STATUS"].ToString(), Str(r["AGREE"]), DateStr(r["DUE_DT"]),
                        r["MGR_SCORE"] == DBNull.Value ? null : Convert.ToDecimal(r["MGR_SCORE"])), lp));
            }
            var rsCache = new Dictionary<int, EvalRuleset?>();
            EvalRuleset? curRs = null;   // cách quyết định theo quy tắc hiện hành (cả trang cùng 1 loại đánh giá)
            foreach (var row in rows)
            {
                var lvs = levels.Where(l => l.CASE_ID == (int)row["ID"]!).ToList();
                row["LEVELS"] = lvs;
                // Đề xuất của hệ thống cho hồ sơ chờ HR chốt (null = HR xem, kèm lý do)
                if ((string?)row["STATUS"] != "WAITING_HR") continue;
                int rid = (int)row["RULESET_ID"]!;
                curRs ??= await _rules.GetCurrentAsync(form);
                if (!rsCache.TryGetValue(rid, out var rs)) rsCache[rid] = rs = await _rules.GetForDecisionAsync(rid, form, curRs);
                if (rs == null) continue;
                var oc = EmpEvalDecision.Decide(rs, (string)row["FORM_TYPE"]!, (bool)row["IS_STAFF"]!, (string?)row["HR_PASS"], (decimal?)row["HR_SCORE"],
                    lvs.Select(l => new EmpEvalDecision.Level(l.SEQ, l.LEVEL_CD!, l.STATUS!, l.AGREE, l.MGR_SCORE)));
                row["SUGGEST"] = oc.Result; row["SUGGEST_REASON"] = oc.Reason;
            }
        }

        return new { success = true, total, page, page_size = pageSize, total_pages = (int)Math.Ceiling(total / (double)pageSize), summary, data = rows,
                     wkReady, wkSummary };
    }

    // Hệ thống quyết định cho 1 hồ sơ theo cài đặt HR trên bộ quy tắc của hồ sơ (EmpEvalDecision)
    public async Task<EmpEvalDecision.Outcome> DecideAsync(int caseId, OracleTxScope? tx = null)
    {
        const string hs = "SELECT FORM_TYPE, IS_STAFF, HR_SCORE, HR_PASS, RULESET_ID FROM HRMS.HR_EVAL_CASE WHERE ID = :C";
        const string ls = "SELECT SEQ, LEVEL_CD, STATUS, AGREE, MGR_SCORE FROM HRMS.HR_EVAL_CASE_LEVEL WHERE CASE_ID = :C";
        Func<System.Data.IDataReader, (string Form, bool Staff, decimal? Hr, string? Pass, int Rid)> mh = r =>
            (r["FORM_TYPE"].ToString()!, Str(r["IS_STAFF"]) == "Y", r["HR_SCORE"] == DBNull.Value ? null : Convert.ToDecimal(r["HR_SCORE"]),
             Str(r["HR_PASS"]), Convert.ToInt32(r["RULESET_ID"]));
        Func<System.Data.IDataReader, EmpEvalDecision.Level> ml = r =>
            new(Convert.ToInt32(r["SEQ"]), r["LEVEL_CD"].ToString()!, r["STATUS"].ToString()!, Str(r["AGREE"]),
                r["MGR_SCORE"] == DBNull.Value ? null : Convert.ToDecimal(r["MGR_SCORE"]));
        var h = (tx == null ? await _db.ExecuteQueryAsync(hs, mh, new OracleParameter("C", caseId))
                            : await _db.ExecuteQueryAsync(tx, hs, mh, new OracleParameter("C", caseId))).First();
        var lv = tx == null ? await _db.ExecuteQueryAsync(ls, ml, new OracleParameter("C", caseId))
                            : await _db.ExecuteQueryAsync(tx, ls, ml, new OracleParameter("C", caseId));
        var rules = await _rules.GetForDecisionAsync(h.Rid, h.Form);   // cách quyết định theo quy tắc hiện hành
        if (rules == null) return new(null, "Không tìm thấy bộ quy tắc của hồ sơ");
        return EmpEvalDecision.Decide(rules, h.Form, h.Staff, h.Pass, h.Hr, lv);
    }

    public async Task<object?> DetailAsync(int caseId)
    {
        var head = (await _db.ExecuteQueryAsync(@"
            SELECT K.*, E.CNAME, B.DEPTNM DEPT_NAME, B.TEAMNM LINE_NAME, B.WORKNM WORK_NAME,
                   -- Công việc thực hiện (như trang Hồ sơ): ECM100.INTEREST -> EAM420.TEN; ảnh minh hoạ theo mã này
                   E.INTEREST JOB_CD, J.TEN JOB_NAME,
                   CASE WHEN K.FORM_TYPE = 'RENEW' AND EXISTS (
                   SELECT 1 FROM HRMS.HR_EVAL_CASE_LEVEL L2, HRMS.HR_EVAL_RULESET R2
                    WHERE L2.CASE_ID = K.ID AND R2.ID = K.RULESET_ID AND L2.STATUS = 'DONE' AND L2.AGREE = 'Y'
                      AND L2.MGR_SCORE < NVL(R2.PASS_MANAGER, 80)) THEN 'Y' ELSE 'N' END MGR_BAD
              FROM HRMS.HR_EVAL_CASE K
              JOIN HRMS.ECM100 E ON E.EMPCD = K.EMPCD
              LEFT JOIN (SELECT DEPTCD, LINECD, WORKCD, MAX(DEPTNM) DEPTNM, MAX(TEAMNM) TEAMNM, MAX(WORKNM) WORKNM FROM HRMS.EAM410
                          GROUP BY DEPTCD, LINECD, WORKCD) B
                     ON B.DEPTCD = K.DEPTCD AND B.LINECD = K.LINECD AND B.WORKCD = K.WORKCD
              LEFT JOIN (SELECT STT, TEN, ROW_NUMBER() OVER (PARTITION BY STT ORDER BY MONTHID DESC) RN
                           FROM HRMS.EAM420 WHERE TEN IS NOT NULL) J ON J.STT = E.INTEREST AND J.RN = 1
             WHERE K.ID = :C",
            r =>
            {
                var d = new Dictionary<string, object?>();
                for (int i = 0; i < r.FieldCount; i++)
                {
                    var v = r.GetValue(i);
                    d[r.GetName(i)] = v == DBNull.Value ? null : v is DateTime dt ? dt.ToString("yyyy-MM-dd HH:mm") : v;
                }
                return d;
            },
            new OracleParameter("C", caseId))).FirstOrDefault();
        if (head == null) return null;
        AddNextPeriod(head);
        // NV xác nhận tái ký (10/12/2026): K.* đã có sẵn cột WK_* sau DDL; tính thêm HR được "Gửi lại" không — giống ListAsync
        bool wkReady = head["FORM_TYPE"]?.ToString() == "RENEW" && await EmpEvalWorkerConfirmService.ReadyAsync(_db, _config);
        if (wkReady)
        {
            // Ngày dự kiến gửi (END-ASK) + đã qua mốc END-DUE mà chưa gửi — như danh sách (phiếu chưa gửi hiện đúng ngày)
            var mk = (await _db.ExecuteQueryAsync(@"
                SELECT K.END_DATE - :ASK SEND_ON, CASE WHEN K.WK_STATUS IS NULL AND TRUNC(SYSDATE) > K.END_DATE - :DUE THEN 'Y' ELSE 'N' END PAST
                  FROM HRMS.HR_EVAL_CASE K WHERE K.ID = :C",
                r => (On: DateStr(r["SEND_ON"]), Past: r["PAST"].ToString() == "Y"),
                new OracleParameter("ASK", EmpEvalWorkerConfirmService.AskDaysOf(_config)),
                new OracleParameter("DUE", EmpEvalWorkerConfirmService.DueDaysOf(_config)),
                new OracleParameter("C", caseId))).FirstOrDefault();
            head["WK_SEND_ON"] = mk.On;
            head["WK_PAST"] = mk.Past;
            head["WK_HOLD"] = (await _db.ExecuteQueryAsync($@"
                SELECT CASE WHEN K.WK_STATUS IS NULL AND {EmpEvalWorkerConfirmService.HoldSql} THEN 'Y' ELSE 'N' END F FROM HRMS.HR_EVAL_CASE K WHERE K.ID = :C",
                r => r["F"].ToString(), new OracleParameter("C", caseId))).FirstOrDefault() == "Y";
            head["WK_CAN_RESEND"] = (await _db.ExecuteQueryAsync($@"
                SELECT CASE WHEN K.STATUS <> 'CANCELLED' AND {EmpEvalWorkerConfirmService.ActiveSql}
                             AND (K.WK_STATUS IN ('PENDING','NORESP') OR (K.WK_STATUS IS NULL AND NVL(K.FINAL_RESULT, '-') <> 'NOT_RENEW'
                                  AND (TRUNC(SYSDATE) >= K.END_DATE - :ASK OR {EmpEvalWorkerConfirmService.HoldSql})))
                            THEN 'Y' ELSE 'N' END F
                  FROM HRMS.HR_EVAL_CASE K JOIN HRMS.ECM100 E ON E.EMPCD = K.EMPCD WHERE K.ID = :C",
                r => r["F"].ToString(), new OracleParameter("ASK", EmpEvalWorkerConfirmService.AskDaysOf(_config)),
                new OracleParameter("C", caseId))).FirstOrDefault() == "Y";
        }

        var p = () => new OracleParameter("C", caseId);
        var items = await _db.ExecuteQueryAsync(@"
            SELECT ITEM_CD, PERIOD_FROM, PERIOD_TO, CNT, SCORE, RULE_TEXT FROM HRMS.HR_EVAL_CASE_ITEM WHERE CASE_ID = :C",
            r => new
            {
                ITEM_CD = r["ITEM_CD"].ToString(), ITEM_NAME = EmpEvalRuleService.ItemName(r["ITEM_CD"].ToString()!),
                PERIOD_FROM = DateStr(r["PERIOD_FROM"]), PERIOD_TO = DateStr(r["PERIOD_TO"]),
                CNT = r["CNT"] == DBNull.Value ? 0 : Convert.ToDecimal(r["CNT"]),
                SCORE = r["SCORE"] == DBNull.Value ? 0 : Convert.ToDecimal(r["SCORE"]),
                RULE_TEXT = Str(r["RULE_TEXT"])
            }, p());
        var days = await _db.ExecuteQueryAsync(@"
            SELECT ID, ITEM_CD, DAT, KIND, VAL, MINUS_PT, NOTE, EXCLUDED, IS_MANUAL FROM HRMS.HR_EVAL_CASE_DAY WHERE CASE_ID = :C ORDER BY ITEM_CD, DAT",
            r => new
            {
                ID = Convert.ToInt32(r["ID"]), ITEM_CD = r["ITEM_CD"].ToString(), DAT = DateStr(r["DAT"]), KIND = Str(r["KIND"]),
                VAL = r["VAL"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(r["VAL"]),
                MINUS = r["MINUS_PT"] == DBNull.Value ? 0 : Convert.ToDecimal(r["MINUS_PT"]),
                NOTE = Str(r["NOTE"]), EXCLUDED = Str(r["EXCLUDED"]) == "Y", IS_MANUAL = Str(r["IS_MANUAL"]) == "Y"
            }, p());
        var levels = await _db.ExecuteQueryAsync(@"
            SELECT L.SEQ, L.LEVEL_CD, L.EMPCD, E.CNAME, L.STATUS, L.START_DT, L.DUE_DT, L.DONE_DT, L.AGREE, L.MGR_SCORE,
                   L.CONFIRM_ALL, L.REMARK, L.AUTO_NOTE
              FROM HRMS.HR_EVAL_CASE_LEVEL L LEFT JOIN HRMS.ECM100 E ON E.EMPCD = L.EMPCD
             WHERE L.CASE_ID = :C ORDER BY L.SEQ",
            r => new
            {
                SEQ = Convert.ToInt32(r["SEQ"]), LEVEL_CD = r["LEVEL_CD"].ToString(), EMPCD = r["EMPCD"].ToString(), CNAME = Str(r["CNAME"]),
                STATUS = r["STATUS"].ToString(), START_DT = DateTimeStr(r["START_DT"]), DUE_DT = DateTimeStr(r["DUE_DT"]),
                DONE_DT = DateTimeStr(r["DONE_DT"]), AGREE = Str(r["AGREE"]),
                MGR_SCORE = r["MGR_SCORE"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(r["MGR_SCORE"]),
                CONFIRM_ALL = Str(r["CONFIRM_ALL"]) == "Y", REMARK = Str(r["REMARK"]), AUTO_NOTE = Str(r["AUTO_NOTE"])
            }, p());
        var answers = await _db.ExecuteQueryAsync(
            "SELECT LEVEL_SEQ, CRIT_SEQ, VAL FROM HRMS.HR_EVAL_CASE_ANSWER WHERE CASE_ID = :C ORDER BY LEVEL_SEQ, CRIT_SEQ",
            r => new { LEVEL_SEQ = Convert.ToInt32(r["LEVEL_SEQ"]), CRIT_SEQ = Convert.ToInt32(r["CRIT_SEQ"]), VAL = Convert.ToDecimal(r["VAL"]) }, p());
        var tasks = await _db.ExecuteQueryAsync(
            "SELECT SEQ, TASK_NAME, TASK_DETAIL, TASK_NAME_EN, TASK_DETAIL_EN FROM HRMS.HR_EVAL_CASE_TASK WHERE CASE_ID = :C ORDER BY SEQ",
            r => new { SEQ = Convert.ToInt32(r["SEQ"]), TASK_NAME = Str(r["TASK_NAME"]), TASK_DETAIL = Str(r["TASK_DETAIL"]),
                       TASK_NAME_EN = Str(r["TASK_NAME_EN"]), TASK_DETAIL_EN = Str(r["TASK_DETAIL_EN"]) }, p());
        var logs = await _db.ExecuteQueryAsync(@"
            SELECT G.ACTION, G.LEVEL_SEQ, G.DETAIL, G.ACTOR_EMPCD, G.INST_DT, E.CNAME ACTOR_NAME
              FROM HRMS.HR_EVAL_CASE_LOG G LEFT JOIN HRMS.ECM100 E ON E.EMPCD = G.ACTOR_EMPCD
             WHERE G.CASE_ID = :C ORDER BY G.ID DESC",
            r => new
            {
                ACTION = r["ACTION"].ToString(), LEVEL_SEQ = r["LEVEL_SEQ"] == DBNull.Value ? (int?)null : Convert.ToInt32(r["LEVEL_SEQ"]),
                DETAIL = Str(r["DETAIL"]), ACTOR_EMPCD = Str(r["ACTOR_EMPCD"]), INST_DT = DateTimeStr(r["INST_DT"]),
                ACTOR_NAME = Str(r["ACTOR_NAME"])   // VNI — phiếu in ghi rõ họ tên HR chốt (12/12/2026)
            }, p());
        var rules = await _rules.GetByIdAsync(Convert.ToInt32(head["RULESET_ID"]));

        var st = head["STATUS"]?.ToString();
        var suggest = st == "WAITING_HR" ? await DecideAsync(caseId) : null;
        // Kết luận quản lý theo cách gộp HIỆN HÀNH (MGR_AGG) — MGR_AGREE/MGR_SCORE trên hồ sơ chỉ là của cấp chấm gần nhất
        var dec = await _rules.GetForDecisionAsync(Convert.ToInt32(head["RULESET_ID"]), head["FORM_TYPE"]!.ToString()!);
        var concl = dec == null ? null : EmpEvalDecision.Conclude(dec, head["FORM_TYPE"]!.ToString()!,
            levels.Select(l => new EmpEvalDecision.Level(l.SEQ, l.LEVEL_CD!, l.STATUS!, l.AGREE, l.MGR_SCORE))).C;
        return new { head, items, days, levels, answers, tasks, logs, criteria = rules?.CRITERIA, passManager = rules?.PASS_MANAGER, wkReady,
                     // % mỗi mức (kiểu chấm nằm ở từng câu — criteria[].SCALE_TYPE, 24/12/2026)
                     scalePcts = rules == null ? null : new { L4 = EmpEvalRuleService.PctsFor(rules, "L4"), L5 = EmpEvalRuleService.PctsFor(rules, "L5") },
                     // ngưỡng đạt điểm nhân sự của hồ sơ (văn phòng / công nhân) — trang chấm ghi "Đạt (≥ 60)" cho quản lý dễ hiểu
                     passHr = head["IS_STAFF"]?.ToString() == "Y" ? rules?.PASS_STAFF : rules?.PASS_WORKER,
                     bonusMax = rules?.BONUS_MAX,   // trần điểm cộng của phiên bản hồ sơ — hiện cạnh ô HR cộng tay
                     concl = concl == null ? null : new { agree = concl.Agree, score = concl.Score, text = concl.Text },
                     suggest = suggest == null ? null : new { result = suggest.Result, reason = suggest.Reason } };
    }

    // ════════════════════════════════════════════════════════════════════
    //  THÔNG BÁO + LOG
    // ════════════════════════════════════════════════════════════════════

    internal static void AddNotify(Dictionary<string, (int Count, DateTime Due, string Form)> map, string emp, DateTime due, string form)
    {
        map[emp] = map.TryGetValue(emp, out var x)
            ? (x.Count + 1, due < x.Due ? due : x.Due, x.Form == form ? form : "MIXED")
            : (1, due, form);
    }

    // Gộp 1 thông báo / người chấm (HR gửi 300 hồ sơ thì mỗi quản lý nhận 1 tin "có N hồ sơ")
    internal async Task NotifyTodoAsync(Dictionary<string, (int Count, DateTime Due, string Form)> map)
    {
        if (map.Count == 0) return;
        var can = NotifyFilter();
        foreach (var (emp, x) in map)
        {
            if (!can(emp)) continue;
            try
            {
                var ph = new Dictionary<string, string>
                {
                    ["count"] = x.Count.ToString(),
                    ["formName"] = x.Form switch { "RENEW" => "tái ký hợp đồng", "PROBATION" => "thử việc", _ => "tái ký / thử việc" },
                    ["dueDate"] = x.Due.ToString("dd/MM/yyyy")
                };
                var phEn = new Dictionary<string, string>(ph)
                {
                    ["formNameEn"] = x.Form switch { "RENEW" => "contract renewal", "PROBATION" => "probation", _ => "renewal / probation" }
                };
                var (title, body, titleEn, bodyEn) = await _noti.GetTemplateAsync("EVAL_TODO", ph, phEn);
                await _noti.SendNotificationAsync(new SendNotificationRequest
                {
                    TITLE = title, BODY = body, TITLE_EN = titleEn, BODY_EN = bodyEn,
                    NOTI_TYPE = "EMPCD", TARGET_VAL = emp, LINK_ACTION = "EVAL_TODO", CREATED_BY = "SYSTEM"
                });
            }
            catch (Exception ex) { Console.WriteLine($"[EmpEval] notify {emp} failed: {ex.Message}"); }
        }
    }

    // Test local dùng DB thật -> ngoài Production chỉ báo EmpEval:NotifyTestEmpCds
    private Func<string, bool> NotifyFilter()
    {
        var allow = (_config["EmpEval:NotifyTestEmpCds"] ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
        return emp => _env.IsProduction() || allow.Contains(emp);
    }

    // Báo người vừa được phân công chấm (25/12/2026, mẫu EVAL_ASSIGNED) — gọi SAU commit từ trang Phân công (gán tay / Excel)
    // và Chuyển giao. byEmp: người MỚI vào ô -> các ô (tổ + cấp); 1 người nhiều ô gộp 1 tin. Lỗi không làm hỏng việc đã lưu.
    public async Task NotifyAssignedAsync(Dictionary<string, List<(string D, string L, string W, string Lv)>> byEmp)
    {
        try
        {
            var can = NotifyFilter();
            var targets = byEmp.Where(x => x.Value.Count > 0 && can(x.Key)).ToList();
            if (targets.Count == 0 || !await _noti.IsTemplateActiveAsync("EVAL_ASSIGNED")) return;
            var names = (await _db.ExecuteQueryAsync(
                "SELECT DEPTCD, LINECD, WORKCD, MAX(TEAMNM) LN, MAX(WORKNM) WN FROM HRMS.EAM410 GROUP BY DEPTCD, LINECD, WORKCD",
                r => (K: $"{r["DEPTCD"]}|{r["LINECD"]}|{r["WORKCD"]}", N: $"{Str(r["LN"])} · {Str(r["WN"])}".Trim(' ', '·'))))
                .GroupBy(x => x.K).ToDictionary(g => g.Key, g => g.First().N);
            foreach (var (emp, cells) in targets)
            {
                try
                {
                    var teams = cells.Select(c => $"{(names.GetValueOrDefault($"{c.D}|{c.L}|{c.W}") is { Length: > 0 } n ? n : $"{c.L} · {c.W}")} ({EmpEvalDecision.LvName.GetValueOrDefault(c.Lv, c.Lv)})")
                                     .Distinct().ToList();
                    string list = string.Join(", ", teams.Take(3)), more = teams.Count > 3 ? $" (+{teams.Count - 3})" : "";
                    var ph = new Dictionary<string, string> { ["count"] = teams.Count.ToString(), ["teams"] = list + more };
                    var (title, body, titleEn, bodyEn) = await _noti.GetTemplateAsync("EVAL_ASSIGNED", ph);
                    await _noti.SendNotificationAsync(new SendNotificationRequest
                    {
                        TITLE = title, BODY = body, TITLE_EN = titleEn, BODY_EN = bodyEn,
                        NOTI_TYPE = "EMPCD", TARGET_VAL = emp, LINK_ACTION = "EVAL_ASSIGNED", CREATED_BY = "SYSTEM"
                    });
                }
                catch (Exception ex) { Console.WriteLine($"[EmpEval] notify assigned {emp} failed: {ex.Message}"); }
            }
        }
        catch (Exception ex) { Console.WriteLine($"[EmpEval] notify assigned failed: {ex.Message}"); }
    }

    internal async Task LogAsync(OracleTxScope? tx, int caseId, string action, int? levelSeq, string detail, string actor)
    {
        const string sql = @"
            INSERT INTO HRMS.HR_EVAL_CASE_LOG (CASE_ID, ACTION, LEVEL_SEQ, DETAIL, ACTOR_EMPCD)
            VALUES (:C, :A, :L, :D, :ACT)";
        var ps = new[]
        {
            new OracleParameter("C", caseId), new OracleParameter("A", action),
            new OracleParameter("L", (object?)levelSeq ?? DBNull.Value),
            new OracleParameter("D", OracleDbType.NVarchar2) { Value = Cut(detail, 1000) },
            new OracleParameter("ACT", actor)
        };
        if (tx == null) await _db.ExecuteNonQueryAsync(sql, ps);
        else await _db.ExecuteNonQueryAsync(tx, sql, ps);
    }

    // HĐ tiếp theo (bảng HR 28/11: "thể hiện thời gian kết thúc HĐ, loại HĐ và thời hạn tiếp theo"):
    // bắt đầu = ngày hết hạn + 1; 1Y..5Y tính ngày kết thúc, KXD (không thời hạn) để trống.
    // Thử việc đạt: HĐ 1 năm kể từ ngày hết thử việc + 1.
    public static (string From, string? To) NextPeriod(DateTime end, string? term)
    {
        var from = end.Date.AddDays(1);
        DateTime? to = term is { Length: 2 } && term[1] == 'Y' && char.IsDigit(term[0])
            ? from.AddYears(term[0] - '0').AddDays(-1) : null;
        return (from.ToString("yyyy-MM-dd"), to?.ToString("yyyy-MM-dd"));
    }

    // Gắn NEXT_FROM / NEXT_TO vào 1 dòng dữ liệu đã có END_DATE (chuỗi yyyy-MM-dd...) + NEXT_TERM
    internal static void AddNextPeriod(Dictionary<string, object?> row)
    {
        if (row.GetValueOrDefault("END_DATE") is not string e || e.Length < 10 || !DateTime.TryParse(e[..10], out var end)) return;
        var (from, to) = NextPeriod(end, row.GetValueOrDefault("NEXT_TERM") as string);
        row["NEXT_FROM"] = from;
        row["NEXT_TO"] = to;
    }

    // ── helpers ──
    private static string? Str(object v) => v == DBNull.Value ? null : v.ToString();
    private static string? DateStr(object v) => v == DBNull.Value ? null : ((DateTime)v).ToString("yyyy-MM-dd");
    private static string? DateTimeStr(object v) => v == DBNull.Value ? null : ((DateTime)v).ToString("yyyy-MM-dd HH:mm");
    private static object F(string? s) => string.IsNullOrWhiteSpace(s) ? DBNull.Value : "Y";
    private static object V(string? s) => string.IsNullOrWhiteSpace(s) ? DBNull.Value : s.Trim();
    private static string? Cut(string? s, int max) => s == null ? null : s.Length <= max ? s : s[..max];
}
