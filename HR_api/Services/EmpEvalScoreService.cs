using HR_api.Data;
using HR_api.Models.EmpEval;
using Oracle.ManagedDataAccess.Client;

namespace HR_api.Services;

// Tính ĐIỂM NHÂN SỰ cho đánh giá tái ký HĐ — lấy dữ liệu ERP theo bộ quy tắc (EmpEvalRuleService).
// Mặc định theo bảng chỉ số HR 28/11/2026 (DANH_GIA_NV_PHAN_TICH.txt mục 6):
//   KP          end date - 180: mỗi ngày trừ 20, quá 3 ngày = 0
//   Kỷ luật     end date - 365: KL 3 tháng trừ 20, KL 6 tháng trừ 50 / lần
//               (bỏ mã 20.3.68 "không tăng lương định kỳ" + mã nghỉ KP %.2.4 / %.3.6 vì đã tính ở mục KP)
//   Trễ / sớm   end date - 180: mỗi ngày có phút trễ+sớm (EBM200.T_EL) <= 5 phút trừ 10, > 5 phút trừ 20;
//               KHÔNG tính ngày có đăng ký: ra cổng (GATE_PASS), nghỉ / công tác (EFM410 hoặc đơn app đã duyệt)
//   Chuyên cần  end date - 365: 100 - (ngày CP + KP) / 312 x 100
// Mỗi mục kẹp 0..100. Điểm nhân sự = trung bình các mục đang bật. Dưới ngưỡng mới rớt (60 công nhân / 70 A01001).
public class EmpEvalScoreService
{

    private readonly OracleService _db;
    public EmpEvalScoreService(OracleService db) => _db = db;

    // windowMode: RULE (theo từng mục, mặc định) | CONTRACT (toàn thời hạn HĐ) | 6M (6 tháng gần nhất)
    public async Task<EvalHrScore> ComputeAsync(EvalRuleset rules, string empcd, DateTime endDate,
                                                string windowMode = "RULE", DateTime? contractStart = null)
    {
        var emp = (await _db.ExecuteQueryAsync(
            "SELECT DEPTCD FROM HRMS.ECM100 WHERE EMPCD = :E",
            r => r["DEPTCD"] == DBNull.Value ? null : r["DEPTCD"].ToString(),
            new OracleParameter("E", empcd))).FirstOrDefault();
        bool isStaff = EmpEvalRuleService.IsStaffDept(rules, emp);   // phòng văn phòng do HR đặt (mặc định A01001)

        // Dữ liệu chấm công hôm nay chưa chốt -> chỉ lấy tới hôm qua
        var to = (endDate.Date < DateTime.Today ? endDate.Date : DateTime.Today.AddDays(-1));

        var result = new EvalHrScore
        {
            EMPCD = empcd, DEPTCD = emp, IS_STAFF = isStaff, END_DATE = endDate.ToString("yyyy-MM-dd"),
            RULESET_ID = rules.ID, VERSION_NO = rules.VERSION_NO,
            PASS_LINE = isStaff ? rules.PASS_STAFF : rules.PASS_WORKER
        };

        foreach (var item in rules.ITEMS.Where(i => i.IS_ACTIVE).OrderBy(i => i.SORT_ORDER))
        {
            DateTime from = windowMode switch
            {
                "CONTRACT" when contractStart.HasValue => contractStart.Value.Date,
                "6M" => to.AddMonths(-6),     // 6 tháng dữ liệu gần nhất (hồ sơ tạo trước ngày hết HĐ nên không lùi từ ngày hết HĐ)
                _    => endDate.Date.AddDays(-item.WINDOW_DAYS)
            };
            var s = item.ITEM_CD switch
            {
                "KP"          => await KpAsync(item, empcd, from, to),
                "DISCIPLINE"  => await DisciplineAsync(item, empcd, from, to),
                "LATE_EARLY"  => await LateEarlyAsync(item, empcd, from, to),
                "ATTENDANCE"  => await AttendanceAsync(item, empcd, from, to, windowMode == "6M" ? to : endDate.Date),
                "EARLY_LUNCH" => await EarlyLunchAsync(item, empcd, from, to),
                "MISS_PUNCH"  => await MissPunchAsync(item, empcd, from, to),
                EmpEvalRuleService.OtItem => await OtUnconfirmedAsync(item, empcd, from, to),
                _ => null
            };
            if (s == null) continue;
            s.ITEM_CD = item.ITEM_CD;
            s.ITEM_NAME = EmpEvalRuleService.ItemName(item.ITEM_CD);
            s.PERIOD_FROM = from.ToString("yyyy-MM-dd");
            s.PERIOD_TO = to.ToString("yyyy-MM-dd");
            s.SCORE = Math.Round(Math.Clamp(s.SCORE, 0m, 100m), 2);
            result.ITEMS.Add(s);
        }

        result.HR_SCORE = result.ITEMS.Count == 0 ? 0 : Math.Round(result.ITEMS.Average(i => i.SCORE), 2);

        // Điểm cộng khoá học: hoàn thành trong thời hạn HĐ (không theo kỳ từng mục), mỗi khoá tính 1 lần
        if (rules.BONUS_COURSES.Count > 0 && result.ITEMS.Count > 0)
        {
            var bonus = await TrainingBonusAsync(rules, empcd, contractStart?.Date ?? endDate.Date.AddDays(-365), to);
            result.HR_SCORE = Math.Min(100, Math.Round(result.HR_SCORE + bonus.SCORE, 2));
            result.ITEMS.Add(bonus);
        }
        result.HR_PASS  = result.PASS_LINE == null || result.HR_SCORE >= result.PASS_LINE.Value;
        return result;
    }

    private async Task<EvalHrItemScore> TrainingBonusAsync(EvalRuleset rules, string empcd, DateTime from, DateTime to)
    {
        var pts = rules.BONUS_COURSES.ToDictionary(c => c.COURSE_ID);
        var done = await _db.ExecuteQueryAsync(@"
            SELECT CL.COURSE_ID, MAX(C.TITLE) TITLE, MAX(E.COMPLETION_DATE) D
              FROM HRMS.HR_TRAINING_ENROLLMENT E JOIN HRMS.HR_TRAINING_CLASS CL ON CL.ID = E.CLASS_ID
              JOIN HRMS.HR_TRAINING_COURSE C ON C.ID = CL.COURSE_ID
             WHERE E.EMPCD = :E AND E.STATUS = 'COMPLETED' AND E.COMPLETION_DATE >= :F AND E.COMPLETION_DATE < :T + 1
             GROUP BY CL.COURSE_ID ORDER BY 3",
            r => (Course: Convert.ToInt32(r["COURSE_ID"]), Title: r["TITLE"].ToString(), Date: (DateTime)r["D"]), P(empcd, from, to));
        var details = done.Where(d => pts.ContainsKey(d.Course)).Select(d => new EvalHrDetail
        {
            DATE = d.Date.ToString("yyyy-MM-dd"), KIND = $"TRAIN:{d.Course}", VALUE = pts[d.Course].POINTS, NOTE = d.Title
        }).ToList();
        decimal max = rules.BONUS_MAX ?? EmpEvalRuleService.BonusMaxDefault;
        return new EvalHrItemScore
        {
            ITEM_CD = EmpEvalRuleService.BonusItem, ITEM_NAME = EmpEvalRuleService.ItemName(EmpEvalRuleService.BonusItem),
            PERIOD_FROM = from.ToString("yyyy-MM-dd"), PERIOD_TO = to.ToString("yyyy-MM-dd"),
            COUNT = details.Count,
            SCORE = Math.Min(max, details.Sum(d => d.VALUE ?? 0)),
            RULE_TEXT = $"Hoàn thành khoá học HR chọn + HR cộng tay, tối đa +{max:0.##}",
            DETAILS = details
        };
    }

    // HĐ có thời hạn (EAM900 DEFINITE='T') mới nhất của NV — dùng khi chưa có ngày hết HĐ truyền vào
    public async Task<(DateTime Start, DateTime End)?> LatestDefiniteContractAsync(string empcd)
    {
        var rows = await _db.ExecuteQueryAsync(@"
            SELECT ST_DATE, ED_DATE FROM (
                SELECT ST_DATE, ED_DATE FROM HRMS.EAM900
                 WHERE EMPCD = :E AND DEFINITE = 'T' AND ED_DATE IS NOT NULL
                 ORDER BY ST_DATE DESC
            ) WHERE ROWNUM = 1",
            r => ((DateTime)r["ST_DATE"], (DateTime)r["ED_DATE"]),
            new OracleParameter("E", empcd));
        return rows.Count == 0 ? null : rows[0];
    }

    // ── Từng chỉ số ─────────────────────────────────────────────────────────

    private static OracleParameter[] P(string empcd, DateTime from, DateTime to) => new[]
    {
        new OracleParameter("E", empcd),
        new OracleParameter("F", OracleDbType.Date) { Value = from },
        new OracleParameter("T", OracleDbType.Date) { Value = to }
    };

    // Ngày đã có đăng ký (không tính vi phạm trễ/sớm, ăn sớm): nghỉ / công tác trong ERP hoặc đơn app đã duyệt
    private const string RegisteredDayFilter = @"
        AND NOT EXISTS (SELECT 1 FROM HRMS.EFM410 L WHERE L.EMPCD = :E AND TRUNC(L.FR_DAT) = {0})
        AND NOT EXISTS (SELECT 1 FROM HRMS.HR_LEAVE_REQUEST Q JOIN HRMS.HR_REQUEST RQ ON RQ.REQUEST_ID = Q.REQUEST_ID
                         WHERE Q.EMPCD = :E AND RQ.STATUS IN ('APPROVED','ASSIGNED')
                           AND {0} BETWEEN TRUNC(Q.FROM_DATE) AND TRUNC(Q.TO_DATE))";

    private async Task<EvalHrItemScore> KpAsync(EvalRuleItem it, string empcd, DateTime from, DateTime to)
    {
        var days = await _db.ExecuteQueryAsync(@"
            SELECT DISTINCT TRUNC(FR_DAT) D FROM HRMS.EFM410
             WHERE EMPCD = :E AND LEAVECD = 'KP' AND FR_DAT >= :F AND FR_DAT < :T + 1
             ORDER BY 1",
            r => (DateTime)r["D"], P(empcd, from, to));
        decimal per = it.P1 ?? 20, zeroOver = it.P2 ?? 3;
        int n = days.Count;
        return new EvalHrItemScore
        {
            COUNT = n,
            SCORE = n > zeroOver ? 0 : 100 - n * per,
            RULE_TEXT = $"Mỗi ngày trừ {per:0.##}, quá {zeroOver:0.##} ngày = 0",
            DETAILS = days.Select(d => new EvalHrDetail { DATE = d.ToString("yyyy-MM-dd"), KIND = "KP", MINUS = per }).ToList()
        };
    }

    private async Task<EvalHrItemScore> DisciplineAsync(EvalRuleItem it, string empcd, DateTime from, DateTime to)
    {
        // Mã KL không tính do HR đặt (mặc định 20.3.68 không tăng lương + mã nghỉ KP %.2.4 / %.3.6); có % = khớp mẫu
        var skip = EmpEvalRuleService.SplitCodes(it.CODES);
        var ps = P(empcd, from, to).ToList();
        var cond = string.Concat(skip.Select((c, i) =>
        {
            ps.Add(new OracleParameter($"X{i}", c));
            return c.Contains('%') || c.Contains('_') ? $" AND NVL(CODE, '-') NOT LIKE :X{i}" : $" AND NVL(CODE, '-') <> :X{i}";
        }));
        var rows = await _db.ExecuteQueryAsync($@"
            SELECT START_DAT, TIME_DIS, CODE, REMAR FROM HRMS.DISCIPLINE_HISTORY
             WHERE EMPCD = :E AND START_DAT >= :F AND START_DAT < :T + 1{cond}
             ORDER BY START_DAT",
            r => new
            {
                D = (DateTime)r["START_DAT"],
                M = r["TIME_DIS"] == DBNull.Value ? 0m : Convert.ToDecimal(r["TIME_DIS"]),
                Code = r["CODE"]?.ToString(),
                Remar = r["REMAR"] == DBNull.Value ? null : r["REMAR"].ToString()
            }, ps.ToArray());
        decimal p3m = it.P1 ?? 20, p6m = it.P2 ?? 50, heavy = it.P3 ?? 6;
        var details = rows.Select(x => new EvalHrDetail
        {
            DATE = x.D.ToString("yyyy-MM-dd"), KIND = x.Code, VALUE = x.M,
            MINUS = x.M >= heavy ? p6m : p3m, NOTE = x.Remar            // REMAR là font VNI — web hiển thị class vni-font
        }).ToList();
        return new EvalHrItemScore
        {
            COUNT = rows.Count,
            SCORE = 100 - details.Sum(d => d.MINUS),
            RULE_TEXT = $"KL dưới {heavy:0.##} tháng trừ {p3m:0.##}, từ {heavy:0.##} tháng trừ {p6m:0.##} / lần"
                        + (skip.Count > 0 ? $"; không tính mã {string.Join(", ", skip)}" : ""),
            DETAILS = details
        };
    }

    private async Task<EvalHrItemScore> LateEarlyAsync(EvalRuleItem it, string empcd, DateTime from, DateTime to)
    {
        var rows = await _db.ExecuteQueryAsync($@"
            SELECT B.DAT, B.T_EL FROM HRMS.EBM200 B
             WHERE B.EMPCD = :E AND B.DAT >= :F AND B.DAT < :T + 1 AND NVL(B.T_EL, 0) > 0
               AND NOT EXISTS (SELECT 1 FROM HRMS.GATE_PASS G WHERE G.EMPCD = :E AND G.DAT = TO_CHAR(B.DAT, 'YYYYMMDD'))
               {string.Format(RegisteredDayFilter, "TRUNC(B.DAT)")}
             ORDER BY B.DAT",
            r => (D: (DateTime)r["DAT"], Min: Convert.ToDecimal(r["T_EL"])), P(empcd, from, to));
        decimal limit = it.P1 ?? 5, small = it.P2 ?? 10, big = it.P3 ?? 20;
        var details = rows.Select(x => new EvalHrDetail
        {
            DATE = x.D.ToString("yyyy-MM-dd"), VALUE = x.Min, MINUS = x.Min <= limit ? small : big
        }).ToList();
        return new EvalHrItemScore
        {
            COUNT = rows.Count,
            SCORE = 100 - details.Sum(d => d.MINUS),
            RULE_TEXT = $"Mỗi lần ≤ {limit:0.##} phút trừ {small:0.##}, > {limit:0.##} phút trừ {big:0.##}; bỏ ngày có ra cổng / nghỉ / công tác",
            DETAILS = details
        };
    }

    // Ngày công chuẩn QUY THEO ĐỘ DÀI KỲ (HR 01/12 "chia ra"): P1 = ngày công chuẩn 1 năm (312) do HR đặt;
    // kỳ 1 năm -> 312, 6 tháng -> ~156, toàn HĐ 3 năm -> ~936. Kỳ tính tới ngày hết HĐ (6 tháng: tới ngày lấy dữ liệu).
    public static decimal AttendanceBase(decimal? perYear, DateTime from, DateTime periodEnd)
    {
        decimal year = perYear is > 0 ? perYear.Value : 312;
        int days = Math.Max(1, (periodEnd.Date - from.Date).Days);
        return Math.Max(1, Math.Round(year * days / 365m, 0));
    }

    private async Task<EvalHrItemScore> AttendanceAsync(EvalRuleItem it, string empcd, DateTime from, DateTime to, DateTime periodEnd)
    {
        // Mã nghỉ tính vào chuyên cần do HR đặt (mặc định CP, KP)
        var codes = EmpEvalRuleService.SplitCodes(it.CODES);
        if (codes.Count == 0) codes = new() { "CP", "KP" };
        var ps = P(empcd, from, to).ToList();
        ps.AddRange(codes.Select((c, i) => new OracleParameter($"L{i}", c)));
        var days = await _db.ExecuteQueryAsync($@"
            SELECT TRUNC(FR_DAT) D, MAX(LEAVECD) CD FROM HRMS.EFM410
             WHERE EMPCD = :E AND LEAVECD IN ({string.Join(",", codes.Select((_, i) => ":L" + i))}) AND FR_DAT >= :F AND FR_DAT < :T + 1
             GROUP BY TRUNC(FR_DAT) ORDER BY 1",
            r => (D: (DateTime)r["D"], Cd: r["CD"].ToString()), ps.ToArray());
        decimal baseDays = AttendanceBase(it.P1, from, periodEnd);
        return new EvalHrItemScore
        {
            COUNT = days.Count,
            SCORE = 100 - days.Count / baseDays * 100,
            RULE_TEXT = $"100 - (ngày {string.Join(" + ", codes)}) / {baseDays:0.##} x 100 (chuẩn {(it.P1 is > 0 ? it.P1.Value : 312):0.##} ngày / năm, quy theo kỳ)",
            DETAILS = days.Select(d => new EvalHrDetail { DATE = d.D.ToString("yyyy-MM-dd"), KIND = d.Cd }).ToList()
        };
    }

    // Mặc định TẮT — chỉ bữa trưa của ca, bỏ ngày đã đăng ký nghỉ / công tác
    private async Task<EvalHrItemScore> EarlyLunchAsync(EvalRuleItem it, string empcd, DateTime from, DateTime to)
    {
        decimal mins = it.P1 ?? 15, per = it.P2 ?? 20;
        var ps = P(empcd, from, to).ToList();
        ps.Add(new OracleParameter("MINS", OracleDbType.Decimal) { Value = mins });
        var rows = await _db.ExecuteQueryAsync($@"
            SELECT C.DAT, ROUND((C.START_TIME_L - C.TIME_EAT) * 1440) EARLY_MIN
              FROM HRMS.CANTEEN_DAILY_LOG C
             WHERE C.EMPCD = :E AND C.DAT >= :F AND C.DAT < :T + 1 AND C.TYPE_MEAL = 'LUNCH'
               AND C.TIME_EAT IS NOT NULL AND C.START_TIME_L IS NOT NULL
               AND C.TIME_EAT <= C.START_TIME_L - :MINS / 1440
               {string.Format(RegisteredDayFilter, "TRUNC(C.DAT)")}
             ORDER BY C.DAT",
            r => (D: (DateTime)r["DAT"], M: Convert.ToDecimal(r["EARLY_MIN"])), ps.ToArray());
        return new EvalHrItemScore
        {
            COUNT = rows.Count,
            SCORE = 100 - rows.Count * per,
            RULE_TEXT = $"Quẹt cơm trưa sớm từ {mins:0.##} phút: trừ {per:0.##} / lần",
            DETAILS = rows.Select(x => new EvalHrDetail { DATE = x.D.ToString("yyyy-MM-dd"), VALUE = x.M, MINUS = per }).ToList()
        };
    }

    // Quên xác nhận tăng ca: có tăng ca nhưng NV không bấm xác nhận, HR phải gửi "ký bổ sung" (trang Xác nhận chấm công).
    // Mỗi ngày tính 1 lần, kể cả NV đã ký bổ sung sau đó. KIND: SUPP_DONE đã ký bổ sung | SUPP_PEND chưa ký | SUPP_REJ trạng thái khác (admin / ERP đổi).
    private async Task<EvalHrItemScore> OtUnconfirmedAsync(EvalRuleItem it, string empcd, DateTime from, DateTime to)
    {
        decimal per = it.P2 ?? 10;
        var rows = await _db.ExecuteQueryAsync(@"
            SELECT TRUNC(WORK_DATE) D,
                   CASE WHEN MAX(CASE WHEN CONFIRM_STATUS = 'CONFIRMED' THEN 1 ELSE 0 END) = 1 THEN 'SUPP_DONE'
                        WHEN MAX(CASE WHEN CONFIRM_STATUS = 'SUPP_PEND' THEN 1 ELSE 0 END) = 1 THEN 'SUPP_PEND'
                        ELSE 'SUPP_REJ' END ST
              FROM HRMS.HR_OT_REQUEST
             WHERE EMPCD = :E AND SUPP_REQUESTED_DATE IS NOT NULL AND WORK_DATE >= :F AND WORK_DATE < :T + 1
             GROUP BY TRUNC(WORK_DATE) ORDER BY 1",
            r => (D: (DateTime)r["D"], St: r["ST"].ToString()), P(empcd, from, to));
        return new EvalHrItemScore
        {
            COUNT = rows.Count,
            SCORE = 100 - rows.Count * per,
            RULE_TEXT = $"Mỗi ngày HR phải gửi ký bổ sung tăng ca trừ {per:0.##}",
            DETAILS = rows.Select(x => new EvalHrDetail { DATE = x.D.ToString("yyyy-MM-dd"), KIND = x.St, MINUS = per }).ToList()
        };
    }

    // Mặc định TẮT — HR chốt "tính hết": gồm cả người mới chưa có vân tay, không bỏ ngày công tác
    private async Task<EvalHrItemScore> MissPunchAsync(EvalRuleItem it, string empcd, DateTime from, DateTime to)
    {
        decimal per = it.P2 ?? 20;
        var rows = await _db.ExecuteQueryAsync(@"
            SELECT A.DAT, MAX(A.REASON) REASON FROM HRMS.ADD_TIME A
             WHERE A.EMPCD = :E AND A.DAT >= :F AND A.DAT < :T + 1
               AND UPPER(TRIM(A.REASON)) IN ('NOT TIME IN','NOT TIME OUT','NOT TIME IN AND NOT TIME OUT','NEW COMMER (NOT IN OUT)')
             GROUP BY A.DAT ORDER BY A.DAT",
            r => (D: (DateTime)r["DAT"], R: r["REASON"]?.ToString()), P(empcd, from, to));
        return new EvalHrItemScore
        {
            COUNT = rows.Count,
            SCORE = 100 - rows.Count * per,
            RULE_TEXT = $"Mỗi ngày thiếu quẹt vào / ra trừ {per:0.##}",
            DETAILS = rows.Select(x => new EvalHrDetail { DATE = x.D.ToString("yyyy-MM-dd"), KIND = x.R, MINUS = per }).ToList()
        };
    }
}
