using HR_web.API;
using Newtonsoft.Json.Linq;

namespace HR_web.API.Service;

// Sơ đồ tổ chức (12/12/2026) — passthrough sang HR_api (apiHR/OrgChart/*). Quyền xem / đề xuất / duyệt do API kiểm
// theo mã NV đang đăng nhập (web chỉ truyền CurrentUser.EmpCd, không nhận mã từ trình duyệt).
public class OrgChartService
{
    private readonly ApiService _api;
    public OrgChartService(ApiService api) { _api = api; }

    private const string Err = "{\"success\":false,\"message\":\"Lỗi kết nối server\"}";
    private static async Task<string> ReadAsync(HttpResponseMessage? res)
        => res?.IsSuccessStatusCode == true ? await res.Content.ReadAsStringAsync() : Err;
    private static string E(string s) => Uri.EscapeDataString(s ?? "");

    public async Task<string> ConfigAsync() => await ReadAsync(await _api.GetAsync_Raw("OrgChart/config"));
    public async Task<string> ChartsAsync(string empcd) => await ReadAsync(await _api.GetAsync_Raw("OrgChart/charts", $"empcd={E(empcd)}"));
    public async Task<string> ChartAsync(int id, string empcd) => await ReadAsync(await _api.GetAsync_Raw("OrgChart/chart", $"id={id}&empcd={E(empcd)}"));
    public async Task<string> ChangesAsync(string empcd, string? status, int? chartId)
        => await ReadAsync(await _api.GetAsync_Raw("OrgChart/changes", $"empcd={E(empcd)}&status={E(status ?? "")}" + (chartId != null ? $"&chartId={chartId}" : "")));
    public async Task<string> ProposeAsync(object body) => await ReadAsync(await _api.PostAsync("OrgChart/propose", body));
    public async Task<string> DecideAsync(object body) => await ReadAsync(await _api.PostAsync("OrgChart/decide", body));
    public async Task<string> MoveNodeAsync(object body) => await ReadAsync(await _api.PostAsync("OrgChart/node-move", body));
    public async Task<string> SaveNodeAsync(object body) => await ReadAsync(await _api.PostAsync("OrgChart/node-save", body));
    public async Task<string> DeleteNodesAsync(object body) => await ReadAsync(await _api.PostAsync("OrgChart/node-delete-many", body));
    public async Task<string> AddNodesAsync(object body) => await ReadAsync(await _api.PostAsync("OrgChart/node-add-many", body));
    public async Task<string> ImportNodesAsync(object body) => await ReadAsync(await _api.PostAsync("OrgChart/node-import", body));
    public async Task<string> PlaceNodeAsync(object body) => await ReadAsync(await _api.PostAsync("OrgChart/node-place", body));
    public async Task<string> ChartSettingsAsync(string empcd) => await ReadAsync(await _api.GetAsync_Raw("OrgChart/chart-settings", $"empcd={E(empcd)}"));
    public async Task<string> SaveChartAsync(object body) => await ReadAsync(await _api.PostAsync("OrgChart/chart-save", body));
    public async Task<string> MoveChartAsync(object body) => await ReadAsync(await _api.PostAsync("OrgChart/chart-move", body));
    public async Task<string> SetConfigAsync(object body)
    {
        var raw = await ReadAsync(await _api.PostAsync("OrgChart/set-config", body));
        await RefreshWorkerFlagAsync();
        return raw;
    }

    // Công nhân có thấy menu "Sơ đồ tổ chức" không (SideMenuBuilder.OrgWorkerOn) — đọc lúc khởi động + khi HR đổi
    // công tắc + tối đa 5 phút / lần khi có người mở trang sơ đồ. Lỗi -> giữ giá trị cũ (mặc định tắt).
    private static DateTime _flagAt = DateTime.MinValue;
    public async Task RefreshWorkerFlagAsync(bool force = true)
    {
        if (!force && DateTime.UtcNow - _flagAt < TimeSpan.FromMinutes(5)) return;
        try
        {
            var o = JObject.Parse(await ReadAsync(await _api.GetAsync_Raw("OrgChart/config")));
            if (o["success"]?.Value<bool>() == true) HR_web.Helpers.SideMenuBuilder.OrgWorkerOn = o["workerView"]?.Value<bool>() == true;
            _flagAt = DateTime.UtcNow;
        }
        catch { }
    }
}
