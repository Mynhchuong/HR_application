using HR_api.Models.EmpEval;

namespace HR_api.Services;

// Hệ thống quyết định kết quả đánh giá HĐ theo cài đặt của HR (yêu cầu 02/12/2026: "HR quản lý logic,
// kết quả do hệ thống quyết định"). Dùng chung cho: đề xuất ở danh sách / chi tiết, chốt hàng loạt, tự chốt.
// Trả Result = null khi rơi vào ô "HR xem" (kèm lý do) -> HR chốt tay.
// Cấu hình nằm trên bộ quy tắc (Scripts/alter_emp_eval_decision.sql); trống = mặc định = hành vi trước 02/12.
public static class EmpEvalDecision
{
    public const string Gate = "GATE", Mix = "MIX";
    public const string HrReview = "HR";
    public const string AggLast = "LAST", AggAnyNo = "ANY_NO", AggMajority = "MAJORITY", AggAvg = "AVG";
    public const string NoRespHr = "HR", NoRespAgree = "AGREE", NoRespDisagree = "DISAGREE";

    public static readonly string[] Modes = { Gate, Mix };
    public static readonly string[] CellValues = { "RENEW", "NOT_RENEW", HrReview };
    public static readonly string[] Aggs = { AggLast, AggAnyNo, AggMajority, AggAvg };
    public static readonly string[] NoResps = { NoRespHr, NoRespAgree, NoRespDisagree };

    // Mặc định khi DB trống — giữ đúng cách chốt cũ (2 cửa, lệch thì HR xem, theo cấp cuối, HR bấm chốt)
    public static void ApplyDefaults(EvalRuleset r)
    {
        r.DEC_MODE     = Modes.Contains(r.DEC_MODE) ? r.DEC_MODE : Gate;
        r.MIX_HR_PCT ??= 50;
        r.DEC_PASS_NO  = CellValues.Contains(r.DEC_PASS_NO) ? r.DEC_PASS_NO : HrReview;
        r.DEC_FAIL_YES = CellValues.Contains(r.DEC_FAIL_YES) ? r.DEC_FAIL_YES : HrReview;
        r.MGR_AGG      = Aggs.Contains(r.MGR_AGG) ? r.MGR_AGG : AggLast;
        // User chốt 06/12/2026: không cấp nào chấm -> LUÔN để HR xét (tự quyết hoặc yêu cầu chấm lại), bỏ "coi như
        // đồng ý / không đồng ý" (gộp điểm + coi như đồng ý từng cho QL 100 điểm khi không ai chấm). Giá trị cũ trên DB bỏ qua.
        r.NO_RESPONSE  = NoRespHr;
        r.AUTO_FINAL   = r.AUTO_FINAL == "Y" ? "Y" : "N";
    }

    public static bool IsDefault(EvalRuleset r)
        => r.DEC_MODE == Gate && r.DEC_PASS_NO == HrReview && r.DEC_FAIL_YES == HrReview && r.MGR_AGG == AggLast
           && r.NO_RESPONSE == NoRespHr && r.AUTO_FINAL != "Y";

    // Kiểm giá trị GỐC HR gửi lên (gọi TRƯỚC ApplyDefaults — không âm thầm đổi giá trị sai thành mặc định).
    // Trống = dùng mặc định. MIX_HR_PCT kiểm mọi lúc (cột NUMBER(5,2), số quá lớn sẽ lỗi Oracle khi lưu).
    public static string? Validate(EvalRuleset r)
    {
        static bool Ok(string? v, string[] list) => string.IsNullOrEmpty(v) || list.Contains(v);
        if (!Ok(r.DEC_MODE, Modes)) return "Cách quyết định không hợp lệ";
        if (r.MIX_HR_PCT is < 0 or > 100) return "% điểm nhân sự trong điểm gộp phải từ 0 đến 100";
        if (!Ok(r.DEC_PASS_NO, CellValues) || !Ok(r.DEC_FAIL_YES, CellValues)) return "Bảng quyết định không hợp lệ";
        if (!Ok(r.MGR_AGG, Aggs)) return "Cách lấy kết luận các cấp không hợp lệ";
        if (!Ok(r.NO_RESPONSE, NoResps)) return "Cách xử lý khi không ai chấm không hợp lệ";
        if (!string.IsNullOrEmpty(r.AUTO_FINAL) && r.AUTO_FINAL is not ("Y" or "N")) return "Cài đặt tự chốt không hợp lệ";
        return null;
    }

    public record Level(int Seq, string LevelCd, string Status, string? Agree, decimal? Score);
    public record Outcome(string? Result, string Reason);

    internal static readonly Dictionary<string, string> LvName = new()
        { ["TEAMLEAD"] = "Team Lead", ["SUP"] = "Supervisor", ["DEPUTY"] = "Deputy", ["MANAGER"] = "Manager", ["EXPAT"] = "Expat" };
    static string F(decimal? d) => d?.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) ?? "";
    static string Res(string r) => r switch { "RENEW" => "Tái ký", "NOT_RENEW" => "Không tái ký", "PASS" => "Đạt", "FAIL" => "Không đạt", _ => r };

    public record Concl(string? Agree, decimal? Score, string Text);

    /// <summary>Kết luận quản lý gộp các cấp theo MGR_AGG (dùng chung cho đề xuất + hiển thị hồ sơ / Excel).
    /// Stop != null: chưa kết luận được (lý do cho HR).</summary>
    public static (Concl? C, Outcome? Stop) Conclude(EvalRuleset rs, string form, IEnumerable<Level> levels)
    {
        bool renew = form == "RENEW";
        var all = levels.ToList();
        // Tổ chưa phân công ai (gửi xong chuyển thẳng chờ HR) -> KHÔNG áp "không ai chấm = đồng ý"; HR phải xem
        if (all.Count == 0) return (null, new Outcome(null, "Tổ chưa có người được phân công chấm"));
        // Còn cấp đang chấm / chưa tới lượt -> chưa quyết (chỉ chốt khi các cấp đã xong hoặc quá hạn)
        if (all.Any(l => l.Status is "ACTIVE" or "WAITING")) return (null, new Outcome(null, "Các cấp chưa chấm xong"));
        decimal line = rs.PASS_MANAGER ?? (renew ? EmpEvalRuleService.RenewAgreeDefault : 80);
        var done = all.Where(l => l.Status == "DONE" && l.Agree is "Y" or "N").OrderBy(l => l.Seq).ToList();

        // Dữ liệu cũ: cấp Đồng ý tái ký dù điểm tiêu chí dưới ngưỡng (form chấm nay đã chặn) -> HR xem
        var bad = renew ? done.FirstOrDefault(l => l.Agree == "Y" && l.Score < line) : null;
        if (bad != null) return (null, new Outcome(null, $"{LvName.GetValueOrDefault(bad.LevelCd, bad.LevelCd)} đồng ý dù chỉ {F(bad.Score)} điểm (cần {F(line)})"));

        // ── Kết luận quản lý (gộp các cấp) ──
        string? mgr; decimal? mgrScore; string mgrTxt;
        if (done.Count == 0)
        {
            return (null, new Outcome(null, "Không cấp nào chấm (đều quá hạn) — HR xét hoặc yêu cầu chấm lại"));
        }
        else if (rs.MGR_AGG == AggAnyNo)
        {
            var no = done.FirstOrDefault(l => l.Agree == "N");
            mgr = no == null ? "Y" : "N";
            mgrScore = done.Where(l => l.Score != null).Select(l => l.Score).DefaultIfEmpty(null).Min();
            mgrTxt = no == null ? $"cả {done.Count} cấp đồng ý" : $"{LvName.GetValueOrDefault(no.LevelCd, no.LevelCd)} không đồng ý";
        }
        else if (rs.MGR_AGG == AggMajority)
        {
            int y = done.Count(l => l.Agree == "Y"), n = done.Count - y;
            if (y == n) return (null, new Outcome(null, $"Các cấp hoà nhau ({y} đồng ý / {n} không)"));
            mgr = y > n ? "Y" : "N";
            var sc = done.Where(l => l.Score != null).Select(l => l.Score!.Value).ToList();
            mgrScore = sc.Count > 0 ? Math.Round(sc.Average(), 2) : null;
            mgrTxt = $"đa số {(mgr == "Y" ? "đồng ý" : "không đồng ý")} ({y}/{n})";
        }
        else if (rs.MGR_AGG == AggAvg)
        {
            // Trung bình điểm các cấp đã chấm (user 07/12/2026): đạt ngưỡng PASS_MANAGER = đồng ý, không nhìn nút Đồng ý từng cấp
            var sc = done.Where(l => l.Score != null).Select(l => l.Score!.Value).ToList();
            if (sc.Count == 0) return (null, new Outcome(null, "Các cấp đã chấm chưa có điểm để tính trung bình"));
            mgrScore = Math.Round(sc.Average(), 2);
            mgr = mgrScore >= line ? "Y" : "N";
            mgrTxt = $"trung bình {sc.Count} cấp {F(mgrScore)} điểm ({(mgr == "Y" ? "≥" : "<")} {F(line)}) → {(mgr == "Y" ? "đồng ý" : "không đồng ý")}";
        }
        else
        {
            var last = done[^1];
            mgr = last.Agree; mgrScore = last.Score;
            mgrTxt = $"{LvName.GetValueOrDefault(last.LevelCd, last.LevelCd)} (cấp cuối đã chấm) {(mgr == "Y" ? "đồng ý" : "không đồng ý")}";
        }

        return (new Concl(mgr, mgrScore, mgrTxt), null);
    }

    /// <summary>Kết quả hệ thống đề xuất cho 1 hồ sơ. hrPass/hrScore chỉ dùng cho tái ký.</summary>
    public static Outcome Decide(EvalRuleset rs, string form, bool isStaff, string? hrPass, decimal? hrScore, IEnumerable<Level> levels)
    {
        bool renew = form == "RENEW";
        var (c, stop) = Conclude(rs, form, levels);
        if (stop != null) return stop;
        string? mgr = c!.Agree; decimal? mgrScore = c.Score; string mgrTxt = c.Text;

        // ── Thử việc: chỉ có phần quản lý ──
        if (!renew)
        {
            var r = mgr == "Y" ? "PASS" : "FAIL";
            return new(r, $"{mgrTxt} → {Res(r)}");
        }

        decimal hrLine = (isStaff ? rs.PASS_STAFF : rs.PASS_WORKER) ?? 0;
        if (hrScore == null || hrPass == null) return new(null, "Chưa có điểm nhân sự");

        // ── Tái ký, gộp điểm: % điểm NS + phần còn lại điểm quản lý (quy về thang 100) so ngưỡng NS của nhóm ──
        if (rs.DEC_MODE == Mix)
        {
            decimal maxMgr = rs.CRITERIA.Sum(c => c.WEIGHT);
            if (maxMgr <= 0) maxMgr = 100;
            decimal m100 = mgrScore != null ? mgrScore.Value * 100 / maxMgr : (mgr == "Y" ? 100 : 0);
            decimal p = (rs.MIX_HR_PCT ?? 50) / 100m;
            decimal mixed = Math.Round(hrScore.Value * p + m100 * (1 - p), 2);
            string mixTxt = $"Điểm gộp {F(mixed)} = NS {F(hrScore)} × {F(rs.MIX_HR_PCT)}% + QL {F(m100)} × {F(100 - rs.MIX_HR_PCT)}%";
            if (mixed < hrLine) return new("NOT_RENEW", $"{mixTxt} (< {F(hrLine)}) → {Res("NOT_RENEW")}");
            // Đủ điểm gộp nhưng quản lý KHÔNG đồng ý ký HĐ: không để điểm che quyết định của quản lý (user chốt 03/12)
            // -> theo ô "NS đạt + QL không đồng ý" của bảng quyết định
            if (mgr != "Y")
            {
                string mixWhy = $"{mixTxt} (≥ {F(hrLine)}) nhưng {mgrTxt}";
                return rs.DEC_PASS_NO == HrReview ? new(null, mixWhy + " — HR xem") : new(rs.DEC_PASS_NO, $"{mixWhy} → {Res(rs.DEC_PASS_NO!)}");
            }
            return new("RENEW", $"{mixTxt} (≥ {F(hrLine)}), {mgrTxt} → {Res("RENEW")}");
        }

        // ── Tái ký, 2 cửa theo bảng quyết định ──
        bool hrOk = hrPass == "Y";
        string cell = (hrOk, mgr == "Y") switch
        {
            (true, true)   => "RENEW",
            (false, false) => "NOT_RENEW",
            (true, false)  => rs.DEC_PASS_NO!,
            (false, true)  => rs.DEC_FAIL_YES!
        };
        string why = $"Điểm NS {F(hrScore)} {(hrOk ? "đạt" : "rớt")}, {mgrTxt}";
        return cell == HrReview ? new(null, why + " — lệch, HR xem") : new(cell, $"{why} → {Res(cell)}");
    }
}
