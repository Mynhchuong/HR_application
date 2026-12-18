using HR_api.Helpers;
using HR_api.Models.Training;
using HR_api.Services;
using HR_api.Data;
using Oracle.ManagedDataAccess.Client;
using Microsoft.AspNetCore.Mvc;

namespace HR_api.Controllers;

// Teacher-specific endpoints.
[ApiController]
[Route("apiHR/[controller]")]
public class TrainingTeachController : ControllerBase
{
    private readonly TrainingSessionService _session;
    private readonly TrainingMaterialService _material;
    private readonly TrainingQAService _qa;
    private readonly TrainingClassService _class;
    private readonly TrainingTestService _test;
    private readonly TrainingAttemptService _attempt;
    private readonly TrainingAuthHelper _auth;
    private readonly OracleService _db;
    private readonly TrainingReportService _report;

    public TrainingTeachController(
        TrainingSessionService session,
        TrainingMaterialService material,
        TrainingQAService qa,
        TrainingClassService cls,
        TrainingTestService test,
        TrainingAttemptService attempt,
        TrainingAuthHelper auth,
        OracleService db,
        TrainingReportService report)
    {
        _session  = session;
        _material = material;
        _qa       = qa;
        _class    = cls;
        _test     = test;
        _attempt  = attempt;
        _auth     = auth;
        _db       = db;
        _report   = report;
    }

    // GET /apiHR/TrainingTeach/my-classes?empcd=
    [HttpGet("my-classes")]
    public async Task<IActionResult> MyClasses([FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });
        // List Class có EMPCD trong HR_TRAINING_CLASS_TEACHER — reuse _class.ListAsync filter theo teacher.
        var all = await _class.ListAsync(null, null, null);
        var teach = await _class.GetTeachersForEmpAsync(empcd);   // helper (thêm dưới đây)
        var classIds = teach.Select(t => t.CLASS_ID).ToHashSet();
        // Bỏ lớp NHÁP: IsTeacherAsync chặn lớp DRAFT nên GV bấm vào là 403 (rà soát 09/12/2026, R16) — HR chưa mở lớp thì GV chưa cần thấy
        var mine = all.Where(c => classIds.Contains(c.ID) && c.STATUS != "CANCELLED" && c.STATUS != "DRAFT").ToList();
        return Ok(new { success = true, data = mine });
    }

    // GET /apiHR/TrainingTeach/session/{id}/attendance?empcd= — teacher view
    [HttpGet("session/{id}/attendance")]
    public async Task<IActionResult> SessionAttendance(int id, [FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });

        if (!await _auth.IsTeacherOfSessionAsync(empcd, id) && !await HrCanAsync(empcd, "SESSION", id))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền truy cập buổi học này" });
        }

        var v = await _session.GetAttendanceViewAsync(id);
        if (v.SESSION == null) return Ok(new { success = false, message = "Không tìm thấy session" });
        // CAN_EDIT=false: GV nhóm khác chỉ được xem (dạy thay — HR chốt 10/12/2026)
        var canEdit = await _auth.IsTeacherOfSessionGroupAsync(empcd, id) || await HrCanAsync(empcd, "SESSION", id);
        return Ok(new { success = true, data = new { v.SESSION, v.ATTENDANCE, CAN_EDIT = canEdit } });
    }

    // POST /apiHR/TrainingTeach/session/confirm
    [HttpPost("session/confirm")]
    public async Task<IActionResult> ConfirmAttendance([FromBody] ConfirmAttendanceRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.LOGIN_USER))
            return Ok(new { success = false, message = "LOGIN_USER required" });

        if (!await _auth.IsTeacherOfSessionGroupAsync(req.LOGIN_USER, req.SESSION_ID) && !await HrCanAsync(req.LOGIN_USER, "SESSION", req.SESSION_ID))
        {
            return StatusCode(403, new { success = false, message = "Buổi này của nhóm khác — bạn chỉ xem được. Nhờ HR gán thêm nhóm nếu dạy thay." });
        }

        try
        {
            await _session.ConfirmAttendanceAsync(req);
            return Ok(new { success = true });
        }
        catch (InvalidOperationException ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // POST /apiHR/TrainingTeach/session/confirm-batch
    [HttpPost("session/confirm-batch")]
    public async Task<IActionResult> ConfirmAttendanceBatch([FromBody] ConfirmAttendanceBatchRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.LOGIN_USER))
            return Ok(new { success = false, message = "LOGIN_USER required" });

        if (!await _auth.IsTeacherOfSessionGroupAsync(req.LOGIN_USER, req.SESSION_ID) && !await HrCanAsync(req.LOGIN_USER, "SESSION", req.SESSION_ID))
        {
            return StatusCode(403, new { success = false, message = "Buổi này của nhóm khác — bạn chỉ xem được. Nhờ HR gán thêm nhóm nếu dạy thay." });
        }

        try
        {
            var n = await _session.ConfirmAttendanceBatchAsync(req);
            return Ok(new { success = true, data = new { updated = n } });
        }
        catch (InvalidOperationException ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // GET /apiHR/TrainingTeach/class/{id}/absent-stats?empcd=
    [HttpGet("class/{id}/absent-stats")]
    public async Task<IActionResult> AbsentStats(int id, [FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });

        if (!await _auth.IsTeacherAsync(empcd, id) && !await HrCanAsync(empcd, "CLASS", id))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền xem thống kê vắng của lớp học này" });
        }

        var data = await _session.GetAbsentStatsAsync(id);
        return Ok(new { success = true, data });
    }

    // POST /apiHR/TrainingTeach/enrollment/drop
    [HttpPost("enrollment/drop")]
    public async Task<IActionResult> DropStudent([FromBody] DropStudentRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.LOGIN_USER))
            return Ok(new { success = false, message = "LOGIN_USER required" });

        if (!await _auth.IsTeacherAsync(req.LOGIN_USER, req.CLASS_ID) && !await HrCanAsync(req.LOGIN_USER, "CLASS", req.CLASS_ID))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền xoá học viên khỏi lớp học này" });
        }

        try
        {
            await _session.DropStudentAsync(req);
            return Ok(new { success = true });
        }
        catch (InvalidOperationException ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // POST /apiHR/TrainingTeach/material/save — teacher upload material Class-level
    [HttpPost("material/save")]
    public async Task<IActionResult> MaterialSave([FromBody] SaveMaterialRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.LOGIN_USER))
            return Ok(new { success = false, message = "LOGIN_USER required" });

        if (req.CLASS_ID.HasValue)
        {
            if (!await _auth.IsTeacherAsync(req.LOGIN_USER, req.CLASS_ID.Value) && !await HrCanAsync(req.LOGIN_USER, "CLASS", req.CLASS_ID.Value))
            {
                return StatusCode(403, new { success = false, message = "Bạn không có quyền tải tài liệu lên lớp học này" });
            }
        }
        else if (req.SESSION_ID.HasValue)
        {
            if (!await _auth.IsTeacherOfSessionGroupAsync(req.LOGIN_USER, req.SESSION_ID.Value) && !await HrCanAsync(req.LOGIN_USER, "SESSION", req.SESSION_ID.Value))
            {
                return StatusCode(403, new { success = false, message = "Bạn không có quyền tải video lên buổi học này" });
            }
        }
        else
        {
            if (!await _auth.IsHrOrAdminAsync(req.LOGIN_USER)
                || (req.COURSE_ID.HasValue && !await _auth.CanAccessCourseAsync(req.LOGIN_USER, req.COURSE_ID.Value)))
            {
                return StatusCode(403, new { success = false, message = "Chỉ có HR/Admin mới được tải tài liệu hệ thống" });
            }
        }

        try
        {
            var id = await _material.SaveAsync(req);
            return Ok(new { success = true, data = new { id } });
        }
        catch (InvalidOperationException ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // POST /apiHR/TrainingTeach/material/delete
    [HttpPost("material/delete")]
    public async Task<IActionResult> MaterialDelete([FromBody] DeleteMaterialRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.LOGIN_USER))
            return Ok(new { success = false, message = "LOGIN_USER required" });

        if (!await _auth.IsTeacherOfMaterialAsync(req.LOGIN_USER, req.ID) && !await HrCanAsync(req.LOGIN_USER, "MATERIAL", req.ID))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền xoá tài liệu này" });
        }

        try
        {
            await _material.DeleteAsync(req);
            return Ok(new { success = true });
        }
        catch (InvalidOperationException ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // POST /apiHR/TrainingTeach/qa/answer
    [HttpPost("qa/answer")]
    public async Task<IActionResult> QAAnswer([FromBody] AnswerQuestionRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.LOGIN_USER))
            return Ok(new { success = false, message = "LOGIN_USER required" });

        // GV của lớp, hoặc HR/CSR/Lean trong phạm vi role tạo khoá trả lời thay (HR chốt 10/12/2026 —
        // trước đây HR qua được cổng này nhưng service lại chặn "không phải teacher" → bấm gửi là lỗi)
        var qaTeacher = await _auth.IsTeacherOfQuestionAsync(req.LOGIN_USER, req.ID);
        if (!qaTeacher && !await HrCanAsync(req.LOGIN_USER, "QUESTION", req.ID))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền trả lời câu hỏi này" });
        }

        try
        {
            await _qa.AnswerAsync(req, hrOverride: !qaTeacher);
            return Ok(new { success = true });
        }
        catch (InvalidOperationException ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // POST /apiHR/TrainingTeach/qa/delete
    [HttpPost("qa/delete")]
    public async Task<IActionResult> QADelete([FromBody] DeleteQuestionRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.LOGIN_USER))
            return Ok(new { success = false, message = "LOGIN_USER required" });

        if (!await _auth.IsTeacherOfQuestionAsync(req.LOGIN_USER, req.ID) && !await HrCanAsync(req.LOGIN_USER, "QUESTION", req.ID))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền xoá câu hỏi này" });
        }

        try
        {
            await _qa.DeleteAsync(req);
            return Ok(new { success = true });
        }
        catch (InvalidOperationException ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ═══════════════════════════════════════════════════════════════
    //  TEST — teacher soạn + chấm ESSAY (§6)
    // ═══════════════════════════════════════════════════════════════

    // POST /apiHR/TrainingTeach/test/save — teacher soạn test cho Class mình dạy
    [HttpPost("test/save")]
    public async Task<IActionResult> TestSave([FromBody] SaveTestRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.LOGIN_USER))
            return Ok(new { success = false, message = "LOGIN_USER required" });

        if (req.CLASS_ID.HasValue)
        {
            if (!await _auth.IsTeacherAsync(req.LOGIN_USER, req.CLASS_ID.Value) && !await HrCanAsync(req.LOGIN_USER, "CLASS", req.CLASS_ID.Value))
            {
                return StatusCode(403, new { success = false, message = "Bạn không có quyền tạo/sửa bài kiểm tra cho lớp học này" });
            }
        }
        else
        {
            if (!await _auth.IsHrOrAdminAsync(req.LOGIN_USER)
                || (req.TEMPLATE_COURSE_ID.HasValue && !await _auth.CanAccessCourseAsync(req.LOGIN_USER, req.TEMPLATE_COURSE_ID.Value)))
            {
                return StatusCode(403, new { success = false, message = "Chỉ có HR/Admin mới được tạo đề thi mẫu" });
            }
        }

        try
        {
            var id = await _test.SaveAsync(req);
            return Ok(new { success = true, data = new { id } });
        }
        catch (InvalidOperationException ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // POST /apiHR/TrainingTeach/test/questions/save
    [HttpPost("test/questions/save")]
    public async Task<IActionResult> TestQuestionsSave([FromBody] SaveTestQuestionsRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.LOGIN_USER))
            return Ok(new { success = false, message = "LOGIN_USER required" });

        // Phải là teacher CỦA CHÍNH Class chứa TEST_ID này (hoặc HR/Admin) — không dùng
        // IsActiveTeacherAsync (chỉ check "đang dạy lớp active nào đó", không gắn với TEST_ID
        // truyền vào) vì sẽ cho phép teacher lớp A sửa câu hỏi test của lớp B (đã phát hiện ở audit).
        if (!await _auth.IsTeacherOfTestAsync(req.LOGIN_USER, req.TEST_ID) && !await HrCanAsync(req.LOGIN_USER, "TEST", req.TEST_ID))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền sửa câu hỏi cho bài kiểm tra này" });
        }

        try
        {
            await _test.SaveQuestionsAsync(req);
            return Ok(new { success = true });
        }
        catch (InvalidOperationException ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // POST /apiHR/TrainingTeach/test/publish
    [HttpPost("test/publish")]
    public async Task<IActionResult> TestPublish([FromBody] ChangeTestStatusRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.LOGIN_USER))
            return Ok(new { success = false, message = "LOGIN_USER required" });

        if (!await _auth.IsTeacherOfTestAsync(req.LOGIN_USER, req.ID) && !await HrCanAsync(req.LOGIN_USER, "TEST", req.ID))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền xuất bản bài kiểm tra này" });
        }

        try
        {
            if (req.OPEN_NOW) req.AVAILABLE_FROM = DateTime.Now;   // "Mở ngay bây giờ"
            await _test.PublishAsync(req.ID, req.LOGIN_USER, req.AVAILABLE_FROM, req.AVAILABLE_TO);
            return Ok(new { success = true });
        }
        catch (InvalidOperationException ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // POST /apiHR/TrainingTeach/test/update-schedule — sửa AVAILABLE_FROM/TO cho bài đã publish
    [HttpPost("test/update-schedule")]
    public async Task<IActionResult> TestUpdateSchedule([FromBody] ChangeTestStatusRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.LOGIN_USER))
            return Ok(new { success = false, message = "LOGIN_USER required" });

        if (!await _auth.IsTeacherOfTestAsync(req.LOGIN_USER, req.ID) && !await HrCanAsync(req.LOGIN_USER, "TEST", req.ID))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền sửa lịch bài kiểm tra này" });
        }

        try
        {
            if (req.OPEN_NOW) req.AVAILABLE_FROM = DateTime.Now;
            await _test.UpdateScheduleAsync(req.ID, req.LOGIN_USER, req.AVAILABLE_FROM, req.AVAILABLE_TO);
            return Ok(new { success = true });
        }
        catch (InvalidOperationException ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // GET /apiHR/TrainingTeach/test/{id}/report?empcd= — điểm + chi tiết câu sai cho giáo viên đứng lớp
    [HttpGet("test/{id}/report")]
    public async Task<IActionResult> TestReport(int id, [FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });

        if (!await _auth.IsTeacherOfTestAsync(empcd, id) && !await HrCanAsync(empcd, "TEST", id))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền xem báo cáo bài kiểm tra này" });
        }

        var data = await _report.GetTestReportAsync(id);
        if (data == null) return Ok(new { success = false, message = "Không tìm thấy bài kiểm tra" });
        return Ok(new { success = true, data });
    }

    // GET /apiHR/TrainingTeach/test/{id}/live?empcd= — màn hình kết quả trực tiếp (GV chiếu lên lớp): mọi bài đã nộp, mới nhất trước
    [HttpGet("test/{id}/live")]
    public async Task<IActionResult> TestLive(int id, [FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });

        if (!await _auth.IsTeacherOfTestAsync(empcd, id) && !await HrCanAsync(empcd, "TEST", id))
            return StatusCode(403, new { success = false, message = "Bạn không có quyền xem kết quả bài kiểm tra này" });

        var data = await _report.GetTestLiveAsync(id);
        if (data == null) return Ok(new { success = false, message = "Không tìm thấy bài kiểm tra" });
        return Ok(new { success = true, data });
    }

    // GET /apiHR/TrainingTeach/test/{id}/pending-grade?empcd= — attempts có ESSAY chưa chấm
    [HttpGet("test/{id}/pending-grade")]
    public async Task<IActionResult> PendingGrade(int id, [FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });

        if (!await _auth.IsTeacherOfTestAsync(empcd, id) && !await HrCanAsync(empcd, "TEST", id))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền chấm bài kiểm tra này" });
        }

        // Truyền empcd để lọc theo nhóm GV phụ trách (GV nhóm chỉ thấy bài học viên nhóm mình)
        var data = await _attempt.GetPendingGradeAsync(id, empcd);
        return Ok(new { success = true, data });
    }

    // POST /apiHR/TrainingTeach/test/grade — chấm 1 câu ESSAY
    [HttpPost("test/grade")]
    public async Task<IActionResult> Grade([FromBody] GradeAnswerRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.LOGIN_USER))
            return Ok(new { success = false, message = "LOGIN_USER required" });

        // GV của lớp (đúng nhóm — service kiểm tiếp), hoặc HR/CSR/Lean trong phạm vi role chấm thay (HR chốt 10/12/2026)
        var gradeTeacher = await _auth.IsTeacherOfAnswerAsync(req.LOGIN_USER, req.ANSWER_ID);
        if (!gradeTeacher && !await HrCanAsync(req.LOGIN_USER, "ANSWER", req.ANSWER_ID))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền chấm câu hỏi này" });
        }

        var (ok, err) = await _attempt.GradeAnswerAsync(req, hrOverride: !gradeTeacher);
        return Ok(new { success = ok, message = err });
    }

    // POST /apiHR/TrainingTeach/test/close — dừng bài thi đang PUBLISHED/OPEN (lỡ publish nhầm hoặc
    // đề bị lỗi) — không xóa/sửa được nữa (đã publish, bảo vệ dữ liệu học viên đã làm) nhưng ít
    // nhất chặn không cho học viên làm/nộp bài thêm.
    [HttpPost("test/close")]
    public async Task<IActionResult> TestClose([FromBody] ChangeTestStatusRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.LOGIN_USER))
            return Ok(new { success = false, message = "LOGIN_USER required" });

        if (!await _auth.IsTeacherOfTestAsync(req.LOGIN_USER, req.ID) && !await HrCanAsync(req.LOGIN_USER, "TEST", req.ID))
            return StatusCode(403, new { success = false, message = "Không có quyền dừng bài kiểm tra này" });

        try
        {
            await _test.CloseAsync(req.ID, req.LOGIN_USER);
            return Ok(new { success = true });
        }
        catch (InvalidOperationException ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // POST /apiHR/TrainingTeach/test/delete — chỉ xóa DRAFT
    [HttpPost("test/delete")]
    public async Task<IActionResult> TestDelete([FromBody] ChangeTestStatusRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.LOGIN_USER))
            return Ok(new { success = false, message = "LOGIN_USER required" });

        // Phải là teacher của Class chứa test này (hoặc HR/Admin) — trước đây dùng IsActiveTeacherAsync
        // (chỉ check "đang dạy lớp active nào đó") nên teacher lớp khác cũng xoá được test này.
        if (!await _auth.IsTeacherOfTestAsync(req.LOGIN_USER, req.ID) && !await HrCanAsync(req.LOGIN_USER, "TEST", req.ID))
            return StatusCode(403, new { success = false, message = "Không có quyền xóa bài kiểm tra" });

        try
        {
            await _test.DeleteAsync(req.ID);
            return Ok(new { success = true });
        }
        catch (InvalidOperationException ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // POST /apiHR/TrainingTeach/class/set-final-test
    [HttpPost("class/set-final-test")]
    public async Task<IActionResult> SetFinalTest([FromBody] SetFinalTestRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.LOGIN_USER))
            return Ok(new { success = false, message = "LOGIN_USER required" });

        if (!await _auth.IsTeacherAsync(req.LOGIN_USER, req.CLASS_ID) && !await HrCanAsync(req.LOGIN_USER, "CLASS", req.CLASS_ID))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền sửa cấu hình lớp học này" });
        }

        try
        {
            // §16 ràng buộc code layer: TEST_ID phải thuộc đúng Class này + IS_TEMPLATE=0.
            await _class.ValidateFinalTestAsync(req.TEST_ID, req.CLASS_ID);

            await _db.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_TRAINING_CLASS
                   SET FINAL_TEST_ID = :FTID
                 WHERE ID = :CID",
                new OracleParameter("FTID", (object?)req.TEST_ID ?? DBNull.Value),
                new OracleParameter("CID",  req.CLASS_ID));

            return Ok(new { success = true });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // GET /apiHR/TrainingTeach/class/{id}/check-access
    [HttpGet("class/{id}/check-access")]
    public async Task<IActionResult> CheckClassAccess(int id, [FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });

        var hasAccess = await _auth.IsTeacherAsync(empcd, id)
                        || (await _auth.IsHrOrAdminAsync(empcd) && await _auth.CanAccessClassAsync(empcd, id));
        return Ok(new { success = true, data = hasAccess });
    }

    // GET /apiHR/TrainingTeach/session/{id}/check-access
    [HttpGet("session/{id}/check-access")]
    public async Task<IActionResult> CheckSessionAccess(int id, [FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });

        var hasAccess = await _auth.IsTeacherOfSessionAsync(empcd, id)
                        || (await _auth.IsHrOrAdminAsync(empcd) && await _auth.CanAccessEntityAsync(empcd, "SESSION", id));
        return Ok(new { success = true, data = hasAccess });
    }

    // GET /apiHR/TrainingTeach/test/{id}/check-access
    [HttpGet("test/{id}/check-access")]
    public async Task<IActionResult> CheckTestAccess(int id, [FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });

        var hasAccess = await _auth.IsTeacherOfTestAsync(empcd, id)
                        || (await _auth.IsHrOrAdminAsync(empcd) && await _auth.CanAccessEntityAsync(empcd, "TEST", id));
        return Ok(new { success = true, data = hasAccess });
    }

    // HR/CSR/Lean chỉ được đi tắt (không phải GV) với lớp / buổi / đề / tài liệu thuộc khoá do role mình tạo —
    // trước đây mọi HR/CSR/Lean ghi được dữ liệu lớp của role khác qua các trang giảng dạy (rà soát 09/12/2026).
    // Luôn đặt SAU điều kiện IsTeacher… (GV kiêm CSR như 24092522 vẫn qua bằng quyền GV).
    private async Task<bool> HrCanAsync(string? empcd, string kind, int id)
        => !string.IsNullOrWhiteSpace(empcd) && await _auth.IsHrOrAdminAsync(empcd)
           && (kind == "CLASS" ? await _auth.CanAccessClassAsync(empcd, id) : await _auth.CanAccessEntityAsync(empcd, kind, id));

    // GV của lớp, hoặc HR/CSR/Lean trong phạm vi role tạo khoá — thứ tự OR này giữ được GV kiêm CSR (vd 24092522)
    private async Task<bool> CanManageClassAsync(string? empcd, int classId)
        => !string.IsNullOrWhiteSpace(empcd)
           && (await _auth.IsTeacherAsync(empcd, classId)
               || (await _auth.IsHrOrAdminAsync(empcd) && await _auth.CanAccessClassAsync(empcd, classId)));

    // GET /apiHR/TrainingTeach/course-tests?classId=15&empcd=
    // Trước đây không kiểm quyền: ai đăng nhập cũng liệt kê được đề mọi khoá (rà soát 09/12/2026)
    [HttpGet("course-tests")]
    public async Task<IActionResult> GetCourseTests(int classId, string? empcd = null)
    {
        if (!await CanManageClassAsync(empcd, classId))
            return StatusCode(403, new { success = false, message = "Bạn không phụ trách lớp học này" });
        var list = await _test.GetCourseTestsAsync(classId);
        return Ok(new { success = true, data = list });
    }

    // POST /apiHR/TrainingTeach/test/copy
    [HttpPost("test/copy")]
    public async Task<IActionResult> TestCopy([FromBody] CopyTestRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.LOGIN_USER))
            return Ok(new { success = false, message = "LOGIN_USER required" });
        if (req.SOURCE_TEST_ID <= 0)
            return Ok(new { success = false, message = "SOURCE_TEST_ID invalid" });

        var targetClassIds = new List<int>();
        if (req.COPY_TO_ALL_CLASSES_IN_COURSE && req.TARGET_CLASS_ID.HasValue)
        {
            var otherIds = await _test.GetOtherClassIdsInCourseAsync(req.TARGET_CLASS_ID.Value);
            targetClassIds.AddRange(otherIds);
            if (!targetClassIds.Contains(req.TARGET_CLASS_ID.Value))
                targetClassIds.Add(req.TARGET_CLASS_ID.Value);
        }
        else if (req.TARGET_CLASS_ID.HasValue)
        {
            targetClassIds.Add(req.TARGET_CLASS_ID.Value);
        }
        else
        {
            return Ok(new { success = false, message = "Vui lòng chọn lớp học cần sao chép đề thi" });
        }

        // Kiểm quyền (rà soát 09/12/2026 — trước đây ai cũng copy được đề bất kỳ sang lớp bất kỳ, bản copy mang
        // CREATED_BY người copy nên người đó mở TestPreview thấy đáp án):
        //  - người copy phải là GV lớp đích hoặc HR/CSR/Lean trong phạm vi; "tất cả lớp trong khoá" chỉ HR/CSR/Lean;
        //  - đề nguồn phải CÙNG KHOÁ với lớp đích;
        //  - không copy đề của lớp mình đang HỌC (GV kiêm HV) trừ khi là HR/CSR/Lean.
        bool isHr = await _auth.IsHrOrAdminAsync(req.LOGIN_USER);
        if (req.COPY_TO_ALL_CLASSES_IN_COURSE && !(isHr && await _auth.CanAccessClassAsync(req.LOGIN_USER, req.TARGET_CLASS_ID!.Value)))
            return StatusCode(403, new { success = false, message = "Chỉ HR được sao chép đề cho tất cả lớp trong khoá" });
        var srcCourse = await _test.GetTestCourseIdAsync(req.SOURCE_TEST_ID);
        if (srcCourse == null)
            return Ok(new { success = false, message = "Không tìm thấy đề nguồn" });
        if (!isHr && await _auth.IsStudentOfTestAsync(req.LOGIN_USER, req.SOURCE_TEST_ID))
            return StatusCode(403, new { success = false, message = "Không thể sao chép đề của lớp bạn đang học" });
        if (!isHr)
        {
            // HR chốt 10/12/2026: GV chỉ copy đề MẪU của khoá, đề ĐÃ KHOÁ, hoặc đề của lớp mình dạy — không lấy
            // được đề đang mở / nháp của lớp khác (tránh lộ đề đang thi).
            var src = (await _db.ExecuteQueryAsync(
                "SELECT STATUS, IS_TEMPLATE, CLASS_ID FROM HRMS.HR_TRAINING_TEST WHERE ID = :ID",
                r => new
                {
                    ST  = r["STATUS"]?.ToString() ?? "",
                    TPL = r["IS_TEMPLATE"] is DBNull ? 0 : Convert.ToInt32(r["IS_TEMPLATE"]),
                    CID = r["CLASS_ID"] is DBNull ? (int?)null : Convert.ToInt32(r["CLASS_ID"]),
                }, new OracleParameter("ID", req.SOURCE_TEST_ID))).FirstOrDefault();
            bool okSrc = src != null && (src.TPL == 1 || src.ST == "CLOSED"
                         || (src.CID.HasValue && await _auth.IsTeacherAsync(req.LOGIN_USER, src.CID.Value)));
            if (!okSrc)
                return Ok(new { success = false, message = "Đề này đang mở / còn nháp ở lớp khác — chỉ sao chép được đề mẫu của khoá hoặc đề đã khoá. Cần gấp thì nhờ HR sao chép." });
        }
        foreach (var cid in targetClassIds)
        {
            if (await _test.GetClassCourseIdAsync(cid) != srcCourse)
                return Ok(new { success = false, message = "Chỉ sao chép được đề trong cùng khoá học" });
            if (!await CanManageClassAsync(req.LOGIN_USER, cid))
                return StatusCode(403, new { success = false, message = "Bạn không phụ trách lớp học đích" });
        }

        try
        {
            var createdIds = await _test.CopyTestAsync(req.SOURCE_TEST_ID, targetClassIds, req.LOGIN_USER);
            return Ok(new { success = true, message = $"Đã sao chép đề thi thành công sang {createdIds.Count} lớp học!", data = createdIds });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }
}

public class SetFinalTestRequest
{
    public int CLASS_ID { get; set; }
    public int? TEST_ID { get; set; }
    public string LOGIN_USER { get; set; } = "";
}
