using HR_web.Models.Training;

namespace HR_web.API.Service;

// Wrapper cho các endpoint apiHR/Training/team/* — team schedule view (§14.5).
public class TrainingService
{
    private readonly ApiService _api;

    public TrainingService(ApiService api) { _api = api; }

    public async Task<List<TeamScheduleItem>> GetTeamScheduleAsync(
        string empcd, DateTime? from, DateTime? to, string? status)
    {
        try
        {
            var q = $"empcd={empcd}";
            if (from.HasValue)                     q += $"&from={from.Value:yyyy-MM-dd}";
            if (to.HasValue)                       q += $"&to={to.Value:yyyy-MM-dd}";
            if (!string.IsNullOrWhiteSpace(status)) q += $"&status={status}";
            var res = await _api.GetAsync<TeamScheduleResponse>("Training/team/schedule", q);
            return res?.data ?? new();
        }
        catch (Exception ex) { Console.WriteLine($"[TrainingService] GetTeamSchedule error: {ex.Message}"); return new(); }
    }

    public async Task<List<TeamScheduleItem>> GetTodayAsync(string empcd)
    {
        try
        {
            var res = await _api.GetAsync<TeamScheduleResponse>("Training/team/today", $"empcd={empcd}");
            return res?.data ?? new();
        }
        catch (Exception ex) { Console.WriteLine($"[TrainingService] GetToday error: {ex.Message}"); return new(); }
    }

    // ═══════════════════════════════════════════════════════════════
    //  §14 REPORTS
    // ═══════════════════════════════════════════════════════════════

    public async Task<List<ClassListItem>> GetClassListAsync(string? status = null, string? search = null, int? courseId = null)
    {
        try
        {
            var q = "";
            if (!string.IsNullOrWhiteSpace(status)) q += $"status={status}&";
            if (!string.IsNullOrWhiteSpace(search)) q += $"search={Uri.EscapeDataString(search)}&";
            if (courseId.HasValue)                 q += $"courseId={courseId.Value}&";
            var res = await _api.GetAsync<ClassListResponse>("TrainingAdmin/class/list", q);
            return res?.data ?? new();
        }
        catch (Exception ex) { Console.WriteLine($"[TrainingService] GetClassList error: {ex.Message}"); return new(); }
    }

    public async Task<ReportClassModel?> GetClassReportAsync(int classId)
    {
        try
        {
            var res = await _api.GetAsync<ReportClassResponse>($"TrainingAdmin/report/class/{classId}", "");
            return res?.data;
        }
        catch (Exception ex) { Console.WriteLine($"[TrainingService] GetClassReport error: {ex.Message}"); return null; }
    }

    public async Task<List<FailedStudentModel>?> GetFailedStudentsAsync(int classId)
    {
        try
        {
            var res = await _api.GetAsync<FailedStudentsResponse>($"TrainingAdmin/class/{classId}/failed-students", "");
            return res?.data;
        }
        catch (Exception ex) { Console.WriteLine($"[TrainingService] GetFailedStudents error: {ex.Message}"); return null; }
    }

    public async Task<ReportCourseModel?> GetCourseReportAsync(int courseId)
    {
        try
        {
            var res = await _api.GetAsync<ReportCourseResponse>($"TrainingAdmin/report/course/{courseId}", "");
            return res?.data;
        }
        catch (Exception ex) { Console.WriteLine($"[TrainingService] GetCourseReport error: {ex.Message}"); return null; }
    }

    public async Task<ReportAttendanceMatrix?> GetAttendanceMatrixAsync(int classId)
    {
        try
        {
            var res = await _api.GetAsync<AttendanceResponse>($"TrainingAdmin/report/attendance/{classId}", "");
            return res?.data;
        }
        catch (Exception ex) { Console.WriteLine($"[TrainingService] GetAttendance error: {ex.Message}"); return null; }
    }

    public async Task<ReportTestModel?> GetTestReportAsync(int testId)
    {
        try
        {
            var res = await _api.GetAsync<ReportTestResponse>($"TrainingAdmin/report/test/{testId}", "");
            return res?.data;
        }
        catch (Exception ex) { Console.WriteLine($"[TrainingService] GetTestReport error: {ex.Message}"); return null; }
    }

    public async Task<ReviewReportModel?> GetSatisfactionReportAsync(int classId)
    {
        try
        {
            var res = await _api.GetAsync<ReviewReportResponse>("TrainingAdmin/review/report", $"classId={classId}");
            return res?.data;
        }
        catch (Exception ex) { Console.WriteLine($"[TrainingService] GetSatisfaction error: {ex.Message}"); return null; }
    }

    public async Task<TestDetailData?> GetTestDetailAsync(int testId)
    {
        try
        {
            var res = await _api.GetAsync<TestDetailResponse>("TrainingAdmin/test/detail", $"id={testId}");
            return res?.success == true ? res.data : null;
        }
        catch (Exception ex) { Console.WriteLine($"[TrainingService] GetTestDetail error: {ex.Message}"); return null; }
    }

    public async Task<List<CourseTestItem>?> GetCourseTestsAsync(int classId, string empcd)
    {
        try
        {
            var res = await _api.GetAsync<CourseTestsResponse>("TrainingTeach/course-tests", $"classId={classId}&empcd={Uri.EscapeDataString(empcd)}");
            return res?.data;
        }
        catch (Exception ex) { Console.WriteLine($"[TrainingService] GetCourseTests error: {ex.Message}"); return null; }
    }

    public async Task<bool> IsActiveTeacherAsync(string empcd)
    {
        try
        {
            var res = await _api.GetAsync<HasScopeResponse>("Training/is-active-teacher", $"empcd={empcd}");
            return res?.success == true && res.data;
        }
        catch (Exception ex) { Console.WriteLine($"[TrainingService] IsActiveTeacher error: {ex.Message}"); return false; }
    }

    public async Task<bool> CheckClassAccessAsync(int classId, string empcd)
    {
        try
        {
            var res = await _api.GetAsync<HasScopeResponse>($"TrainingTeach/class/{classId}/check-access", $"empcd={empcd}");
            return res?.success == true && res.data;
        }
        catch { return false; }
    }

    public async Task<bool> CheckSessionAccessAsync(int sessionId, string empcd)
    {
        try
        {
            var res = await _api.GetAsync<HasScopeResponse>($"TrainingTeach/session/{sessionId}/check-access", $"empcd={empcd}");
            return res?.success == true && res.data;
        }
        catch { return false; }
    }

    public async Task<bool> CheckTestAccessAsync(int testId, string empcd)
    {
        try
        {
            var res = await _api.GetAsync<HasScopeResponse>($"TrainingTeach/test/{testId}/check-access", $"empcd={empcd}");
            return res?.success == true && res.data;
        }
        catch { return false; }
    }

    // T = object/JObject (các proxy trả thẳng cho JS): API báo lỗi (403 không có quyền, 500...) thì trả lại
    // NGUYÊN thông báo của API + status/denied, KHÔNG trả null — trước 23/12/2026 JS đọc null.success bị lỗi,
    // trang Đào tạo đứng ở "Đang tải…" hoặc để trống mà không báo gì.
    public async Task<T?> GetFromApiAsync<T>(string endpoint, string q = "")
    {
        if (typeof(T) != typeof(object) && typeof(T) != typeof(Newtonsoft.Json.Linq.JObject))
            return await _api.GetAsync<T>(endpoint, q);

        var resp = await _api.GetAsync_Raw(endpoint, q);
        string? body = null;
        try { if (resp != null) body = await resp.Content.ReadAsStringAsync(); } catch { }
        Newtonsoft.Json.Linq.JObject? obj = null;
        try { if (!string.IsNullOrWhiteSpace(body)) obj = Newtonsoft.Json.Linq.JToken.Parse(body) as Newtonsoft.Json.Linq.JObject; } catch { }

        if (resp != null && resp.IsSuccessStatusCode)
            return obj == null ? default : (T)(object)obj;

        int code = resp == null ? 0 : (int)resp.StatusCode;
        obj ??= new Newtonsoft.Json.Linq.JObject();
        obj["success"] = false;
        obj["status"]  = code;
        if (code == 401 || code == 403) obj["denied"] = true;
        if (string.IsNullOrWhiteSpace(obj.Value<string>("message")))
            obj["message"] = code == 403 ? "Bạn không có quyền xem nội dung này."
                           : code == 0   ? "Không kết nối được máy chủ, vui lòng thử lại."
                           : $"Máy chủ đang lỗi (mã {code}), vui lòng thử lại sau.";
        return (T)(object)obj;
    }

    public async Task<HttpResponseMessage?> PostToApiAsync(string endpoint, object data)
    {
        return await _api.PostAsync(endpoint, data);
    }
}
