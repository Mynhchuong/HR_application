using HR_web.API.Service;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json.Linq;

namespace HR_web.Controllers.EvalReview;

// Quản lý chấm đánh giá tái ký HĐ / thử việc (bước 3). Người chấm luôn là người đăng nhập — HR_api kiểm tra
// người đó đúng là cấp đang chờ của hồ sơ. Role được gán ở trang Phân công: Sup/Deputy/Manager/Expat + Worker (25/12/2026).
// Expat dùng chung trang này (layout Expat tự chọn qua _ViewStart, nhãn Anh/Hàn trong view).
// Worker chỉ vào được khi đang có phân công / hồ sơ chấm (IsEvaluatorAsync), không thêm quyền quản lý nào khác.
[Authorize(Roles = "Supervisor,DeputyManager,Manager,Expat,Admin,Worker")]
public class EvalReviewController : BaseController
{
    private readonly EmpEvalService _service;
    public EvalReviewController(EmpEvalService service) => _service = service;

    private const string NoSession = "{\"success\":false,\"message\":\"Phiên đăng nhập hết hạn\"}";

    private async Task<bool> WorkerBlockedAsync(bool fresh = false)
        => CurrentUser?.RoleName == "Worker" && !await _service.IsEvaluatorAsync(CurrentUser.EmpCd, fresh);

    public async Task<IActionResult> Index()
        => await WorkerBlockedAsync(fresh: true) ? RedirectToAction("Index", "Home") : View();

    [HttpGet]
    public async Task<IActionResult> GetList(string tab = "TODO")
        => string.IsNullOrEmpty(CurrentUser?.EmpCd) ? Content(NoSession, "application/json")
           : Content(await _service.MyListRawAsync(CurrentUser.EmpCd, tab), "application/json");

    [HttpGet]
    public async Task<IActionResult> GetCount()
        => string.IsNullOrEmpty(CurrentUser?.EmpCd) || await WorkerBlockedAsync() ? Json(new { success = true, count = 0 })
           : Content(await _service.MyCountRawAsync(CurrentUser.EmpCd), "application/json");

    [HttpGet]
    public async Task<IActionResult> GetAssignments()
        => string.IsNullOrEmpty(CurrentUser?.EmpCd) ? Content(NoSession, "application/json")
           : Content(await _service.MyAssignmentsRawAsync(CurrentUser.EmpCd), "application/json");

    [HttpGet]
    public async Task<IActionResult> GetCase(int id)
        => string.IsNullOrEmpty(CurrentUser?.EmpCd) ? Content(NoSession, "application/json")
           : Content(await _service.MyCaseRawAsync(id, CurrentUser.EmpCd), "application/json");

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Submit([FromBody] JObject body)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd)) return Content(NoSession, "application/json");
        body["APPROVER"] = CurrentUser.EmpCd;   // không tin người chấm do trình duyệt gửi
        return Content(await _service.SubmitRawAsync(body), "application/json");
    }

    public class BulkBody { public List<int> Ids { get; set; } = new(); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmBulk([FromBody] BulkBody body)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd)) return Content(NoSession, "application/json");
        return Content(await _service.ConfirmBulkRawAsync(new { CASE_IDS = body.Ids, APPROVER = CurrentUser.EmpCd }), "application/json");
    }
}
