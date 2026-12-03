using System.Text;
using HR_api.Data;
using HR_api.Models.EmpEval;
using Oracle.ManagedDataAccess.Client;

namespace HR_api.Services;

// Quản lý chấm hồ sơ đánh giá (bước 3) — DANH_GIA_NV_PHAN_TICH.txt mục 6:
//   - Cấp chấm chi tiết ĐẦU TIÊN (chưa có cấp nào trước đó chấm xong — kể cả khi cấp dưới quá hạn):
//     RENEW chấm Có/Không từng tiêu chí + đồng ý / không đồng ý ký HĐ; PROBATION chấm điểm theo tỉ trọng + "Công việc hiện tại".
//   - Cấp sau: thấy kết quả cấp trước (xanh/đỏ), sửa trực tiếp (không bắt buộc lý do) hoặc "đồng ý" giữ nguyên;
//     được đồng ý hàng loạt.
//   - Mỗi cấp lưu bộ điểm riêng (HR_EVAL_CASE_ANSWER theo LEVEL_SEQ) -> giữ cả bản cấp dưới lẫn bản cấp trên sửa.
//   - Thử việc: đạt = tổng điểm >= ngưỡng (80), không có lựa chọn đồng ý riêng.
// Chỉ người được giao đúng cấp đang ACTIVE mới nộp được (web truyền người đăng nhập, API kiểm tra).
public class EmpEvalReviewService
{
    private readonly OracleService _db;
    private readonly EmpEvalRuleService _rules;
    private readonly EmpEvalCaseService _cases;

    public EmpEvalReviewService(OracleService db, EmpEvalRuleService rules, EmpEvalCaseService cases)
    {
        _db = db; _rules = rules; _cases = cases;
    }

    // tab: TODO (đang chờ tôi) | DONE (tôi đã chấm / đã quá hạn, hồ sơ chưa chốt) | FINAL (HR đã chốt — chỉ xem)
    public async Task<List<Dictionary<string, object?>>> MyListAsync(string approver, string tab)
    {
        string cond = tab switch
        {
            "DONE"  => "L.STATUS IN ('DONE','TIMEOUT') AND K.STATUS IN ('IN_PROGRESS','WAITING_HR')",
            "FINAL" => "L.STATUS IN ('DONE','TIMEOUT') AND K.STATUS = 'FINAL'",
            _       => "L.STATUS = 'ACTIVE' AND K.STATUS = 'IN_PROGRESS'"
        };
        var rows = await _db.ExecuteQueryAsync($@"
            SELECT * FROM (
                SELECT K.ID, K.FORM_TYPE, K.EMPCD, E.CNAME, K.DEPTCD, K.LINECD, K.WORKCD, B.TEAMNM LINE_NAME, B.WORKNM WORK_NAME,
                       K.IS_STAFF, K.END_DATE, K.NEXT_TERM, K.HR_SCORE, K.HR_PASS, K.LONG_LEAVE, K.STATUS, K.FINAL_RESULT,
                       L.SEQ MY_SEQ, L.LEVEL_CD MY_LEVEL, L.STATUS MY_STATUS, L.DUE_DT MY_DUE, L.AGREE MY_AGREE,
                       (SELECT MAX(P.SEQ) FROM HRMS.HR_EVAL_CASE_LEVEL P WHERE P.CASE_ID = K.ID AND P.SEQ < L.SEQ AND P.STATUS = 'DONE') PREV_SEQ
                  FROM HRMS.HR_EVAL_CASE_LEVEL L
                  JOIN HRMS.HR_EVAL_CASE K ON K.ID = L.CASE_ID
                  JOIN HRMS.ECM100 E ON E.EMPCD = K.EMPCD
                  LEFT JOIN (SELECT DEPTCD, LINECD, WORKCD, MAX(TEAMNM) TEAMNM, MAX(WORKNM) WORKNM FROM HRMS.EAM410
                              GROUP BY DEPTCD, LINECD, WORKCD) B
                         ON B.DEPTCD = K.DEPTCD AND B.LINECD = K.LINECD AND B.WORKCD = K.WORKCD
                 WHERE L.EMPCD = :A AND {cond}
                 ORDER BY {(tab == "TODO" ? "L.DUE_DT, K.END_DATE" : "K.END_DATE DESC")}, K.EMPCD
            ) WHERE ROWNUM <= 1000",
            r => new Dictionary<string, object?>
            {
                ["ID"] = Convert.ToInt32(r["ID"]), ["FORM_TYPE"] = r["FORM_TYPE"].ToString(), ["EMPCD"] = r["EMPCD"].ToString(),
                ["CNAME"] = Str(r["CNAME"]), ["DEPTCD"] = Str(r["DEPTCD"]), ["LINECD"] = Str(r["LINECD"]), ["WORKCD"] = Str(r["WORKCD"]),
                ["LINE_NAME"] = Str(r["LINE_NAME"]), ["WORK_NAME"] = Str(r["WORK_NAME"]), ["IS_STAFF"] = Str(r["IS_STAFF"]) == "Y",
                ["END_DATE"] = DateStr(r["END_DATE"]), ["NEXT_TERM"] = Str(r["NEXT_TERM"]),
                ["HR_SCORE"] = r["HR_SCORE"] == DBNull.Value ? null : Convert.ToDecimal(r["HR_SCORE"]), ["HR_PASS"] = Str(r["HR_PASS"]),
                ["LONG_LEAVE"] = Str(r["LONG_LEAVE"]) == "Y", ["STATUS"] = r["STATUS"].ToString(), ["FINAL_RESULT"] = Str(r["FINAL_RESULT"]),
                ["MY_SEQ"] = Convert.ToInt32(r["MY_SEQ"]), ["MY_LEVEL"] = r["MY_LEVEL"].ToString(), ["MY_STATUS"] = r["MY_STATUS"].ToString(),
                ["MY_DUE"] = DateTimeStr(r["MY_DUE"]), ["MY_AGREE"] = Str(r["MY_AGREE"]),
                ["PREV_SEQ"] = r["PREV_SEQ"] == DBNull.Value ? null : Convert.ToInt32(r["PREV_SEQ"])
            },
            new OracleParameter("A", approver));

        foreach (var row in rows) EmpEvalCaseService.AddNextPeriod(row);

        // Kết quả cấp trước gần nhất (để tô xanh/đỏ + cảnh báo khi đồng ý hàng loạt)
        var withPrev = rows.Where(r => r["PREV_SEQ"] != null).ToList();
        if (withPrev.Count > 0)
        {
            var ps = withPrev.Select((r, i) => new OracleParameter($"C{i}", r["ID"])).ToArray();
            var prev = await _db.ExecuteQueryAsync($@"
                SELECT CASE_ID, SEQ, LEVEL_CD, AGREE, MGR_SCORE FROM HRMS.HR_EVAL_CASE_LEVEL
                 WHERE STATUS = 'DONE' AND CASE_ID IN ({string.Join(",", ps.Select(p => ":" + p.ParameterName))})",
                r => (Case: Convert.ToInt32(r["CASE_ID"]), Seq: Convert.ToInt32(r["SEQ"]), Lv: r["LEVEL_CD"].ToString(),
                      Agree: Str(r["AGREE"]), Score: r["MGR_SCORE"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(r["MGR_SCORE"])), ps);
            foreach (var r in withPrev)
            {
                var p = prev.FirstOrDefault(x => x.Case == (int)r["ID"]! && x.Seq == (int)r["PREV_SEQ"]!);
                r["PREV_LEVEL"] = p.Lv; r["PREV_AGREE"] = p.Agree; r["PREV_SCORE"] = p.Score;
            }
        }
        return rows;
    }

    public async Task<int> MyTodoCountAsync(string approver)
        => (await _db.ExecuteQueryAsync(@"
            SELECT COUNT(*) N FROM HRMS.HR_EVAL_CASE_LEVEL L JOIN HRMS.HR_EVAL_CASE K ON K.ID = L.CASE_ID
             WHERE L.EMPCD = :A AND L.STATUS = 'ACTIVE' AND K.STATUS = 'IN_PROGRESS'",
            r => Convert.ToInt32(r["N"]), new OracleParameter("A", approver))).FirstOrDefault();

    // Chi tiết để chấm — chỉ người có cấp trong hồ sơ mới xem được
    public async Task<object?> MyCaseAsync(int caseId, string approver)
    {
        var mine = await _db.ExecuteQueryAsync(
            "SELECT SEQ FROM HRMS.HR_EVAL_CASE_LEVEL WHERE CASE_ID = :C AND EMPCD = :A",
            r => Convert.ToInt32(r["SEQ"]), new OracleParameter("C", caseId), new OracleParameter("A", approver));
        if (mine.Count == 0) return null;
        return await _cases.DetailAsync(caseId);
    }

    // ── Nộp đánh giá ────────────────────────────────────────────────────────
    public async Task<(bool ok, string msg)> SubmitAsync(EvalSubmitRequest req)
    {
        string approver = (req.APPROVER ?? "").Trim();
        if (approver == "") return (false, "Thiếu người chấm");

        (string Emp, DateTime Due, string Form)? next;
        await using (var tx = await _db.BeginTransactionAsync())
        {
            var lv = (await _db.ExecuteQueryAsync(tx, @"
                SELECT L.SEQ, L.LEVEL_CD, K.FORM_TYPE, K.STATUS, K.RULESET_ID, K.IS_STAFF
                  FROM HRMS.HR_EVAL_CASE_LEVEL L JOIN HRMS.HR_EVAL_CASE K ON K.ID = L.CASE_ID
                 WHERE L.CASE_ID = :C AND L.EMPCD = :A AND L.STATUS = 'ACTIVE'
                   FOR UPDATE OF L.STATUS",
                r => new { Seq = Convert.ToInt32(r["SEQ"]), Lv = r["LEVEL_CD"].ToString()!, Form = r["FORM_TYPE"].ToString()!,
                           Status = r["STATUS"].ToString()!, Rid = Convert.ToInt32(r["RULESET_ID"]), IsStaff = Str(r["IS_STAFF"]) == "Y" },
                new OracleParameter("C", req.CASE_ID), new OracleParameter("A", approver))).FirstOrDefault();
            if (lv == null) return (false, "Hồ sơ không còn chờ bạn chấm (đã chấm, đã quá hạn hoặc HR đã thu hồi)");
            if (lv.Status != "IN_PROGRESS") return (false, "Hồ sơ không còn đang đánh giá");

            var rules = await _rules.GetByIdAsync(lv.Rid);
            if (rules == null) return (false, "Không tìm thấy quy tắc của hồ sơ");
            var crit = rules.CRITERIA.OrderBy(c => c.SEQ).ToList();
            bool renew = lv.Form == "RENEW";

            int? prevSeq = (await _db.ExecuteQueryAsync(tx,
                "SELECT MAX(SEQ) S FROM HRMS.HR_EVAL_CASE_LEVEL WHERE CASE_ID = :C AND SEQ < :S AND STATUS = 'DONE'",
                r => r["S"] == DBNull.Value ? (int?)null : Convert.ToInt32(r["S"]),
                new OracleParameter("C", req.CASE_ID), new OracleParameter("S", lv.Seq))).FirstOrDefault();

            List<EvalAnswerInput> answers;
            string? agree;
            if (req.CONFIRM_ALL)
            {
                if (prevSeq == null) return (false, "Chưa có cấp trước chấm — bạn cần chấm chi tiết");
                answers = await _db.ExecuteQueryAsync(tx,
                    "SELECT CRIT_SEQ, VAL FROM HRMS.HR_EVAL_CASE_ANSWER WHERE CASE_ID = :C AND LEVEL_SEQ = :S",
                    r => new EvalAnswerInput { CRIT_SEQ = Convert.ToInt32(r["CRIT_SEQ"]), VAL = Convert.ToDecimal(r["VAL"]) },
                    new OracleParameter("C", req.CASE_ID), new OracleParameter("S", prevSeq.Value));
                agree = (await _db.ExecuteQueryAsync(tx,
                    "SELECT AGREE FROM HRMS.HR_EVAL_CASE_LEVEL WHERE CASE_ID = :C AND SEQ = :S",
                    r => Str(r["AGREE"]), new OracleParameter("C", req.CASE_ID), new OracleParameter("S", prevSeq.Value))).FirstOrDefault();
            }
            else
            {
                answers = req.ANSWERS ?? new();
                agree = req.AGREE?.Trim().ToUpper();
            }

            // Chỉ giữ tiêu chí có trong quy tắc, mỗi tiêu chí 1 dòng (trình duyệt gửi trùng -> lấy dòng sau cùng)
            answers = answers.Where(a => crit.Any(c => c.SEQ == a.CRIT_SEQ))
                             .GroupBy(a => a.CRIT_SEQ).Select(g => g.Last()).ToList();
            // Kiểm tra đủ + đúng thang điểm cho từng tiêu chí
            foreach (var c in crit)
            {
                var a = answers.FirstOrDefault(x => x.CRIT_SEQ == c.SEQ);
                if (a == null) return (false, $"Chưa chấm tiêu chí {c.SEQ}: {c.NAME_VI}");
                if (renew && a.VAL is not (0 or 1)) return (false, $"Tiêu chí {c.SEQ}: chỉ chọn Có / Không");
                if (!renew && (a.VAL < 0 || a.VAL > c.WEIGHT)) return (false, $"Tiêu chí {c.SEQ}: điểm từ 0 đến {c.WEIGHT:0.##}");
            }

            decimal score = renew
                ? EmpEvalRuleService.RenewScore(crit, seq => answers.Any(a => a.CRIT_SEQ == seq && a.VAL >= 1))
                : answers.Sum(a => a.VAL);
            if (renew)
            {
                if (agree is not ("Y" or "N")) return (false, "Chọn đồng ý hoặc không đồng ý ký hợp đồng");
                decimal line = rules.PASS_MANAGER ?? EmpEvalRuleService.RenewAgreeDefault;
                if (agree == "Y" && score < line)
                    return (false, req.CONFIRM_ALL
                        ? $"Cấp trước đồng ý nhưng chỉ đạt {score:0.##} điểm (cần {line:0.##}) — bạn cần chấm chi tiết"
                        : $"Chỉ đạt {score:0.##} điểm — cần ít nhất {line:0.##} điểm mới được đồng ý tái ký");
            }
            else agree = score >= (rules.PASS_MANAGER ?? 80) ? "Y" : "N";

            // Thử việc: cấp chấm chi tiết đầu tiên phải điền "Công việc hiện tại" (ít nhất 1 việc)
            bool firstDetailed = prevSeq == null;
            var tasks = (req.TASKS ?? new()).Where(t => !string.IsNullOrWhiteSpace(t.TASK_NAME)).Take(3).ToList();
            if (!renew && firstDetailed && !req.CONFIRM_ALL && tasks.Count == 0)
                return (false, "Điền ít nhất 1 công việc chính hiện tại của nhân viên");

            // Tái ký + nhân viên Staff (IS_STAFF): cấp chấm chi tiết đầu tiên phải điền mô tả công
            // việc CẢ tiếng Việt lẫn tiếng Anh, để Expat/HR/quản lý không biết tiếng Việt vẫn đọc
            // được Staff đó đang làm gì.
            bool needJobDesc = renew && firstDetailed && lv.IsStaff;
            string? jobDescVi = req.JOB_DESC_VI?.Trim().Normalize(NormalizationForm.FormC);
            string? jobDescEn = req.JOB_DESC_EN?.Trim().Normalize(NormalizationForm.FormC);
            // Expat là cấp chấm đầu tiên (các cấp dưới trống): không bắt viết tiếng Việt, chỉ cần tiếng Anh
            bool expatLv = lv.Lv == "EXPAT";
            if (needJobDesc && expatLv && string.IsNullOrWhiteSpace(jobDescEn))
                return (false, "Staff: please enter the job description in English");
            if (needJobDesc && !expatLv && (string.IsNullOrWhiteSpace(jobDescVi) || string.IsNullOrWhiteSpace(jobDescEn)))
                return (false, "Nhân viên Staff: nhập mô tả công việc cả tiếng Việt và tiếng Anh");
            if (needJobDesc && ((jobDescVi?.Length ?? 0) > 1200 || (jobDescEn?.Length ?? 0) > 1200))
                return (false, "Mô tả công việc tối đa 1200 ký tự mỗi ngôn ngữ");

            await _db.ExecuteNonQueryAsync(tx, "DELETE FROM HRMS.HR_EVAL_CASE_ANSWER WHERE CASE_ID = :C AND LEVEL_SEQ = :S",
                new OracleParameter("C", req.CASE_ID), new OracleParameter("S", lv.Seq));
            await _db.ExecuteBulkInsertAsync(tx, @"
                INSERT INTO HRMS.HR_EVAL_CASE_ANSWER (CASE_ID, LEVEL_SEQ, CRIT_SEQ, VAL) VALUES (:C, :S, :CS, :V)",
                answers.Count,
                new OracleParameter("C", OracleDbType.Int32) { Value = Enumerable.Repeat(req.CASE_ID, answers.Count).ToArray() },
                new OracleParameter("S", OracleDbType.Int32) { Value = Enumerable.Repeat(lv.Seq, answers.Count).ToArray() },
                new OracleParameter("CS", OracleDbType.Int32) { Value = answers.Select(a => a.CRIT_SEQ).ToArray() },
                new OracleParameter("V", OracleDbType.Decimal) { Value = answers.Select(a => a.VAL).ToArray() });

            if (!renew && tasks.Count > 0)
            {
                await _db.ExecuteNonQueryAsync(tx, "DELETE FROM HRMS.HR_EVAL_CASE_TASK WHERE CASE_ID = :C", new OracleParameter("C", req.CASE_ID));
                int i = 0;
                foreach (var t in tasks)
                    await _db.ExecuteNonQueryAsync(tx, @"
                        INSERT INTO HRMS.HR_EVAL_CASE_TASK (CASE_ID, SEQ, TASK_NAME, TASK_DETAIL) VALUES (:C, :S, :N, :D)",
                        new OracleParameter("C", req.CASE_ID), new OracleParameter("S", ++i),
                        new OracleParameter("N", OracleDbType.NVarchar2) { Value = Cut(t.TASK_NAME!.Trim(), 300) },
                        new OracleParameter("D", OracleDbType.NVarchar2) { Value = (object?)Cut(t.TASK_DETAIL?.Trim(), 1000) ?? DBNull.Value });
            }

            if (needJobDesc)
            {
                await _db.ExecuteNonQueryAsync(tx,
                    "UPDATE HRMS.HR_EVAL_CASE SET JOB_DESC_VI = :VI, JOB_DESC_EN = :EN WHERE ID = :C",
                    new OracleParameter("VI", OracleDbType.NVarchar2) { Value = (object?)Cut(jobDescVi, 1200) ?? DBNull.Value },
                    new OracleParameter("EN", OracleDbType.NVarchar2) { Value = Cut(jobDescEn, 1200) },
                    new OracleParameter("C", req.CASE_ID));
            }

            await _db.ExecuteNonQueryAsync(tx, @"
                UPDATE HRMS.HR_EVAL_CASE_LEVEL
                   SET STATUS = 'DONE', DONE_DT = SYSDATE, AGREE = :AG, MGR_SCORE = :SC, CONFIRM_ALL = :CA, REMARK = :RM
                 WHERE CASE_ID = :C AND SEQ = :S",
                new OracleParameter("AG", agree), new OracleParameter("SC", OracleDbType.Decimal) { Value = score },
                new OracleParameter("CA", req.CONFIRM_ALL ? "Y" : "N"),
                new OracleParameter("RM", OracleDbType.NVarchar2) { Value = (object?)Cut(req.REMARK?.Trim(), 1000) ?? DBNull.Value },
                new OracleParameter("C", req.CASE_ID), new OracleParameter("S", lv.Seq));
            await _db.ExecuteNonQueryAsync(tx,
                "UPDATE HRMS.HR_EVAL_CASE SET MGR_AGREE = :AG, MGR_SCORE = :SC, UPDT_ID = :A WHERE ID = :C",
                new OracleParameter("AG", agree), new OracleParameter("SC", OracleDbType.Decimal) { Value = score },
                new OracleParameter("A", approver), new OracleParameter("C", req.CASE_ID));

            next = await _cases.ActivateNextAsync(tx, req.CASE_ID, lv.Seq, null);
            await _cases.LogAsync(tx, req.CASE_ID, req.CONFIRM_ALL ? "CONFIRM" : "SCORE", lv.Seq,
                $"{lv.Lv} {(req.CONFIRM_ALL ? "đồng ý kết quả cấp trước" : "chấm")}: {(renew ? (agree == "Y" ? "đồng ý ký HĐ" : "không đồng ý ký HĐ") : (agree == "Y" ? "đạt" : "không đạt"))}, điểm {score}"
                + (next == null ? " — chuyển HR chốt" : ""), approver);
            await tx.CommitAsync();
        }

        if (next != null)
        {
            var map = new Dictionary<string, (int Count, DateTime Due, string Form)>();
            EmpEvalCaseService.AddNotify(map, next.Value.Emp, next.Value.Due, next.Value.Form);
            await _cases.NotifyTodoAsync(map);
        }
        return (true, "Đã lưu đánh giá");
    }

    // Đồng ý hàng loạt: giữ nguyên kết quả cấp trước cho các hồ sơ đã có cấp trước chấm
    public async Task<(int ok, List<string> errors)> BulkConfirmAsync(List<int> caseIds, string approver)
    {
        int n = 0; var errors = new List<string>();
        foreach (var id in caseIds.Distinct())
        {
            var (ok, msg) = await SubmitAsync(new EvalSubmitRequest { CASE_ID = id, APPROVER = approver, CONFIRM_ALL = true });
            if (ok) n++; else errors.Add($"#{id}: {msg}");
        }
        return (n, errors);
    }

    private static string? Str(object v) => v == DBNull.Value ? null : v.ToString();
    private static string? DateStr(object v) => v == DBNull.Value ? null : ((DateTime)v).ToString("yyyy-MM-dd");
    private static string? DateTimeStr(object v) => v == DBNull.Value ? null : ((DateTime)v).ToString("yyyy-MM-dd HH:mm");
    // Chuẩn hoá NFC trước khi cắt: chữ Việt kiểu tổ hợp ("e" + dấu) tốn 2-3 ký tự trong cột NVARCHAR2
    private static string? Cut(string? s, int max) { if (s == null) return null; s = s.Normalize(NormalizationForm.FormC); return s.Length <= max ? s : s[..max]; }
}
