using HR_api.Data;
using HR_api.Models.EmpEval;
using HR_api.Models.Notification;
using HR_api.Helpers;
using Oracle.ManagedDataAccess.Client;

namespace HR_api.Services;

// HR xử lý cuối hồ sơ đánh giá (bước 4) — DANH_GIA_NV_PHAN_TICH.txt mục 6:
//   - Sửa vi phạm khi ERP sai: bỏ tính 1 ngày / thêm dòng tay -> tính lại điểm mục + điểm nhân sự (có log ai, lúc nào)
//   - Yêu cầu làm lại: HR chọn cấp + hạn mới (cũng dùng để mở lại cho cấp đã quá hạn); các cấp sau quay về chờ
//   - Chốt: HR quyết kết quả cuối (không sửa điểm quản lý); chốt hàng loạt chỉ cho hồ sơ KHÔNG lệch
//     (tái ký: điểm NS đạt + quản lý đồng ý -> tái ký; cả 2 không -> không tái ký; thử việc: theo kết luận quản lý)
//   - Chốt xong báo app cho các quản lý đã chấm (KHÔNG báo NV được đánh giá)
public class EmpEvalHrService
{
    private readonly OracleService _db;
    private readonly EmpEvalRuleService _rules;
    private readonly EmpEvalCaseService _cases;
    private readonly NotificationHelper _noti;
    private readonly IWebHostEnvironment _env;
    private readonly IConfiguration _config;

    public EmpEvalHrService(OracleService db, EmpEvalRuleService rules, EmpEvalCaseService cases,
                            NotificationHelper noti, IWebHostEnvironment env, IConfiguration config)
    {
        _db = db; _rules = rules; _cases = cases; _noti = noti; _env = env; _config = config;
    }

    private record CaseHead(int Id, string Form, string Status, int RulesetId, bool IsStaff, string Emp);

    private async Task<CaseHead?> HeadAsync(int caseId, OracleTxScope? tx = null)
    {
        const string sql = "SELECT ID, FORM_TYPE, STATUS, RULESET_ID, IS_STAFF, EMPCD FROM HRMS.HR_EVAL_CASE WHERE ID = :C";
        Func<OracleDataReader, CaseHead> map = r => new CaseHead(Convert.ToInt32(r["ID"]), r["FORM_TYPE"].ToString()!, r["STATUS"].ToString()!,
            Convert.ToInt32(r["RULESET_ID"]), r["IS_STAFF"].ToString() == "Y", r["EMPCD"].ToString()!);
        var p = new OracleParameter("C", caseId);
        return (tx == null ? await _db.ExecuteQueryAsync(sql, map, p) : await _db.ExecuteQueryAsync(tx, sql, map, p)).FirstOrDefault();
    }

    private static bool Open(string status) => status is "LISTED" or "IN_PROGRESS" or "WAITING_HR";

    // ── Sửa vi phạm ─────────────────────────────────────────────────────────

    public async Task<(bool ok, string msg)> ToggleDayAsync(int caseId, EvalDayToggleRequest req)
    {
        var h = await HeadAsync(caseId);
        if (h == null) return (false, "Không tìm thấy hồ sơ");
        if (!Open(h.Status)) return (false, "Hồ sơ đã chốt / đã huỷ");
        var day = (await _db.ExecuteQueryAsync(
            "SELECT ITEM_CD, DAT, KIND FROM HRMS.HR_EVAL_CASE_DAY WHERE ID = :D AND CASE_ID = :C",
            r => (Item: r["ITEM_CD"].ToString()!, Dat: (DateTime)r["DAT"], Kind: r["KIND"] == DBNull.Value ? "" : r["KIND"].ToString()),
            new OracleParameter("D", req.DAY_ID), new OracleParameter("C", caseId))).FirstOrDefault();
        if (day.Item == null) return (false, "Không tìm thấy dòng vi phạm");

        await using var tx = await _db.BeginTransactionAsync();
        if (await _cases.LockOpenStatusAsync(tx, caseId) is { } lockErr) return (false, lockErr);
        int upd = await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_EVAL_CASE_DAY SET EXCLUDED = :E WHERE ID = :D AND CASE_ID = :C",
            new OracleParameter("E", req.EXCLUDED ? "Y" : "N"), new OracleParameter("D", req.DAY_ID), new OracleParameter("C", caseId));
        // Tính lại / Gửi chạy cùng lúc vừa thay dòng chi tiết (ID mới) -> không đổi gì, không báo thành công giả
        if (upd == 0) return (false, "Dữ liệu vừa được tính lại — tải lại hồ sơ rồi thao tác lại");
        var score = await _cases.RescoreAsync(tx, h.Id);
        await _cases.LogAsync(tx, caseId, "HR_ADJUST", null,
            $"{(req.EXCLUDED ? "Bỏ tính" : "Tính lại")} {EmpEvalRuleService.ItemName(day.Item)} ngày {day.Dat:dd/MM/yyyy} {day.Kind}".Trim()
            + (string.IsNullOrWhiteSpace(req.NOTE) ? "" : $" — {req.NOTE.Trim()}") + $" → điểm NS {Sc(score)}", req.ACTOR_EMPCD ?? "SYSTEM");
        await tx.CommitAsync();
        return (true, Done("Đã cập nhật", score));
    }

    public async Task<(bool ok, string msg)> AddDayAsync(int caseId, EvalDayAddRequest req)
    {
        var h = await HeadAsync(caseId);
        if (h == null) return (false, "Không tìm thấy hồ sơ");
        if (h.Form != "RENEW") return (false, "Thử việc không có điểm nhân sự");
        if (!Open(h.Status)) return (false, "Hồ sơ đã chốt / đã huỷ");
        if (!DateTime.TryParse(req.DAT, out var dat)) return (false, "Ngày không hợp lệ");
        if (req.ITEM_CD == EmpEvalRuleService.BonusItem) return await AddBonusAsync(h, dat, req);
        var rules = await _rules.GetByIdAsync(h.RulesetId);
        var it = rules?.ITEMS.FirstOrDefault(i => i.ITEM_CD == req.ITEM_CD && i.IS_ACTIVE);
        if (it == null) return (false, "Chỉ số không có trong quy tắc của hồ sơ");
        if (req.ITEM_CD is "DISCIPLINE" or "LATE_EARLY" && (req.VAL ?? 0) <= 0)
            return (false, req.ITEM_CD == "DISCIPLINE" ? "Nhập số tháng kỷ luật" : "Nhập số phút trễ / sớm");

        // Hồ sơ chưa có dòng điểm của chỉ số này (lỗi tính điểm lúc tạo) -> dòng tay sẽ không được tính
        var hasItem = (await _db.ExecuteQueryAsync(
            "SELECT COUNT(*) N FROM HRMS.HR_EVAL_CASE_ITEM WHERE CASE_ID = :C AND ITEM_CD = :CD",
            r => Convert.ToInt32(r["N"]), new OracleParameter("C", caseId), new OracleParameter("CD", req.ITEM_CD))).FirstOrDefault() > 0;
        if (!hasItem) return (false, "Hồ sơ chưa có điểm của chỉ số này — bấm \"Tính lại\" trước rồi thêm dòng");

        decimal minus = MinusFor(it, req.VAL);
        await using var tx = await _db.BeginTransactionAsync();
        if (await _cases.LockOpenStatusAsync(tx, caseId) is { } lockErr) return (false, lockErr);
        if (await DuplicateManualAsync(tx, caseId, req.ITEM_CD, dat, req.VAL, req.NOTE)) return (false, "Đã có dòng giống hệt (cùng ngày, giá trị, ghi chú)");
        await _db.ExecuteNonQueryAsync(tx, @"
            INSERT INTO HRMS.HR_EVAL_CASE_DAY (CASE_ID, ITEM_CD, DAT, KIND, VAL, MINUS_PT, NOTE, EXCLUDED, IS_MANUAL)
            VALUES (:C, :CD, :DT, 'HR', :V, :M, :N, 'N', 'Y')",
            new OracleParameter("C", caseId), new OracleParameter("CD", req.ITEM_CD),
            new OracleParameter("DT", OracleDbType.Date) { Value = dat.Date },
            new OracleParameter("V", OracleDbType.Decimal) { Value = (object?)req.VAL ?? DBNull.Value },
            new OracleParameter("M", OracleDbType.Decimal) { Value = minus },
            new OracleParameter("N", OracleDbType.NVarchar2) { Value = (object?)Cut(req.NOTE?.Trim(), 500) ?? DBNull.Value });
        var score = await _cases.RescoreAsync(tx, h.Id);
        await _cases.LogAsync(tx, caseId, "HR_ADJUST", null,
            $"Thêm tay {EmpEvalRuleService.ItemName(req.ITEM_CD)} ngày {dat:dd/MM/yyyy}" + (req.VAL != null ? $" ({req.VAL})" : "")
            + (string.IsNullOrWhiteSpace(req.NOTE) ? "" : $" — {req.NOTE.Trim()}") + $" → điểm NS {Sc(score)}", req.ACTOR_EMPCD ?? "SYSTEM");
        await tx.CommitAsync();
        return (true, Done("Đã thêm", score));
    }

    // HR cộng điểm tay (05/12/2026): số điểm + lý do bắt buộc; tổng điểm cộng vẫn không vượt BONUS_MAX của quy tắc
    private async Task<(bool ok, string msg)> AddBonusAsync(CaseHead h, DateTime dat, EvalDayAddRequest req)
    {
        if (req.VAL is not > 0 || req.VAL > 100) return (false, "Nhập số điểm cộng (lớn hơn 0, tối đa 100)");
        var note = req.NOTE?.Trim();
        if (string.IsNullOrEmpty(note) || note.Length < 3) return (false, "Ghi lý do cộng điểm");
        var rules = await _rules.GetByIdAsync(h.RulesetId);
        decimal max = rules?.BONUS_MAX ?? EmpEvalRuleService.BonusMaxDefault;
        if (max <= 0) return (false, "Quy tắc của hồ sơ này không cho điểm cộng (tối đa 0)");
        await using var tx = await _db.BeginTransactionAsync();
        if (await _cases.LockOpenStatusAsync(tx, h.Id) is { } lockErr) return (false, lockErr);
        if (await DuplicateManualAsync(tx, h.Id, EmpEvalRuleService.BonusItem, dat, req.VAL, note)) return (false, "Đã có dòng giống hệt (cùng ngày, số điểm, lý do)");
        await _db.ExecuteNonQueryAsync(tx, @"
            INSERT INTO HRMS.HR_EVAL_CASE_DAY (CASE_ID, ITEM_CD, DAT, KIND, VAL, MINUS_PT, NOTE, EXCLUDED, IS_MANUAL)
            VALUES (:C, :CD, :DT, 'HR', :V, 0, :N, 'N', 'Y')",
            new OracleParameter("C", h.Id), new OracleParameter("CD", EmpEvalRuleService.BonusItem),
            new OracleParameter("DT", OracleDbType.Date) { Value = dat.Date },
            new OracleParameter("V", OracleDbType.Decimal) { Value = req.VAL },
            new OracleParameter("N", OracleDbType.NVarchar2) { Value = Cut(note, 500) });
        var score = await _cases.RescoreAsync(tx, h.Id);
        // Tổng điểm cộng (còn tính) vượt trần -> báo HR là phần dư không được cộng
        var raw = (await _db.ExecuteQueryAsync(tx,
            "SELECT NVL(SUM(VAL), 0) S FROM HRMS.HR_EVAL_CASE_DAY WHERE CASE_ID = :C AND ITEM_CD = :CD AND EXCLUDED = 'N'",
            r => Convert.ToDecimal(r["S"]), new OracleParameter("C", h.Id), new OracleParameter("CD", EmpEvalRuleService.BonusItem))).First();
        await _cases.LogAsync(tx, h.Id, "HR_ADJUST", null, $"Cộng tay +{req.VAL:0.##} điểm — {note} → điểm NS {Sc(score)}", req.ACTOR_EMPCD ?? "SYSTEM");
        await tx.CommitAsync();
        return (true, Done("Đã thêm", score) + (raw > max ? $" (tổng điểm cộng {raw:0.##} vượt tối đa, chỉ tính +{max:0.##})" : ""));
    }

    public async Task<(bool ok, string msg)> DeleteDayAsync(int caseId, EvalDayDeleteRequest req)
    {
        var h = await HeadAsync(caseId);
        if (h == null) return (false, "Không tìm thấy hồ sơ");
        if (!Open(h.Status)) return (false, "Hồ sơ đã chốt / đã huỷ");
        await using var tx = await _db.BeginTransactionAsync();
        if (await _cases.LockOpenStatusAsync(tx, caseId) is { } lockErr) return (false, lockErr);
        int n = await _db.ExecuteNonQueryAsync(tx, "DELETE FROM HRMS.HR_EVAL_CASE_DAY WHERE ID = :D AND CASE_ID = :C AND IS_MANUAL = 'Y'",
            new OracleParameter("D", req.DAY_ID), new OracleParameter("C", caseId));
        if (n == 0) return (false, "Chỉ xoá được dòng HR thêm tay (dòng từ ERP thì bấm bỏ tính)");
        var score = await _cases.RescoreAsync(tx, h.Id);
        await _cases.LogAsync(tx, caseId, "HR_ADJUST", null, $"Xoá dòng thêm tay → điểm NS {Sc(score)}", req.ACTOR_EMPCD ?? "SYSTEM");
        await tx.CommitAsync();
        return (true, Done("Đã xoá", score));
    }

    private static string Sc(decimal? score) => score?.ToString("0.##") ?? "(chưa có)";
    private static string Done(string what, decimal? score) =>
        score == null ? $"{what} — hồ sơ chưa có điểm nhân sự, bấm \"Tính lại\"" : $"{what} — điểm nhân sự {score:0.##}";

    // Bấm đúp / gửi lại: cùng chỉ số + ngày + giá trị + ghi chú vừa thêm tay (khoá hồ sơ đã giữ nên request sau thấy dòng trước)
    private async Task<bool> DuplicateManualAsync(OracleTxScope tx, int caseId, string item, DateTime dat, decimal? val, string? note)
    {
        var n = (await _db.ExecuteQueryAsync(tx, @"
            SELECT COUNT(*) N FROM HRMS.HR_EVAL_CASE_DAY
             WHERE CASE_ID = :C AND ITEM_CD = :CD AND DAT = :DT AND IS_MANUAL = 'Y'
               AND NVL(VAL, -1) = NVL(:V, -1) AND NVL(NOTE, N' ') = NVL(:N, N' ')",
            r => Convert.ToInt32(r["N"]),
            new OracleParameter("C", caseId), new OracleParameter("CD", item),
            new OracleParameter("DT", OracleDbType.Date) { Value = dat.Date },
            new OracleParameter("V", OracleDbType.Decimal) { Value = (object?)val ?? DBNull.Value },
            new OracleParameter("N", OracleDbType.NVarchar2) { Value = (object?)Cut(note?.Trim(), 500) ?? DBNull.Value })).FirstOrDefault();
        return n > 0;
    }

    // Điểm trừ cho 1 dòng theo thông số của chỉ số (dòng HR thêm tay)
    private static decimal MinusFor(EvalRuleItem it, decimal? val) => it.ITEM_CD switch
    {
        "KP"          => it.P1 ?? 20,
        "DISCIPLINE"  => (val ?? 3) >= (it.P3 ?? 6) ? it.P2 ?? 50 : it.P1 ?? 20,
        "LATE_EARLY"  => (val ?? 0) <= (it.P1 ?? 5) ? it.P2 ?? 10 : it.P3 ?? 20,
        "ATTENDANCE"  => 0,
        EmpEvalRuleService.OtItem => it.P2 ?? 10,   // khớp EmpEvalScoreService.OtUnconfirmedAsync
        _             => it.P2 ?? 20
    };

    // ── Yêu cầu làm lại ─────────────────────────────────────────────────────

    public async Task<(bool ok, string msg)> RedoAsync(int caseId, EvalRedoRequest req)
    {
        if (!DateTime.TryParse(req.DUE, out var due) || due.Date < DateTime.Today) return (false, "Hạn mới phải từ hôm nay trở đi");
        (string Emp, DateTime Due, string Form) notify;
        await using (var tx = await _db.BeginTransactionAsync())
        {
            if (await _cases.LockOpenStatusAsync(tx, caseId) is { } lockErr) return (false, lockErr);   // khoá hồ sơ trước dòng cấp
            var h = await HeadAsync(caseId, tx);
            if (h == null) return (false, "Không tìm thấy hồ sơ");
            if (h.Status is not ("IN_PROGRESS" or "WAITING_HR")) return (false, "Chỉ yêu cầu làm lại khi hồ sơ đang đánh giá hoặc chờ HR chốt");
            var lv = (await _db.ExecuteQueryAsync(tx, "SELECT LEVEL_CD, EMPCD, STATUS FROM HRMS.HR_EVAL_CASE_LEVEL WHERE CASE_ID = :C AND SEQ = :S",
                r => (Lv: r["LEVEL_CD"].ToString()!, Emp: r["EMPCD"].ToString()!, St: r["STATUS"].ToString()!),
                new OracleParameter("C", caseId), new OracleParameter("S", req.LEVEL_SEQ))).FirstOrDefault();
            if (lv.Emp == null) return (false, "Không tìm thấy cấp này trong hồ sơ");
            // Chỉ làm lại cấp ĐÃ qua (đã chấm / quá hạn) — chọn cấp chưa tới lượt sẽ thành 2 cấp cùng đang chấm
            if (lv.St is not ("DONE" or "TIMEOUT")) return (false, "Chỉ yêu cầu làm lại cấp đã chấm hoặc đã quá hạn");

            DateTime dueEnd = due.Date.AddDays(1).AddSeconds(-1);
            // Cấp được chọn mở lại; các cấp sau quay về chờ (kết quả cũ vẫn lưu trong lịch sử điểm của cấp đó)
            await _db.ExecuteNonQueryAsync(tx, @"
                UPDATE HRMS.HR_EVAL_CASE_LEVEL SET STATUS = 'ACTIVE', START_DT = SYSDATE, DUE_DT = :DD, DONE_DT = NULL, AUTO_NOTE = :N
                 WHERE CASE_ID = :C AND SEQ = :S",
                new OracleParameter("DD", OracleDbType.Date) { Value = dueEnd },
                new OracleParameter("N", OracleDbType.NVarchar2) { Value = "HR yêu cầu làm lại" + (string.IsNullOrWhiteSpace(req.NOTE) ? "" : ": " + Cut(req.NOTE.Trim(), 250)) },
                new OracleParameter("C", caseId), new OracleParameter("S", req.LEVEL_SEQ));
            await _db.ExecuteNonQueryAsync(tx, @"
                UPDATE HRMS.HR_EVAL_CASE_LEVEL SET STATUS = 'WAITING', START_DT = NULL, DUE_DT = NULL, DONE_DT = NULL,
                       AUTO_NOTE = NULL   -- bỏ ghi chú vòng trước (cấp dưới chưa đánh giá...), vòng mới tự ghi lại nếu quá hạn
                 WHERE CASE_ID = :C AND SEQ > :S",
                new OracleParameter("C", caseId), new OracleParameter("S", req.LEVEL_SEQ));
            // Kết luận trên hồ sơ quay về cấp đã chấm gần nhất TRƯỚC cấp làm lại (bỏ kết luận vòng trước của
            // cấp làm lại + các cấp sau) — tránh HR thấy kết luận cũ nếu cấp làm lại quá hạn rồi về "Chờ HR chốt"
            await _db.ExecuteNonQueryAsync(tx, @"
                UPDATE HRMS.HR_EVAL_CASE K
                   SET STATUS = 'IN_PROGRESS', UPDT_ID = :A,
                       (MGR_AGREE, MGR_SCORE) = (SELECT MAX(L.AGREE) KEEP (DENSE_RANK LAST ORDER BY L.SEQ),
                                                        MAX(L.MGR_SCORE) KEEP (DENSE_RANK LAST ORDER BY L.SEQ)
                                                   FROM HRMS.HR_EVAL_CASE_LEVEL L
                                                  WHERE L.CASE_ID = K.ID AND L.SEQ < :S AND L.STATUS = 'DONE')
                 WHERE K.ID = :C",
                new OracleParameter("A", req.ACTOR_EMPCD ?? "SYSTEM"), new OracleParameter("S", req.LEVEL_SEQ),
                new OracleParameter("C", caseId));
            await _cases.LogAsync(tx, caseId, "REDO", req.LEVEL_SEQ,
                $"HR yêu cầu {lv.Lv} {lv.Emp} làm lại, hạn {due:dd/MM/yyyy}" + (string.IsNullOrWhiteSpace(req.NOTE) ? "" : $" — {req.NOTE.Trim()}"),
                req.ACTOR_EMPCD ?? "SYSTEM");
            await tx.CommitAsync();
            notify = (lv.Emp, dueEnd, h.Form);
        }
        var map = new Dictionary<string, (int Count, DateTime Due, string Form)>();
        EmpEvalCaseService.AddNotify(map, notify.Emp, notify.Due, notify.Form);
        await _cases.NotifyTodoAsync(map);
        return (true, "Đã gửi yêu cầu làm lại");
    }

    // ── Chốt ────────────────────────────────────────────────────────────────

    public async Task<(int ok, List<string> skipped)> FinalizeAsync(EvalFinalizeRequest req, bool onlyWaitingHr = false)
    {
        string actor = req.ACTOR_EMPCD ?? "SYSTEM";
        string? forced = req.RESULT?.Trim().ToUpper();
        if (forced != null && forced is not ("RENEW" or "NOT_RENEW" or "PASS" or "FAIL"))
            return (0, new() { "Kết quả không hợp lệ" });

        var skipped = new List<string>();
        var notify = new Dictionary<string, (int Count, string Form, string Emp)>();
        int ok = 0;
        // NV xác nhận tái ký (HR 10/12/2026) — chỉ khi tính năng SẴN SÀNG (cờ bật + đủ cột), cờ tắt thì y như trước.
        // Hệ thống quyết định (chốt theo đề xuất / tự chốt) với phiếu tái ký:
        //   NV Không đồng ý / Không phản hồi -> bỏ qua (mọi kết quả), HR chốt tay từng phiếu;
        //   kết quả Tái ký mà NV chưa Đồng ý (chưa gửi / đang chờ) -> bỏ qua, chờ NV; Không tái ký -> chốt như cũ.
        // HR chốt tay (RESULT có giá trị) không bị chặn.
        bool wkOn = (forced == null || onlyWaitingHr) && await EmpEvalWorkerConfirmService.ReadyAsync(_db, _config);
        foreach (var id in req.IDS.Distinct())
        {
            await using var tx = await _db.BeginTransactionAsync();
            var c = (await _db.ExecuteQueryAsync(tx, @"
                SELECT EMPCD, FORM_TYPE, STATUS, FINAL_RESULT FROM HRMS.HR_EVAL_CASE K WHERE ID = :C FOR UPDATE OF K.STATUS",
                r => new { Emp = r["EMPCD"].ToString()!, Form = r["FORM_TYPE"].ToString()!, Status = r["STATUS"].ToString()!,
                           Prev = r["FINAL_RESULT"] == DBNull.Value ? null : r["FINAL_RESULT"].ToString() },
                new OracleParameter("C", id))).FirstOrDefault();
            if (c == null) { skipped.Add($"#{id}: không tìm thấy"); continue; }
            // Sửa kết quả đã chốt (kể cả hệ thống tự chốt): chỉ chốt từng hồ sơ, bắt buộc lý do (02/12/2026)
            bool reFinal = c.Status == "FINAL" && forced != null;
            if (reFinal && req.IDS.Distinct().Count() > 1) { skipped.Add($"{c.Emp}: sửa kết quả đã chốt làm từng hồ sơ"); continue; }
            if (reFinal && string.IsNullOrWhiteSpace(req.NOTE)) { skipped.Add($"{c.Emp}: sửa kết quả đã chốt phải ghi lý do"); continue; }
            if (!reFinal && c.Status is not ("WAITING_HR" or "IN_PROGRESS")) { skipped.Add($"{c.Emp}: chưa gửi / đã chốt / đã huỷ"); continue; }
            if (reFinal && c.Prev == forced) { skipped.Add($"{c.Emp}: kết quả không đổi"); continue; }
            string? wk = null;
            if (wkOn && c.Form == "RENEW")
            {
                wk = (await _db.ExecuteQueryAsync(tx, "SELECT WK_STATUS FROM HRMS.HR_EVAL_CASE WHERE ID = :C",
                    r => r["WK_STATUS"] is DBNull ? null : r["WK_STATUS"].ToString(), new OracleParameter("C", id))).FirstOrDefault();
                if (wk == "DISAGREE") { skipped.Add($"{c.Emp}: NV không đồng ý tái ký — HR chốt riêng"); continue; }
                if (wk == "NORESP") { skipped.Add($"{c.Emp}: NV không phản hồi xác nhận tái ký — HR chốt riêng"); continue; }
            }
            if (onlyWaitingHr)   // tự chốt: hồ sơ phải VẪN chờ HR và quyết định tính lại TRONG transaction vẫn ra đúng kết quả đó
            {
                if (c.Status != "WAITING_HR") { skipped.Add($"{c.Emp}: không còn chờ HR chốt"); continue; }
                var again = await _cases.DecideAsync(id, tx);
                if (again.Result != forced) { skipped.Add($"{c.Emp}: dữ liệu vừa thay đổi — để lần sau"); continue; }
            }

            string? result = forced;
            if (result == null)
            {
                if (c.Status != "WAITING_HR") { skipped.Add($"{c.Emp}: các cấp chưa đánh giá xong"); continue; }
                var oc = await _cases.DecideAsync(id, tx);   // theo cài đặt "Hệ thống quyết định" trên Quy tắc
                result = oc.Result;
                if (result == null) { skipped.Add($"{c.Emp}: {oc.Reason} — HR chốt riêng"); continue; }
            }
            if ((c.Form == "RENEW") != (result is "RENEW" or "NOT_RENEW")) { skipped.Add($"{c.Emp}: kết quả không đúng loại đánh giá"); continue; }
            if (wkOn && c.Form == "RENEW" && result == "RENEW" && wk != "AGREE") { skipped.Add($"{c.Emp}: NV chưa xác nhận tái ký — chờ NV đồng ý"); continue; }

            await _db.ExecuteNonQueryAsync(tx, @"
                UPDATE HRMS.HR_EVAL_CASE SET STATUS = 'FINAL', FINAL_RESULT = :R, FINAL_NOTE = :N, FINAL_BY = :A, FINAL_DT = SYSDATE, UPDT_ID = :A2
                 WHERE ID = :C",
                new OracleParameter("R", result),
                new OracleParameter("N", OracleDbType.NVarchar2) { Value = (object?)Cut(req.NOTE?.Trim(), 1000) ?? DBNull.Value },
                new OracleParameter("A", actor), new OracleParameter("A2", actor), new OracleParameter("C", id));
            // Báo kết quả cho người ĐÃ tham gia (đã chấm / đã tới lượt) — lấy trước khi đổi trạng thái cấp
            var approvers = await _db.ExecuteQueryAsync(tx,
                "SELECT DISTINCT EMPCD FROM HRMS.HR_EVAL_CASE_LEVEL WHERE CASE_ID = :C AND STATUS IN ('DONE','TIMEOUT','ACTIVE')",
                r => r["EMPCD"].ToString()!, new OracleParameter("C", id));
            // HR chốt sớm: cấp ĐANG chấm -> quá hạn (rời danh sách "Cần chấm"); cấp chưa tới lượt giữ nguyên WAITING
            // (không ghi "quá hạn" cho người chưa từng được giao, danh sách quản lý đã lọc theo trạng thái hồ sơ)
            await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_EVAL_CASE_LEVEL SET STATUS = 'TIMEOUT', DONE_DT = SYSDATE WHERE CASE_ID = :C AND STATUS = 'ACTIVE'",
                new OracleParameter("C", id));
            await _cases.LogAsync(tx, id, reFinal ? "REFINAL" : "FINAL", null,
                (reFinal ? $"HR sửa kết quả: {c.Prev} → {result}" : $"{(actor == "SYSTEM" ? "Hệ thống tự chốt" : "HR chốt")}: {result}")
                + (forced == null ? " (theo đề xuất)" : "")
                + (string.IsNullOrWhiteSpace(req.NOTE) ? "" : $" — {req.NOTE.Trim()}"), actor);
            await tx.CommitAsync();

            ok++;
            foreach (var a in approvers)
                notify[a] = notify.TryGetValue(a, out var x) ? (x.Count + 1, x.Form == c.Form ? c.Form : "MIXED", x.Emp) : (1, c.Form, c.Emp);
        }
        await NotifyResultAsync(notify);
        return (ok, skipped);
    }

    // Hệ thống tự chốt (bộ quy tắc bật AUTO_FINAL): hồ sơ chờ HR chốt mà hàm quyết định ra được kết quả.
    // Ô "HR xem" / chưa có điểm -> để nguyên chờ HR. ids = null: quét tất cả (job 10 phút).
    public async Task<int> AutoFinalizeAsync(IEnumerable<int>? ids = null)
    {
        if (!await _rules.DecisionColsReadyAsync()) return 0;
        // Chỉ 7h–20h như nhắc hạn (thông báo cho quản lý) — chấm lúc tối thì sáng hôm sau job 10 phút tự chốt
        var hour = DateTime.Now.Hour;
        if (hour < 7 || hour >= 20) return 0;
        var only = ids?.Distinct().ToList();
        if (only != null && only.Count == 0) return 0;
        string baseSql = @"
            SELECT K.ID FROM HRMS.HR_EVAL_CASE K
              JOIN HRMS.HR_EVAL_RULESET R ON R.FORM_TYPE = K.FORM_TYPE AND R.IS_CURRENT = 'Y'   -- tự chốt theo quy tắc HIỆN HÀNH
             WHERE K.STATUS = 'WAITING_HR' AND R.AUTO_FINAL = 'Y'
               AND NVL(K.LONG_LEAVE, 'N') <> 'Y'   -- nghỉ dài / thai sản: hệ thống không tự chốt, để HR xem";
        // NV không đồng ý / không phản hồi xác nhận tái ký (10/12/2026): không tự chốt — chỉ khi tính năng sẵn sàng (cờ + cột).
        // Tái ký mà NV chưa Đồng ý: FinalizeAsync tự bỏ qua trong transaction (để job lần sau chốt khi NV đã đồng ý).
        if (await EmpEvalWorkerConfirmService.ReadyAsync(_db, _config))
            baseSql += @"
               AND (K.FORM_TYPE <> 'RENEW' OR NVL(K.WK_STATUS, '-') NOT IN ('DISAGREE','NORESP'))";
        var cand = new List<int>();
        if (only == null) cand = await _db.ExecuteQueryAsync(baseSql, r => Convert.ToInt32(r["ID"]));
        else
            foreach (var chunk in only.Chunk(500))   // Oracle: IN tối đa 1000 phần tử
            {
                var ps = chunk.Select((v, i) => new OracleParameter($"I{i}", v)).ToArray();
                cand.AddRange(await _db.ExecuteQueryAsync($"{baseSql} AND K.ID IN ({string.Join(",", ps.Select(p => ":" + p.ParameterName))})",
                    r => Convert.ToInt32(r["ID"]), ps));
            }
        int n = 0;
        foreach (var id in cand)
        {
            try   // 1 hồ sơ lỗi không chặn các hồ sơ sau (job 10 phút sẽ thử lại hồ sơ đó)
            {
                var oc = await _cases.DecideAsync(id);
                if (oc.Result == null) continue;
                var (ok, _) = await FinalizeAsync(new EvalFinalizeRequest { IDS = new() { id }, RESULT = oc.Result, NOTE = oc.Reason, ACTOR_EMPCD = "SYSTEM" },
                                                  onlyWaitingHr: true);
                n += ok;
            }
            catch (Exception ex) { Console.Error.WriteLine($"EmpEval auto-final #{id} failed: {ex.Message}"); }
        }
        return n;
    }

    // 1 tin / quản lý: "HR đã chốt kết quả đánh giá ... của NV 25120113" hoặc "... của 5 NV"
    private async Task NotifyResultAsync(Dictionary<string, (int Count, string Form, string Emp)> map)
    {
        if (map.Count == 0) return;
        var allow = (_config["EmpEval:NotifyTestEmpCds"] ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
        foreach (var (emp, x) in map)
        {
            if (!_env.IsProduction() && !allow.Contains(emp)) continue;
            try
            {
                var ph = new Dictionary<string, string>
                {
                    ["formName"] = x.Form switch { "RENEW" => "tái ký hợp đồng", "PROBATION" => "thử việc", _ => "tái ký / thử việc" },
                    ["empCd"] = x.Count == 1 ? x.Emp : $"{x.Count} NV"
                };
                var phEn = new Dictionary<string, string>(ph)
                {
                    ["formNameEn"] = x.Form switch { "RENEW" => "contract renewal", "PROBATION" => "probation", _ => "renewal / probation" },
                    ["empCd"] = x.Count == 1 ? x.Emp : $"{x.Count} employees"
                };
                var (title, body, titleEn, bodyEn) = await _noti.GetTemplateAsync("EVAL_RESULT", ph, phEn);
                await _noti.SendNotificationAsync(new SendNotificationRequest
                {
                    TITLE = title, BODY = body, TITLE_EN = titleEn, BODY_EN = bodyEn,
                    NOTI_TYPE = "EMPCD", TARGET_VAL = emp, LINK_ACTION = "EVAL_RESULT", CREATED_BY = "SYSTEM"
                });
            }
            catch (Exception ex) { Console.WriteLine($"[EmpEval] notify result {emp} failed: {ex.Message}"); }
        }
    }

    // ── Dữ liệu xuất Excel theo tháng ───────────────────────────────────────

    public async Task<object> ExportDataAsync(string month, string form)
    {
        // NV xác nhận tái ký (10/12/2026): chỉ tái ký, chỉ khi bật cờ + đã có cột WK_* — chưa có thì Excel không có cột
        bool wkReady = form == "RENEW" && await EmpEvalWorkerConfirmService.ReadyAsync(_db, _config);
        var cases = await _db.ExecuteQueryAsync($@"
            SELECT K.ID, K.EMPCD, E.CNAME, E.IGENTDAT, K.DEPTCD, K.LINECD, K.WORKCD, B.DEPTNM, B.TEAMNM, B.WORKNM,
                   K.IS_STAFF, K.CONTRACT_ST, K.END_DATE, K.CONTRACT_SEQ, K.NEXT_TERM, K.STATUS, K.HR_SCORE, K.HR_PASS,
                   K.LONG_LEAVE, K.MGR_AGREE, K.MGR_SCORE, K.FINAL_RESULT, K.FINAL_NOTE, K.FINAL_BY, K.FINAL_DT, K.RULESET_ID
                   {(wkReady ? ", K.WK_STATUS, K.WK_DUE, K.WK_ANSWER_DT" : "")}
              FROM HRMS.HR_EVAL_CASE K
              JOIN HRMS.ECM100 E ON E.EMPCD = K.EMPCD
              LEFT JOIN (SELECT DEPTCD, LINECD, WORKCD, MAX(DEPTNM) DEPTNM, MAX(TEAMNM) TEAMNM, MAX(WORKNM) WORKNM FROM HRMS.EAM410
                          GROUP BY DEPTCD, LINECD, WORKCD) B ON B.DEPTCD = K.DEPTCD AND B.LINECD = K.LINECD AND B.WORKCD = K.WORKCD
             WHERE K.PERIOD_MONTH = :M AND K.FORM_TYPE = :F AND K.STATUS <> 'CANCELLED'
             ORDER BY K.IS_STAFF, K.DEPTCD, K.LINECD, K.WORKCD, K.EMPCD",
            r =>
            {
                var d = new Dictionary<string, object?>();
                for (int i = 0; i < r.FieldCount; i++)
                {
                    var v = r.GetValue(i);
                    // Lúc NV xác nhận cần cả giờ (Excel "dd/MM/yyyy HH:mm")
                    var fmt = r.GetName(i) == "WK_ANSWER_DT" ? "yyyy-MM-dd HH:mm" : "yyyy-MM-dd";
                    d[r.GetName(i)] = v == DBNull.Value ? null : v is DateTime dt ? dt.ToString(fmt) : v;
                }
                return d;
            },
            new OracleParameter("M", month), new OracleParameter("F", form));
        foreach (var row in cases) EmpEvalCaseService.AddNextPeriod(row);

        var items = await _db.ExecuteQueryAsync(@"
            SELECT I.CASE_ID, I.ITEM_CD, I.CNT, I.SCORE FROM HRMS.HR_EVAL_CASE_ITEM I
              JOIN HRMS.HR_EVAL_CASE K ON K.ID = I.CASE_ID
             WHERE K.PERIOD_MONTH = :M AND K.FORM_TYPE = :F",
            r => new { CASE_ID = Convert.ToInt32(r["CASE_ID"]), ITEM_CD = r["ITEM_CD"].ToString(),
                       CNT = r["CNT"] == DBNull.Value ? 0 : Convert.ToDecimal(r["CNT"]), SCORE = r["SCORE"] == DBNull.Value ? 0 : Convert.ToDecimal(r["SCORE"]) },
            new OracleParameter("M", month), new OracleParameter("F", form));

        var levels = await _db.ExecuteQueryAsync(@"
            SELECT L.CASE_ID, L.SEQ, L.LEVEL_CD, L.EMPCD, L.STATUS, L.AGREE, L.MGR_SCORE, L.REMARK FROM HRMS.HR_EVAL_CASE_LEVEL L
              JOIN HRMS.HR_EVAL_CASE K ON K.ID = L.CASE_ID
             WHERE K.PERIOD_MONTH = :M AND K.FORM_TYPE = :F ORDER BY L.CASE_ID, L.SEQ",
            r => new { CASE_ID = Convert.ToInt32(r["CASE_ID"]), SEQ = Convert.ToInt32(r["SEQ"]), LEVEL_CD = r["LEVEL_CD"].ToString(),
                       EMPCD = r["EMPCD"].ToString(), STATUS = r["STATUS"].ToString(),
                       AGREE = r["AGREE"] == DBNull.Value ? null : r["AGREE"].ToString(),
                       MGR_SCORE = r["MGR_SCORE"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(r["MGR_SCORE"]),
                       REMARK = r["REMARK"] == DBNull.Value ? null : r["REMARK"].ToString() },
            new OracleParameter("M", month), new OracleParameter("F", form));

        // Cột "Quản lý kết luận": gộp các cấp theo cách HIỆN HÀNH (MGR_AGG), không chỉ cấp chấm gần nhất
        var cur = await _rules.GetCurrentAsync(form);
        var rsCache = new Dictionary<int, EvalRuleset?>();
        foreach (var row in cases)
        {
            int id = Convert.ToInt32(row["ID"]), rid = Convert.ToInt32(row["RULESET_ID"]);
            var lv = levels.Where(l => l.CASE_ID == id).ToList();
            if (lv.Count == 0) continue;
            if (!rsCache.TryGetValue(rid, out var rs)) rsCache[rid] = rs = await _rules.GetForDecisionAsync(rid, form, cur);
            if (rs == null) continue;
            var c = EmpEvalDecision.Conclude(rs, form, lv.Select(l => new EmpEvalDecision.Level(l.SEQ, l.LEVEL_CD!, l.STATUS!, l.AGREE, l.MGR_SCORE))).C;
            if (c == null) continue;   // chưa kết luận được (đang chấm / hoà / không ai chấm) -> giữ giá trị cấp gần nhất
            row["MGR_AGREE"] = c.Agree; row["MGR_SCORE"] = c.Score;
        }
        return new { success = true, cases, items, levels, wkReady };
    }

    private static string? Cut(string? s, int max) => s == null ? null : s.Length <= max ? s : s[..max];
}
