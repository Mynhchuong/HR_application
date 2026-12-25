using Microsoft.AspNetCore.Mvc;
using HR_api.Models.EmpEval;
using HR_api.Services;

namespace HR_api.Controllers;

// Đánh giá tái ký HĐ / thử việc — bước 1: bộ quy tắc (có phiên bản) + tính điểm nhân sự.
// Phân quyền (chỉ HR/Admin chỉnh quy tắc) nằm ở HR_web như các module khác.
[ApiController]
[Route("apiHR/[controller]")]
public class EmpEvalController : ControllerBase
{
    private readonly EmpEvalRuleService _rules;
    private readonly EmpEvalScoreService _score;
    private readonly EmpEvalCaseService _cases;
    private readonly EmpEvalReviewService _review;
    private readonly EmpEvalHrService _hr;
    private readonly EmpEvalWorkerConfirmService _wk;

    public EmpEvalController(EmpEvalRuleService rules, EmpEvalScoreService score, EmpEvalCaseService cases,
                             EmpEvalReviewService review, EmpEvalHrService hr, EmpEvalWorkerConfirmService wk)
    {
        _hr = hr;
        _wk = wk;
        _rules = rules;
        _score = score;
        _cases = cases;
        _review = review;
    }

    // GET /apiHR/EmpEval/rules?form=RENEW|PROBATION — phiên bản đang áp dụng
    [HttpGet("rules")]
    public async Task<IActionResult> GetRules(string form = "RENEW")
    {
        try
        {
            form = (form ?? "").ToUpper();
            if (!EmpEvalRuleService.FormTypes.Contains(form)) return Ok(new { success = false, message = "Loại đánh giá không hợp lệ" });
            var data = await _rules.GetCurrentAsync(form);
            return Ok(new
            {
                success = true, tablesReady = await _rules.TablesReadyAsync(), decisionReady = await _rules.DecisionColsReadyAsync(),
                bonusReady = await _rules.BonusColsReadyAsync(),
                scaleReady = await _rules.AllScaleReadyAsync(),   // cột kiểu chấm theo câu + % mức + mô tả đã thêm chưa
                courses = form == "RENEW" ? await _rules.BonusCourseOptionsAsync() : null,   // khoá học để chọn cộng điểm
                data
            });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // GET /apiHR/EmpEval/rules/versions?form= — lịch sử các phiên bản
    [HttpGet("rules/versions")]
    public async Task<IActionResult> GetVersions(string form = "RENEW")
    {
        try { return Ok(new { success = true, data = await _rules.ListVersionsAsync((form ?? "").ToUpper()) }); }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // GET /apiHR/EmpEval/rules/{id} — xem 1 phiên bản cũ
    [HttpGet("rules/{id:int}")]
    public async Task<IActionResult> GetRuleset(int id)
    {
        try
        {
            var data = await _rules.GetByIdAsync(id);
            return Ok(data == null ? new { success = false, message = "Không tìm thấy phiên bản" } : (object)new { success = true, data });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // POST /apiHR/EmpEval/rules/save — HR lưu = tạo phiên bản mới (hồ sơ đang chạy giữ bản cũ)
    [HttpPost("rules/save")]
    public async Task<IActionResult> SaveRules([FromBody] EvalRulesetSaveRequest req)
    {
        try
        {
            if (req?.RULESET == null) return Ok(new { success = false, message = "Thiếu dữ liệu" });
            if (!await _rules.TablesReadyAsync()) return Ok(new { success = false, message = "Chưa tạo bảng quy tắc (create_emp_eval_rules.sql)" });
            var id = await _rules.SaveNewVersionAsync(req.RULESET, string.IsNullOrWhiteSpace(req.ACTOR_EMPCD) ? "SYSTEM" : req.ACTOR_EMPCD);
            return Ok(new { success = true, message = "Đã lưu phiên bản mới", data = new { id } });
        }
        catch (InvalidOperationException ex) { return Ok(new { success = false, message = ex.Message }); }
        catch (Exception ex) { return Ok(new { success = false, message = "Lưu thất bại: " + ex.Message }); }
    }

    // POST /apiHR/EmpEval/hr-score-preview — tính thử quy tắc CHƯA lưu (tối đa 20 NV), mỗi NV lấy HĐ có thời hạn mới nhất
    [HttpPost("hr-score-preview")]
    public async Task<IActionResult> HrScorePreview([FromBody] EvalHrPreviewRequest req)
    {
        try
        {
            if (req?.RULESET == null) return Ok(new { success = false, message = "Thiếu quy tắc" });
            req.RULESET.FORM_TYPE = "RENEW";
            var err = EmpEvalRuleService.Validate(req.RULESET);
            if (err != null) return Ok(new { success = false, message = err });

            var emps = req.EMPCDS.Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => e.Trim()).Distinct().Take(20).ToList();
            if (emps.Count == 0) return Ok(new { success = false, message = "Nhập ít nhất 1 mã NV" });

            var results = new List<object>();
            foreach (var emp in emps)
            {
                var contract = await _score.LatestDefiniteContractAsync(emp);
                if (contract == null) { results.Add(new { EMPCD = emp, error = "Không có hợp đồng có thời hạn trong ERP" }); continue; }
                var s = await _score.ComputeAsync(req.RULESET, emp, contract.Value.End, (req.WINDOW ?? "RULE").ToUpper(), contract.Value.Start);
                results.Add(new { EMPCD = emp, contract = new { start = contract.Value.Start.ToString("yyyy-MM-dd"), end = contract.Value.End.ToString("yyyy-MM-dd") }, data = s });
            }
            return Ok(new { success = true, data = results });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // GET /apiHR/EmpEval/hr-score?empcd=&end_date=yyyy-MM-dd&window=RULE|CONTRACT|6M&ruleset_id=
    // Tính thử điểm nhân sự 1 NV — không truyền end_date thì lấy HĐ có thời hạn mới nhất (EAM900).
    // ruleset_id = 0/trống -> phiên bản đang áp dụng (dùng cho nút "Tính thử" trước khi HR lưu quy tắc).
    [HttpGet("hr-score")]
    public async Task<IActionResult> HrScore(string empcd, string? end_date = null, string window = "RULE", int ruleset_id = 0)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(empcd)) return Ok(new { success = false, message = "Thiếu mã NV" });
            empcd = empcd.Trim();

            var contract = await _score.LatestDefiniteContractAsync(empcd);
            DateTime end;
            if (!string.IsNullOrWhiteSpace(end_date))
            {
                if (!DateTime.TryParse(end_date, out end)) return Ok(new { success = false, message = "Ngày hết HĐ không hợp lệ" });
            }
            else if (contract.HasValue) end = contract.Value.End;
            else return Ok(new { success = false, message = $"{empcd} không có hợp đồng có thời hạn trong ERP" });

            var rules = ruleset_id > 0 ? await _rules.GetByIdAsync(ruleset_id) : await _rules.GetCurrentAsync("RENEW");
            if (rules == null) return Ok(new { success = false, message = "Không tìm thấy phiên bản quy tắc" });

            var data = await _score.ComputeAsync(rules, empcd, end, (window ?? "RULE").ToUpper(), contract?.Start);
            return Ok(new
            {
                success = true,
                contract = contract == null ? null : new { start = contract.Value.Start.ToString("yyyy-MM-dd"), end = contract.Value.End.ToString("yyyy-MM-dd") },
                data
            });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // ════════════════════════════════════════════════════════════════════
    //  HỒ SƠ ĐÁNH GIÁ (bước 2) — trang HR
    // ════════════════════════════════════════════════════════════════════

    private async Task<IActionResult?> NotReady()
        => await _cases.TablesReadyAsync() ? null
           : Ok(new { success = false, message = "Chưa tạo bảng hồ sơ đánh giá (create_emp_eval_rules.sql + create_emp_eval_cases.sql)" });

    // Tự chốt ngay sau khi chấm / gửi (nếu Quy tắc bật). Lỗi ở đây không làm hỏng thao tác vừa lưu — job 10 phút quét lại.
    private async Task TryAutoFinalAsync(IEnumerable<int> ids)
    {
        try { await _hr.AutoFinalizeAsync(ids); }
        catch (Exception ex) { Console.Error.WriteLine($"EmpEval auto-final failed: {ex.Message}"); }
    }

    // GET /apiHR/EmpEval/cases/months?form= — tháng có hồ sơ + số chờ gửi / chờ chốt
    [HttpGet("cases/months")]
    public async Task<IActionResult> CaseMonths(string form = "RENEW")
    {
        try
        {
            if (await NotReady() is { } nr) return nr;
            form = (form ?? "RENEW").ToUpper();
            if (!EmpEvalRuleService.FormTypes.Contains(form)) return Ok(new { success = false, message = "Loại đánh giá không hợp lệ" });
            return Ok(new { success = true, data = await _cases.MonthsAsync(form) });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // GET /apiHR/EmpEval/cases?month=YYYYMM&form=RENEW&group=W|S&status=&deptcd=&linecd=&workcd=&search=&page=&page_size=
    [HttpGet("cases")]
    // wk (NV xác nhận tái ký, 10/12/2026): AGREE | DISAGREE | NORESP | PENDING | NONE (chưa gửi) — chỉ có tác dụng khi đã bật
    public async Task<IActionResult> Cases(string? month, string form = "RENEW", string? group = null, string? status = null,
                                           string? deptcd = null, string? search = null, int page = 1, int page_size = 50, string? wk = null,
                                           string? linecd = null, string? workcd = null)
    {
        try
        {
            if (await NotReady() is { } nr) return nr;
            form = (form ?? "RENEW").ToUpper();
            if (!EmpEvalRuleService.FormTypes.Contains(form)) return Ok(new { success = false, message = "Loại đánh giá không hợp lệ" });
            return Ok(await _cases.ListAsync(month, form, group, status, deptcd, search, page, page_size, wk, linecd, workcd));
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // GET /apiHR/EmpEval/cases/{id}
    [HttpGet("cases/{id:int}")]
    public async Task<IActionResult> CaseDetail(int id)
    {
        try
        {
            if (await NotReady() is { } nr) return nr;
            var data = await _cases.DetailAsync(id);
            return Ok(data == null ? new { success = false, message = "Không tìm thấy hồ sơ" } : (object)new { success = true, data });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // POST /apiHR/EmpEval/cases/generate — HR bấm "Tạo danh sách ngay" (job 10 phút cũng tự chạy)
    // month (yyyyMM, tuỳ chọn) — trang Hồ sơ tự gọi khi HR chọn tháng (quét tới hết tháng đó)
    [HttpPost("cases/generate")]
    public async Task<IActionResult> Generate([FromQuery] string? month = null)
    {
        try
        {
            if (await NotReady() is { } nr) return nr;
            await _cases.CancelResignedAsync();
            var (renew, prob) = await _cases.GenerateAsync(month);
            return Ok(new { success = true, message = $"Đã tạo {renew} hồ sơ tái ký, {prob} hồ sơ thử việc mới", data = new { renew, prob } });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // POST /apiHR/EmpEval/cases/send — HR chọn hồ sơ trong danh sách rồi gửi đánh giá
    [HttpPost("cases/send")]
    public async Task<IActionResult> Send([FromBody] EvalCaseIdsRequest req)
    {
        try
        {
            if (await NotReady() is { } nr) return nr;
            if (req?.IDS == null || req.IDS.Count == 0) return Ok(new { success = false, message = "Chưa chọn hồ sơ" });
            var (sent, errors) = await _cases.SendAsync(req.IDS, req.ACTOR_EMPCD ?? "SYSTEM");
            if (sent > 0) await TryAutoFinalAsync(req.IDS);
            return Ok(new { success = sent > 0, message = $"Đã gửi {sent} hồ sơ" + (errors.Count > 0 ? $", {errors.Count} hồ sơ lỗi" : ""), errors });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // POST /apiHR/EmpEval/cases/cancel — HR loại hồ sơ khỏi danh sách
    [HttpPost("cases/cancel")]
    public async Task<IActionResult> Cancel([FromBody] EvalCaseIdsRequest req)
    {
        try
        {
            if (await NotReady() is { } nr) return nr;
            if (req?.IDS == null || req.IDS.Count == 0) return Ok(new { success = false, message = "Chưa chọn hồ sơ" });
            int n = await _cases.CancelAsync(req.IDS, string.IsNullOrWhiteSpace(req.REASON) ? "HR huỷ" : req.REASON.Trim(), req.ACTOR_EMPCD ?? "SYSTEM");
            return Ok(new { success = n > 0, message = $"Đã huỷ {n} hồ sơ" });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // POST /apiHR/EmpEval/cases/{id}/recalc — tính lại điểm nhân sự (đổi kỳ: theo mục / toàn kỳ HĐ / 6 tháng)
    [HttpPost("cases/{id:int}/recalc")]
    public async Task<IActionResult> Recalc(int id, [FromBody] EvalRecalcRequest req)
    {
        try
        {
            if (await NotReady() is { } nr) return nr;
            var (ok, msg) = await _cases.RecalcAsync(id, req?.WINDOW, req?.ACTOR_EMPCD ?? "SYSTEM");
            return Ok(new { success = ok, message = msg });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // ════════════════════════════════════════════════════════════════════
    //  QUẢN LÝ CHẤM (bước 3) — approver = người đăng nhập (HR_web gán), API kiểm tra quyền theo cấp
    // ════════════════════════════════════════════════════════════════════

    // GET /apiHR/EmpEval/my?approver=&tab=TODO|DONE|FINAL
    [HttpGet("my")]
    public async Task<IActionResult> My(string approver, string tab = "TODO")
    {
        try
        {
            if (await NotReady() is { } nr) return nr;
            if (string.IsNullOrWhiteSpace(approver)) return Ok(new { success = false, message = "Thiếu người chấm" });
            return Ok(new { success = true, data = await _review.MyListAsync(approver.Trim(), (tab ?? "TODO").ToUpper()) });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // GET /apiHR/EmpEval/my/count?approver= — số hồ sơ đang chờ (badge menu)
    [HttpGet("my/count")]
    public async Task<IActionResult> MyCount(string approver)
    {
        try
        {
            if (!await _cases.TablesReadyAsync() || string.IsNullOrWhiteSpace(approver)) return Ok(new { success = true, count = 0 });
            return Ok(new { success = true, count = await _review.MyTodoCountAsync(approver.Trim()) });
        }
        catch { return Ok(new { success = true, count = 0 }); }
    }

    // GET /apiHR/EmpEval/my/is-evaluator?approver= — Worker có được gán chấm / có hồ sơ chấm không (menu + quyền vào trang, 25/12/2026)
    [HttpGet("my/is-evaluator")]
    public async Task<IActionResult> MyIsEvaluator(string approver)
    {
        try
        {
            if (!await _cases.TablesReadyAsync() || string.IsNullOrWhiteSpace(approver)) return Ok(new { success = true, data = false });
            return Ok(new { success = true, data = await _review.IsEvaluatorAsync(approver.Trim()) });
        }
        catch { return Ok(new { success = true, data = false }); }
    }

    // GET /apiHR/EmpEval/my/assignments?approver= — sơ đồ phân công và tiến độ các tổ người này được giao
    [HttpGet("my/assignments")]
    public async Task<IActionResult> MyAssignments(string approver)
    {
        try
        {
            if (await NotReady() is { } nr) return nr;
            if (string.IsNullOrWhiteSpace(approver)) return Ok(new { success = false, message = "Thiếu người chấm" });
            return Ok(new { success = true, data = await _review.MyAssignmentsAsync(approver.Trim()) });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // GET /apiHR/EmpEval/my/{id}?approver=
    [HttpGet("my/{id:int}")]
    public async Task<IActionResult> MyCase(int id, string approver)
    {
        try
        {
            if (await NotReady() is { } nr) return nr;
            var data = await _review.MyCaseAsync(id, (approver ?? "").Trim());
            return Ok(data == null ? new { success = false, message = "Bạn không có quyền xem hồ sơ này" } : (object)new { success = true, data });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // POST /apiHR/EmpEval/my/submit
    [HttpPost("my/submit")]
    public async Task<IActionResult> Submit([FromBody] EvalSubmitRequest req)
    {
        try
        {
            if (await NotReady() is { } nr) return nr;
            if (req == null) return Ok(new { success = false, message = "Thiếu dữ liệu" });
            var (ok, msg) = await _review.SubmitAsync(req);
            if (ok) await TryAutoFinalAsync(new[] { req.CASE_ID });
            return Ok(new { success = ok, message = msg });
        }
        catch (Exception ex) { return Ok(new { success = false, message = "Lưu thất bại: " + ex.Message }); }
    }

    // POST /apiHR/EmpEval/my/confirm-bulk — đồng ý giữ nguyên kết quả cấp trước cho nhiều hồ sơ
    [HttpPost("my/confirm-bulk")]
    public async Task<IActionResult> ConfirmBulk([FromBody] EvalBulkConfirmRequest req)
    {
        try
        {
            if (await NotReady() is { } nr) return nr;
            if (req?.CASE_IDS == null || req.CASE_IDS.Count == 0 || string.IsNullOrWhiteSpace(req.APPROVER))
                return Ok(new { success = false, message = "Chưa chọn hồ sơ" });
            var (n, errors) = await _review.BulkConfirmAsync(req.CASE_IDS, req.APPROVER.Trim());
            if (n > 0) await TryAutoFinalAsync(req.CASE_IDS);
            return Ok(new { success = n > 0, ok = n, failed = errors.Count,
                            message = $"Đã đồng ý {n} hồ sơ" + (errors.Count > 0 ? $", {errors.Count} hồ sơ không xử lý được" : ""), errors });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // ════════════════════════════════════════════════════════════════════
    //  HR XỬ LÝ CUỐI (bước 4)
    // ════════════════════════════════════════════════════════════════════

    private async Task<IActionResult> Run(Func<Task<(bool ok, string msg)>> fn)
    {
        try
        {
            if (await NotReady() is { } nr) return nr;
            var (ok, msg) = await fn();
            return Ok(new { success = ok, message = msg });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    [HttpPost("cases/{id:int}/day-toggle")]
    public Task<IActionResult> DayToggle(int id, [FromBody] EvalDayToggleRequest req) => Run(() => _hr.ToggleDayAsync(id, req));

    [HttpPost("cases/{id:int}/day-add")]
    public Task<IActionResult> DayAdd(int id, [FromBody] EvalDayAddRequest req) => Run(() => _hr.AddDayAsync(id, req));

    [HttpPost("cases/{id:int}/day-delete")]
    public Task<IActionResult> DayDelete(int id, [FromBody] EvalDayDeleteRequest req) => Run(() => _hr.DeleteDayAsync(id, req));

    [HttpPost("cases/{id:int}/redo")]
    public Task<IActionResult> Redo(int id, [FromBody] EvalRedoRequest req) => Run(() => _hr.RedoAsync(id, req));

    // POST /apiHR/EmpEval/cases/finalize — RESULT trống = chốt theo đề xuất (bỏ qua hồ sơ lệch kết quả)
    [HttpPost("cases/finalize")]
    public async Task<IActionResult> Finalize([FromBody] EvalFinalizeRequest req)
    {
        try
        {
            if (await NotReady() is { } nr) return nr;
            if (req?.IDS == null || req.IDS.Count == 0) return Ok(new { success = false, message = "Chưa chọn hồ sơ" });
            var (n, skipped) = await _hr.FinalizeAsync(req);
            return Ok(new { success = n > 0, message = $"Đã chốt {n} hồ sơ" + (skipped.Count > 0 ? $", bỏ qua {skipped.Count}" : ""), skipped });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // GET /apiHR/EmpEval/cases/export?month=YYYYMM&form= — dữ liệu cho file Excel tháng (HR_web dựng file)
    [HttpGet("cases/export")]
    public async Task<IActionResult> Export(string month, string form = "RENEW")
    {
        try
        {
            if (await NotReady() is { } nr) return nr;
            return Ok(await _hr.ExportDataAsync(month ?? "", (form ?? "RENEW").ToUpper()));
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // ════════════════════════════════════════════════════════════════════
    //  NV XÁC NHẬN TÁI KÝ HĐ (10/12/2026) — HR_api không có đăng nhập: EMPCD LUÔN do HR_web gán từ phiên (CurrentUser)
    // ════════════════════════════════════════════════════════════════════

    // GET /apiHR/EmpEval/worker/my?empcd=&id= — chưa bật / không có phiếu -> data null
    [HttpGet("worker/my")]
    public async Task<IActionResult> WorkerMy(string empcd, int? id = null)
    {
        try
        {
            if (id is > 0)
            {
                var one = await _wk.GetForWorkerAsync(empcd ?? "", id);
                // Có id mà không phải phiếu của mình / chưa gửi -> không tiết lộ phiếu có tồn tại hay không
                if (one == null && await _wk.ReadyAsync()) return Ok(new { success = false, message = "Không tìm thấy phiếu xác nhận" });
                return Ok(new { success = true, data = one });
            }
            return Ok(new { success = true, data = await _wk.GetForWorkerAsync(empcd ?? "", null) });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // POST /apiHR/EmpEval/worker/answer — { CASE_ID, EMPCD, CHOICE: AGREE|DISAGREE, CHANNEL: APP|WEB }
    [HttpPost("worker/answer")]
    public async Task<IActionResult> WorkerAnswer([FromBody] EvalWorkerAnswerRequest req)
    {
        try
        {
            if (req == null || string.IsNullOrWhiteSpace(req.EMPCD)) return Ok(new { success = false, message = "Không tìm thấy phiếu xác nhận" });
            var (ok, msg, data) = await _wk.AnswerAsync(req.EMPCD, req.CASE_ID, req.CHOICE, req.CHANNEL);
            return Ok(new { success = ok, message = msg, data });
        }
        catch (Exception ex) { return Ok(new { success = false, message = "Lưu thất bại: " + ex.Message }); }
    }

    // GET /apiHR/EmpEval/worker/popup?empcd= — PopupGate / thẻ Trang chủ: { ID, END_DATE, DUE, DAYS_LEFT } hoặc null
    [HttpGet("worker/popup")]
    public async Task<IActionResult> WorkerPopup(string empcd)
    {
        try { return Ok(new { success = true, data = await _wk.PopupItemAsync(empcd ?? "") }); }
        catch { return Ok(new { success = true, data = (object?)null }); }   // thẻ / popup không được làm lỗi Trang chủ
    }

    // POST /apiHR/EmpEval/cases/worker-resend — HR gửi lại: { IDS, DUE: yyyy-MM-dd, ACTOR_EMPCD }
    [HttpPost("cases/worker-resend")]
    public async Task<IActionResult> WorkerResend([FromBody] EvalWorkerResendRequest req)
    {
        try
        {
            if (await NotReady() is { } nr) return nr;
            if (!await _wk.ReadyAsync()) return Ok(new { success = false, message = "Chức năng chưa được bật trên hệ thống" });
            if (req?.IDS == null || req.IDS.Count == 0) return Ok(new { success = false, message = "Chưa chọn hồ sơ" });
            var (n, errors) = await _wk.ResendAsync(req.IDS, req.DUE, string.IsNullOrWhiteSpace(req.ACTOR_EMPCD) ? "SYSTEM" : req.ACTOR_EMPCD.Trim());
            if (n == 0 && errors.Count == 1 && !errors[0].Contains(':')) return Ok(new { success = false, message = errors[0] });   // lỗi chung (hạn sai...)
            return Ok(new { success = n > 0, message = $"Đã gửi lại {n} NV" + (errors.Count > 0 ? $", bỏ qua {errors.Count}" : ""), errors });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }
}
