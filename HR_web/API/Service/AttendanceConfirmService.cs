using HR_web.Models.AttendanceConfirm;
using Newtonsoft.Json;

namespace HR_web.API.Service;

public class AttendanceConfirmService
{
    private readonly ApiService _api;

    public AttendanceConfirmService(ApiService api)
    {
        _api = api;
    }

    public async Task<AttendanceMissingListResponse> GetMissingListAsync(
        string callerEmpcd, string? deptId = null, string? lineId = null, string? workId = null,
        string? search = null, string? status = null, string? missingType = null, string? fromDate = null, string? toDate = null,
        int page = 1, int pageSize = 50, string? view = null)
    {
        try
        {
            var query = $"caller_empcd={callerEmpcd}&page={page}&page_size={pageSize}";
            if (!string.IsNullOrEmpty(deptId))     query += $"&dept_id={deptId}";
            if (!string.IsNullOrEmpty(lineId))     query += $"&line_id={lineId}";
            if (!string.IsNullOrEmpty(workId))     query += $"&work_id={workId}";
            if (!string.IsNullOrEmpty(search))     query += $"&search={Uri.EscapeDataString(search)}";
            if (!string.IsNullOrEmpty(status))     query += $"&status={status}";
            if (!string.IsNullOrEmpty(missingType))query += $"&missing_type={missingType}";
            if (!string.IsNullOrEmpty(fromDate))   query += $"&from_date={fromDate}";
            if (!string.IsNullOrEmpty(toDate))     query += $"&to_date={toDate}";
            if (!string.IsNullOrEmpty(view))       query += $"&view={view}";

            var result = await _api.GetAsync<AttendanceMissingListResponse>("attendanceconfirm/missing-list", query);
            return result ?? new AttendanceMissingListResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new AttendanceMissingListResponse { success = false, message = ex.Message }; }
    }

    public async Task<OtSuppPendingListResponse> GetSuppPendingOtAsync(
        string callerEmpcd, string? deptId = null, string? lineId = null, string? workId = null, string? search = null,
        string? fromDate = null, string? toDate = null, string? view = null)
    {
        try
        {
            var query = $"caller_empcd={callerEmpcd}";
            if (!string.IsNullOrEmpty(view))   query += $"&view={view}";
            if (!string.IsNullOrEmpty(deptId)) query += $"&dept_id={deptId}";
            if (!string.IsNullOrEmpty(lineId)) query += $"&line_id={lineId}";
            if (!string.IsNullOrEmpty(workId)) query += $"&work_id={workId}";
            if (!string.IsNullOrEmpty(search)) query += $"&search={Uri.EscapeDataString(search)}";
            if (!string.IsNullOrEmpty(fromDate)) query += $"&date_from={fromDate}";
            if (!string.IsNullOrEmpty(toDate))   query += $"&date_to={toDate}";

            var result = await _api.GetAsync<OtSuppPendingListResponse>("attendanceconfirm/supp-pending-ot", query);
            return result ?? new OtSuppPendingListResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new OtSuppPendingListResponse { success = false, message = ex.Message }; }
    }

    public async Task<SimpleApiResponse> RemindSuppOtAsync(RemindSuppOtRequest req)
    {
        try
        {
            var response = await _api.PostAsync("attendanceconfirm/remind-supp-ot", req);
            if (response != null)
            {
                var json = await response.Content.ReadAsStringAsync();
                return JsonConvert.DeserializeObject<SimpleApiResponse>(json) ?? new SimpleApiResponse { success = false, message = "Lỗi parse response" };
            }
            return new SimpleApiResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new SimpleApiResponse { success = false, message = ex.Message }; }
    }

    public async Task<MyPendingResponse> GetMyPendingAsync(string empcd)
    {
        try
        {
            var result = await _api.GetAsync<MyPendingResponse>("attendanceconfirm/my-pending", $"empcd={empcd}");
            return result ?? new MyPendingResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new MyPendingResponse { success = false, message = ex.Message }; }
    }

    public async Task<MyDayResponse> GetMyDayAsync(string empcd, string workDate)
    {
        try
        {
            var result = await _api.GetAsync<MyDayResponse>("attendanceconfirm/my-day", $"empcd={empcd}&work_date={workDate}");
            return result ?? new MyDayResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new MyDayResponse { success = false, message = ex.Message }; }
    }

    public async Task<AttConfirmLogResponse> GetLogAsync(string empcd, string workDate, string? callerEmpcd = null)
    {
        try
        {
            if (string.IsNullOrEmpty(empcd) || string.IsNullOrEmpty(workDate))
                return new AttConfirmLogResponse { success = false, message = "Thiếu empcd hoặc work_date" };

            var q = $"empcd={Uri.EscapeDataString(empcd)}&work_date={Uri.EscapeDataString(workDate)}";
            if (!string.IsNullOrEmpty(callerEmpcd)) q += $"&caller_empcd={Uri.EscapeDataString(callerEmpcd)}";
            var result = await _api.GetAsync<AttConfirmLogResponse>("attendanceconfirm/log", q);
            return result ?? new AttConfirmLogResponse { success = false, message = "Lỗi kết nối API" };
        }
        catch (Exception ex)
        {
            return new AttConfirmLogResponse { success = false, message = ex.Message };
        }
    }

    public async Task<SimpleApiResponse> SubmitWorkerAsync(WorkerSubmitRequest req)
    {
        try
        {
            var response = await _api.PostAsync("attendanceconfirm/submit-worker", req);
            if (response != null)
            {
                var json = await response.Content.ReadAsStringAsync();
                return JsonConvert.DeserializeObject<SimpleApiResponse>(json) ?? new SimpleApiResponse { success = false, message = "Lỗi parse response" };
            }
            return new SimpleApiResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new SimpleApiResponse { success = false, message = ex.Message }; }
    }

    public async Task<SimpleApiResponse> ManagerConfirmAsync(ManagerConfirmRequest req)
    {
        try
        {
            var response = await _api.PostAsync("attendanceconfirm/manager-confirm", req);
            if (response != null)
            {
                var json = await response.Content.ReadAsStringAsync();
                return JsonConvert.DeserializeObject<SimpleApiResponse>(json) ?? new SimpleApiResponse { success = false, message = "Lỗi parse response" };
            }
            return new SimpleApiResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new SimpleApiResponse { success = false, message = ex.Message }; }
    }

    public async Task<SimpleApiResponse> HrRequestRedoAsync(HrRequestRedoRequest req)
    {
        try
        {
            var response = await _api.PostAsync("attendanceconfirm/hr-request-redo", req);
            if (response != null)
            {
                var json = await response.Content.ReadAsStringAsync();
                return JsonConvert.DeserializeObject<SimpleApiResponse>(json) ?? new SimpleApiResponse { success = false, message = "Lỗi parse response" };
            }
            return new SimpleApiResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new SimpleApiResponse { success = false, message = ex.Message }; }
    }

    public async Task<AttendanceConfirmResponse> RequestConfirmAsync(RequestConfirmBulkRequest req)
    {
        try
        {
            var response = await _api.PostAsync("attendanceconfirm/request-confirm", req);
            if (response != null)
            {
                var json = await response.Content.ReadAsStringAsync();
                return JsonConvert.DeserializeObject<AttendanceConfirmResponse>(json) ?? new AttendanceConfirmResponse { success = false, message = "Lỗi parse response" };
            }
            return new AttendanceConfirmResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new AttendanceConfirmResponse { success = false, message = ex.Message }; }
    }
}
