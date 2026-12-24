using HR_web.Models;
using Newtonsoft.Json;

namespace HR_web.API.Service;

public class UserDeptService
{
    private readonly ApiService _api;

    public UserDeptService(ApiService api)
    {
        _api = api;
    }

    public async Task<object?> GetListAsync(string? empcd, string? deptcd, string? linecd, string? workcd, int page, int pageSize, string? issue = null)
    {
        try
        {
            var q = new List<string>();
            if (!string.IsNullOrEmpty(empcd))  q.Add($"empcd={Uri.EscapeDataString(empcd)}");
            if (!string.IsNullOrEmpty(deptcd)) q.Add($"deptcd={Uri.EscapeDataString(deptcd)}");
            if (!string.IsNullOrEmpty(linecd)) q.Add($"linecd={Uri.EscapeDataString(linecd)}");
            if (!string.IsNullOrEmpty(workcd)) q.Add($"workcd={Uri.EscapeDataString(workcd)}");
            if (!string.IsNullOrEmpty(issue))  q.Add($"issue={Uri.EscapeDataString(issue)}");
            q.Add($"page={page}");
            q.Add($"page_size={pageSize}");

            var res = await _api.GetAsync_Raw("UserDept", string.Join("&", q));
            if (res == null || !res.IsSuccessStatusCode) return null;
            return JsonConvert.DeserializeObject(await res.Content.ReadAsStringAsync());
        }
        catch { return null; }
    }

    public async Task<(bool success, string message, int inserted, int skipped)> ImportAsync(
        List<Dictionary<string, string?>> rows, string? createdBy = null)
    {
        try
        {
            var payload = new { CreatedBy = createdBy, Rows = rows };
            var res = await _api.PostAsync("UserDept/import", payload);
            if (res == null || !res.IsSuccessStatusCode)
                return (false, "Lỗi kết nối API", 0, 0);

            var json = JsonConvert.DeserializeObject<dynamic>(await res.Content.ReadAsStringAsync());
            bool ok  = (bool)(json?.success ?? false);
            return (ok,
                    (string)(json?.message ?? ""),
                    (int)(json?.inserted   ?? 0),
                    (int)(json?.skipped    ?? 0));
        }
        catch (Exception ex)
        {
            return (false, ex.Message, 0, 0);
        }
    }

    public async Task<List<DropdownModel>> GetDeptOptionsAsync()
        => await _api.GetAsync<List<DropdownModel>>("UserDept/dept-options") ?? new();

    public async Task<List<DropdownModel>> GetLineOptionsAsync(string deptcds)
    {
        if (string.IsNullOrEmpty(deptcds)) return new();
        return await _api.GetAsync<List<DropdownModel>>("UserDept/line-options", $"deptcds={Uri.EscapeDataString(deptcds)}") ?? new();
    }

    public async Task<List<DropdownModel>> GetWorkOptionsAsync(string deptcds, string linecds)
    {
        if (string.IsNullOrEmpty(deptcds) || string.IsNullOrEmpty(linecds)) return new();
        return await _api.GetAsync<List<DropdownModel>>("UserDept/work-options",
            $"deptcds={Uri.EscapeDataString(deptcds)}&linecds={Uri.EscapeDataString(linecds)}") ?? new();
    }

    public async Task<(bool success, string message, int inserted, int skipped)> ManualCreateAsync(
        string empcd, string? createdBy, List<string> deptcds, List<string> linecds, List<string> workcds)
    {
        try
        {
            var payload = new { EmpCd = empcd, CreatedBy = createdBy, DeptCds = deptcds, LineCds = linecds, WorkCds = workcds };
            var res = await _api.PostAsync("UserDept/manual", payload);
            if (res == null || !res.IsSuccessStatusCode) return (false, "Lỗi kết nối API", 0, 0);
            var json = JsonConvert.DeserializeObject<dynamic>(await res.Content.ReadAsStringAsync());
            bool ok = (bool)(json?.success ?? false);
            return (ok, (string)(json?.message ?? ""), (int)(json?.inserted ?? 0), (int)(json?.skipped ?? 0));
        }
        catch (Exception ex) { return (false, ex.Message, 0, 0); }
    }

    public async Task<object?> GetFilterScopeAsync(string empcd)
    {
        try
        {
            var res = await _api.GetAsync_Raw("UserDept/filter-scope", $"empcd={Uri.EscapeDataString(empcd)}");
            if (res == null || !res.IsSuccessStatusCode)
                return new { success = false, data = new List<object>() };
            return JsonConvert.DeserializeObject(await res.Content.ReadAsStringAsync());
        }
        catch { return new { success = false, data = new List<object>() }; }
    }

    public async Task<bool> DeleteAsync(string empcd, string? deptcd, string? linecd, string? workcd)
    {
        try
        {
            var q = new List<string> { $"empcd={Uri.EscapeDataString(empcd)}" };
            if (!string.IsNullOrEmpty(deptcd)) q.Add($"deptcd={Uri.EscapeDataString(deptcd)}");
            if (!string.IsNullOrEmpty(linecd)) q.Add($"linecd={Uri.EscapeDataString(linecd)}");
            if (!string.IsNullOrEmpty(workcd)) q.Add($"workcd={Uri.EscapeDataString(workcd)}");

            return await _api.DeleteAsync("UserDept", string.Join("&", q));
        }
        catch { return false; }
    }

    // 24/12/2026 sửa / xoá nhiều — trả nguyên JSON của API
    private static async Task<string> Raw(HttpResponseMessage? res) =>
        res == null || !res.IsSuccessStatusCode ? "{\"success\":false,\"message\":\"Lỗi kết nối API\"}" : await res.Content.ReadAsStringAsync();
    public async Task<string> GetUserAsync(string empcd) => await Raw(await _api.GetAsync_Raw("UserDept/user", $"empcd={Uri.EscapeDataString(empcd)}"));
    public async Task<string> SaveUserAsync(object body) => await Raw(await _api.PostAsync("UserDept/save-user", body));
    public async Task<string> DeleteManyAsync(object body) => await Raw(await _api.PostAsync("UserDept/delete-many", body));
    // Bỏ hết phạm vi 1 NV (đổi vai xuống Worker có tick "bỏ phạm vi")
    public async Task<bool> DeleteAllAsync(string empcd)
    {
        // đọc "success" của API (API luôn trả 200, lỗi nằm trong body)
        try
        {
            var res = await _api.DeleteAsync_Raw($"UserDept?empcd={Uri.EscapeDataString(empcd)}&all=true");
            if (res == null || !res.IsSuccessStatusCode) return false;
            return Newtonsoft.Json.Linq.JObject.Parse(await res.Content.ReadAsStringAsync())["success"]?.ToObject<bool>() == true;
        }
        catch { return false; }
    }
}
