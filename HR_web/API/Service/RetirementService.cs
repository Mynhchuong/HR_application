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
    public Task<string> ProfileConfigRawAsync(object body) => PostRawAsync("Retirement/profile-config", body);
    public Task<string> RulesRawAsync()                 => GetRawAsync("Retirement/rules", "");
    public Task<string> SaveRulesRawAsync(object body)  => PostRawAsync("Retirement/rules", body);

    // Thẻ trên trang Hồ sơ — lỗi thì trả null (trang Hồ sơ vẫn hiện bình thường, chỉ thiếu thẻ)
    // Fields = các dòng HR cho hiện (AGE,REACH,RETIRE,NOTICE,STATUS); Row null = HR tắt thẻ / NV chưa tới khoảng HR cài
    public async Task<(JObject? Row, int NoticeDays, string Fields)> MeAsync(string empcd)
    {
        try
        {
            var o = JObject.Parse(await GetRawAsync("Retirement/me", "empcd=" + Uri.EscapeDataString(empcd)));
            return (o["success"]?.ToObject<bool>() == true ? o["data"] as JObject : null, o["noticeDays"]?.ToObject<int>() ?? 45,
                    o["fields"]?.ToString() ?? "AGE,REACH,RETIRE,NOTICE,STATUS");
        }
        catch { return (null, 45, ""); }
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
