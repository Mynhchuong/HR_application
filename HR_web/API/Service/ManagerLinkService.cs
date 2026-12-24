namespace HR_web.API.Service;

// Nối Tài khoản / Phân quyền phạm vi / Phân công đánh giá / Sơ đồ tổ chức (24/12/2026) — passthrough sang HR_api/ManagerLink.
public class ManagerLinkService
{
    private readonly ApiService _api;
    public ManagerLinkService(ApiService api) { _api = api; }

    private const string Err = "{\"success\":false,\"message\":\"Lỗi kết nối server\"}";
    private static async Task<string> ReadAsync(HttpResponseMessage? res)
        => res?.IsSuccessStatusCode == true ? await res.Content.ReadAsStringAsync() : Err;

    public async Task<string> HandoverAsync(object body) => await ReadAsync(await _api.PostAsync("ManagerLink/handover", body));
    public async Task<string> AuditAsync() => await ReadAsync(await _api.GetAsync_Raw("ManagerLink/audit"));
    public async Task<string> PersonAsync(string empcd) => await ReadAsync(await _api.GetAsync_Raw("ManagerLink/person", $"empcd={Uri.EscapeDataString(empcd ?? "")}"));
}
