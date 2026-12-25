using Microsoft.Extensions.Caching.Memory;

namespace HR_web.API.Service;

/// <summary>Đánh giá tái ký HĐ / thử việc — chuyển tiếp nguyên JSON của HR_api/Controllers/EmpEvalController.cs.</summary>
public class EmpEvalService
{
    private readonly ApiService _api;
    private readonly IMemoryCache _cache;
    public EmpEvalService(ApiService api, IMemoryCache cache) { _api = api; _cache = cache; }

    private const string Fail = "{\"success\":false,\"message\":\"Không kết nối được máy chủ\"}";

    public Task<string> RulesRawAsync(string form)   => GetRawAsync("EmpEval/rules", $"form={Uri.EscapeDataString(form)}");
    public Task<string> VersionsRawAsync(string form) => GetRawAsync("EmpEval/rules/versions", $"form={Uri.EscapeDataString(form)}");
    public Task<string> RulesetRawAsync(int id)       => GetRawAsync($"EmpEval/rules/{id}", "");
    public Task<string> SaveRulesRawAsync(object body)  => PostRawAsync("EmpEval/rules/save", body);
    public Task<string> PreviewRawAsync(object body)    => PostRawAsync("EmpEval/hr-score-preview", body);

    // ── Hồ sơ đánh giá (bước 2) ──
    public Task<string> CasesRawAsync(string qs)             => GetRawAsync("EmpEval/cases", qs);
    public Task<string> MonthsRawAsync(string form)          => GetRawAsync("EmpEval/cases/months", $"form={Uri.EscapeDataString(form)}");
    public Task<string> CaseRawAsync(int id)                 => GetRawAsync($"EmpEval/cases/{id}", "");
    public Task<string> GenerateRawAsync(string? month = null) =>
        PostRawAsync("EmpEval/cases/generate" + (string.IsNullOrEmpty(month) ? "" : "?month=" + Uri.EscapeDataString(month)), new { });
    public Task<string> SendRawAsync(object body)            => PostRawAsync("EmpEval/cases/send", body);
    public Task<string> CancelRawAsync(object body)          => PostRawAsync("EmpEval/cases/cancel", body);
    public Task<string> RecalcRawAsync(int id, object body)  => PostRawAsync($"EmpEval/cases/{id}/recalc", body);

    // ── Quản lý chấm (bước 3) ──
    public Task<string> MyListRawAsync(string approver, string tab) => GetRawAsync("EmpEval/my", $"approver={Uri.EscapeDataString(approver)}&tab={Uri.EscapeDataString(tab)}");
    public Task<string> MyCountRawAsync(string approver)            => GetRawAsync("EmpEval/my/count", $"approver={Uri.EscapeDataString(approver)}");
    public Task<string> MyAssignmentsRawAsync(string approver)       => GetRawAsync("EmpEval/my/assignments", $"approver={Uri.EscapeDataString(approver)}");
    public Task<string> MyCaseRawAsync(int id, string approver)     => GetRawAsync($"EmpEval/my/{id}", $"approver={Uri.EscapeDataString(approver)}");
    public Task<string> SubmitRawAsync(object body)                 => PostRawAsync("EmpEval/my/submit", body);
    public Task<string> ConfirmBulkRawAsync(object body)            => PostRawAsync("EmpEval/my/confirm-bulk", body);

    // Worker được HR gán chấm (25/12/2026): hiện menu + cho vào trang. Menu gọi mỗi lần tải trang -> nhớ 5 phút.
    // fresh = bỏ qua bộ nhớ (lúc mở trang: HR vừa gán xong, bấm thông báo vào là được ngay, menu cập nhật theo)
    public async Task<bool> IsEvaluatorAsync(string empcd, bool fresh = false)
    {
        string key = "evalr:" + empcd;
        if (!fresh && _cache.TryGetValue(key, out bool v)) return v;
        try
        {
            var res = await _api.GetAsync<HR_web.Models.Training.HasScopeResponse>("EmpEval/my/is-evaluator", $"approver={Uri.EscapeDataString(empcd)}");
            if (res == null) return false;   // lỗi kết nối -> không nhớ, lần sau hỏi lại
            v = res.success && res.data;
        }
        catch { return false; }
        _cache.Set(key, v, TimeSpan.FromMinutes(5));
        return v;
    }

    // ── HR xử lý cuối (bước 4) ──
    public Task<string> DayToggleRawAsync(int id, object body) => PostRawAsync($"EmpEval/cases/{id}/day-toggle", body);
    public Task<string> DayAddRawAsync(int id, object body)    => PostRawAsync($"EmpEval/cases/{id}/day-add", body);
    public Task<string> DayDeleteRawAsync(int id, object body) => PostRawAsync($"EmpEval/cases/{id}/day-delete", body);
    public Task<string> RedoRawAsync(int id, object body)      => PostRawAsync($"EmpEval/cases/{id}/redo", body);
    public Task<string> FinalizeRawAsync(object body)          => PostRawAsync("EmpEval/cases/finalize", body);
    public Task<string> ExportRawAsync(string month, string form)
        => GetRawAsync("EmpEval/cases/export", $"month={Uri.EscapeDataString(month)}&form={Uri.EscapeDataString(form)}");

    // ── NV xác nhận tái ký HĐ (10/12/2026) — empcd luôn lấy từ phiên đăng nhập ở controller ──
    public Task<string> WorkerMyRawAsync(string empcd, int? id)
        => GetRawAsync("EmpEval/worker/my", $"empcd={Uri.EscapeDataString(empcd)}" + (id is > 0 ? $"&id={id}" : ""));
    public Task<string> WorkerAnswerRawAsync(object body)   => PostRawAsync("EmpEval/worker/answer", body);
    public Task<string> WorkerPopupRawAsync(string empcd)   => GetRawAsync("EmpEval/worker/popup", $"empcd={Uri.EscapeDataString(empcd)}");
    public Task<string> WorkerResendRawAsync(object body)   => PostRawAsync("EmpEval/cases/worker-resend", body);

    private async Task<string> GetRawAsync(string path, string qs)
    {
        try
        {
            var r = await _api.GetAsync_Raw(path, qs);
            return r == null || !r.IsSuccessStatusCode ? Fail : await r.Content.ReadAsStringAsync();
        }
        catch { return Fail; }
    }

    private async Task<string> PostRawAsync(string path, object body)
    {
        try
        {
            var r = await _api.PostAsync(path, body);
            return r == null || !r.IsSuccessStatusCode ? Fail : await r.Content.ReadAsStringAsync();
        }
        catch { return Fail; }
    }
}
