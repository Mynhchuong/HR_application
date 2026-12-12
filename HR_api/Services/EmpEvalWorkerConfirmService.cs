using System.Globalization;
using HR_api.Data;
using HR_api.Helpers;
using HR_api.Models.Notification;
using HR_api.Tpm;
using Oracle.ManagedDataAccess.Client;

namespace HR_api.Services;

// Câu "HĐ tiếp theo" dùng chung cho thông báo, API NV và log (HR 10/12/2026).
// NEXT_TERM NULL / mã lạ -> coi như KXD (giống GenerateAsync).
public static class EmpEvalWorkerText
{
    public record Next(string Term, DateTime From, DateTime? To, string Vi, string En);

    public static string D(DateTime d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    public static Next Build(DateTime end, string? term)
    {
        var t = term != null && EmpEvalRuleService.TermCodes.Contains(term) ? term : "KXD";
        var (f, to) = EmpEvalCaseService.NextPeriod(end, t);
        var from = DateTime.ParseExact(f, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        DateTime? toD = to == null ? null : DateTime.ParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (t == "KXD" || toD == null)
            return new(t, from, null, $"Không xác định thời hạn kể từ ngày {D(from)}", $"indefinite-term contract starting {D(from)}");
        int n = t[0] - '0';
        return new(t, from, toD, $"Xác định thời hạn {n} năm từ ngày {D(from)} đến ngày {D(toD.Value)}",
                   $"fixed-term contract of {n} year(s) from {D(from)} to {D(toD.Value)}");
    }
}

// NV xác nhận tiếp tục tái ký HĐ (HR yêu cầu 10/12/2026 — Scripts/alter_emp_eval_worker_confirm.sql, DANH_GIA_NV_PHAN_TICH.txt mục 10):
//   Job : tới mốc END-10 gửi NV câu hỏi (hạn hết ngày END-3), nhắc 1 lần trước hạn 1 ngày, quá hạn -> NORESP (không coi là đồng ý)
//   NV  : chọn Đồng ý / Không đồng ý ở /RenewConfirm, đổi ý được tới hết hạn; mọi lần chọn / gửi / nhắc ghi HR_EVAL_CASE_LOG (WK_*)
//   HR  : thấy trạng thái ở /EmpEval/Cases + Excel tháng, "Gửi lại" mở hạn mới (NORESP / đang chờ / chưa gửi đã tới mốc)
// NV CHỈ thấy ngày hết HĐ, công việc, HĐ tiếp theo, hạn, lựa chọn của mình — không bao giờ trả điểm / kết quả quản lý / HR chốt.
// Luôn bật (bỏ cờ WorkerConfirmEnabled 11/12/2026). Thiếu cột WK_* (chưa chạy DDL) -> job bỏ qua, API NV trả null, HR ẩn cột.
public class EmpEvalWorkerConfirmService
{
    private readonly OracleService _db;
    private readonly NotificationHelper _noti;
    private readonly EmpEvalCaseService _cases;
    private readonly IWebHostEnvironment _env;
    private readonly IConfiguration _config;

    public EmpEvalWorkerConfirmService(OracleService db, NotificationHelper noti, EmpEvalCaseService cases,
                                       IWebHostEnvironment env, IConfiguration config)
    {
        _db = db; _noti = noti; _cases = cases; _env = env; _config = config;
    }

    // NV còn làm việc (HR 10/12): JEAJIKGB = 'Y' và chưa tới ngày nghỉ (RETDAT YYYYMMDD) — so theo SYSDATE của DB
    internal const string ActiveSql = "E.JEAJIKGB = 'Y' AND (E.RETDAT IS NULL OR E.RETDAT > TO_CHAR(SYSDATE, 'YYYYMMDD'))";
    // Điểm nhân sự dưới ngưỡng (HR_PASS = 'N', hiện 60đ) mà HR chưa chốt Tái ký -> KHÔNG tự gửi NV xác nhận; HR xem riêng,
    // quyết tái ký thì bấm "Gửi" tay (được gửi sớm, không chờ mốc END-ASK). User 12/12/2026.
    internal const string HoldSql = "K.HR_PASS = 'N' AND NVL(K.FINAL_RESULT, '-') <> 'RENEW'";
    // Công việc thực hiện: ECM100.INTEREST -> EAM420.TEN (VNI) — cùng cách DetailAsync
    private const string JobJoin = @"
              LEFT JOIN (SELECT STT, TEN, ROW_NUMBER() OVER (PARTITION BY STT ORDER BY MONTHID DESC) RN
                           FROM HRMS.EAM420 WHERE TEN IS NOT NULL) J ON J.STT = E.INTEREST AND J.RN = 1";

    // ── Cờ + cột ─────────────────────────────────────────────────────────
    private int AskDays => Math.Clamp(_config.GetValue<int?>("EmpEval:WorkerAskDays") ?? 10, 1, 60);
    private int DueDays { get { int d = Math.Clamp(_config.GetValue<int?>("EmpEval:WorkerDueDays") ?? 3, 0, 30); return d < AskDays ? d : 3; } }
    private int ResendMaxDays => Math.Clamp(_config.GetValue<int?>("EmpEval:WorkerResendMaxDays") ?? 30, 1, 120);
    internal static int AskDaysOf(IConfiguration c) => Math.Clamp(c.GetValue<int?>("EmpEval:WorkerAskDays") ?? 10, 1, 60);
    internal static int DueDaysOf(IConfiguration c) { int a = AskDaysOf(c), d = Math.Clamp(c.GetValue<int?>("EmpEval:WorkerDueDays") ?? 3, 0, 30); return d < a ? d : 3; }

    private static volatile bool _cols;
    private static DateTime _colsProbeUtc = DateTime.MinValue;

    // Đã chạy alter_emp_eval_worker_confirm.sql chưa (đủ 6 cột WK_*). Chưa có thì probe lại sau 60 giây.
    // MỌI câu SQL nhắc tới cột WK_ chỉ chạy khi hàm này trả true.
    public static async Task<bool> ColsReadyAsync(OracleService db)
    {
        if (_cols) return true;
        if (DateTime.UtcNow < _colsProbeUtc) return false;
        bool ok;
        try
        {
            ok = (await db.ExecuteQueryAsync(@"
                SELECT COUNT(*) AS C FROM ALL_TAB_COLUMNS WHERE OWNER = 'HRMS' AND TABLE_NAME = 'HR_EVAL_CASE'
                   AND COLUMN_NAME IN ('WK_STATUS','WK_ROUND','WK_SENT_DT','WK_DUE','WK_REMIND_DT','WK_ANSWER_DT')",
                r => Convert.ToInt32(r["C"]))).FirstOrDefault() == 6;
        }
        catch { ok = false; }
        _cols = ok;
        _colsProbeUtc = ok ? DateTime.MaxValue : DateTime.UtcNow.AddSeconds(60);
        return ok;
    }
    public Task<bool> ColsReadyAsync() => ColsReadyAsync(_db);

    // Đủ cột: dùng cho job, API NV, popup, Trang chủ, trang HR, Excel, Gửi lại (tham số c giữ cho chữ ký cũ, không dùng)
    public static Task<bool> ReadyAsync(OracleService db, IConfiguration c) => ColsReadyAsync(db);
    public async Task<bool> ReadyAsync() => await ColsReadyAsync() && await _cases.TablesReadyAsync();

    // ════════════════════════════════════════════════════════════════════
    //  JOB (EmpEvalHostedService, 10 phút)
    // ════════════════════════════════════════════════════════════════════

    public async Task<(int noResp, int sent, int reminded)> TickAsync()
    {
        if (!await ReadyAsync()) return (0, 0, 0);
        // HR tắt mẫu EVAL_WK_ASK ở /NotiTemplate (hoặc chưa INSERT) = tạm dừng cả bước này
        if (!await _noti.IsTemplateActiveAsync("EVAL_WK_ASK")) return (0, 0, 0);

        int noResp = 0, sent = 0, reminded = 0;
        try { noResp = await CloseExpiredAsync(); }
        catch (Exception ex) { Console.Error.WriteLine($"[EmpEvalWk] chốt quá hạn lỗi: {ex.Message}"); }

        var hour = DateTime.Now.Hour;   // gửi / nhắc chỉ 7h–20h như RemindDueSoonAsync
        if (hour < 7 || hour >= 20) return (noResp, 0, 0);
        try { sent = await SendFirstAsync(); }
        catch (Exception ex) { Console.Error.WriteLine($"[EmpEvalWk] gửi lần đầu lỗi: {ex.Message}"); }
        try { reminded = await RemindAsync(); }
        catch (Exception ex) { Console.Error.WriteLine($"[EmpEvalWk] nhắc lỗi: {ex.Message}"); }
        return (noResp, sent, reminded);
    }

    // 1. Quá hạn mà vẫn PENDING -> NORESP (từng dòng, kiểm lại trong UPDATE). Không báo NV.
    private async Task<int> CloseExpiredAsync()
    {
        var rows = await _db.ExecuteQueryAsync(@"
            SELECT ID, WK_DUE, NVL(WK_ROUND, 1) WK_ROUND FROM HRMS.HR_EVAL_CASE
             WHERE WK_STATUS = 'PENDING' AND SYSDATE > WK_DUE AND STATUS <> 'CANCELLED'",
            r => (Id: Convert.ToInt32(r["ID"]), Due: (DateTime)r["WK_DUE"], Round: Convert.ToInt32(r["WK_ROUND"])));
        int n = 0;
        foreach (var x in rows)
        {
            await using var tx = await _db.BeginTransactionAsync();
            int u = await _db.ExecuteNonQueryAsync(tx, @"
                UPDATE HRMS.HR_EVAL_CASE SET WK_STATUS = 'NORESP'
                 WHERE ID = :C AND WK_STATUS = 'PENDING' AND SYSDATE > WK_DUE AND STATUS <> 'CANCELLED'",
                new OracleParameter("C", x.Id));
            if (u != 1) continue;
            await _cases.LogAsync(tx, x.Id, "WK_NORESP", null,
                $"NV không phản hồi xác nhận tái ký — hết hạn {EmpEvalWorkerText.D(x.Due)} (lượt {x.Round})", "SYSTEM");
            await tx.CommitAsync();
            n++;
        }
        return n;
    }

    private record CaseInfo(int Id, string Emp, DateTime End, string? Term, string? Job, DateTime? Due);

    private static CaseInfo MapInfo(OracleDataReader r) => new(
        Convert.ToInt32(r["ID"]), r["EMPCD"].ToString()!, (DateTime)r["END_DATE"],
        r["NEXT_TERM"] is DBNull ? null : r["NEXT_TERM"].ToString(),
        r["JOB_NAME"] is DBNull ? null : r["JOB_NAME"].ToString(),
        r["WK_DUE"] is DBNull ? null : (DateTime)r["WK_DUE"]);

    private async Task<CaseInfo?> InfoAsync(int caseId) => (await _db.ExecuteQueryAsync($@"
            SELECT K.ID, K.EMPCD, K.END_DATE, K.NEXT_TERM, K.WK_DUE, J.TEN JOB_NAME
              FROM HRMS.HR_EVAL_CASE K
              JOIN HRMS.ECM100 E ON E.EMPCD = K.EMPCD {JobJoin}
             WHERE K.ID = :C",
            MapInfo, new OracleParameter("C", caseId))).FirstOrDefault();

    // 2. Gửi lần đầu: END-ASK <= hôm nay <= END-DUE, NV còn làm, chưa gửi, chưa chốt Không tái ký.
    //    Đã qua END-DUE mà chưa gửi (phiếu tạo quá trễ / lúc mới go-live) -> KHÔNG tự gửi, HR bấm "Gửi lại".
    private async Task<int> SendFirstAsync()
    {
        int ask = AskDays, due = DueDays;
        var rows = await _db.ExecuteQueryAsync($@"
            SELECT K.ID, K.EMPCD, K.END_DATE, K.NEXT_TERM, K.WK_DUE, J.TEN JOB_NAME
              FROM HRMS.HR_EVAL_CASE K
              JOIN HRMS.ECM100 E ON E.EMPCD = K.EMPCD AND {ActiveSql} {JobJoin}
             WHERE K.FORM_TYPE = 'RENEW' AND K.STATUS <> 'CANCELLED' AND K.WK_STATUS IS NULL
               AND NVL(K.FINAL_RESULT, '-') <> 'NOT_RENEW'
               AND NOT ({HoldSql})
               AND TRUNC(SYSDATE) >= K.END_DATE - :ASK
               AND TRUNC(SYSDATE) <= K.END_DATE - :DUE",
            MapInfo, new OracleParameter("ASK", ask), new OracleParameter("DUE", due));
        int n = 0;
        foreach (var c in rows)
        {
            try
            {
                await using var tx = await _db.BeginTransactionAsync();
                // WHERE WK_STATUS IS NULL: 2 tiến trình chạy cùng lúc thì chỉ 1 bên gửi
                int u = await _db.ExecuteNonQueryAsync(tx, @"
                    UPDATE HRMS.HR_EVAL_CASE
                       SET WK_STATUS = 'PENDING', WK_ROUND = NVL(WK_ROUND, 0) + 1, WK_SENT_DT = SYSDATE,
                           WK_DUE = END_DATE - :DUE + 1 - 1/86400, WK_REMIND_DT = NULL
                     WHERE ID = :C AND WK_STATUS IS NULL AND STATUS <> 'CANCELLED'",
                    new OracleParameter("DUE", due), new OracleParameter("C", c.Id));
                if (u != 1) continue;
                var dueDay = c.End.Date.AddDays(-due);
                await _cases.LogAsync(tx, c.Id, "WK_SEND", null,
                    $"Gửi NV xác nhận tái ký — hạn hết ngày {EmpEvalWorkerText.D(dueDay)} (lượt 1)", "SYSTEM");
                await tx.CommitAsync();
                n++;
                await NotifyAsync("EVAL_WK_ASK", c with { Due = dueDay }, "SYSTEM");
            }
            catch (Exception ex) { Console.Error.WriteLine($"[EmpEvalWk] gửi #{c.Id} lỗi: {ex.Message}"); }
        }
        return n;
    }

    // 3. Nhắc 1 lần / lượt vào ngày trước hạn (vừa gửi trong ngày cuối thì khỏi nhắc)
    private async Task<int> RemindAsync()
    {
        if (!await _noti.IsTemplateActiveAsync("EVAL_WK_REMIND")) return 0;
        var rows = await _db.ExecuteQueryAsync($@"
            SELECT K.ID, K.EMPCD, K.END_DATE, K.NEXT_TERM, K.WK_DUE, J.TEN JOB_NAME
              FROM HRMS.HR_EVAL_CASE K
              JOIN HRMS.ECM100 E ON E.EMPCD = K.EMPCD AND {ActiveSql} {JobJoin}
             WHERE K.FORM_TYPE = 'RENEW' AND K.STATUS <> 'CANCELLED'
               AND K.WK_STATUS = 'PENDING' AND K.WK_REMIND_DT IS NULL
               AND TRUNC(SYSDATE) >= TRUNC(K.WK_DUE) - 1 AND SYSDATE <= K.WK_DUE
               AND K.WK_SENT_DT < TRUNC(K.WK_DUE) - 1",
            MapInfo);
        int n = 0;
        foreach (var c in rows)
        {
            try
            {
                await using var tx = await _db.BeginTransactionAsync();
                int u = await _db.ExecuteNonQueryAsync(tx, @"
                    UPDATE HRMS.HR_EVAL_CASE SET WK_REMIND_DT = SYSDATE
                     WHERE ID = :C AND WK_STATUS = 'PENDING' AND WK_REMIND_DT IS NULL",
                    new OracleParameter("C", c.Id));
                if (u != 1) continue;
                await _cases.LogAsync(tx, c.Id, "WK_REMIND", null,
                    $"Nhắc NV xác nhận tái ký — hạn hết ngày {EmpEvalWorkerText.D(c.Due!.Value)}", "SYSTEM");
                await tx.CommitAsync();
                n++;
                await NotifyAsync("EVAL_WK_REMIND", c, "SYSTEM");
            }
            catch (Exception ex) { Console.Error.WriteLine($"[EmpEvalWk] nhắc #{c.Id} lỗi: {ex.Message}"); }
        }
        return n;
    }

    // ── Thông báo cho NV: mẫu tắt -> bỏ qua (trạng thái + log vẫn ghi); ngoài Production chỉ gửi EmpEval:NotifyTestEmpCds ──
    private async Task NotifyAsync(string key, CaseInfo c, string createdBy)
    {
        try
        {
            if (!await _noti.IsTemplateActiveAsync(key)) return;
            var allow = (_config["EmpEval:NotifyTestEmpCds"] ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
            if (!_env.IsProduction() && !allow.Contains(c.Emp)) return;   // test local dùng DB thật -> không báo người thật

            var nx = EmpEvalWorkerText.Build(c.End, c.Term);
            var job = VniConverter.ToUnicode(c.Job)?.Trim();
            var ph = new Dictionary<string, string>
            {
                ["endDate"] = EmpEvalWorkerText.D(c.End),
                ["jobName"] = string.IsNullOrEmpty(job) ? "—" : job,
                ["dueDate"] = c.Due == null ? "" : EmpEvalWorkerText.D(c.Due.Value),
                ["nextContract"] = nx.Vi,
                ["nextContractEn"] = nx.En,
                ["nextFrom"] = EmpEvalWorkerText.D(nx.From)
            };
            var phEn = new Dictionary<string, string>(ph) { ["nextContract"] = nx.En };
            var (title, body, titleEn, bodyEn) = await _noti.GetTemplateAsync(key, ph, phEn);
            await _noti.SendNotificationAsync(new SendNotificationRequest
            {
                TITLE = title, BODY = body, TITLE_EN = titleEn, BODY_EN = bodyEn,
                NOTI_TYPE = "EMPCD", TARGET_VAL = c.Emp, LINK_ACTION = $"EVAL_WK:{c.Id}",
                PRIORITY = "HIGH",   // người đã tắt push vẫn nhận
                CREATED_BY = createdBy
            });
        }
        catch (Exception ex) { Console.Error.WriteLine($"[EmpEvalWk] báo {key} cho {c.Emp} lỗi: {ex.Message}"); }
    }

    // ════════════════════════════════════════════════════════════════════
    //  NV (mã NV luôn do HR_web gán từ phiên đăng nhập)
    // ════════════════════════════════════════════════════════════════════

    // id trống: phiếu RENEW đã gửi + chưa huỷ, ưu tiên PENDING rồi lần gửi mới nhất. null = không có phiếu / chưa bật.
    public async Task<Dictionary<string, object?>?> GetForWorkerAsync(string empcd, int? caseId)
    {
        if (string.IsNullOrWhiteSpace(empcd) || !await ReadyAsync()) return null;
        var ps = new List<OracleParameter> { new("E", empcd.Trim()) };
        string filter;
        if (caseId is > 0) { filter = "AND K.ID = :C"; ps.Add(new OracleParameter("C", caseId.Value)); }
        else filter = "AND K.STATUS <> 'CANCELLED'";
        var row = (await _db.ExecuteQueryAsync($@"
            SELECT * FROM (
                SELECT K.ID, K.STATUS, K.END_DATE, K.NEXT_TERM, K.WK_STATUS, K.WK_DUE, K.WK_ANSWER_DT, J.TEN JOB_NAME,
                       CASE WHEN {ActiveSql} THEN 'Y' ELSE 'N' END ACT,
                       CASE WHEN K.WK_DUE IS NOT NULL AND SYSDATE <= K.WK_DUE THEN 'Y' ELSE 'N' END IN_TIME,
                       TRUNC(K.WK_DUE) - TRUNC(SYSDATE) DAYS_LEFT
                  FROM HRMS.HR_EVAL_CASE K
                  JOIN HRMS.ECM100 E ON E.EMPCD = K.EMPCD {JobJoin}
                 WHERE K.EMPCD = :E AND K.FORM_TYPE = 'RENEW' AND K.WK_STATUS IS NOT NULL {filter}
                 ORDER BY CASE WHEN K.WK_STATUS = 'PENDING' THEN 0 ELSE 1 END, K.WK_SENT_DT DESC
            ) WHERE ROWNUM = 1",
            r => new
            {
                Id = Convert.ToInt32(r["ID"]), Status = r["STATUS"].ToString()!, End = (DateTime)r["END_DATE"],
                Term = r["NEXT_TERM"] is DBNull ? null : r["NEXT_TERM"].ToString(),
                Wk = r["WK_STATUS"].ToString()!,
                Due = r["WK_DUE"] is DBNull ? (DateTime?)null : (DateTime)r["WK_DUE"],
                Ans = r["WK_ANSWER_DT"] is DBNull ? (DateTime?)null : (DateTime)r["WK_ANSWER_DT"],
                Job = r["JOB_NAME"] is DBNull ? null : r["JOB_NAME"].ToString(),
                Act = r["ACT"].ToString() == "Y", InTime = r["IN_TIME"].ToString() == "Y",
                Left = r["DAYS_LEFT"] is DBNull ? (int?)null : Convert.ToInt32(r["DAYS_LEFT"])
            },
            ps.ToArray())).FirstOrDefault();
        if (row == null) return null;

        var nx = EmpEvalWorkerText.Build(row.End, row.Term);
        string? closed = row.Status == "CANCELLED" || !row.Act ? "CANCELLED"
                       : row.Wk == "NORESP" || !row.InTime ? "EXPIRED" : null;
        bool canAnswer = closed == null && row.Wk is "PENDING" or "AGREE" or "DISAGREE";
        var history = await _db.ExecuteQueryAsync(@"
            SELECT ACTION, INST_DT FROM HRMS.HR_EVAL_CASE_LOG
             WHERE CASE_ID = :C AND ACTION IN ('WK_AGREE','WK_DISAGREE') ORDER BY ID DESC",
            r => (object)new { ACTION = r["ACTION"].ToString(), AT = r["INST_DT"] is DBNull ? null : ((DateTime)r["INST_DT"]).ToString("yyyy-MM-dd HH:mm") },
            new OracleParameter("C", row.Id));
        var job = VniConverter.ToUnicode(row.Job)?.Trim();

        // CHỈ các trường dưới đây (spec mục 3.1) — không điểm, không kết quả quản lý / HR
        return new Dictionary<string, object?>
        {
            ["ID"] = row.Id,
            ["END_DATE"] = row.End.ToString("yyyy-MM-dd"),
            ["JOB_NAME"] = string.IsNullOrEmpty(job) ? null : job,
            ["NEXT_TERM"] = nx.Term,
            ["NEXT_FROM"] = nx.From.ToString("yyyy-MM-dd"),
            ["NEXT_TO"] = nx.To?.ToString("yyyy-MM-dd"),
            ["NEXT_TEXT_VI"] = nx.Vi,
            ["NEXT_TEXT_EN"] = nx.En,
            ["WK_STATUS"] = row.Wk,
            ["WK_DUE"] = row.Due?.ToString("yyyy-MM-dd HH:mm"),
            ["WK_ANSWER_DT"] = row.Ans?.ToString("yyyy-MM-dd HH:mm"),
            ["CAN_ANSWER"] = canAnswer,
            ["DAYS_LEFT"] = row.Left,
            ["CLOSED_REASON"] = closed,
            ["HISTORY"] = history
        };
    }

    // Kiểm toàn bộ ở server trong 1 transaction, giờ theo SYSDATE của DB
    public async Task<(bool ok, string msg, object? data)> AnswerAsync(string empcd, int caseId, string? choice, string? channel)
    {
        if (string.IsNullOrWhiteSpace(empcd) || !await ReadyAsync()) return (false, "Chức năng chưa được bật trên hệ thống", null);
        empcd = empcd.Trim();
        var ch = (choice ?? "").Trim().ToUpper();
        if (ch is not ("AGREE" or "DISAGREE")) return (false, "Lựa chọn không hợp lệ", null);
        var via = string.Equals(channel, "APP", StringComparison.OrdinalIgnoreCase) ? "APP" : "WEB";

        string prev;
        await using (var tx = await _db.BeginTransactionAsync())
        {
            // AND K.EMPCD = :E: không khoá / không tiết lộ phiếu của người khác
            var c = (await _db.ExecuteQueryAsync(tx, $@"
                SELECT K.FORM_TYPE, K.STATUS, K.WK_STATUS, NVL(K.WK_ROUND, 1) WK_ROUND, K.END_DATE, K.NEXT_TERM,
                       CASE WHEN {ActiveSql} THEN 'Y' ELSE 'N' END ACT,
                       CASE WHEN K.WK_DUE IS NOT NULL AND SYSDATE <= K.WK_DUE THEN 'Y' ELSE 'N' END IN_TIME
                  FROM HRMS.HR_EVAL_CASE K
                  JOIN HRMS.ECM100 E ON E.EMPCD = K.EMPCD
                 WHERE K.ID = :C AND K.EMPCD = :E
                   FOR UPDATE OF K.WK_STATUS",
                r => new
                {
                    Form = r["FORM_TYPE"].ToString(), Status = r["STATUS"].ToString(),
                    Wk = r["WK_STATUS"] is DBNull ? null : r["WK_STATUS"].ToString(),
                    Round = Convert.ToInt32(r["WK_ROUND"]), End = (DateTime)r["END_DATE"],
                    Term = r["NEXT_TERM"] is DBNull ? null : r["NEXT_TERM"].ToString(),
                    Act = r["ACT"].ToString() == "Y", InTime = r["IN_TIME"].ToString() == "Y"
                },
                new OracleParameter("C", caseId), new OracleParameter("E", empcd))).FirstOrDefault();
            if (c == null || c.Form != "RENEW") return (false, "Không tìm thấy phiếu xác nhận", null);
            if (c.Status == "CANCELLED" || !c.Act) return (false, "Phiếu không còn hiệu lực", null);
            if (c.Wk is null or "NORESP" || !c.InTime) return (false, "Đã hết hạn xác nhận. Vui lòng liên hệ PNS", null);
            prev = c.Wk;
            if (prev != ch)   // bấm lại đúng lựa chọn cũ: không ghi log, không báo
            {
                await _db.ExecuteNonQueryAsync(tx, @"
                    UPDATE HRMS.HR_EVAL_CASE SET WK_STATUS = :CH, WK_ANSWER_DT = SYSDATE, UPDT_ID = :E WHERE ID = :C",
                    new OracleParameter("CH", ch), new OracleParameter("E", empcd), new OracleParameter("C", caseId));
                var nx = EmpEvalWorkerText.Build(c.End, c.Term);
                var what = ch == "AGREE" ? "Đồng ý tái ký" : "Không đồng ý tái ký";
                await _cases.LogAsync(tx, caseId, ch == "AGREE" ? "WK_AGREE" : "WK_DISAGREE", null,
                    (prev == "PENDING" ? $"NV chọn {what}" : $"NV đổi ý: {what}") + $" (lượt {c.Round})"
                    + (ch == "AGREE" ? $" — HĐ tiếp: {nx.Vi}" : "") + $" (qua {via})", empcd);
                await tx.CommitAsync();
            }
        }

        if (prev != ch)
        {
            try   // lỗi báo không làm hỏng kết quả đã lưu
            {
                var info = await InfoAsync(caseId);
                if (info != null) await NotifyAsync(ch == "AGREE" ? "EVAL_WK_AGREED" : "EVAL_WK_DISAGREED", info, "SYSTEM");
            }
            catch (Exception ex) { Console.Error.WriteLine($"[EmpEvalWk] báo kết quả #{caseId} lỗi: {ex.Message}"); }
        }
        object? data = null;
        try { data = await GetForWorkerAsync(empcd, caseId); } catch { /* đã lưu xong — trang tự tải lại */ }
        return (true, ch == "AGREE" ? "Đã ghi nhận: Đồng ý tái ký hợp đồng" : "Đã ghi nhận: Không đồng ý tái ký hợp đồng", data);
    }

    // Popup khi mở app + thẻ Trang chủ: phiếu đang chờ NV chọn, còn hạn. null = không có / chưa bật.
    public async Task<Dictionary<string, object?>?> PopupItemAsync(string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd) || !await ReadyAsync()) return null;
        return (await _db.ExecuteQueryAsync($@"
            SELECT * FROM (
                SELECT K.ID, K.END_DATE, K.WK_DUE, TRUNC(K.WK_DUE) - TRUNC(SYSDATE) DAYS_LEFT
                  FROM HRMS.HR_EVAL_CASE K
                  JOIN HRMS.ECM100 E ON E.EMPCD = K.EMPCD AND {ActiveSql}
                 WHERE K.EMPCD = :E AND K.FORM_TYPE = 'RENEW' AND K.STATUS <> 'CANCELLED'
                   AND K.WK_STATUS = 'PENDING' AND SYSDATE <= K.WK_DUE
                 ORDER BY K.WK_DUE
            ) WHERE ROWNUM = 1",
            r => new Dictionary<string, object?>
            {
                ["ID"] = Convert.ToInt32(r["ID"]),
                ["END_DATE"] = ((DateTime)r["END_DATE"]).ToString("yyyy-MM-dd"),
                ["DUE"] = ((DateTime)r["WK_DUE"]).ToString("yyyy-MM-dd HH:mm"),
                ["DAYS_LEFT"] = Convert.ToInt32(r["DAYS_LEFT"])
            },
            new OracleParameter("E", empcd.Trim()))).FirstOrDefault();
    }

    public Task<Dictionary<string, object?>?> HomeItemAsync(string empcd) => PopupItemAsync(empcd);

    // ════════════════════════════════════════════════════════════════════
    //  HR "Gửi lại" (từng người / chọn nhiều) — mở hạn mới, được phép sau ngày hết HĐ
    // ════════════════════════════════════════════════════════════════════

    public async Task<(int ok, List<string> errors)> ResendAsync(List<int> ids, string? dueStr, string actor)
    {
        if (!await ReadyAsync()) return (0, new() { "Chức năng chưa được bật trên hệ thống" });
        if (!DateTime.TryParseExact(dueStr ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var due))
            return (0, new() { "Hạn mới không hợp lệ" });
        // So với ngày của DB (không dùng giờ máy app)
        var inRange = (await _db.ExecuteQueryAsync(
            "SELECT CASE WHEN :D >= TRUNC(SYSDATE) AND :D <= TRUNC(SYSDATE) + :MX THEN 'Y' ELSE 'N' END F FROM DUAL",
            r => r["F"].ToString(),
            new OracleParameter("D", OracleDbType.Date) { Value = due.Date },
            new OracleParameter("MX", ResendMaxDays))).FirstOrDefault() == "Y";
        if (!inRange) return (0, new() { "Hạn mới không hợp lệ" });

        int ask = AskDays, n = 0;
        var errors = new List<string>();
        var toNotify = new List<int>();
        foreach (var id in ids.Distinct())
        {
            try
            {
                await using var tx = await _db.BeginTransactionAsync();
                var c = (await _db.ExecuteQueryAsync(tx, $@"
                    SELECT K.EMPCD, K.FORM_TYPE, K.STATUS, K.WK_STATUS, NVL(K.WK_ROUND, 0) WK_ROUND, K.FINAL_RESULT,
                           CASE WHEN {ActiveSql} THEN 'Y' ELSE 'N' END ACT,
                           CASE WHEN TRUNC(SYSDATE) < K.END_DATE - :ASK AND NOT ({HoldSql}) THEN 'Y' ELSE 'N' END EARLY
                      FROM HRMS.HR_EVAL_CASE K
                      JOIN HRMS.ECM100 E ON E.EMPCD = K.EMPCD
                     WHERE K.ID = :C
                       FOR UPDATE OF K.WK_STATUS",
                    r => new
                    {
                        Emp = r["EMPCD"].ToString()!, Form = r["FORM_TYPE"].ToString(), Status = r["STATUS"].ToString(),
                        Wk = r["WK_STATUS"] is DBNull ? null : r["WK_STATUS"].ToString(),
                        Round = Convert.ToInt32(r["WK_ROUND"]),
                        Final = r["FINAL_RESULT"] is DBNull ? null : r["FINAL_RESULT"].ToString(),
                        Act = r["ACT"].ToString() == "Y", Early = r["EARLY"].ToString() == "Y"
                    },
                    new OracleParameter("ASK", ask), new OracleParameter("C", id))).FirstOrDefault();
                if (c == null) { errors.Add($"#{id}: không tìm thấy"); continue; }
                if (c.Form != "RENEW" || c.Status == "CANCELLED") { errors.Add($"{c.Emp}: phiếu đã huỷ"); continue; }
                if (!c.Act) { errors.Add($"{c.Emp}: NV đã nghỉ việc"); continue; }
                if (c.Wk is "AGREE" or "DISAGREE") { errors.Add($"{c.Emp}: NV đã xác nhận"); continue; }
                if (c.Wk == null && c.Early) { errors.Add($"{c.Emp}: chưa tới ngày gửi"); continue; }
                // Đã chốt Không tái ký trước khi gửi -> không hỏi NV (job cũng không gửi)
                if (c.Wk == null && c.Final == "NOT_RENEW") { errors.Add($"{c.Emp}: HR đã chốt Không tái ký — không gửi xác nhận"); continue; }

                await _db.ExecuteNonQueryAsync(tx, @"
                    UPDATE HRMS.HR_EVAL_CASE
                       SET WK_STATUS = 'PENDING', WK_ROUND = NVL(WK_ROUND, 0) + 1, WK_SENT_DT = SYSDATE,
                           WK_DUE = :D + 1 - 1/86400, WK_REMIND_DT = NULL, UPDT_ID = :A
                     WHERE ID = :C",
                    new OracleParameter("D", OracleDbType.Date) { Value = due.Date },
                    new OracleParameter("A", actor), new OracleParameter("C", id));
                await _cases.LogAsync(tx, id, "WK_RESEND", null,
                    $"HR gửi lại xác nhận — hạn mới {EmpEvalWorkerText.D(due)} (lượt {c.Round + 1})", actor);
                await tx.CommitAsync();
                n++;
                toNotify.Add(id);
            }
            catch (Exception ex) { errors.Add($"#{id}: {ex.Message}"); }
        }
        foreach (var id in toNotify)
        {
            try
            {
                var info = await InfoAsync(id);
                if (info != null) await NotifyAsync("EVAL_WK_ASK", info, actor);
            }
            catch (Exception ex) { Console.Error.WriteLine($"[EmpEvalWk] báo gửi lại #{id} lỗi: {ex.Message}"); }
        }
        return (n, errors);
    }
}
