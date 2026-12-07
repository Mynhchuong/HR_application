using HR_web.Models.Leave;
using Newtonsoft.Json;

namespace HR_web.API.Service;

public class LeaveService
{
    private readonly ApiService _api;

    public LeaveService(ApiService api)
    {
        _api = api;
    }

    public async Task<LeaveMyRequestsPagedResponse> GetMyRequestsAsync(
        string empcd, string? source = null, int page = 1, int pageSize = 20,
        string? dateFrom = null, string? dateTo = null)
    {
        try
        {
            var q = new List<string> { $"empcd={Uri.EscapeDataString(empcd)}" };
            if (!string.IsNullOrEmpty(source))   q.Add($"source={Uri.EscapeDataString(source)}");
            if (!string.IsNullOrEmpty(dateFrom)) q.Add($"date_from={Uri.EscapeDataString(dateFrom)}");
            if (!string.IsNullOrEmpty(dateTo))   q.Add($"date_to={Uri.EscapeDataString(dateTo)}");
            q.Add($"page={page}");
            q.Add($"page_size={pageSize}");
            var response = await _api.GetAsync_Raw("leave/my-requests", string.Join("&", q));
            if (response != null && response.IsSuccessStatusCode)
            {
                var json   = await response.Content.ReadAsStringAsync();
                var result = JsonConvert.DeserializeObject<LeaveMyRequestsPagedResponse>(json);
                if (result != null) return result;
            }
            return new LeaveMyRequestsPagedResponse { success = false, message = "Lỗi kết nối API", data = new() };
        }
        catch (Exception ex) { return new LeaveMyRequestsPagedResponse { success = false, message = ex.Message, data = new() }; }
    }

    // Deadline check cho AL: STIME của ca ngày FROM_DATE - 7.5h.
    // Trả raw JSON để HR_web passthrough — không cần định nghĩa model riêng.
    public async Task<string> GetAlDeadlineRawAsync(string empcd, string fromDate)
    {
        try
        {
            var q = $"empcd={Uri.EscapeDataString(empcd)}&from_date={Uri.EscapeDataString(fromDate)}";
            var response = await _api.GetAsync_Raw("leave/al-deadline", q);
            if (response != null && response.IsSuccessStatusCode)
                return await response.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối API\"}";
        }
        catch (Exception ex)
        {
            return "{\"success\":false,\"message\":" + JsonConvert.SerializeObject(ex.Message) + "}";
        }
    }

    // Deadline check cho NL (trước giờ vào ca) và DT/VS/KT (trước giờ hết ca) khi FROM_DATE = hôm nay.
    // ── Thời hạn đăng ký nghỉ (HR tự cài, 2026-12-01) ──
    private async Task<string> RawGet(string endpoint, string q)
    {
        try
        {
            var response = await _api.GetAsync_Raw(endpoint, q);
            if (response != null && response.IsSuccessStatusCode) return await response.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối API\"}";
        }
        catch (Exception ex) { return "{\"success\":false,\"message\":" + JsonConvert.SerializeObject(ex.Message) + "}"; }
    }
    public Task<string> GetDateRuleRawAsync(string empcd, string leaveType) =>
        RawGet("leave/date-rule", $"empcd={Uri.EscapeDataString(empcd)}&leave_type={Uri.EscapeDataString(leaveType)}");
    public Task<string> CheckDateRawAsync(string empcd, string leaveType, string fromDate) =>
        RawGet("leave/check-date", $"empcd={Uri.EscapeDataString(empcd)}&leave_type={Uri.EscapeDataString(leaveType)}&from_date={Uri.EscapeDataString(fromDate)}");
    public Task<string> GetTimeRulesRawAsync() => RawGet("leave/time-rules", "");
    public async Task<string> SaveTimeRulesRawAsync(object body)
    {
        try
        {
            var response = await _api.PostAsync("leave/time-rules/save", body);
            if (response != null && response.IsSuccessStatusCode) return await response.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối API\"}";
        }
        catch (Exception ex) { return "{\"success\":false,\"message\":" + JsonConvert.SerializeObject(ex.Message) + "}"; }
    }

    public async Task<string> GetSameDayDeadlineRawAsync(string empcd, string leaveType, string fromDate)
    {
        try
        {
            var q = $"empcd={Uri.EscapeDataString(empcd)}&leave_type={Uri.EscapeDataString(leaveType)}&from_date={Uri.EscapeDataString(fromDate)}";
            var response = await _api.GetAsync_Raw("leave/same-day-deadline", q);
            if (response != null && response.IsSuccessStatusCode)
                return await response.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối API\"}";
        }
        catch (Exception ex)
        {
            return "{\"success\":false,\"message\":" + JsonConvert.SerializeObject(ex.Message) + "}";
        }
    }

    public async Task<LeaveActionResponse> CreateAsync(LeaveCreateRequest request)
    {
        try
        {
            var response = await _api.PostAsync("leave/submit", request);
            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                return JsonConvert.DeserializeObject<LeaveActionResponse>(json)
                       ?? new LeaveActionResponse { success = false, message = "Lỗi parse response" };
            }
            return new LeaveActionResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new LeaveActionResponse { success = false, message = ex.Message }; }
    }

    public async Task<LeaveActionResponse> UpdateAsync(LeaveUpdateRequest request)
    {
        try
        {
            var response = await _api.PutAsync<LeaveActionResponse>("leave/update", request);
            return response ?? new LeaveActionResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new LeaveActionResponse { success = false, message = ex.Message }; }
    }

    public async Task<LeaveActionResponse> DeleteAsync(string requestId, string empcd)
    {
        try
        {
            var q  = $"request_id={Uri.EscapeDataString(requestId)}&empcd={Uri.EscapeDataString(empcd)}";
            var ok = await _api.DeleteAsync("leave/delete", q);
            return ok ? new LeaveActionResponse { success = true,  message = "Đã xoá đơn nghỉ" }
                      : new LeaveActionResponse { success = false, message = "Lỗi xoá đơn" };
        }
        catch (Exception ex) { return new LeaveActionResponse { success = false, message = ex.Message }; }
    }

    public async Task<LeaveActionResponse> ConfirmAsync(string requestId, string empcd)
    {
        try
        {
            var payload  = new { REQUEST_ID = requestId, EMPCD = empcd };
            var response = await _api.PostAsync("leave/confirm", payload);
            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                return JsonConvert.DeserializeObject<LeaveActionResponse>(json)
                       ?? new LeaveActionResponse { success = false, message = "Lỗi parse response" };
            }
            return new LeaveActionResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new LeaveActionResponse { success = false, message = ex.Message }; }
    }

    public async Task<LeaveListPagedResponse> GetApprovalListAsync(
        string approverEmpcd,
        string? status = null, string? search = null,
        string? deptId = null, string? lineId = null, string? workId = null,
        string? dateFrom = null, string? dateTo = null,
        int page = 1, int pageSize = 50, string? leaveType = null)
    {
        try
        {
            var q = new List<string> { $"approver_empcd={Uri.EscapeDataString(approverEmpcd)}" };
            if (!string.IsNullOrEmpty(status))    q.Add($"status={Uri.EscapeDataString(status)}");
            if (!string.IsNullOrEmpty(leaveType)) q.Add($"leave_type={Uri.EscapeDataString(leaveType)}");
            if (!string.IsNullOrEmpty(search))   q.Add($"search={Uri.EscapeDataString(search)}");
            if (!string.IsNullOrEmpty(deptId))   q.Add($"dept_id={Uri.EscapeDataString(deptId)}");
            if (!string.IsNullOrEmpty(lineId))   q.Add($"line_id={Uri.EscapeDataString(lineId)}");
            if (!string.IsNullOrEmpty(workId))   q.Add($"work_id={Uri.EscapeDataString(workId)}");
            if (!string.IsNullOrEmpty(dateFrom)) q.Add($"date_from={Uri.EscapeDataString(dateFrom)}");
            if (!string.IsNullOrEmpty(dateTo))   q.Add($"date_to={Uri.EscapeDataString(dateTo)}");
            q.Add($"page={page}");
            q.Add($"page_size={pageSize}");
            var response = await _api.GetAsync_Raw("leave/approval-list", string.Join("&", q));
            if (response != null && response.IsSuccessStatusCode)
            {
                var json   = await response.Content.ReadAsStringAsync();
                var result = JsonConvert.DeserializeObject<LeaveListPagedResponse>(json);
                if (result != null) return result;
            }
            return new LeaveListPagedResponse { success = false, message = "Lỗi kết nối API", data = new() };
        }
        catch (Exception ex) { return new LeaveListPagedResponse { success = false, message = ex.Message, data = new() }; }
    }

    public async Task<LeaveActionResponse> ApproveAsync(string requestId, string approverEmpcd, string? comment = null)
    {
        try
        {
            var payload  = new { REQUEST_ID = requestId, APPROVER_EMPCD = approverEmpcd, COMMENT = comment };
            var response = await _api.PostAsync("leave/approve", payload);
            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                return JsonConvert.DeserializeObject<LeaveActionResponse>(json)
                       ?? new LeaveActionResponse { success = false, message = "Lỗi parse response" };
            }
            return new LeaveActionResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new LeaveActionResponse { success = false, message = ex.Message }; }
    }

    public async Task<LeaveActionResponse> RejectAsync(string requestId, string approverEmpcd, string? comment = null)
    {
        try
        {
            var payload  = new { REQUEST_ID = requestId, APPROVER_EMPCD = approverEmpcd, COMMENT = comment };
            var response = await _api.PostAsync("leave/reject", payload);
            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                return JsonConvert.DeserializeObject<LeaveActionResponse>(json)
                       ?? new LeaveActionResponse { success = false, message = "Lỗi parse response" };
            }
            return new LeaveActionResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new LeaveActionResponse { success = false, message = ex.Message }; }
    }

    public async Task<LeaveScheduleResponse> GetTeamScheduleAsync(string approverEmpcd, int? month = null, int? year = null)
    {
        try
        {
            var q = new List<string> { $"approver_empcd={Uri.EscapeDataString(approverEmpcd)}" };
            if (month.HasValue) q.Add($"month={month}");
            if (year.HasValue)  q.Add($"year={year}");
            var response = await _api.GetAsync_Raw("leave/team-schedule", string.Join("&", q));
            if (response != null && response.IsSuccessStatusCode)
            {
                var json   = await response.Content.ReadAsStringAsync();
                var result = JsonConvert.DeserializeObject<LeaveScheduleResponse>(json);
                if (result != null) return result;
            }
            return new LeaveScheduleResponse { success = false, message = "Lỗi kết nối API", data = new() };
        }
        catch (Exception ex) { return new LeaveScheduleResponse { success = false, message = ex.Message, data = new() }; }
    }

    public async Task<LeaveActionResponse> AssignAsync(LeaveAssignRequest request)
    {
        try
        {
            var response = await _api.PostAsync("leave/assign", request);
            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                return JsonConvert.DeserializeObject<LeaveActionResponse>(json)
                       ?? new LeaveActionResponse { success = false, message = "Lỗi parse response" };
            }
            return new LeaveActionResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new LeaveActionResponse { success = false, message = ex.Message }; }
    }

    public async Task<LeaveAssignPagedResponse> GetMyAssignmentsAsync(
        string assigner_empcd,
        string? status = null, string? search = null,
        string? dateFrom = null, string? dateTo = null,
        int page = 1, int pageSize = 20)
    {
        try
        {
            var q = new List<string> { $"assigner_empcd={Uri.EscapeDataString(assigner_empcd)}" };
            if (!string.IsNullOrEmpty(status))   q.Add($"status={Uri.EscapeDataString(status)}");
            if (!string.IsNullOrEmpty(search))   q.Add($"search={Uri.EscapeDataString(search)}");
            if (!string.IsNullOrEmpty(dateFrom)) q.Add($"date_from={Uri.EscapeDataString(dateFrom)}");
            if (!string.IsNullOrEmpty(dateTo))   q.Add($"date_to={Uri.EscapeDataString(dateTo)}");
            q.Add($"page={page}");
            q.Add($"page_size={pageSize}");
            var response = await _api.GetAsync_Raw("leave/my-assignments", string.Join("&", q));
            if (response != null && response.IsSuccessStatusCode)
            {
                var json   = await response.Content.ReadAsStringAsync();
                var result = Newtonsoft.Json.JsonConvert.DeserializeObject<LeaveAssignPagedResponse>(json);
                if (result != null) return result;
            }
            return new LeaveAssignPagedResponse { success = false, message = "Lỗi kết nối API", data = new() };
        }
        catch (Exception ex) { return new LeaveAssignPagedResponse { success = false, message = ex.Message, data = new() }; }
    }

    public async Task<LeaveAssignmentLogPagedResponse> GetAssignmentLogAsync(
        string? assignerCd = null, string? search = null,
        string? deptId = null, string? lineId = null, string? workId = null,
        string? status = null, string? dateFrom = null, string? dateTo = null,
        int page = 1, int pageSize = 50)
    {
        try
        {
            var q = new List<string>();
            if (!string.IsNullOrEmpty(assignerCd)) q.Add($"assigner_cd={Uri.EscapeDataString(assignerCd)}");
            if (!string.IsNullOrEmpty(search))     q.Add($"search={Uri.EscapeDataString(search)}");
            if (!string.IsNullOrEmpty(deptId))     q.Add($"dept_id={Uri.EscapeDataString(deptId)}");
            if (!string.IsNullOrEmpty(lineId))     q.Add($"line_id={Uri.EscapeDataString(lineId)}");
            if (!string.IsNullOrEmpty(workId))     q.Add($"work_id={Uri.EscapeDataString(workId)}");
            if (!string.IsNullOrEmpty(status))     q.Add($"status={Uri.EscapeDataString(status)}");
            if (!string.IsNullOrEmpty(dateFrom))   q.Add($"date_from={Uri.EscapeDataString(dateFrom)}");
            if (!string.IsNullOrEmpty(dateTo))     q.Add($"date_to={Uri.EscapeDataString(dateTo)}");
            q.Add($"page={page}");
            q.Add($"page_size={pageSize}");
            var response = await _api.GetAsync_Raw("leave/assignment-log", string.Join("&", q));
            if (response != null && response.IsSuccessStatusCode)
            {
                var json   = await response.Content.ReadAsStringAsync();
                var result = Newtonsoft.Json.JsonConvert.DeserializeObject<LeaveAssignmentLogPagedResponse>(json);
                if (result != null) return result;
            }
            return new LeaveAssignmentLogPagedResponse { success = false, message = "Lỗi kết nối API", data = new() };
        }
        catch (Exception ex) { return new LeaveAssignmentLogPagedResponse { success = false, message = ex.Message, data = new() }; }
    }

    public async Task<LeaveListPagedResponse> GetHRListAsync(
        string? status = null, string? source = null, string? search = null,
        string? deptId = null, string? lineId = null, string? workId = null,
        string? dateFrom = null, string? dateTo = null,
        int page = 1, int pageSize = 50, string? leaveType = null, bool nlStreakOnly = false)
    {
        try
        {
            var q = new List<string>();
            if (!string.IsNullOrEmpty(status))    q.Add($"status={Uri.EscapeDataString(status)}");
            if (!string.IsNullOrEmpty(source))    q.Add($"source={Uri.EscapeDataString(source)}");
            if (!string.IsNullOrEmpty(leaveType)) q.Add($"leave_type={Uri.EscapeDataString(leaveType)}");
            if (!string.IsNullOrEmpty(search))   q.Add($"search={Uri.EscapeDataString(search)}");
            if (!string.IsNullOrEmpty(deptId))   q.Add($"dept_id={Uri.EscapeDataString(deptId)}");
            if (!string.IsNullOrEmpty(lineId))   q.Add($"line_id={Uri.EscapeDataString(lineId)}");
            if (!string.IsNullOrEmpty(workId))   q.Add($"work_id={Uri.EscapeDataString(workId)}");
            if (!string.IsNullOrEmpty(dateFrom)) q.Add($"date_from={Uri.EscapeDataString(dateFrom)}");
            if (!string.IsNullOrEmpty(dateTo))   q.Add($"date_to={Uri.EscapeDataString(dateTo)}");
            if (nlStreakOnly) q.Add("nl_streak_only=true");
            q.Add($"page={page}");
            q.Add($"page_size={pageSize}");
            var response = await _api.GetAsync_Raw("leave/hr-list", string.Join("&", q));
            if (response != null && response.IsSuccessStatusCode)
            {
                var json   = await response.Content.ReadAsStringAsync();
                var result = JsonConvert.DeserializeObject<LeaveListPagedResponse>(json);
                if (result != null) return result;
            }
            return new LeaveListPagedResponse { success = false, message = "Lỗi kết nối API", data = new() };
        }
        catch (Exception ex) { return new LeaveListPagedResponse { success = false, message = ex.Message, data = new() }; }
    }

    public async Task<LeaveListPagedResponse> GetClerkListAsync(
        string  clerkEmpCd,
        string? status   = null, string? source  = null, string? search  = null,
        string? deptId   = null, string? lineId   = null, string? workId  = null,
        string? dateFrom = null, string? dateTo   = null,
        int page = 1, int pageSize = 50, string? leaveType = null)
    {
        try
        {
            var q = new List<string>();
            q.Add($"clerk_empcd={Uri.EscapeDataString(clerkEmpCd)}");
            if (!string.IsNullOrEmpty(status))    q.Add($"status={Uri.EscapeDataString(status)}");
            if (!string.IsNullOrEmpty(source))    q.Add($"source={Uri.EscapeDataString(source)}");
            if (!string.IsNullOrEmpty(leaveType)) q.Add($"leave_type={Uri.EscapeDataString(leaveType)}");
            if (!string.IsNullOrEmpty(search))   q.Add($"search={Uri.EscapeDataString(search)}");
            if (!string.IsNullOrEmpty(deptId))   q.Add($"dept_id={Uri.EscapeDataString(deptId)}");
            if (!string.IsNullOrEmpty(lineId))   q.Add($"line_id={Uri.EscapeDataString(lineId)}");
            if (!string.IsNullOrEmpty(workId))   q.Add($"work_id={Uri.EscapeDataString(workId)}");
            if (!string.IsNullOrEmpty(dateFrom)) q.Add($"date_from={Uri.EscapeDataString(dateFrom)}");
            if (!string.IsNullOrEmpty(dateTo))   q.Add($"date_to={Uri.EscapeDataString(dateTo)}");
            q.Add($"page={page}");
            q.Add($"page_size={pageSize}");
            var response = await _api.GetAsync_Raw("leave/clerk", string.Join("&", q));
            if (response != null && response.IsSuccessStatusCode)
            {
                var json   = await response.Content.ReadAsStringAsync();
                var result = JsonConvert.DeserializeObject<LeaveListPagedResponse>(json);
                if (result != null) return result;
            }
            return new LeaveListPagedResponse { success = false, message = "Lỗi kết nối API", data = new() };
        }
        catch (Exception ex) { return new LeaveListPagedResponse { success = false, message = ex.Message, data = new() }; }
    }

    // Sắp lịch nghỉ: NV trong phạm vi phân trang bằng SQL (HR_api LeaveController.GetAssignEmps) — trả nguyên JSON
    public async Task<string> GetAssignEmpsRawAsync(string approverEmpcd, string? search, string? dept, string? line,
        string? work, int page, int pageSize, bool all)
    {
        var q = new List<string> { $"approver_empcd={Uri.EscapeDataString(approverEmpcd)}", $"page={page}", $"page_size={pageSize}" };
        if (!string.IsNullOrWhiteSpace(search)) q.Add($"search={Uri.EscapeDataString(search)}");
        if (!string.IsNullOrWhiteSpace(dept))   q.Add($"dept={Uri.EscapeDataString(dept)}");
        if (!string.IsNullOrWhiteSpace(line))   q.Add($"line={Uri.EscapeDataString(line)}");
        if (!string.IsNullOrWhiteSpace(work))   q.Add($"work={Uri.EscapeDataString(work)}");
        if (all) q.Add("all=1");
        var res = await _api.GetAsync_Raw("leave/assign-emps", string.Join("&", q));
        return res?.IsSuccessStatusCode == true ? await res.Content.ReadAsStringAsync() : "{\"success\":false,\"message\":\"Lỗi kết nối\"}";
    }

    public async Task<string> GetAssignEmpFiltersRawAsync(string approverEmpcd)
    {
        var res = await _api.GetAsync_Raw("leave/assign-emp-filters", $"approver_empcd={Uri.EscapeDataString(approverEmpcd)}");
        return res?.IsSuccessStatusCode == true ? await res.Content.ReadAsStringAsync() : "{\"success\":false,\"data\":[]}";
    }

    public async Task<object?> GetAnnualLeaveBalanceAsync(string approverEmpcd)
    {
        try
        {
            var response = await _api.GetAsync_Raw("leave/annual-balance",
                $"approver_empcd={Uri.EscapeDataString(approverEmpcd)}");
            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                return Newtonsoft.Json.JsonConvert.DeserializeObject(json);
            }
            return new { success = false, message = "Lỗi kết nối API" };
        }
        catch (Exception ex) { return new { success = false, message = ex.Message }; }
    }

    public async Task<object?> GetMyBalanceAsync(string empcd)
    {
        try
        {
            var response = await _api.GetAsync_Raw("leave/my-balance",
                $"empcd={Uri.EscapeDataString(empcd)}");
            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                return Newtonsoft.Json.JsonConvert.DeserializeObject(json);
            }
            return new { success = false, message = "Lỗi kết nối API" };
        }
        catch (Exception ex) { return new { success = false, message = ex.Message }; }
    }

    public async Task<AdminEmpListResponse> GetAdminEmpListAsync(
        string? search = null, string? deptId = null, string? lineId = null, string? workId = null)
    {
        try
        {
            var q = new List<string>();
            if (!string.IsNullOrEmpty(search))  q.Add($"search={Uri.EscapeDataString(search)}");
            if (!string.IsNullOrEmpty(deptId))  q.Add($"dept_id={Uri.EscapeDataString(deptId)}");
            if (!string.IsNullOrEmpty(lineId))  q.Add($"line_id={Uri.EscapeDataString(lineId)}");
            if (!string.IsNullOrEmpty(workId))  q.Add($"work_id={Uri.EscapeDataString(workId)}");
            var response = await _api.GetAsync_Raw("leave/admin-emp-list", string.Join("&", q));
            if (response != null && response.IsSuccessStatusCode)
            {
                var json   = await response.Content.ReadAsStringAsync();
                var result = JsonConvert.DeserializeObject<AdminEmpListResponse>(json);
                if (result != null) return result;
            }
            return new AdminEmpListResponse { success = false, message = "Lỗi kết nối API", data = new() };
        }
        catch (Exception ex) { return new AdminEmpListResponse { success = false, message = ex.Message, data = new() }; }
    }

    public async Task<AdminAssignResponse> AdminAssignAsync(LeaveAssignRequest request)
    {
        try
        {
            var response = await _api.PostAsync("leave/admin-assign", request);
            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                return JsonConvert.DeserializeObject<AdminAssignResponse>(json)
                       ?? new AdminAssignResponse { success = false, message = "Lỗi parse response" };
            }
            return new AdminAssignResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new AdminAssignResponse { success = false, message = ex.Message }; }
    }

    public async Task<AdminConfirmedLeavePagedResponse> GetAdminConfirmedLeavesAsync(
        string? deptId = null, string? lineId = null, string? workId = null,
        string? dateFrom = null, string? dateTo = null, string? status = null,
        string? search = null,
        int page = 1, int pageSize = 50)
    {
        try
        {
            var q = new List<string>();
            if (!string.IsNullOrEmpty(deptId))   q.Add($"dept_id={Uri.EscapeDataString(deptId)}");
            if (!string.IsNullOrEmpty(lineId))   q.Add($"line_id={Uri.EscapeDataString(lineId)}");
            if (!string.IsNullOrEmpty(workId))   q.Add($"work_id={Uri.EscapeDataString(workId)}");
            if (!string.IsNullOrEmpty(dateFrom)) q.Add($"date_from={Uri.EscapeDataString(dateFrom)}");
            if (!string.IsNullOrEmpty(dateTo))   q.Add($"date_to={Uri.EscapeDataString(dateTo)}");
            if (!string.IsNullOrEmpty(status))   q.Add($"status={Uri.EscapeDataString(status)}");
            if (!string.IsNullOrEmpty(search))   q.Add($"search={Uri.EscapeDataString(search)}");
            q.Add($"page={page}"); q.Add($"page_size={pageSize}");
            var res = await _api.GetAsync_Raw("leave/admin-confirmed-leaves", string.Join("&", q));
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<AdminConfirmedLeavePagedResponse>(await res.Content.ReadAsStringAsync())
                       ?? new AdminConfirmedLeavePagedResponse { success = false };
            return new AdminConfirmedLeavePagedResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new AdminConfirmedLeavePagedResponse { success = false, message = ex.Message }; }
    }

    public async Task<AdminBulkDeleteResponse> AdminDeleteLeavesAsync(AdminBulkDeleteRequest request)
    {
        try
        {
            var res = await _api.PostAsync("leave/admin-delete-leaves", request);
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<AdminBulkDeleteResponse>(await res.Content.ReadAsStringAsync())
                       ?? new AdminBulkDeleteResponse { success = false };
            return new AdminBulkDeleteResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new AdminBulkDeleteResponse { success = false, message = ex.Message }; }
    }

    // HR mở ký lại đơn chờ duyệt đã quá hạn (dùng chung model bulk; total_deleted = số đơn đã mở)
    public async Task<string> AdminReapproveRawAsync(string path, AdminBulkDeleteRequest request)
    {
        try
        {
            var res = await _api.PostAsync(path, request);
            return res?.IsSuccessStatusCode == true ? await res.Content.ReadAsStringAsync()
                 : "{\"success\":false,\"message\":\"Lỗi kết nối server\"}";
        }
        catch (Exception ex) { return JsonConvert.SerializeObject(new { success = false, message = ex.Message }); }
    }

    public async Task<LeaveActionResponse> MarkDocSubmittedAsync(string requestId, string actorEmpcd)
    {
        try
        {
            var payload  = new { REQUEST_ID = requestId, ACTOR_EMPCD = actorEmpcd };
            var response = await _api.PostAsync("leave/doc-submitted", payload);
            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                return JsonConvert.DeserializeObject<LeaveActionResponse>(json)
                       ?? new LeaveActionResponse { success = false, message = "Lỗi parse response" };
            }
            return new LeaveActionResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new LeaveActionResponse { success = false, message = ex.Message }; }
    }

    public async Task<LeaveActionResponse> RequestDocResubmitAsync(string requestId, string actorEmpcd, string? remark)
    {
        try
        {
            var payload  = new { REQUEST_ID = requestId, ACTOR_EMPCD = actorEmpcd, REMARK = remark };
            var response = await _api.PostAsync("leave/doc-resubmit-request", payload);
            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                return JsonConvert.DeserializeObject<LeaveActionResponse>(json)
                       ?? new LeaveActionResponse { success = false, message = "Lỗi parse response" };
            }
            return new LeaveActionResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new LeaveActionResponse { success = false, message = ex.Message }; }
    }

    public async Task<string> GetDocDayListRawAsync(string requestId)
    {
        try
        {
            var response = await _api.GetAsync_Raw("leave/doc-day-list", $"requestId={Uri.EscapeDataString(requestId)}");
            if (response != null && response.IsSuccessStatusCode)
                return await response.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối API\"}";
        }
        catch (Exception ex)
        {
            return "{\"success\":false,\"message\":" + JsonConvert.SerializeObject(ex.Message) + "}";
        }
    }

    public async Task<string> ConfirmDocDaysRawAsync(object payload)
    {
        try
        {
            var response = await _api.PostAsync("leave/doc-confirm-days", payload);
            if (response != null && response.IsSuccessStatusCode)
                return await response.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối API\"}";
        }
        catch (Exception ex)
        {
            return "{\"success\":false,\"message\":" + JsonConvert.SerializeObject(ex.Message) + "}";
        }
    }

    // Trang sửa Absent Code ERP trực tiếp (thay cho gõ tay trong đơn nghỉ MySamho, HR đổi ý 2026-09-10).
    public async Task<string> GetErpAbsentListRawAsync(
        string dateFrom, string dateTo, string? empcd, string? deptcd, string? linecd, string? workcd,
        string? leavecd, string? msStatus, string? msLeaveType, string? docStatus, string? remark,
        int page, int pageSize)
    {
        try
        {
            var q = new List<string> {
                $"date_from={Uri.EscapeDataString(dateFrom)}",
                $"date_to={Uri.EscapeDataString(dateTo)}",
                $"page={page}", $"page_size={pageSize}"
            };
            if (!string.IsNullOrEmpty(empcd))      q.Add($"empcd={Uri.EscapeDataString(empcd)}");
            if (!string.IsNullOrEmpty(deptcd))     q.Add($"deptcd={Uri.EscapeDataString(deptcd)}");
            if (!string.IsNullOrEmpty(linecd))     q.Add($"linecd={Uri.EscapeDataString(linecd)}");
            if (!string.IsNullOrEmpty(workcd))     q.Add($"workcd={Uri.EscapeDataString(workcd)}");
            if (!string.IsNullOrEmpty(leavecd))    q.Add($"leavecd={Uri.EscapeDataString(leavecd)}");
            if (!string.IsNullOrEmpty(msStatus))   q.Add($"ms_status={Uri.EscapeDataString(msStatus)}");
            if (!string.IsNullOrEmpty(msLeaveType)) q.Add($"ms_leave_type={Uri.EscapeDataString(msLeaveType)}");
            if (!string.IsNullOrEmpty(docStatus))  q.Add($"doc_status={Uri.EscapeDataString(docStatus)}");
            if (!string.IsNullOrEmpty(remark))     q.Add($"remark={Uri.EscapeDataString(remark)}");
            var response = await _api.GetAsync_Raw("leave/erp-absent-list", string.Join("&", q));
            if (response != null && response.IsSuccessStatusCode)
                return await response.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối API\"}";
        }
        catch (Exception ex)
        {
            return "{\"success\":false,\"message\":" + JsonConvert.SerializeObject(ex.Message) + "}";
        }
    }

    public async Task<string> GetAbsentCodeListRawAsync()
    {
        try
        {
            var response = await _api.GetAsync_Raw("leave/absent-code-list", "");
            if (response != null && response.IsSuccessStatusCode)
                return await response.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối API\"}";
        }
        catch (Exception ex)
        {
            return "{\"success\":false,\"message\":" + JsonConvert.SerializeObject(ex.Message) + "}";
        }
    }

    public async Task<string> ErpAbsentUpdateRawAsync(object payload)
    {
        try
        {
            var response = await _api.PostAsync("leave/erp-absent-update", payload);
            if (response != null && response.IsSuccessStatusCode)
                return await response.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối API\"}";
        }
        catch (Exception ex)
        {
            return "{\"success\":false,\"message\":" + JsonConvert.SerializeObject(ex.Message) + "}";
        }
    }

    // Phát hiện đơn Đã duyệt/Sắp lịch trên MySamho nhưng chưa có dòng ERP (EFM410) tương ứng — bug
    // thật phát hiện 2026-11-02 (SP_015_NEW lúc Approve chạy xong không lỗi nhưng không ghi được).
    public async Task<string> GetErpMissingListRawAsync(string dateFrom, string dateTo, string? empcd)
    {
        try
        {
            var q = new List<string> { $"date_from={Uri.EscapeDataString(dateFrom)}", $"date_to={Uri.EscapeDataString(dateTo)}" };
            if (!string.IsNullOrEmpty(empcd)) q.Add($"empcd={Uri.EscapeDataString(empcd)}");
            var response = await _api.GetAsync_Raw("leave/erp-missing-list", string.Join("&", q));
            if (response != null && response.IsSuccessStatusCode)
                return await response.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối API\"}";
        }
        catch (Exception ex)
        {
            return "{\"success\":false,\"message\":" + JsonConvert.SerializeObject(ex.Message) + "}";
        }
    }

    public async Task<string> InsertErpMissingRawAsync(object payload)
    {
        try
        {
            var response = await _api.PostAsync("leave/erp-missing-insert", payload);
            if (response != null && response.IsSuccessStatusCode)
                return await response.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối API\"}";
        }
        catch (Exception ex)
        {
            return "{\"success\":false,\"message\":" + JsonConvert.SerializeObject(ex.Message) + "}";
        }
    }

    public async Task<bool> CheckSundayAllowedAsync(string empCd)
    {
        try
        {
            var r = await _api.GetAsync<SundayAllowedResp>($"leave/sunday-allowed?empCd={Uri.EscapeDataString(empCd)}");
            return r?.allowed == true;
        }
        catch { return false; }
    }

    public async Task<SundayListResponse> GetSundayListAsync(string? deptCd, string? lineCd, string? workCd, string? search)
    {
        try
        {
            var q = new List<string>();
            if (!string.IsNullOrEmpty(deptCd)) q.Add($"deptCd={Uri.EscapeDataString(deptCd)}");
            if (!string.IsNullOrEmpty(lineCd)) q.Add($"lineCd={Uri.EscapeDataString(lineCd)}");
            if (!string.IsNullOrEmpty(workCd)) q.Add($"workCd={Uri.EscapeDataString(workCd)}");
            if (!string.IsNullOrEmpty(search)) q.Add($"search={Uri.EscapeDataString(search)}");
            var res = await _api.GetAsync_Raw("leave/sunday-list", string.Join("&", q));
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<SundayListResponse>(await res.Content.ReadAsStringAsync())
                       ?? new SundayListResponse { success = false };
            return new SundayListResponse { success = false };
        }
        catch { return new SundayListResponse { success = false }; }
    }

    public async Task<SundayActionResponse> SundayAddAsync(string empCd, string loginUser)
    {
        try
        {
            var res = await _api.PostAsync("leave/sunday-add", new { EmpCd = empCd, LoginUser = loginUser });
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<SundayActionResponse>(await res.Content.ReadAsStringAsync())
                       ?? new SundayActionResponse { success = false };
            return new SundayActionResponse { success = false, message = "Lỗi kết nối" };
        }
        catch (Exception ex) { return new SundayActionResponse { success = false, message = ex.Message }; }
    }

    public async Task<SundayActionResponse> SundayRemoveAsync(string empCd, string loginUser)
    {
        try
        {
            var res = await _api.PostAsync("leave/sunday-remove", new { EmpCd = empCd, LoginUser = loginUser });
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<SundayActionResponse>(await res.Content.ReadAsStringAsync())
                       ?? new SundayActionResponse { success = false };
            return new SundayActionResponse { success = false, message = "Lỗi kết nối" };
        }
        catch (Exception ex) { return new SundayActionResponse { success = false, message = ex.Message }; }
    }

    public async Task<SundayActionResponse> SundayBulkRemoveAsync(List<string> empCds, string loginUser)
    {
        try
        {
            var res = await _api.PostAsync("leave/sunday-bulk-remove", new { EmpCds = empCds, LoginUser = loginUser });
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<SundayActionResponse>(await res.Content.ReadAsStringAsync())
                       ?? new SundayActionResponse { success = false };
            return new SundayActionResponse { success = false, message = "Lỗi kết nối" };
        }
        catch (Exception ex) { return new SundayActionResponse { success = false, message = ex.Message }; }
    }

    public async Task<SundayImportResponse> SundayImportAsync(List<string> empCds, string loginUser)
    {
        try
        {
            var res = await _api.PostAsync("leave/sunday-import", new { Items = empCds, LoginUser = loginUser });
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<SundayImportResponse>(await res.Content.ReadAsStringAsync())
                       ?? new SundayImportResponse { success = false };
            return new SundayImportResponse { success = false, message = "Lỗi kết nối" };
        }
        catch (Exception ex) { return new SundayImportResponse { success = false, message = ex.Message }; }
    }

    private class SundayAllowedResp { public bool allowed { get; set; } }
}
