using HR_api.Helpers;
using HR_api.Models.Training;
using HR_api.Services;
using Microsoft.AspNetCore.Mvc;

namespace HR_api.Controllers;

// User-facing endpoints (student view).
[ApiController]
[Route("apiHR/[controller]")]
public class TrainingController : ControllerBase
{
    private readonly TrainingEnrollmentService _enroll;
    private readonly TrainingSessionService _session;
    private readonly TrainingClassService _class;
    private readonly TrainingMaterialService _material;
    private readonly TrainingQAService _qa;
    private readonly TrainingAttemptService _attempt;
    private readonly TrainingReviewService _review;
    private readonly TrainingTeamService _team;
    private readonly TrainingAuthHelper _auth;
    private readonly TrainingTestService _test;
    private readonly TrainingVideoProgressService _videoProgress;

    public TrainingController(
        TrainingEnrollmentService enroll,
        TrainingSessionService session,
        TrainingClassService cls,
        TrainingMaterialService material,
        TrainingQAService qa,
        TrainingAttemptService attempt,
        TrainingReviewService review,
        TrainingTeamService team,
        TrainingAuthHelper auth,
        TrainingTestService test,
        TrainingVideoProgressService videoProgress)
    {
        _enroll   = enroll;
        _session  = session;
        _class    = cls;
        _material = material;
        _qa       = qa;
        _attempt  = attempt;
        _review   = review;
        _team     = team;
        _auth     = auth;
        _test     = test;
        _videoProgress = videoProgress;
    }

    // GET /apiHR/Training/my-classes?empcd=
    [HttpGet("my-classes")]
    public async Task<IActionResult> MyClasses([FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });
        var data = await _enroll.GetMyClassesAsync(empcd);
        return Ok(new { success = true, data });
    }

    // GET /apiHR/Training/is-active-teacher?empcd=
    [HttpGet("is-active-teacher")]
    public async Task<IActionResult> IsActiveTeacher([FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });
        var active = await _auth.IsActiveTeacherAsync(empcd);
        return Ok(new { success = true, data = active });
    }

    // GET /apiHR/Training/class/{id}/detail?empcd= — cho student xem lớp mình được assign
    [HttpGet("class/{id}/detail")]
    public async Task<IActionResult> ClassDetail(int id, [FromQuery] string? empcd)
    {
        if (!string.IsNullOrWhiteSpace(empcd))
        {
            if (!await _auth.IsStudentAsync(empcd, id) &&
                !await _auth.IsTeacherAsync(empcd, id) &&
                !await _auth.IsHrOrAdminAsync(empcd))
            {
                return StatusCode(403, new { success = false, message = "Bạn không có quyền truy cập thông tin lớp học này" });
            }
        }

        var cls = await _class.GetDetailAsync(id, empcd);
        if (cls == null) return Ok(new { success = false, message = "Không tìm thấy lớp" });
        var sessions = await _class.GetSessionsAsync(id, empcd);
        var teachers = await _class.GetTeachersAsync(id);
        var groups   = await _class.GetGroupsAsync(id);
        var materials = await _material.ListByClassAsync(id, empcd);
        // Enrollment của chính người xem — FE dùng GROUP_ID/GROUP_NAME để hiện "nhóm của bạn + GV nhóm mình"
        var myEnrollment = string.IsNullOrWhiteSpace(empcd) ? null : await _enroll.GetOneAsync(id, empcd);
        return Ok(new { success = true, data = new { cls, sessions, teachers, groups, materials, myEnrollment } });
    }

    // GET /apiHR/Training/class/{id}/register-info?empcd= — trang Đăng ký lớp (link từ Bản tin) cho NV CHƯA là HV.
    // Trước đây trang này gọi class/{id}/detail, endpoint đó trả 403 với người chưa là HV/GV/HR -> trang báo
    // "Lỗi kết nối", không ai tự đăng ký được (rà soát 09/12/2026). Chỉ trả thông tin tối thiểu (không lộ tài liệu,
    // buổi học, danh sách HV) và chỉ cho lớp đăng ký tự do; người đã có đăng ký thì luôn xem được trạng thái của mình.
    [HttpGet("class/{id}/register-info")]
    public async Task<IActionResult> RegisterInfo(int id, [FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });
        var cls = await _class.GetDetailAsync(id, empcd);
        if (cls == null) return Ok(new { success = false, message = "Không tìm thấy lớp học" });
        var my = await _enroll.GetOneAsync(id, empcd);
        if (my == null && cls.REGISTRATION_MODE != "OPEN")
            return Ok(new { success = false, message = "Lớp học này không mở đăng ký tự do" });
        // Số chỗ đã giữ — cùng cách đếm với lúc đăng ký (đã vào lớp + đang chờ duyệt)
        var db = HttpContext.RequestServices.GetRequiredService<HR_api.Data.OracleService>();
        cls.ENROLLMENT_COUNT = (await db.ExecuteQueryAsync(
            "SELECT COUNT(*) N FROM HRMS.HR_TRAINING_ENROLLMENT WHERE CLASS_ID = :CID AND STATUS IN ('ENROLLED','PENDING_APPROVAL')",
            r => Convert.ToInt32(r["N"]), new Oracle.ManagedDataAccess.Client.OracleParameter("CID", id))).FirstOrDefault();
        return Ok(new
        {
            success = true,
            data = new
            {
                cls = new
                {
                    cls.ID, cls.CLASS_NAME, cls.COURSE_TITLE, cls.STATUS, cls.REGISTRATION_MODE,
                    cls.REGISTRATION_DEADLINE, cls.MAX_STUDENTS, cls.ENROLLMENT_COUNT, cls.START_DATE, cls.END_DATE
                },
                myEnrollment = my == null ? null : new { my.STATUS }
            }
        });
    }

    // POST /apiHR/Training/class/{id}/register — OPEN mode, NV tự đăng ký
    [HttpPost("class/{id}/register")]
    public async Task<IActionResult> Register(int id, [FromBody] SelfRegisterRequest req)
    {
        req.CLASS_ID = id;
        if (string.IsNullOrWhiteSpace(req.EMPCD))
            return Ok(new { success = false, message = "EMPCD required" });
        var (ok, err) = await _enroll.SelfRegisterAsync(req);
        return Ok(new { success = ok, message = err });
    }

    // GET /apiHR/Training/session/{id}/detail?empcd=
    [HttpGet("session/{id}/detail")]
    public async Task<IActionResult> SessionDetail(int id, [FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });

        var s = await _session.GetDetailAsync(id, empcd);
        if (s == null) return Ok(new { success = false, message = "Không tìm thấy session" });

        if (!await _auth.IsStudentAsync(empcd, s.CLASS_ID) &&
            !await _auth.IsTeacherAsync(empcd, s.CLASS_ID) &&
            !await _auth.IsHrOrAdminAsync(empcd))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền truy cập thông tin buổi học này" });
        }

        return Ok(new { success = true, data = s });
    }

    // POST /apiHR/Training/session/checkin — NV bấm điểm danh
    [HttpPost("session/checkin")]
    public async Task<IActionResult> CheckIn([FromBody] CheckInRequest req)
    {
        var (ok, err) = await _session.CheckInAsync(req);
        return Ok(new { success = ok, message = err });
    }

    // GET /apiHR/Training/class/{id}/materials?empcd=
    [HttpGet("class/{id}/materials")]
    public async Task<IActionResult> Materials(int id, [FromQuery] string? empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });

        if (!await _auth.IsStudentAsync(empcd, id) &&
            !await _auth.IsTeacherAsync(empcd, id) &&
            !await _auth.IsHrOrAdminAsync(empcd))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền truy cập tài liệu lớp học này" });
        }

        var data = await _material.ListByClassAsync(id, empcd);
        return Ok(new { success = true, data });
    }

    // POST /apiHR/Training/material/view — track xem tài liệu
    [HttpPost("material/view")]
    public async Task<IActionResult> MaterialView([FromBody] MaterialViewRequest req)
    {
        var newView = await _material.TrackViewAsync(req);
        return Ok(new { success = true, data = new { newView } });
    }

    // GET /apiHR/Training/session/{id}/materials?empcd= — video/tài liệu riêng của 1 buổi (đào tạo online)
    [HttpGet("session/{id}/materials")]
    public async Task<IActionResult> SessionMaterials(int id, [FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });

        var s = await _session.GetDetailAsync(id, empcd);
        if (s == null) return Ok(new { success = false, message = "Không tìm thấy session" });

        if (!await _auth.IsStudentAsync(empcd, s.CLASS_ID) &&
            !await _auth.IsTeacherAsync(empcd, s.CLASS_ID) &&
            !await _auth.IsHrOrAdminAsync(empcd))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền truy cập tài liệu buổi học này" });
        }

        var data = await _material.ListBySessionAsync(id, empcd);
        return Ok(new { success = true, data });
    }

    // POST /apiHR/Training/videoprogress/update — học viên xem video, báo tiến độ (đào tạo online)
    [HttpPost("videoprogress/update")]
    public async Task<IActionResult> VideoProgressUpdate([FromBody] UpdateVideoProgressRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.EMPCD))
            return Ok(new { success = false, message = "empcd required" });

        // Chặn ghi tiến độ hộ người khác — phải là học viên (hoặc GV/HR) của đúng lớp sở hữu buổi
        // chứa video này, khớp pattern auth-check các endpoint khác trong controller.
        var classId = await _material.GetClassIdBySessionMaterialAsync(req.MATERIAL_ID);
        if (classId == null)
            return Ok(new { success = false, message = "Không tìm thấy video" });
        if (!await _auth.IsStudentAsync(req.EMPCD, classId.Value) &&
            !await _auth.IsTeacherAsync(req.EMPCD, classId.Value) &&
            !await _auth.IsHrOrAdminAsync(req.EMPCD))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền cập nhật tiến độ video này" });
        }

        try
        {
            await _videoProgress.UpdateProgressAsync(req);
            return Ok(new { success = true });
        }
        catch (InvalidOperationException ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // GET /apiHR/Training/class/{id}/qa?empcd=
    [HttpGet("class/{id}/qa")]
    public async Task<IActionResult> QAList(int id, [FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });

        if (!await _auth.IsStudentAsync(empcd, id) &&
            !await _auth.IsTeacherAsync(empcd, id) &&
            !await _auth.IsHrOrAdminAsync(empcd))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền xem Q&A của lớp học này" });
        }

        var data = await _qa.ListByClassAsync(id);
        return Ok(new { success = true, data });
    }

    // POST /apiHR/Training/qa/ask — student đặt câu hỏi
    [HttpPost("qa/ask")]
    public async Task<IActionResult> QAAsk([FromBody] AskQuestionRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.EMPCD))
            return Ok(new { success = false, message = "EMPCD required" });

        if (!await _auth.IsStudentAsync(req.EMPCD, req.CLASS_ID) &&
            !await _auth.IsHrOrAdminAsync(req.EMPCD))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền đặt câu hỏi trong lớp học này" });
        }

        try
        {
            var id = await _qa.AskAsync(req);
            return Ok(new { success = true, data = new { id } });
        }
        catch (InvalidOperationException ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // GET /apiHR/Training/class/{classId}/tests?empcd=
    [HttpGet("class/{classId}/tests")]
    public async Task<IActionResult> GetClassTests(int classId, [FromQuery] string? empcd)
    {
        // Trước đây không kiểm quyền và trả cả đề NHÁP — trang lớp của HV hiện đề nháp kèm nút "Làm bài ngay"
        // (rà soát 09/12/2026). GV / HR trong phạm vi thấy đủ; HV chỉ thấy đề đã công bố.
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });
        bool staff = await _auth.IsTeacherAsync(empcd, classId)
                     || (await _auth.IsHrOrAdminAsync(empcd) && await _auth.CanAccessClassAsync(empcd, classId));
        if (!staff && !await _auth.IsStudentAsync(empcd, classId))
            return StatusCode(403, new { success = false, message = "Bạn không thuộc lớp học này" });
        var data = await _test.ListAsync(classId, null, null, null, empcd);
        if (!staff) data = data.Where(t => t.STATUS != "DRAFT").ToList();
        return Ok(new { success = true, data });
    }

    // ═══════════════════════════════════════════════════════════════
    //  TEST — student làm bài (§6.2-6.5)
    // ═══════════════════════════════════════════════════════════════

    // GET /apiHR/Training/test/{id}?empcd= — full data để làm bài (không lộ IS_CORRECT)
    [HttpGet("test/{id}")]
    public async Task<IActionResult> TestForStudent(int id, [FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });

        if (!await _auth.IsStudentOfTestAsync(empcd, id) &&
            !await _auth.IsTeacherOfTestAsync(empcd, id) &&
            !await _auth.IsHrOrAdminAsync(empcd))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền thực hiện bài kiểm tra này" });
        }

        var (view, err) = await _attempt.GetForStudentAsync(id, empcd);

        // HV (không phải GV của đề / HR) không được xem câu hỏi đề NHÁP hoặc chưa tới giờ mở mà chưa có lượt thi
        // (trước đây gọi thẳng endpoint là ra đủ câu hỏi + lựa chọn, rà soát 09/12/2026). Đã có lượt thi thì
        // vẫn xem lại được kể cả khi đề đã đóng.
        if (view?.TEST != null && view.ATTEMPT == null
            && !await _auth.IsTeacherOfTestAsync(empcd, id) && !await _auth.IsHrOrAdminAsync(empcd))
        {
            bool notOpen = view.TEST.STATUS == "DRAFT"
                        || (view.TEST.AVAILABLE_FROM.HasValue && view.TEST.AVAILABLE_FROM.Value > DateTime.Now);
            if (notOpen)
                return Ok(new { success = false, message = "Bài kiểm tra chưa mở" });
        }
        return Ok(new { success = view != null, message = err, data = view });
    }

    // POST /apiHR/Training/test/start — bấm "Bắt đầu" (idempotent — trả attempt cũ nếu có)
    [HttpPost("test/start")]
    public async Task<IActionResult> TestStart([FromBody] StartAttemptRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.EMPCD))
            return Ok(new { success = false, message = "EMPCD required" });

        if (!await _auth.IsStudentOfTestAsync(req.EMPCD, req.TEST_ID) &&
            !await _auth.IsHrOrAdminAsync(req.EMPCD))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền làm bài kiểm tra này" });
        }

        // Lấy IP + UserAgent để log
        req.IP_ADDRESS ??= HttpContext.Connection.RemoteIpAddress?.ToString();
        req.USER_AGENT ??= Request.Headers.UserAgent.ToString();
        var (att, err) = await _attempt.StartAttemptAsync(req);
        if (att == null)
            return Ok(new { success = false, message = err });

        var (view, viewErr) = await _attempt.GetForStudentAsync(req.TEST_ID, req.EMPCD);
        return Ok(new { success = view != null, message = viewErr, data = view });
    }

    // POST /apiHR/Training/test/save-answer — auto-save mỗi câu
    [HttpPost("test/save-answer")]
    public async Task<IActionResult> TestSaveAnswer([FromBody] SaveAnswerRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.EMPCD))
            return Ok(new { success = false, message = "EMPCD required" });

        if (!await _auth.IsOwnerOfAttemptAsync(req.EMPCD, req.ATTEMPT_ID) &&
            !await _auth.IsHrOrAdminAsync(req.EMPCD))
        {
            return StatusCode(403, new { success = false, message = "Lượt làm bài không hợp lệ" });
        }

        var (ok, err) = await _attempt.SaveAnswerAsync(req);
        return Ok(new { success = ok, message = err });
    }

    // POST /apiHR/Training/test/submit — nộp bài
    [HttpPost("test/submit")]
    public async Task<IActionResult> TestSubmit([FromBody] SubmitAttemptRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.EMPCD))
            return Ok(new { success = false, message = "EMPCD required" });

        if (!await _auth.IsOwnerOfAttemptAsync(req.EMPCD, req.ATTEMPT_ID) &&
            !await _auth.IsHrOrAdminAsync(req.EMPCD))
        {
            return StatusCode(403, new { success = false, message = "Lượt làm bài không hợp lệ" });
        }

        var (result, err) = await _attempt.SubmitAsync(req);
        return Ok(new { success = result != null, message = err, data = result });
    }

    // GET /apiHR/Training/test/{id}/my-result?empcd=
    [HttpGet("test/{id}/my-result")]
    public async Task<IActionResult> TestMyResult(int id, [FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });

        if (!await _auth.IsStudentOfTestAsync(empcd, id) &&
            !await _auth.IsTeacherOfTestAsync(empcd, id) &&
            !await _auth.IsHrOrAdminAsync(empcd))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền xem kết quả bài kiểm tra này" });
        }

        var data = await _attempt.GetMyResultAsync(id, empcd);
        // Chưa có lượt làm nào (vd lớp đã chốt mà NV chưa thi) → báo rõ thay vì "Lỗi tải kết quả."
        return Ok(new { success = data != null, data, message = data == null ? "Bạn chưa làm bài thi này nên chưa có kết quả." : null });
    }

    // ═══════════════════════════════════════════════════════════════
    //  REVIEW (§10) — student submit + xem review của chính mình
    // ═══════════════════════════════════════════════════════════════

    // POST /apiHR/Training/review/submit
    [HttpPost("review/submit")]
    public async Task<IActionResult> ReviewSubmit([FromBody] SubmitReviewRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.EMPCD))
            return Ok(new { success = false, message = "EMPCD required" });

        if (!await _auth.IsStudentAsync(req.EMPCD, req.CLASS_ID) &&
            !await _auth.IsHrOrAdminAsync(req.EMPCD))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền gửi đánh giá cho lớp học này" });
        }

        var (ok, err) = await _review.SubmitAsync(req);
        return Ok(new { success = ok, message = err });
    }

    // GET /apiHR/Training/class/{id}/my-review?empcd=
    [HttpGet("class/{id}/my-review")]
    public async Task<IActionResult> MyReview(int id, [FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });

        if (!await _auth.IsStudentAsync(empcd, id) &&
            !await _auth.IsTeacherAsync(empcd, id) &&
            !await _auth.IsHrOrAdminAsync(empcd))
        {
            return StatusCode(403, new { success = false, message = "Bạn không có quyền xem đánh giá của lớp học này" });
        }

        var data = await _review.GetMyReviewAsync(id, empcd);
        return Ok(new { success = true, data });
    }

    // ═══════════════════════════════════════════════════════════════
    //  TEAM SCHEDULE (§14.5) — Manager/Supervisor/Clerk xem NV mình quản lý
    // ═══════════════════════════════════════════════════════════════

    // GET /apiHR/Training/team/has-scope?empcd= — dùng cho menu builder (show/hide "Lịch training team")
    [HttpGet("team/has-scope")]
    public async Task<IActionResult> TeamHasScope([FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd)) return Ok(new { success = false, data = false });
        var has = await _team.HasScopeAsync(empcd);
        return Ok(new { success = true, data = has });
    }

    // GET /apiHR/Training/team/schedule?empcd=&from=&to=&status=
    // Trả list session của NV thuộc scope. status filter: UPCOMING|ONGOING|COMPLETED|ALL (default ALL).
    [HttpGet("team/schedule")]
    public async Task<IActionResult> TeamSchedule(
        [FromQuery] string empcd,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] string? status)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });
        if (!await _team.HasScopeAsync(empcd))
            return Ok(new { success = false, message = "Bạn không có scope quản lý" });

        var data = await _team.GetScheduleAsync(empcd, from, to, status);
        return Ok(new { success = true, data });
    }

    // GET /apiHR/Training/team/today?empcd= — shortcut: session hôm nay (dùng cho Home dashboard drill-down)
    [HttpGet("team/today")]
    public async Task<IActionResult> TeamToday([FromQuery] string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd))
            return Ok(new { success = false, message = "empcd required" });
        var today = DateTime.Today;
        var data = await _team.GetScheduleAsync(empcd, today, today, null);
        return Ok(new { success = true, data });
    }
}
