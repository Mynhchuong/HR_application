using HR_web.API.Service;
using HR_web.Helpers;
using HR_web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace HR_web.Controllers.HR;

// Quản lý chữ ký (HR, 22/12/2026): nhập số thẻ xem chữ ký; quét toàn bộ chữ ký lọc ảnh không giống chữ ký; yêu cầu
// ký lại (1 người hoặc dán danh sách) = HR_USERS.SIGNATUREBLOB = 'N', GIỮ file cũ → NV bị RequireUpdateProfileFilter bắt
// ký lại (SessionValidator đồng bộ cờ vào phiên đang mở trong vòng 15 phút, không phải chờ đăng nhập lại).
[Authorize(Roles = "Admin,HR")]
public class SignatureAdminController : BaseController
{
    private readonly AccountService _account;
    private readonly ILogger<SignatureAdminController> _logger;

    public SignatureAdminController(AccountService account, ILogger<SignatureAdminController> logger)
    {
        _account = account;
        _logger = logger;
    }

    public IActionResult Index() => View();

    private static bool ValidEmp(string? empCd) => !string.IsNullOrWhiteSpace(empCd) && empCd.Length <= 20 && empCd.All(char.IsLetterOrDigit);

    [HttpGet]
    public async Task<IActionResult> Lookup(string? empCd)
    {
        empCd = empCd?.Trim();
        if (!ValidEmp(empCd)) return Json(new { success = false, message = "Số thẻ không hợp lệ" });

        var users = await _account.GetUserListAsync(empCd: empCd, page: 1, pageSize: 20);
        var u = users.Data.FirstOrDefault(x => string.Equals(x.EmpCd, empCd, StringComparison.OrdinalIgnoreCase));
        if (u == null) return Json(new { success = false, message = "Không tìm thấy nhân viên " + empCd });

        bool hasFile = false; DateTime? updated = null; object? check = null;
        try
        {
            using (new NetworkShareHelper(ImageController.ShareRoot, ImageController.ShareCred))
            {
                var path = Path.Combine(ImageController.SignatureFolder, u.EmpCd + ".jpg");
                if (System.IO.File.Exists(path))
                {
                    hasFile = true;
                    updated = System.IO.File.GetLastWriteTime(path);
                    using var img = await Image.LoadAsync<Rgba32>(path);
                    img.Mutate(x => x.AutoOrient());
                    SignatureCheck.FlattenOnWhite(img);
                    var r = SignatureCheck.Analyze(img);
                    check = new { ok = r.Ok, reason = r.Reason, inkRatio = r.InkRatio, bgMean = r.BgMean, bgStd = r.BgStd, contrast = r.Contrast, colorRatio = r.ColorRatio, thickness = r.Thickness };   // app dùng DefaultContractResolver (giữ hoa thường) → đặt tên camel cho JS
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[SignatureAdmin] Không đọc được chữ ký {EmpCd}", u.EmpCd);
            return Json(new { success = false, message = "Không đọc được ổ mạng chữ ký: " + ex.Message });
        }

        return Json(new
        {
            success = true,
            empCd = u.EmpCd,
            fullName = u.FullName,
            flag = u.SIGNATUREBLOB,
            hasFile,
            updated,
            check,
            imageUrl = hasFile ? Url.Action("GetSignature", "Image", new { empCd = u.EmpCd, v = updated?.Ticks }) : null
        });
    }

    public class RequireBody { public string? EmpCd { get; set; } }
    public class BulkBody { public List<string>? EmpCds { get; set; } }

    // Yêu cầu ký lại (HR 22/12/2026: "không phải xoá mà yêu cầu update chữ ký"): CHỈ đặt HR_USERS.SIGNATUREBLOB = 'N'
    // → Hồ sơ hiện "Chưa có chữ ký" + RequireUpdateProfileFilter bắt NV tải chữ ký mới. GIỮ file ảnh cũ: chữ ký trên các
    // đơn đã duyệt trước đây vẫn hiện; NV tải ảnh mới thì ghi đè.
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RequireResign([FromBody] RequireBody body)
    {
        var empCd = body?.EmpCd?.Trim();
        if (!ValidEmp(empCd)) return Json(new { success = false, message = "Số thẻ không hợp lệ" });
        bool ok = await _account.UpdateSignatureFlagAsync(empCd!, false, CurrentUser?.EmpCd ?? "HR");
        _logger.LogInformation("[SignatureAdmin] {By} yêu cầu ký lại {EmpCd} (ok: {Ok})", CurrentUser?.EmpCd, empCd, ok);
        if (ok) SignatureScanJob.Remove(empCd!);
        return Json(ok
            ? new { success = true, message = $"Đã yêu cầu {empCd} cập nhật lại chữ ký." }
            : new { success = false, message = $"Không cập nhật được {empCd} (không có tài khoản?) — thử lại." });
    }

    // Tra nhanh tên + có ảnh chưa cho danh sách dán vào (xem lại trước khi yêu cầu hàng loạt)
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BulkPreview([FromBody] BulkBody body)
    {
        var list = Clean(body?.EmpCds);
        var rows = new List<object>();
        foreach (var emp in list)
        {
            var users = await _account.GetUserListAsync(empCd: emp, page: 1, pageSize: 20);
            var u = users.Data.FirstOrDefault(x => string.Equals(x.EmpCd, emp, StringComparison.OrdinalIgnoreCase));
            rows.Add(new { empCd = emp, found = u != null, fullName = u?.FullName, flag = u?.SIGNATUREBLOB });
        }
        return Json(new { success = true, data = rows });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BulkRequire([FromBody] BulkBody body)
    {
        var list = Clean(body?.EmpCds);
        if (list.Count == 0) return Json(new { success = false, message = "Danh sách trống" });
        if (list.Count > 500) return Json(new { success = false, message = "Tối đa 500 người một lần" });
        var results = new List<object>();
        int okN = 0;
        foreach (var emp in list)
        {
            bool ok = false;
            try { ok = await _account.UpdateSignatureFlagAsync(emp, false, CurrentUser?.EmpCd ?? "HR"); }
            catch (Exception ex) { _logger.LogWarning(ex, "[SignatureAdmin] Yêu cầu ký lại {EmpCd} lỗi", emp); }
            if (ok) { okN++; SignatureScanJob.Remove(emp); }
            results.Add(new { empCd = emp, ok });
        }
        _logger.LogInformation("[SignatureAdmin] {By} yêu cầu ký lại hàng loạt {Ok}/{Total}", CurrentUser?.EmpCd, okN, list.Count);
        return Json(new { success = true, ok = okN, total = list.Count, data = results });
    }

    // Chuẩn hoá danh sách dán vào: bỏ đuôi .jpg, khoảng trắng, trùng; chỉ giữ số thẻ hợp lệ (chữ/số) — "admin" và
    // tài khoản không phải NV sẽ bị báo "không có tài khoản" ở bước xem lại
    private static List<string> Clean(List<string>? raw) => (raw ?? new())
        .Select(x => System.Text.RegularExpressions.Regex.Replace(x ?? "", @"\.(jpe?g|png)$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim())
        .Where(ValidEmp)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult StartScan()
    {
        bool started = SignatureScanJob.TryStart(_logger);
        return Json(new { success = true, started });
    }

    [HttpGet]
    public IActionResult ScanStatus() => Json(new { success = true, data = SignatureScanJob.Snapshot() });
}
