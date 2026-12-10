using HR_api.Data;
using HR_api.Helpers;
using Microsoft.AspNetCore.Mvc;

namespace HR_api.Controllers;

// Cài đặt chung Đào tạo (10/12/2026): đảo thứ tự câu hỏi / đáp án khi làm bài — 1 công tắc cho mọi bài thi.
public partial class TrainingAdminController
{
    // Công tắc chung cho mọi bài thi -> chỉ HR / Admin (role chính hoặc role phòng ban), không mở cho CSR / Lean
    private async Task<IActionResult?> RequireHrAdminOnlyAsync(string? loginUser)
    {
        var db = HttpContext.RequestServices.GetRequiredService<OracleService>();
        if (string.IsNullOrWhiteSpace(loginUser) || !await DeptRoleHelper.HasAnyRoleAsync(db, loginUser, "HR", "Admin"))
            return StatusCode(403, new { success = false, message = "Chỉ HR / Admin được đổi cài đặt bài thi" });
        return null;
    }

    public class ShuffleSettingRequest
    {
        public bool SHUFFLE_QUESTIONS { get; set; } = true;
        public bool SHUFFLE_OPTIONS { get; set; } = true;
        public string? LOGIN_USER { get; set; }
    }

    // GET /apiHR/TrainingAdmin/setting/shuffle
    [HttpGet("setting/shuffle")]
    public async Task<IActionResult> GetShuffleSetting(string login_user)
    {
        if (await RequireHrAdminOnlyAsync(login_user) is { } authFail) return authFail;
        var db = HttpContext.RequestServices.GetRequiredService<OracleService>();
        var (q, o, ready) = await TrainingShuffle.GetAsync(db, fresh: true);
        return Ok(new { success = true, data = new { SHUFFLE_QUESTIONS = q, SHUFFLE_OPTIONS = o, TABLE_READY = ready } });
    }

    // POST /apiHR/TrainingAdmin/setting/shuffle
    [HttpPost("setting/shuffle")]
    public async Task<IActionResult> SaveShuffleSetting([FromBody] ShuffleSettingRequest req)
    {
        if (await RequireHrAdminOnlyAsync(req.LOGIN_USER) is { } authFail) return authFail;
        var db = HttpContext.RequestServices.GetRequiredService<OracleService>();
        var err = await TrainingShuffle.SaveAsync(db, req.SHUFFLE_QUESTIONS, req.SHUFFLE_OPTIONS, req.LOGIN_USER);
        return Ok(new { success = err == null, message = err ?? "Đã lưu cài đặt bài thi" });
    }

    // GET /apiHR/TrainingAdmin/class/{id}/finalize-precheck?login_user= — đếm trước những gì sẽ làm học viên
    // RỚT OAN khi chốt (chỉ đọc), để popup chốt cảnh báo HR (rà soát 09/12/2026):
    //  - dòng điểm danh GV chưa xác nhận (chỉ dòng TEACHER_CONFIRMED=1 mới được tính chuyên cần);
    //  - học viên chưa có nhóm trong lớp có buổi học riêng theo nhóm (chỉ được tính các buổi chung) — từ 10/12 CHẶN chốt;
    //  - bài cuối khoá chưa có điểm đạt — CHẶN chốt.
    [HttpGet("class/{id}/finalize-precheck")]
    public async Task<IActionResult> FinalizePrecheck(int id, string login_user)
    {
        if (await RequireHrOrAdminAsync(login_user, classId: id) is { } authFail) return authFail;
        var db = HttpContext.RequestServices.GetRequiredService<OracleService>();
        var unconfirmed = (await db.ExecuteQueryAsync(@"
            SELECT COUNT(*) ROWS_N, COUNT(DISTINCT A.EMPCD) EMP_N
              FROM HRMS.HR_TRAINING_ATTENDANCE A
              JOIN HRMS.HR_TRAINING_SESSION S ON S.ID = A.SESSION_ID
              JOIN HRMS.HR_TRAINING_ENROLLMENT E ON E.CLASS_ID = S.CLASS_ID AND E.EMPCD = A.EMPCD
             WHERE S.CLASS_ID = :CID AND S.STATUS = 'COMPLETED'
               AND NVL(A.TEACHER_CONFIRMED, 0) = 0
               AND E.STATUS = 'ENROLLED'",
            r => new { ROWS = Convert.ToInt32(r["ROWS_N"]), EMPS = Convert.ToInt32(r["EMP_N"]) },
            new Oracle.ManagedDataAccess.Client.OracleParameter("CID", id))).First();
        var noGroup = await db.ExecuteQueryAsync(@"
            SELECT E.EMPCD, NVL(EC.CNAME, E.EMPCD) NM
              FROM HRMS.HR_TRAINING_ENROLLMENT E
              LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = E.EMPCD
             WHERE E.CLASS_ID = :CID AND E.STATUS = 'ENROLLED' AND E.GROUP_ID IS NULL
               AND EXISTS (SELECT 1 FROM HRMS.HR_TRAINING_SESSION S
                            WHERE S.CLASS_ID = E.CLASS_ID AND S.GROUP_ID IS NOT NULL AND S.STATUS <> 'CANCELLED')
             ORDER BY E.EMPCD",
            r => new { EMPCD = r["EMPCD"].ToString(), NAME = r["NM"].ToString() },
            new Oracle.ManagedDataAccess.Client.OracleParameter("CID", id));
        // Bài cuối khoá đã gán mà chưa có điểm đạt -> chốt sẽ bị chặn (HR chốt 10/12/2026)
        var finalNoPass = (await db.ExecuteQueryAsync(@"
            SELECT COUNT(*) N FROM HRMS.HR_TRAINING_CLASS CL
              JOIN HRMS.HR_TRAINING_TEST T ON T.ID = CL.FINAL_TEST_ID
             WHERE CL.ID = :CID AND (T.PASS_SCORE IS NULL OR T.PASS_SCORE <= 0)",
            r => Convert.ToInt32(r["N"]),
            new Oracle.ManagedDataAccess.Client.OracleParameter("CID", id))).First() > 0;
        return Ok(new { success = true, data = new
        {
            UNCONFIRMED_ROWS = unconfirmed.ROWS, UNCONFIRMED_STUDENTS = unconfirmed.EMPS,
            NO_GROUP_COUNT = noGroup.Count, NO_GROUP = noGroup.Take(10),
            FINAL_TEST_NO_PASS = finalNoPass
        } });
    }
}
