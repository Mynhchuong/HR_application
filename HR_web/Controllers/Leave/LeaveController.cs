using HR_web.Models.Account;
using HR_web.API.Service;
using HR_web.Models.Leave;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HR_web.Helpers;

namespace HR_web.Controllers.Leave;

[Authorize]
public class LeaveController : BaseController
{
    private readonly LeaveService    _leaveService;
    private readonly GatePassService _gatePassService;
    private readonly TrainingService _trainingService;

    public LeaveController(LeaveService leaveService, GatePassService gatePassService, TrainingService trainingService)
    {
        _leaveService    = leaveService;
        _gatePassService = gatePassService;
        _trainingService = trainingService;
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/LeaveMyRequests
    // ─────────────────────────────────────────────
    public async Task<IActionResult> LeaveMyRequests()
    {
        ViewBag.DateFrom = DateTime.Today.AddMonths(-3).ToString("yyyy-MM-dd");
        ViewBag.DateTo   = DateTime.Today.AddMonths(3).ToString("yyyy-MM-dd");
        ViewBag.CanTakeSundayLeave = await _leaveService.CheckSundayAllowedAsync(CurrentUser?.EmpCd ?? "");
        ViewBag.CurrentEmpCd = CurrentUser?.EmpCd ?? "";
        return View();
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/GetMyRequestsPage (AJAX)
    // ─────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> GetMyRequestsPage(
        string? source = null, int page = 1, int page_size = 20,
        string? date_from = null, string? date_to = null)
    {
        try
        {
            if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
                return Json(new { success = false, message = "Chưa đăng nhập" });

            var result = await _leaveService.GetMyRequestsAsync(
                CurrentUser.EmpCd, source, page, page_size, date_from, date_to);
            return Json(result);
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/AlDeadline?from_date=YYYY-MM-DD (AJAX)
    // Deadline xin AL = STIME ca ngày đó - 7.5h. Frontend gọi khi user chọn ngày.
    // ─────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> AlDeadline(string from_date)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
            return Json(new { success = false, message = "Chưa đăng nhập" });

        var raw = await _leaveService.GetAlDeadlineRawAsync(CurrentUser.EmpCd, from_date ?? "");
        return Content(raw, "application/json");
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/SameDayDeadline?leave_type=&from_date=YYYY-MM-DD (AJAX)
    // Deadline xin NL (trước giờ vào ca) / DT,VS,KT (trước giờ hết ca) khi FROM_DATE = hôm nay.
    // Frontend gọi khi user đổi loại nghỉ, để tự dời min date sang ngày mai nếu đã quá hạn.
    // ─────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> SameDayDeadline(string leave_type, string from_date)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
            return Json(new { success = false, message = "Chưa đăng nhập" });

        var raw = await _leaveService.GetSameDayDeadlineRawAsync(CurrentUser.EmpCd, leave_type ?? "", from_date ?? "");
        return Content(raw, "application/json");
    }

    // ─────────────────────────────────────────────
    // Thời hạn đăng ký nghỉ — HR tự cài (2026-12-01). NV: DateRule (ngày nhỏ nhất được chọn) + CheckDate (trước khi gửi).
    // HR/Admin: trang TimeRules để sửa luật từng loại nghỉ.
    // ─────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> DateRule(string leave_type)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd)) return Json(new { success = false, message = "Chưa đăng nhập" });
        return Content(await _leaveService.GetDateRuleRawAsync(CurrentUser.EmpCd, leave_type ?? ""), "application/json");
    }

    [HttpGet]
    public async Task<IActionResult> CheckDate(string leave_type, string from_date)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd)) return Json(new { success = false, message = "Chưa đăng nhập" });
        return Content(await _leaveService.CheckDateRawAsync(CurrentUser.EmpCd, leave_type ?? "", from_date ?? ""), "application/json");
    }

    public IActionResult TimeRules()
    {
        if (!CurrentUser.HasAnyRole(ErpAbsentRoles)) return Forbid();
        return View();
    }

    [HttpGet]
    public async Task<IActionResult> GetTimeRules()
    {
        if (!CurrentUser.HasAnyRole(ErpAbsentRoles)) return Json(new { success = false, message = "Không có quyền" });
        return Content(await _leaveService.GetTimeRulesRawAsync(), "application/json");
    }

    public sealed class TimeRuleBody { public List<Newtonsoft.Json.Linq.JObject> Items { get; set; } = new(); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveTimeRules([FromBody] TimeRuleBody body)
    {
        if (!CurrentUser.HasAnyRole(ErpAbsentRoles)) return Json(new { success = false, message = "Không có quyền" });
        return Content(await _leaveService.SaveTimeRulesRawAsync(new { Items = body.Items, ActorEmpCd = CurrentUser!.EmpCd }), "application/json");
    }

    // ─────────────────────────────────────────────
    // POST: /Leave/CreateRequest (AJAX)
    // ─────────────────────────────────────────────
    [HttpPost]
    public async Task<IActionResult> CreateRequest([FromBody] LeaveCreateRequest model)
    {
        try
        {
            if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
                return Json(new { success = false, message = "Chưa đăng nhập" });
            model.EMPCD = CurrentUser.EmpCd;
            var result  = await _leaveService.CreateAsync(model);
            return Json(result);
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────
    // POST: /Leave/UpdateRequest (AJAX)
    // ─────────────────────────────────────────────
    [HttpPost]
    public async Task<IActionResult> UpdateRequest([FromBody] LeaveUpdateRequest model)
    {
        try
        {
            if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
                return Json(new { success = false, message = "Chưa đăng nhập" });
            model.EMPCD = CurrentUser.EmpCd;
            var result  = await _leaveService.UpdateAsync(model);
            return Json(result);
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────
    // POST: /Leave/DeleteRequest (AJAX)
    // ─────────────────────────────────────────────
    [HttpPost]
    public async Task<IActionResult> DeleteRequest(string request_id)
    {
        try
        {
            if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
                return Json(new { success = false, message = "Chưa đăng nhập" });
            var result = await _leaveService.DeleteAsync(request_id, CurrentUser.EmpCd);
            return Json(result);
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────
    // POST: /Leave/ConfirmLeave (AJAX)
    // ─────────────────────────────────────────────
    [HttpPost]
    public async Task<IActionResult> ConfirmLeave(string request_id)
    {
        try
        {
            if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
                return Json(new { success = false, message = "Chưa đăng nhập" });
            var result = await _leaveService.ConfirmAsync(request_id, CurrentUser.EmpCd);
            return Json(result);
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/LeaveApprovalForExpat
    // ─────────────────────────────────────────────
    public IActionResult LeaveApprovalForExpat()
    {
        ViewBag.DateFrom     = DateTime.Today.AddMonths(-1).ToString("yyyy-MM-dd");
        ViewBag.DateTo       = DateTime.Today.AddMonths(2).ToString("yyyy-MM-dd");
        ViewBag.CurrentEmpCd = CurrentUser?.EmpCd  ?? "";
        ViewBag.CurrentRole  = CurrentUser?.RoleName ?? "";
        return View(ExpatViews.LeaveApproval);
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/LeaveApprovalList
    // ─────────────────────────────────────────────
    public IActionResult LeaveApprovalList()
    {
        ViewBag.DateFrom     = DateTime.Today.AddMonths(-1).ToString("yyyy-MM-dd");
        ViewBag.DateTo       = DateTime.Today.AddMonths(2).ToString("yyyy-MM-dd");
        ViewBag.CurrentEmpCd = CurrentUser?.EmpCd  ?? "";
        ViewBag.CurrentRole  = CurrentUser?.RoleName ?? "";
        return View();
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/GetApprovalListPage (AJAX)
    // ─────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> GetApprovalListPage(
        string? status = null, string? leave_type = null, string? search = null,
        string? dept_id = null, string? line_id = null, string? work_id = null,
        string? date_from = null, string? date_to = null,
        int page = 1, int page_size = 50)
    {
        try
        {
            if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
                return Json(new { success = false, message = "Chưa đăng nhập" });

            if (CurrentUser.RoleName == "Admin")
            {
                var adminRes = await _leaveService.GetHRListAsync(
                    status, null, search, dept_id, line_id, work_id,
                    date_from, date_to, page, page_size, leave_type);
                return Json(adminRes);
            }

            var result = await _leaveService.GetApprovalListAsync(
                CurrentUser.EmpCd, status, search, dept_id, line_id, work_id,
                date_from, date_to, page, page_size, leave_type);
            return Json(result);
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────
    // POST: /Leave/ApproveRequest (AJAX)
    // ─────────────────────────────────────────────
    [HttpPost]
    public async Task<IActionResult> ApproveRequest(string request_id, string? comment = null)
    {
        try
        {
            if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
                return Json(new { success = false, message = "Chưa đăng nhập" });
            var result = await _leaveService.ApproveAsync(request_id, CurrentUser.EmpCd, comment);
            return Json(result);
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────
    // POST: /Leave/RejectRequest (AJAX)
    // ─────────────────────────────────────────────
    [HttpPost]
    public async Task<IActionResult> RejectRequest(string request_id, string? comment = null)
    {
        try
        {
            if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
                return Json(new { success = false, message = "Chưa đăng nhập" });
            var result = await _leaveService.RejectAsync(request_id, CurrentUser.EmpCd, comment);
            return Json(result);
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/TeamCalendar
    // ─────────────────────────────────────────────
    public IActionResult TeamCalendar()
    {
        ViewBag.CurrentEmpCd = CurrentUser?.EmpCd   ?? "";
        ViewBag.CurrentRole  = CurrentUser?.RoleName ?? "";
        ViewBag.CurrentMonth = DateTime.Today.Month;
        ViewBag.CurrentYear  = DateTime.Today.Year;
        return View();
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/TeamCalendarForExpat
    // ─────────────────────────────────────────────
    public IActionResult TeamCalendarForExpat()
    {
        ViewBag.CurrentEmpCd = CurrentUser?.EmpCd   ?? "";
        ViewBag.CurrentRole  = CurrentUser?.RoleName ?? "";
        ViewBag.CurrentMonth = DateTime.Today.Month;
        ViewBag.CurrentYear  = DateTime.Today.Year;
        return View(ExpatViews.TeamCalendar);
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/TeamSchedule
    // ─────────────────────────────────────────────
    public IActionResult TeamSchedule()
    {
        ViewBag.CurrentEmpCd = CurrentUser?.EmpCd   ?? "";
        ViewBag.CurrentRole  = CurrentUser?.RoleName ?? "";
        ViewBag.CurrentMonth = DateTime.Today.Month;
        ViewBag.CurrentYear  = DateTime.Today.Year;
        return View();
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/GetTeamSchedulePage (AJAX)
    // ─────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> GetTeamSchedulePage(int? month = null, int? year = null)
    {
        try
        {
            if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
                return Json(new { success = false, message = "Chưa đăng nhập" });
            var result = await _leaveService.GetTeamScheduleAsync(CurrentUser.EmpCd, month, year);
            return Json(result);
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/GetTeamTrainingSchedule (AJAX)
    // ─────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> GetTeamTrainingSchedule(int? month = null, int? year = null)
    {
        try
        {
            if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
                return Json(new { success = false, message = "Chưa đăng nhập" });
            
            int y = year  ?? DateTime.Today.Year;
            int m = month ?? DateTime.Today.Month;
            var fromDate = new DateTime(y, m, 1);
            var toDate = fromDate.AddMonths(1).AddDays(-1);

            var list = await _trainingService.GetTeamScheduleAsync(CurrentUser.EmpCd, fromDate, toDate, null);
            return Json(new { success = true, data = list });
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }


    // ─────────────────────────────────────────────
    // POST: /Leave/AssignLeave (AJAX)
    // ─────────────────────────────────────────────
    [HttpPost]
    public async Task<IActionResult> AssignLeave([FromBody] LeaveAssignRequest model)
    {
        try
        {
            if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
                return Json(new { success = false, message = "Chưa đăng nhập" });
            model.ASSIGNER_EMPCD = CurrentUser.EmpCd;
            var result = await _leaveService.AssignAsync(model);
            return Json(result);
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/GetMyAssignmentsPage (AJAX)
    // ─────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> GetMyAssignmentsPage(
        string? status = null, string? search = null,
        string? date_from = null, string? date_to = null,
        int page = 1, int page_size = 20)
    {
        try
        {
            if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
                return Json(new { success = false, message = "Chưa đăng nhập" });
            var result = await _leaveService.GetMyAssignmentsAsync(
                CurrentUser.EmpCd, status, search, date_from, date_to, page, page_size);
            return Json(result);
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/LeaveAssignmentLog
    // ─────────────────────────────────────────────
    public IActionResult LeaveAssignmentLog()
    {
        ViewBag.DateFrom = DateTime.Today.AddMonths(-3).ToString("yyyy-MM-dd");
        ViewBag.DateTo   = DateTime.Today.AddMonths(3).ToString("yyyy-MM-dd");
        return View();
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/GetAssignmentLogPage (AJAX)
    // ─────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> GetAssignmentLogPage(
        string? assigner_cd = null, string? search = null,
        string? dept_id = null, string? line_id = null, string? work_id = null,
        string? status = null, string? date_from = null, string? date_to = null,
        int page = 1, int page_size = 50)
    {
        try
        {
            if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
                return Json(new { success = false, message = "Chưa đăng nhập" });
            var result = await _leaveService.GetAssignmentLogAsync(
                assigner_cd, search, dept_id, line_id, work_id,
                status, date_from, date_to, page, page_size);
            return Json(result);
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/GetAssignEmps (AJAX) — Sắp lịch nghỉ: 1 trang NV trong phạm vi (phân trang SQL); all=true: mọi NV khớp lọc
    // ─────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> GetAssignEmps(string? search = null, string? dept = null, string? line = null,
        string? work = null, int page = 1, int page_size = 30, bool all = false)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
            return Json(new { success = false, message = "Chưa đăng nhập" });
        return Content(await _leaveService.GetAssignEmpsRawAsync(CurrentUser.EmpCd, search, dept, line, work, page, page_size, all),
                       "application/json");
    }

    // GET: /Leave/GetAssignEmpFilters (AJAX) — bộ phận / line / nhóm trong phạm vi cho 3 ô lọc
    [HttpGet]
    public async Task<IActionResult> GetAssignEmpFilters()
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
            return Json(new { success = false, data = Array.Empty<object>() });
        return Content(await _leaveService.GetAssignEmpFiltersRawAsync(CurrentUser.EmpCd), "application/json");
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/GetAnnualLeaveBalance (AJAX)
    // ─────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> GetAnnualLeaveBalance()
    {
        try
        {
            if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
                return Json(new { success = false, message = "Chưa đăng nhập" });
            var result = await _leaveService.GetAnnualLeaveBalanceAsync(CurrentUser.EmpCd);
            return Json(result);
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/GetMyBalance (AJAX)
    // ─────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> GetMyBalance()
    {
        try
        {
            if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
                return Json(new { success = false, message = "Chưa đăng nhập" });
            var result = await _leaveService.GetMyBalanceAsync(CurrentUser.EmpCd);
            return Json(result);
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/LeaveListForHR
    // ─────────────────────────────────────────────
    public IActionResult LeaveListForHR()
    {
        ViewBag.DateFrom = DateTime.Today.AddMonths(-1).ToString("yyyy-MM-dd");
        ViewBag.DateTo   = DateTime.Today.AddMonths(2).ToString("yyyy-MM-dd");
        return View();
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/AdminAssignLeave
    // ─────────────────────────────────────────────
    public IActionResult AdminAssignLeave()
    {
        if (!CurrentUser.HasAnyRole("Admin", "HR"))
            return Forbid();
        ViewBag.CurrentEmpCd = CurrentUser.EmpCd;
        return View();
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/GetAdminEmpList (AJAX)
    // ─────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> GetAdminEmpList(
        string? search = null, string? dept_id = null,
        string? line_id = null, string? work_id = null)
    {
        try
        {
            if (!CurrentUser.HasAnyRole("Admin", "HR"))
                return Json(new { success = false, message = "Không có quyền truy cập" });
            var result = await _leaveService.GetAdminEmpListAsync(search, dept_id, line_id, work_id);
            return Json(result);
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────
    // POST: /Leave/AdminAssign (AJAX)
    // ─────────────────────────────────────────────
    [HttpPost]
    public async Task<IActionResult> AdminAssign([FromBody] LeaveAssignRequest model)
    {
        try
        {
            if (!CurrentUser.HasAnyRole("Admin", "HR"))
                return Json(new { success = false, message = "Không có quyền truy cập" });
            model.ASSIGNER_EMPCD = CurrentUser.EmpCd;
            var result = await _leaveService.AdminAssignAsync(model);
            return Json(result);
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/LeaveListForClerk
    // ─────────────────────────────────────────────
    public IActionResult LeaveListForClerk()
    {
        if (CurrentUser?.RoleName != "Clerk" && CurrentUser?.RoleName != "Admin")
            return Forbid();
        ViewBag.DateFrom = DateTime.Today.AddMonths(-1).ToString("yyyy-MM-dd");
        ViewBag.DateTo   = DateTime.Today.AddMonths(2).ToString("yyyy-MM-dd");
        return View();
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/GetClerkListPage (AJAX)
    // ─────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> GetClerkListPage(
        string? status = null, string? source = null, string? leave_type = null, string? search = null,
        string? dept_id = null, string? line_id = null, string? work_id = null,
        string? date_from = null, string? date_to = null,
        int page = 1, int page_size = 50)
    {
        try
        {
            if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
                return Json(new { success = false, message = "Chưa đăng nhập" });
            var result = await _leaveService.GetClerkListAsync(
                CurrentUser.EmpCd, status, source, search, dept_id, line_id, work_id,
                date_from, date_to, page, page_size, leave_type);
            return Json(result);
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/GetHRListPage (AJAX)
    // ─────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> GetHRListPage(
        string? status = null, string? source = null, string? leave_type = null, string? search = null,
        string? dept_id = null, string? line_id = null, string? work_id = null,
        string? date_from = null, string? date_to = null, bool nl_streak_only = false,
        int page = 1, int page_size = 50)
    {
        try
        {
            if (string.IsNullOrEmpty(CurrentUser?.EmpCd))
                return Json(new { success = false, message = "Chưa đăng nhập" });
            var result = await _leaveService.GetHRListAsync(
                status, source, search, dept_id, line_id, work_id,
                date_from, date_to, page, page_size, leave_type, nl_streak_only);
            return Json(result);
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/AdminManageRequests
    // ─────────────────────────────────────────────
    public IActionResult AdminManageRequests()
    {
        if (!CurrentUser.HasAnyRole("Admin", "HR")) return Forbid();
        ViewBag.CurrentEmpCd = CurrentUser.EmpCd;
        return View();
    }

    [HttpGet]
    public async Task<IActionResult> GetAdminConfirmedLeaves(
        string? dept_id = null, string? line_id = null, string? work_id = null,
        string? date_from = null, string? date_to = null, string? status = null,
        string? search = null,
        int page = 1, int page_size = 100)
    {
        if (!CurrentUser.HasAnyRole("Admin", "HR")) return Forbid();
        var result = await _leaveService.GetAdminConfirmedLeavesAsync(dept_id, line_id, work_id, date_from, date_to, status, search, page, page_size);
        return Json(result);
    }

    [HttpPost]
    public async Task<IActionResult> AdminDeleteLeaves([FromBody] AdminBulkDeleteRequest model)
    {
        if (!CurrentUser.HasAnyRole("Admin", "HR")) return Forbid();
        model.ACTOR_EMPCD = CurrentUser.EmpCd ?? "";
        var result = await _leaveService.AdminDeleteLeavesAsync(model);
        return Json(result);
    }

    // ─────────────────────────────────────────────
    // POST: /Leave/MarkDocSubmitted (AJAX) — HR/Clerk/Admin đánh dấu đã nhận giấy tờ
    // ─────────────────────────────────────────────
    [HttpPost]
    public async Task<IActionResult> MarkDocSubmitted(string requestId)
    {
        if (!CurrentUser.HasAnyRole("HR", "Clerk", "Admin"))
            return Json(new { success = false, message = "Không có quyền" });
        var result = await _leaveService.MarkDocSubmittedAsync(requestId, CurrentUser.EmpCd ?? "");
        return Json(result);
    }

    // ─────────────────────────────────────────────
    // POST: /Leave/RequestDocResubmit (AJAX) — HR/Clerk/Admin yêu cầu nộp lại
    // ─────────────────────────────────────────────
    [HttpPost]
    public async Task<IActionResult> RequestDocResubmit(string requestId, string? remark)
    {
        if (!CurrentUser.HasAnyRole("HR", "Clerk", "Admin"))
            return Json(new { success = false, message = "Không có quyền" });
        var result = await _leaveService.RequestDocResubmitAsync(requestId, CurrentUser.EmpCd ?? "", remark);
        return Json(result);
    }

    // Vai trò xem được chi tiết nộp giấy của NGƯỜI KHÁC (HR/thư ký sửa được, quản lý chỉ xem) —
    // nhân viên thường chỉ xem được đơn của chính mình (check EMPCD bên dưới).
    private static readonly string[] DocEditRoles = { "HR", "Clerk", "Admin" };
    private static readonly string[] DocViewRoles = { "Supervisor", "DeputyManager", "Manager", "Assistant" };
    // Sửa Absent Code ERP trực tiếp (ErpAbsentManage) — CHỈ HR/Admin, Thư ký KHÔNG được vào (yêu
    // cầu 2026-09-10, khác với DocEditRoles ở trên vẫn còn Clerk cho luồng xem/nhập nộp giấy cũ).
    private static readonly string[] ErpAbsentRoles = { "HR", "Admin" };

    // ─────────────────────────────────────────────
    // GET: /Leave/GetDocDayList (AJAX) — từng ngày trong đơn + đã xác nhận nộp giấy chưa.
    // HR/Clerk/Admin xem được mọi đơn (để sửa); quản lý xem được đơn nhân viên (chỉ để xem);
    // nhân viên thường chỉ xem được đơn của chính mình.
    // ─────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> GetDocDayList(string requestId)
    {
        bool isStaffView = CurrentUser.HasAnyRole(DocEditRoles) || CurrentUser.HasAnyRole(DocViewRoles);
        var raw = await _leaveService.GetDocDayListRawAsync(requestId);
        if (!isStaffView)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(raw);
                var empcd = doc.RootElement.TryGetProperty("empcd", out var e) ? e.GetString() : null;
                if (!string.Equals(empcd, CurrentUser?.EmpCd, StringComparison.OrdinalIgnoreCase))
                    return Json(new { success = false, message = "Không có quyền xem" });
            }
            catch { return Json(new { success = false, message = "Không có quyền xem" }); }
        }
        return Content(raw, "application/json");
    }

    // ─────────────────────────────────────────────
    // POST: /Leave/ConfirmDocDays (AJAX) — HR tự gõ Absent Code/remark theo từng ngày, app ghi
    // thẳng sang ERP (EFM410), không đoán/gợi ý tự động.
    // ─────────────────────────────────────────────
    [HttpPost]
    public async Task<IActionResult> ConfirmDocDays([FromBody] LeaveDocConfirmDaysBody body)
    {
        if (!CurrentUser.HasAnyRole("HR", "Clerk", "Admin"))
            return Json(new { success = false, message = "Không có quyền" });
        var payload = new { REQUEST_ID = body.RequestId, ACTOR_EMPCD = CurrentUser.EmpCd ?? "", DAYS = body.Days };
        var raw = await _leaveService.ConfirmDocDaysRawAsync(payload);
        return Content(raw, "application/json");
    }

    // ─────────────────────────────────────────────
    // GET: /Leave/ErpAbsentManage — HR đổi ý (2026-09-10), bỏ gõ tay trong đơn nghỉ MySamho, thay
    // bằng 1 trang sửa Absent Code ERP trực tiếp y chang màn ERP thật (chỉ sửa Leavecd + Remark).
    // ─────────────────────────────────────────────
    public IActionResult ErpAbsentManage()
    {
        if (!CurrentUser.HasAnyRole(ErpAbsentRoles)) return Forbid();
        var today = DateTime.Today;
        ViewBag.DateFrom = today.ToString("yyyy-MM-dd");
        ViewBag.DateTo   = today.ToString("yyyy-MM-dd");
        return View();
    }

    [HttpGet]
    public async Task<IActionResult> GetErpAbsentList(
        string date_from, string date_to, string? empcd = null, string? deptcd = null,
        string? linecd = null, string? workcd = null, string? leavecd = null,
        string? ms_status = null, string? ms_leave_type = null,
        string? doc_status = null, string? remark = null, int page = 1, int page_size = 100)
    {
        if (!CurrentUser.HasAnyRole(ErpAbsentRoles)) return Json(new { success = false, message = "Không có quyền" });
        var raw = await _leaveService.GetErpAbsentListRawAsync(date_from, date_to, empcd, deptcd, linecd, workcd, leavecd, ms_status, ms_leave_type, doc_status, remark, page, page_size);
        return Content(raw, "application/json");
    }

    [HttpGet]
    public async Task<IActionResult> GetAbsentCodeList()
    {
        if (!CurrentUser.HasAnyRole(ErpAbsentRoles)) return Json(new { success = false, message = "Không có quyền" });
        var raw = await _leaveService.GetAbsentCodeListRawAsync();
        return Content(raw, "application/json");
    }

    [HttpPost]
    public async Task<IActionResult> ErpAbsentUpdate([FromBody] ErpAbsentUpdateBody body)
    {
        if (!CurrentUser.HasAnyRole(ErpAbsentRoles)) return Json(new { success = false, message = "Không có quyền" });
        var payload = new {
            EMPCD = body.Empcd, FR_DATE = body.FrDate, LEAVECD = body.Leavecd,
            REMARK = body.Remark, ACTOR_EMPCD = CurrentUser?.EmpCd ?? ""
        };
        var raw = await _leaveService.ErpAbsentUpdateRawAsync(payload);
        return Content(raw, "application/json");
    }

    // Phát hiện đơn Đã duyệt/Sắp lịch trên MySamho nhưng chưa có dòng ERP (bug thật 2026-11-02) +
    // nút tự bù ngay trên trang ErpAbsentManage — cùng quyền với sửa Absent Code (HR/Admin).
    [HttpGet]
    public async Task<IActionResult> GetErpMissingList(string date_from, string date_to, string? empcd = null)
    {
        if (!CurrentUser.HasAnyRole(ErpAbsentRoles)) return Json(new { success = false, message = "Không có quyền" });
        var raw = await _leaveService.GetErpMissingListRawAsync(date_from, date_to, empcd);
        return Content(raw, "application/json");
    }

    [HttpPost]
    public async Task<IActionResult> InsertErpMissing([FromBody] ErpMissingInsertBody body)
    {
        if (!CurrentUser.HasAnyRole(ErpAbsentRoles)) return Json(new { success = false, message = "Không có quyền" });
        var payload = new { DATE_FROM = body.DateFrom, DATE_TO = body.DateTo, ACTOR_EMPCD = CurrentUser?.EmpCd ?? "", ROWS = body.Rows };
        var raw = await _leaveService.InsertErpMissingRawAsync(payload);
        return Content(raw, "application/json");
    }

    [HttpGet]
    public async Task<IActionResult> GetAdminConfirmedGp(
        string? dept_id = null, string? line_id = null, string? work_id = null,
        string? date_from = null, string? date_to = null, int page = 1, int page_size = 100)
    {
        if (!CurrentUser.HasAnyRole("Admin", "HR")) return Forbid();
        var result = await _gatePassService.GetAdminConfirmedGpAsync(dept_id, line_id, work_id, date_from, date_to, page, page_size);
        return Json(result);
    }

    // HR "Yêu cầu ký lại" — mở 3 ngày cho quản lý ký đơn nghỉ / phiếu ra cổng chờ duyệt đã quá hạn (07/12/2026)
    [HttpPost]
    public async Task<IActionResult> AdminReapprove([FromBody] AdminBulkDeleteRequest model, string kind = "leave")
    {
        if (!CurrentUser.HasAnyRole("Admin", "HR")) return Forbid();
        model.ACTOR_EMPCD = CurrentUser.EmpCd ?? "";
        var path = kind == "gp" ? "gatepass/admin-reapprove" : "leave/admin-reapprove";
        return Content(await _leaveService.AdminReapproveRawAsync(path, model), "application/json");
    }

    [HttpPost]
    public async Task<IActionResult> AdminDeleteGp([FromBody] AdminBulkDeleteRequest model)
    {
        if (!CurrentUser.HasAnyRole("Admin", "HR")) return Forbid();
        model.ACTOR_EMPCD = CurrentUser.EmpCd ?? "";
        var result = await _gatePassService.AdminDeleteGpAsync(model);
        return Json(result);
    }

}
