using Newtonsoft.Json.Linq;

namespace HR_web.API.Service;

/// <summary>Theo dõi nghỉ hưu — chuyển tiếp JSON của HR_api/Controllers/RetirementController.cs.</summary>
public class RetirementService
{
    private readonly ApiService _api;
    public RetirementService(ApiService api) { _api = api; }

    private const string Fail = "{\"success\":false,\"message\":\"Không kết nối được máy chủ\"}";

    public Task<string> ListRawAsync()                  => GetRawAsync("Retirement/list", "");
    public Task<string> UpdateRawAsync(object body)     => PostRawAsync("Retirement/update", body);
    public Task<string> ImportRawAsync(object body)     => PostRawAsync("Retirement/import", body);
    public Task<string> ConfigRawAsync(object body)     => PostRawAsync("Retirement/config", body);

    // Thẻ trên trang Hồ sơ — lỗi thì trả null (trang Hồ sơ vẫn hiện bình thường, chỉ thiếu thẻ)
    public async Task<(JObject? Row, int NoticeDays)> MeAsync(string empcd)
    {
        try
        {
            var o = JObject.Parse(await GetRawAsync("Retirement/me", "empcd=" + Uri.EscapeDataString(empcd)));
            return (o["success"]?.ToObject<bool>() == true ? o["data"] as JObject : null, o["noticeDays"]?.ToObject<int>() ?? 45);
        }
        catch { return (null, 45); }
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
