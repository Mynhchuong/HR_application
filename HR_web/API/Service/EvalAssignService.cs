namespace HR_web.API.Service;

/// <summary>Phân công người đánh giá HĐ theo tổ — chuyển tiếp nguyên JSON của HR_api/Controllers/EvalAssignController.cs.</summary>
public class EvalAssignService
{
    private readonly ApiService _api;
    public EvalAssignService(ApiService api) { _api = api; }

    private const string Fail = "{\"success\":false,\"message\":\"Không kết nối được máy chủ\"}";

    public async Task<string> ListRawAsync(string? deptcd, string? linecd, string? workcd, string? empcd,
                                           string? missing, string? onlyWithEmp, int page, int pageSize)
    {
        try
        {
            var qs = $"page={page}&page_size={pageSize}";
            if (!string.IsNullOrWhiteSpace(deptcd))      qs += $"&deptcd={Uri.EscapeDataString(deptcd)}";
            if (!string.IsNullOrWhiteSpace(linecd))      qs += $"&linecd={Uri.EscapeDataString(linecd)}";
            if (!string.IsNullOrWhiteSpace(workcd))      qs += $"&workcd={Uri.EscapeDataString(workcd)}";
            if (!string.IsNullOrWhiteSpace(empcd))       qs += $"&empcd={Uri.EscapeDataString(empcd)}";
            if (!string.IsNullOrWhiteSpace(missing))     qs += $"&missing={Uri.EscapeDataString(missing)}";
            if (!string.IsNullOrWhiteSpace(onlyWithEmp)) qs += $"&only_with_emp={Uri.EscapeDataString(onlyWithEmp)}";
            var r = await _api.GetAsync_Raw("EvalAssign", qs);
            return r == null || !r.IsSuccessStatusCode ? Fail : await r.Content.ReadAsStringAsync();
        }
        catch { return Fail; }
    }

    public async Task<string> LogRawAsync(string deptcd, string linecd, string workcd)
    {
        try
        {
            var r = await _api.GetAsync_Raw("EvalAssign/log",
                $"deptcd={Uri.EscapeDataString(deptcd)}&linecd={Uri.EscapeDataString(linecd)}&workcd={Uri.EscapeDataString(workcd)}");
            return r == null || !r.IsSuccessStatusCode ? Fail : await r.Content.ReadAsStringAsync();
        }
        catch { return Fail; }
    }

    public async Task<string> EmpSearchRawAsync(string? term)
    {
        try
        {
            var r = await _api.GetAsync_Raw("EvalAssign/emp-search", $"term={Uri.EscapeDataString(term ?? "")}");
            return r == null || !r.IsSuccessStatusCode ? "[]" : await r.Content.ReadAsStringAsync();
        }
        catch { return "[]"; }
    }

    public Task<string> SetRawAsync(object body)    => PostRawAsync("EvalAssign/set", body);
    public Task<string> ImportRawAsync(object body) => PostRawAsync("EvalAssign/import", body);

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
