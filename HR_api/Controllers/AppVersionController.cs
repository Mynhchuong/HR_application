using HR_api.Data;
using Microsoft.AspNetCore.Mvc;
using Oracle.ManagedDataAccess.Client;

namespace HR_api.Controllers;

[ApiController]
[Route("apiHR/[controller]")]
public class AppVersionController : ControllerBase
{
    private readonly IConfiguration _config;
    private readonly OracleService  _db;
    private readonly HR_api.Services.AppLinkService _links;

    public AppVersionController(IConfiguration config, OracleService db, HR_api.Services.AppLinkService links)
    {
        _config = config;
        _db     = db;
        _links  = links;
    }

    // GET /apiHR/AppVersion/check?platform=android|ios&version=7.0&empcd=12345678
    //   Trả về:
    //   {
    //      success: true,
    //      currentVersion: "7.0",
    //      latestVersion : "7.1",
    //      minVersion    : "7.1",      // < min → bắt buộc update
    //      forceUpdate   : true|false,
    //      updateUrl     : "https://...",
    //      releaseNote   : "Mô tả thay đổi"
    //   }
    //
    // iOS không có App Store public (phân phối qua Apple Business Manager, mỗi NV 1 link redeem
    // riêng trong HR_APP_LINK — xem AppLinkService.cs) nên UpdateUrl cấu hình tĩnh trong
    // appsettings.json chỉ là fallback. Có empcd -> tra đúng link ĐÃ GÁN cho NV đó (không phải link
    // mới — 1 lần redeem xong thì app đã nằm trong Apple ID của họ, mở lại đúng link cũ sẽ ra thẳng
    // trang app đó trên App Store để bấm Cập nhật, không redeem lại — cùng cơ chế "ALREADY_ASSIGNED"
    // AppLinkService đã dùng ở Guide/Index, yêu cầu 2026-10-26: "xài lại link cũ để update iOS").
    [HttpGet("check")]
    public async Task<IActionResult> Check(string platform = "android", string? version = null, string? empcd = null)
    {
        try
        {
            var isIos = (platform ?? "").Trim().ToLowerInvariant() == "ios";
            var key = isIos ? "iOS" : "Android";
            var section = _config.GetSection($"AppVersion:{key}");

            string latest = section["LatestVersion"] ?? "1.0";
            string min    = section["MinVersion"]    ?? latest;
            string url    = section["UpdateUrl"]     ?? "";
            string note   = section["ReleaseNote"]   ?? "";

            // Link redeem riêng của NV chỉ trả cho lời gọi có API key (tức HR_web, đã biết chắc NV đang đăng
            // nhập). App gọi thẳng không key → chỉ link chung, không thì ai gõ mã thẻ cũng lấy được link
            // của người khác (bảo mật 2026-11-21, xem ApiKeyMiddleware).
            bool trusted = HttpContext.Items[HR_api.Middleware.ApiKeyMiddleware.ValidKeyItem] is true;
            // App iOS bản cũ (trước 21/11/2026) gọi thẳng đây, không key -> không biết NV. Link chung apps.apple.com/app/id...
            // của Custom App luôn báo "not available in your country or region" -> đưa sang trang HR_web /AppVersion/IosLink
            // (đăng nhập trên Safari rồi chuyển tới link redeem riêng). Cấu hình AppVersion:iOS:LinkPageUrl (12/12/2026).
            if (isIos && !trusted && !string.IsNullOrWhiteSpace(section["LinkPageUrl"])) url = section["LinkPageUrl"]!;
            bool forceUpdate = false;
            if (!string.IsNullOrEmpty(version))
                forceUpdate = CompareVersion(version, min) < 0;

            if (isIos && trusted && !string.IsNullOrWhiteSpace(empcd))
            {
                empcd = empcd.Trim();
                var assigned = await _db.ExecuteQueryAsync(@"
                    SELECT LINK_URL, ASSIGNED_DT FROM (
                        SELECT LINK_URL, ASSIGNED_DT FROM HRMS.HR_APP_LINK
                        WHERE ASSIGNED_EMPCD = :E AND STATUS = 'ASSIGNED'
                        ORDER BY ASSIGNED_DT DESC
                    ) WHERE ROWNUM = 1",
                    r => (Url: r["LINK_URL"]?.ToString() ?? "", At: r["ASSIGNED_DT"] == DBNull.Value ? DateTime.MinValue : Convert.ToDateTime(r["ASSIGNED_DT"])),
                    new OracleParameter("E", empcd));
                var cur = assigned.FirstOrDefault();
                if (!string.IsNullOrEmpty(cur.Url)) url = cur.Url;

                // Bị ép cập nhật: phát link redeem CHƯA DÙNG (user cho phép tốn mã, 12/12/2026 — link cũ có khi App Store
                // báo không mở được). Chỉ phát khi chưa có link hoặc link đang giữ đã cấp quá FreshLinkDays ngày (mặc định 7)
                // -> mở app nhiều lần trong lúc chờ cập nhật không tốn thêm mã. Bỏ giới hạn 3 lần (giống HR cấp tay);
                // link cũ chuyển REPLACED như "Đổi máy mới".
                int freshDays = Math.Clamp(section.GetValue<int?>("FreshLinkDays") ?? 7, 1, 365);
                if (forceUpdate && (string.IsNullOrEmpty(cur.Url) || cur.At < DateTime.Now.AddDays(-freshDays)))
                {
                    var r = await _links.ReassignAsync(new HR_api.Models.AppLink.ReassignAppLinkRequest { EMPCD = empcd }, bypassLimit: true);
                    if (r.success && !string.IsNullOrEmpty(r.linkUrl)) url = r.linkUrl;
                }
            }

            return Ok(new
            {
                success        = true,
                currentVersion = version,
                latestVersion  = latest,
                minVersion     = min,
                forceUpdate,
                updateUrl      = url,
                releaseNote    = note
            });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // So sánh phiên bản dạng "7.1.2" vs "7.1.0"
    // Trả -1 nếu a < b, 0 nếu bằng, 1 nếu a > b
    private static int CompareVersion(string a, string b)
    {
        var pa = a.Split('.');
        var pb = b.Split('.');
        int n = Math.Max(pa.Length, pb.Length);
        for (int i = 0; i < n; i++)
        {
            int va = (i < pa.Length && int.TryParse(pa[i], out var x)) ? x : 0;
            int vb = (i < pb.Length && int.TryParse(pb[i], out var y)) ? y : 0;
            if (va != vb) return va < vb ? -1 : 1;
        }
        return 0;
    }
}
