namespace HR_web.API.Service;

/// <summary>Nghỉ việc (26/12/2026) — chuyển tiếp JSON của HR_api/Controllers/ResignController.cs (chỉ đọc ERP).</summary>
public class ResignService
{
    private readonly ApiService _api;
    public ResignService(ApiService api) { _api = api; }

    private const string Fail = "{\"success\":false,\"message\":\"Không kết nối được máy chủ\"}";
    private static string E(string? s) => Uri.EscapeDataString(s ?? "");

    public Task<string> ListRawAsync(string from, string to) => GetRawAsync("Resign/list", $"from={E(from)}&to={E(to)}");
    public Task<string> RetiredRawAsync(string from, string to) => GetRawAsync("Resign/retired", $"from={E(from)}&to={E(to)}");
    public Task<string> RetiredByEmpAsync(string empcds) => GetRawAsync("Resign/retired", $"empcds={E(empcds)}");
    public Task<string> RetiredByBhxhMonthAsync(string yyyymm) => GetRawAsync("Resign/retired", $"bhxh={E(yyyymm)}");
    public Task<string> BhxhMonthsRawAsync() => GetRawAsync("Resign/bhxh/months", "");
    public Task<string> BhxhImportRawAsync(object body) => PostRawAsync("Resign/bhxh/import", body);

    public Task<string> PrintLogRawAsync(object body) => PostRawAsync("Resign/print-log", body);

    private async Task<string> PostRawAsync(string path, object body)
    {
        try
        {
            var r = await _api.PostAsync(path, body);
            return r == null || !r.IsSuccessStatusCode ? Fail : await r.Content.ReadAsStringAsync();
        }
        catch { return Fail; }
    }

    private async Task<string> GetRawAsync(string path, string qs)
    {
        try
        {
            var r = await _api.GetAsync_Raw(path, qs);
            return r == null || !r.IsSuccessStatusCode ? Fail : await r.Content.ReadAsStringAsync();
        }
        catch { return Fail; }
    }
}
