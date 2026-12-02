using HR_web.Models.Account;
using HR_web.API.Service;
using HR_web.Models.AttendanceConfirm;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HR_web.Helpers;

namespace HR_web.Controllers.AttendanceConfirm;

[Authorize]
public class AttendanceConfirmController : BaseController
{
    private readonly AttendanceConfirmService _svc;

    public AttendanceConfirmController(AttendanceConfirmService svc)
    {
        _svc = svc;
    }

    // Mặc định "đầu tháng hiện tại -> hôm qua" bị lật ngược (From > To) đúng ngày mùng 1 — đầu tháng
    // hiện tại = hôm nay, nhưng hôm qua lại là ngày CUỐI tháng TRƯỚC (báo lỗi thật 2026-11-02, màn
    // hình hiện "01/11 -> 01/11" vì FE tự kẹp lại khi thấy From>To). Đúng mùng 1 thì lùi về nguyên
    // tháng trước (đầu tháng trước -> đầu tháng này) thay vì tháng hiện tại rỗng.
    // 2026-12-02: đổi mặc định thành "30 ngày gần nhất -> hôm qua". "Đầu tháng -> hôm qua" làm mấy ngày đầu tháng
    // chỉ còn 1–2 ngày (02/12 = 01/12 -> 01/12) -> đơn CHỜ QUẢN LÝ của tháng trước biến mất khỏi màn hình
    // (báo lỗi thật: quản lý 96030199 không thấy đơn 02091601 ngày 25/11). 30 ngày luôn qua được ranh giới tháng
    // và không còn trường hợp From > To ngày mùng 1.
    private static (string From, string To, string Max) GetDefaultAttendanceConfirmRange()
    {
        var yesterday = DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd");
        return (DateTime.Today.AddDays(-30).ToString("yyyy-MM-dd"), yesterday, yesterday);
    }

    // GET: /AttendanceConfirm/Index — quản lý (scope dept/line/work) + Admin/HR/Clerk (toàn bộ)
    [Authorize(Roles = "Admin,HR,Clerk,Supervisor,DeputyManager,Manager,Expat")]
    public IActionResult Index()
    {
        // Mặc định đầu tháng hiện tại -> hôm qua (yêu cầu HR/Clerk 2026-09-18: xem theo tháng, tháng
        // nào cũng phát sinh nhiều — rolling 30 ngày trước đây dễ lệch qua tháng trước gây khó theo dõi).
        // Chặn tới hôm qua, KHÔNG lấy hôm nay — dữ liệu ADD_TIME hôm nay chưa chốt (bên chấm công tự
        // thêm vân tay tạm cho người vào trễ/quên thật để kịp báo cáo 10h, sáng hôm sau mới đồng bộ
        // lại vân tay thật), backend cũng tự ép trần này (yêu cầu HR 2026-09-22).
        (ViewBag.DateFrom, ViewBag.DateTo, ViewBag.MaxDate) = GetDefaultAttendanceConfirmRange();
        // Backend (ManagerConfirmAsync) đã chặn tự xác nhận phiếu của chính mình (role level so với
        // chính nó luôn bằng nhau nên CanApprove trả false) — nhưng UI chưa ẩn nút, bấm vào vẫn hiện
        // nút "Xác nhận" bình thường rồi mới báo lỗi. Truyền EMPCD hiện tại để JS tự ẩn nút ở dòng của
        // chính mình (audit 2026-09-24).
        ViewBag.CurrentEmpCd = CurrentUser?.EmpCd ?? "";
        // Chỉ Admin/HR mới thấy nút "Yêu cầu làm lại" cho dòng đã CONFIRMED (yêu cầu HR 2026-10-07) —
        // Clerk/Supervisor/Manager/Expat không có quyền này dù cùng vào được trang danh sách.
        ViewBag.IsAdminOrHr = CurrentUser.HasAnyRole("Admin", "HR");
        return View();
    }

    // GET: /AttendanceConfirm/IndexForExpat — bản tiếng Anh cùng trang, dùng chung API với Index()
    // (yêu cầu 2026-09-21: Expat vào menu "Attendance Confirm" nhưng trang toàn tiếng Việt).
    // Cùng pattern GpListForExpat/OtListForExpat/LeaveApprovalForExpat — không giới hạn thêm Roles ở
    // action, chỉ khác view + menu trỏ vào đây.
    public IActionResult IndexForExpat()
    {
        (ViewBag.DateFrom, ViewBag.DateTo, ViewBag.MaxDate) = GetDefaultAttendanceConfirmRange();
        ViewBag.CurrentEmpCd = CurrentUser?.EmpCd ?? "";
        ViewBag.CurrentRole  = CurrentUser?.RoleName ?? "";
        return View(ExpatViews.AttendanceConfirm);
    }

    // GET: /AttendanceConfirm/WorkerForm?date=yyyy-MM-dd — công nhân khai giờ vào/ra 1 ngày.
    // Mặc định hôm qua — dữ liệu hôm nay chưa chốt (xem ghi chú ở Index()), backend cũng tự chặn.
    public IActionResult WorkerForm(string? date)
    {
        ViewBag.WorkDate = string.IsNullOrEmpty(date) ? DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd") : date;
        return View();
    }

    [HttpGet]
    public async Task<IActionResult> GetList(
        string? dept_id, string? line_id, string? work_id, string? search, string? status, string? missing_type,
        string? date_from, string? date_to, int page = 1, int page_size = 50)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd)) return Json(new { success = false, message = "Chưa đăng nhập" });
        var result = await _svc.GetMissingListAsync(
            CurrentUser.EmpCd, dept_id, line_id, work_id, search, status, missing_type, date_from, date_to, page, page_size);
        return Json(result);
    }

    // GET: /AttendanceConfirm/GetSuppPendingOt — HR đã gửi "xác nhận bổ sung" tăng ca, Clerk/Supervisor/
    // Manager cần thấy trong đúng scope của mình để nhắc NV đăng nhập app tự xác nhận.
    [HttpGet]
    public async Task<IActionResult> GetSuppPendingOt(string? dept_id = null, string? line_id = null, string? work_id = null, string? search = null, string? date_from = null, string? date_to = null)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd)) return Json(new { success = false, message = "Chưa đăng nhập" });
        var result = await _svc.GetSuppPendingOtAsync(CurrentUser.EmpCd, dept_id, line_id, work_id, search, date_from, date_to);
        return Json(result);
    }

    // POST: /AttendanceConfirm/RemindSuppOt — nhắc lại NV tự xác nhận bổ sung tăng ca.
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RemindSuppOt([FromBody] RemindSuppOtBody body)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd)) return Json(new { success = false, message = "Chưa đăng nhập" });
        var result = await _svc.RemindSuppOtAsync(new RemindSuppOtRequest
        {
            EMPCD = body.EMPCD, WORK_DATE = body.WORK_DATE, ACTOR_EMPCD = CurrentUser.EmpCd
        });
        return Json(result);
    }

    public class RemindSuppOtBody
    {
        public string EMPCD     { get; set; } = "";
        public string WORK_DATE { get; set; } = "";
    }

    // GET: /AttendanceConfirm/GetMyPending — badge menu sidebar "Xác nhận chấm công" + gợi ý ngày ở WorkerForm
    [HttpGet]
    public async Task<IActionResult> GetMyPending()
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd)) return Json(new { success = false, count = 0, data = new List<object>() });
        var result = await _svc.GetMyPendingAsync(CurrentUser.EmpCd);
        return Json(result);
    }

    [HttpGet]
    public async Task<IActionResult> GetMyDay(string date)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd)) return Json(new { success = false, message = "Chưa đăng nhập" });
        var result = await _svc.GetMyDayAsync(CurrentUser.EmpCd, date);
        return Json(result);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SubmitWorker([FromBody] WorkerSubmitRequest req)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd)) return Json(new { success = false, message = "Chưa đăng nhập" });
        req.EMPCD = CurrentUser.EmpCd; // NV chỉ khai được cho chính mình
        var result = await _svc.SubmitWorkerAsync(req);
        return Json(result);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ManagerConfirm([FromBody] ManagerConfirmRequest req)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd)) return Json(new { success = false, message = "Chưa đăng nhập" });
        req.ACTOR_EMPCD = CurrentUser.EmpCd;
        var result = await _svc.ManagerConfirmAsync(req);
        return Json(result);
    }

    // POST: /AttendanceConfirm/HrRequestRedo — HR/Admin yêu cầu làm lại 1 dòng ĐÃ CONFIRMED.
    [HttpPost, ValidateAntiForgeryToken]
    [Authorize(Roles = "Admin,HR")]
    public async Task<IActionResult> HrRequestRedo([FromBody] HrRequestRedoBody body)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd)) return Json(new { success = false, message = "Chưa đăng nhập" });
        var result = await _svc.HrRequestRedoAsync(new HrRequestRedoRequest
        {
            CONFIRM_ID = body.CONFIRM_ID, ACTOR_EMPCD = CurrentUser.EmpCd, NOTE = body.NOTE
        });
        return Json(result);
    }

    public class HrRequestRedoBody
    {
        public int    CONFIRM_ID { get; set; }
        public string NOTE       { get; set; } = "";
    }

    [HttpPost, ValidateAntiForgeryToken]
    [Authorize(Roles = "Admin,HR,Clerk,Supervisor,DeputyManager,Manager,Expat")]
    public async Task<IActionResult> RequestConfirm([FromBody] List<RequestConfirmTarget> targets)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd)) return Json(new { success = false, message = "Chưa đăng nhập" });
        if (targets == null || targets.Count == 0) return Json(new { success = false, message = "Chưa chọn nhân viên/ngày nào" });

        var req = new RequestConfirmBulkRequest
        {
            ITEMS = targets.Select(t => new RequestConfirmItem
            {
                EMPCD = t.EMPCD, WORK_DATE = t.WORK_DATE, ACTOR_EMPCD = CurrentUser.EmpCd
            }).ToList()
        };
        var result = await _svc.RequestConfirmAsync(req);
        return Json(result);
    }

    public class RequestConfirmTarget { public string EMPCD { get; set; } = ""; public string WORK_DATE { get; set; } = ""; }

    // GET: /AttendanceConfirm/GetLog — lịch sử đổi ý xác nhận chấm công (popup), mirror OT/GetOtLog.
    [HttpGet]
    public async Task<IActionResult> GetLog(string empcd, string work_date)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
            return Json(new { success = false, message = "Chưa đăng nhập" });

        var result = await _svc.GetLogAsync(empcd, work_date, CurrentUser.EmpCd);
        return Json(result);
    }
}
