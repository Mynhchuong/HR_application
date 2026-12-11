using HR_web.API.Service;
using HR_web.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HR_web.Controllers.RenewConfirm;

// NV xác nhận tiếp tục tái ký HĐ (HR 10/12/2026) — mọi role (công nhân, văn phòng, Expat đều có HĐ).
// Lối vào: thông báo EVAL_WK:{id} (NotificationLinkHelper) + popup khi mở app (_PopupGate) + thẻ Trang chủ — KHÔNG có mục menu.
// Mã NV LUÔN lấy từ phiên đăng nhập (CurrentUser), không nhận từ trình duyệt; HR_api kiểm quyền + hạn theo SYSDATE.
[Authorize]
public class RenewConfirmController : BaseController
{
    private readonly EmpEvalService _service;
    public RenewConfirmController(EmpEvalService service) => _service = service;

    private const string NoSession = "{\"success\":false,\"message\":\"Phiên đăng nhập hết hạn\"}";

    public IActionResult Index(int? id)
    {
        ViewBag.CaseId = id is > 0 ? id : null;
        return View();
    }

    [HttpGet]
    public async Task<IActionResult> Get(int? id)
        => string.IsNullOrEmpty(CurrentUser?.EmpCd) ? Content(NoSession, "application/json")
           : Content(await _service.WorkerMyRawAsync(CurrentUser.EmpCd, id), "application/json");

    public class AnswerBody { public int Id { get; set; } public string? Choice { get; set; } }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Answer([FromBody] AnswerBody body)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd)) return Content(NoSession, "application/json");
        // App My Samho tự ghi đè User-Agent (DeviceDetector) -> biết NV bấm trong app hay trình duyệt
        var device = DeviceDetector.Classify(Request.Headers.UserAgent.ToString());
        var channel = device is DeviceDetector.AppIos or DeviceDetector.AppAndroid ? "APP" : "WEB";
        return Content(await _service.WorkerAnswerRawAsync(new
        {
            CASE_ID = body?.Id ?? 0,
            EMPCD = CurrentUser.EmpCd,   // không tin mã NV do trình duyệt gửi
            CHOICE = body?.Choice,
            CHANNEL = channel
        }), "application/json");
    }

    // Thẻ Trang chủ: { ID, END_DATE, DUE, DAYS_LEFT } hoặc null
    [HttpGet]
    public async Task<IActionResult> HomeItem()
        => string.IsNullOrEmpty(CurrentUser?.EmpCd) ? Content(NoSession, "application/json")
           : Content(await _service.WorkerPopupRawAsync(CurrentUser.EmpCd), "application/json");
}
