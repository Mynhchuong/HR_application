using HR_api.Data;
using Microsoft.Extensions.Caching.Memory;
using Oracle.ManagedDataAccess.Client;

namespace HR_api.Helpers;

public class TrainingAuthHelper
{
    private readonly OracleService _db;
    private readonly IMemoryCache  _cache;

    public TrainingAuthHelper(OracleService db, IMemoryCache cache)
    {
        _db = db;
        _cache = cache;
    }

    // Check user là student của class không. Lớp còn DRAFT (HR chưa cấu hình/mở lớp xong) thì
    // KHÔNG cho học viên vào — kể cả đã có dòng enrollment (vd assign trước lúc HR chưa publish xong).
    public async Task<bool> IsStudentAsync(string empcd, int classId)
    {
        if (string.IsNullOrWhiteSpace(empcd)) return false;
        var rows = await _db.ExecuteQueryAsync(@"
            SELECT 1 FROM HRMS.HR_TRAINING_ENROLLMENT E
              JOIN HRMS.HR_TRAINING_CLASS CL ON CL.ID = E.CLASS_ID
             WHERE E.CLASS_ID = :CLASS_ID
               AND E.EMPCD = :EMPCD
               AND E.STATUS IN ('ENROLLED', 'COMPLETED', 'FAILED')
               AND CL.STATUS <> 'DRAFT'
               AND ROWNUM = 1",
            r => 1,
            new OracleParameter("CLASS_ID", classId),
            new OracleParameter("EMPCD", empcd));
        return rows.Any();
    }

    // Check user là student của test không
    public async Task<bool> IsStudentOfTestAsync(string empcd, int testId)
    {
        if (string.IsNullOrWhiteSpace(empcd)) return false;
        var rows = await _db.ExecuteQueryAsync(@"
            SELECT 1 FROM HRMS.HR_TRAINING_ENROLLMENT E
              JOIN HRMS.HR_TRAINING_TEST T ON T.CLASS_ID = E.CLASS_ID
              JOIN HRMS.HR_TRAINING_CLASS CL ON CL.ID = T.CLASS_ID
             WHERE T.ID = :TEST_ID
               AND E.EMPCD = :EMPCD
               AND E.STATUS IN ('ENROLLED', 'COMPLETED', 'FAILED')
               AND CL.STATUS <> 'DRAFT'
               AND ROWNUM = 1",
            r => 1,
            new OracleParameter("TEST_ID", testId),
            new OracleParameter("EMPCD", empcd));
        return rows.Any();
    }

    // Check user sở hữu attempt không
    public async Task<bool> IsOwnerOfAttemptAsync(string empcd, int attemptId)
    {
        if (string.IsNullOrWhiteSpace(empcd)) return false;
        var rows = await _db.ExecuteQueryAsync(@"
            SELECT 1 FROM HRMS.HR_TRAINING_TEST_ATTEMPT
             WHERE ID = :ATTEMPT_ID
               AND EMPCD = :EMPCD
               AND ROWNUM = 1",
            r => 1,
            new OracleParameter("ATTEMPT_ID", attemptId),
            new OracleParameter("EMPCD", empcd));
        return rows.Any();
    }

    // Check user là teacher của class cụ thể (per-class). Lớp còn DRAFT (HR chưa cấu hình/mở lớp
    // xong) thì KHÔNG cho giáo viên vào dù đã được gán — tránh thao tác/vào lớp trước khi HR publish.
    public async Task<bool> IsTeacherAsync(string empcd, int classId)
    {
        if (string.IsNullOrWhiteSpace(empcd)) return false;
        var rows = await _db.ExecuteQueryAsync(@"
            SELECT 1 FROM HRMS.HR_TRAINING_CLASS_TEACHER CT
              JOIN HRMS.HR_TRAINING_CLASS CL ON CL.ID = CT.CLASS_ID
             WHERE CT.CLASS_ID = :CLASS_ID
               AND CT.EMPCD = :EMPCD
               AND CL.STATUS <> 'DRAFT'
               AND ROWNUM = 1",
            r => 1,
            new OracleParameter("CLASS_ID", classId),
            new OracleParameter("EMPCD", empcd));
        return rows.Any();
    }

    // Check user là teacher của test không (test thuộc class user teach, HOẶC user là người tạo test)
    public async Task<bool> IsTeacherOfTestAsync(string empcd, int testId)
    {
        if (string.IsNullOrWhiteSpace(empcd)) return false;
        var rows = await _db.ExecuteQueryAsync(@"
            SELECT 1 FROM HRMS.HR_TRAINING_TEST T
              JOIN HRMS.HR_TRAINING_CLASS CL ON CL.ID = T.CLASS_ID
             WHERE T.ID = :TEST_ID
               AND CL.STATUS <> 'DRAFT'
               AND (
                     T.CREATED_BY = :EMPCD1
                     OR EXISTS (
                         SELECT 1 FROM HRMS.HR_TRAINING_CLASS_TEACHER CT
                          WHERE CT.CLASS_ID = T.CLASS_ID
                            AND CT.EMPCD = :EMPCD2
                     )
                   )
               AND ROWNUM = 1",
            r => 1,
            new OracleParameter("TEST_ID", testId),
            new OracleParameter("EMPCD1", empcd),
            new OracleParameter("EMPCD2", empcd));
        return rows.Any();
    }

    // Check user là teacher của session không
    public async Task<bool> IsTeacherOfSessionAsync(string empcd, int sessionId)
    {
        if (string.IsNullOrWhiteSpace(empcd)) return false;
        var rows = await _db.ExecuteQueryAsync(@"
            SELECT 1 FROM HRMS.HR_TRAINING_CLASS_TEACHER CT
              JOIN HRMS.HR_TRAINING_SESSION S ON S.CLASS_ID = CT.CLASS_ID
              JOIN HRMS.HR_TRAINING_CLASS CL ON CL.ID = CT.CLASS_ID
             WHERE S.ID = :SESSION_ID
               AND CT.EMPCD = :EMPCD
               AND CL.STATUS <> 'DRAFT'
               AND ROWNUM = 1",
            r => 1,
            new OracleParameter("SESSION_ID", sessionId),
            new OracleParameter("EMPCD", empcd));
        return rows.Any();
    }

    // GV ĐÚNG NHÓM của buổi — dùng cho thao tác LƯU (xác nhận điểm danh, tải video buổi). HR chốt 10/12/2026:
    // GV nhóm khác (dạy thay) được XEM điểm danh nhưng chỉ lưu được khi HR gán thêm nhóm đó.
    // Buổi chung (GROUP_ID NULL) thì mọi GV của lớp đều qua; GV có dòng "cả lớp" (GROUP_ID NULL) qua mọi buổi.
    public async Task<bool> IsTeacherOfSessionGroupAsync(string empcd, int sessionId)
    {
        if (string.IsNullOrWhiteSpace(empcd)) return false;
        var rows = await _db.ExecuteQueryAsync(@"
            SELECT 1 FROM HRMS.HR_TRAINING_CLASS_TEACHER CT
              JOIN HRMS.HR_TRAINING_SESSION S ON S.CLASS_ID = CT.CLASS_ID
              JOIN HRMS.HR_TRAINING_CLASS CL ON CL.ID = CT.CLASS_ID
             WHERE S.ID = :SESSION_ID
               AND CT.EMPCD = :EMPCD
               AND CL.STATUS <> 'DRAFT'
               AND (S.GROUP_ID IS NULL OR CT.GROUP_ID IS NULL OR CT.GROUP_ID = S.GROUP_ID)
               AND ROWNUM = 1",
            r => 1,
            new OracleParameter("SESSION_ID", sessionId),
            new OracleParameter("EMPCD", empcd));
        return rows.Any();
    }

    // Check user là teacher của QA question không
    public async Task<bool> IsTeacherOfQuestionAsync(string empcd, int questionId)
    {
        if (string.IsNullOrWhiteSpace(empcd)) return false;
        var rows = await _db.ExecuteQueryAsync(@"
            SELECT 1 FROM HRMS.HR_TRAINING_CLASS_TEACHER CT
              JOIN HRMS.HR_TRAINING_QUESTION Q ON Q.CLASS_ID = CT.CLASS_ID
              JOIN HRMS.HR_TRAINING_CLASS CL ON CL.ID = CT.CLASS_ID
             WHERE Q.ID = :QUESTION_ID
               AND CT.EMPCD = :EMPCD
               AND CL.STATUS <> 'DRAFT'
               AND ROWNUM = 1",
            r => 1,
            new OracleParameter("QUESTION_ID", questionId),
            new OracleParameter("EMPCD", empcd));
        return rows.Any();
    }

    // Check user là teacher của material không (level CLASS hoặc SESSION — video từng buổi online
    // không có CLASS_ID trực tiếp, phải join qua HR_TRAINING_SESSION để lấy CLASS_ID).
    public async Task<bool> IsTeacherOfMaterialAsync(string empcd, int materialId)
    {
        if (string.IsNullOrWhiteSpace(empcd)) return false;
        var rows = await _db.ExecuteQueryAsync(@"
            SELECT 1 FROM HRMS.HR_TRAINING_CLASS_TEACHER CT
              JOIN HRMS.HR_TRAINING_MATERIAL M ON M.CLASS_ID = CT.CLASS_ID
              JOIN HRMS.HR_TRAINING_CLASS CL ON CL.ID = CT.CLASS_ID
             WHERE M.ID = :MATERIAL_ID
               AND CT.EMPCD = :EMPCD
               AND CL.STATUS <> 'DRAFT'
               AND ROWNUM = 1
            UNION ALL
            SELECT 1 FROM HRMS.HR_TRAINING_CLASS_TEACHER CT
              JOIN HRMS.HR_TRAINING_MATERIAL M ON M.SESSION_ID IS NOT NULL
              JOIN HRMS.HR_TRAINING_SESSION S ON S.ID = M.SESSION_ID
              JOIN HRMS.HR_TRAINING_CLASS CL ON CL.ID = S.CLASS_ID
             WHERE M.ID = :MATERIAL_ID
               AND CT.CLASS_ID = S.CLASS_ID
               AND CT.EMPCD = :EMPCD
               AND CL.STATUS <> 'DRAFT'
               AND ROWNUM = 1",
            r => 1,
            new OracleParameter("MATERIAL_ID", materialId),
            new OracleParameter("EMPCD", empcd));
        return rows.Any();
    }

    // Check user là teacher của attempt không (test của attempt thuộc lớp teach)
    public async Task<bool> IsTeacherOfAttemptAsync(string empcd, int attemptId)
    {
        if (string.IsNullOrWhiteSpace(empcd)) return false;
        var rows = await _db.ExecuteQueryAsync(@"
            SELECT 1 FROM HRMS.HR_TRAINING_CLASS_TEACHER CT
              JOIN HRMS.HR_TRAINING_TEST T ON T.CLASS_ID = CT.CLASS_ID
              JOIN HRMS.HR_TRAINING_TEST_ATTEMPT A ON A.TEST_ID = T.ID
              JOIN HRMS.HR_TRAINING_CLASS CL ON CL.ID = CT.CLASS_ID
             WHERE A.ID = :ATTEMPT_ID
               AND CT.EMPCD = :EMPCD
               AND CL.STATUS <> 'DRAFT'
               AND ROWNUM = 1",
            r => 1,
            new OracleParameter("ATTEMPT_ID", attemptId),
            new OracleParameter("EMPCD", empcd));
        return rows.Any();
    }

    // Check user là teacher của answer không
    public async Task<bool> IsTeacherOfAnswerAsync(string empcd, int answerId)
    {
        if (string.IsNullOrWhiteSpace(empcd)) return false;
        var rows = await _db.ExecuteQueryAsync(@"
            SELECT 1 FROM HRMS.HR_TRAINING_CLASS_TEACHER CT
              JOIN HRMS.HR_TRAINING_TEST_ANSWER A ON A.ID = :ANSWER_ID
              JOIN HRMS.HR_TRAINING_TEST_ATTEMPT AT ON AT.ID = A.ATTEMPT_ID
              JOIN HRMS.HR_TRAINING_TEST T ON T.ID = AT.TEST_ID
              JOIN HRMS.HR_TRAINING_CLASS CL ON CL.ID = CT.CLASS_ID
             WHERE T.CLASS_ID = CT.CLASS_ID
               AND CT.EMPCD = :EMPCD
               AND CL.STATUS <> 'DRAFT'
               AND ROWNUM = 1",
            r => 1,
            new OracleParameter("ANSWER_ID", answerId),
            new OracleParameter("EMPCD", empcd));
        return rows.Any();
    }

    public OracleService Db => _db;
    public Task<Dictionary<int, string>> GetCourseRolesAsync() => TrainingScopeHelper.GetCourseRolesAsync(_db);
    public Task<string[]?> GetViewerRolesAsync(string? empcd)  => TrainingScopeHelper.GetViewerRolesAsync(_db, empcd);

    // Quyền xem/sửa 1 khóa học / lớp theo ROLE TẠO — xem TrainingScopeHelper.
    public Task<bool> CanAccessCourseAsync(string? empcd, int courseId) => TrainingScopeHelper.CanAccessCourseAsync(_db, empcd, courseId);
    public Task<bool> CanAccessClassAsync(string? empcd, int classId)   => TrainingScopeHelper.CanAccessClassAsync(_db, empcd, classId);
    public Task<bool> CanAccessEntityAsync(string? empcd, string kind, int id) => TrainingScopeHelper.CanAccessEntityAsync(_db, empcd, kind, id);

    // Check user là HR/Admin/CSR/Lean (truy vấn từ database) — CSR và Lean (role phòng ban) có quyền ngang HR cho module Đào tạo.
    public async Task<bool> IsHrOrAdminAsync(string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd)) return false;
        return await DeptRoleHelper.HasAnyRoleAsync(_db, empcd, "HR", "Admin", "CSR", "Lean");
    }

    // Check user hiện đang là teacher của BẤT KỲ Class active nào
    // → dùng cho SideMenuBuilder + trang cá nhân. Cache 5 phút / EMPCD.
    public async Task<bool> IsActiveTeacherAsync(string empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd)) return false;
        var cacheKey = "training_active_teacher_" + empcd;
        if (_cache.TryGetValue<bool>(cacheKey, out var cached)) return cached;

        var rows = await _db.ExecuteQueryAsync(@"
            SELECT 1 FROM HRMS.HR_TRAINING_CLASS_TEACHER T
              JOIN HRMS.HR_TRAINING_CLASS C ON C.ID = T.CLASS_ID
             WHERE T.EMPCD = :EMPCD
               AND (
                    C.STATUS IN ('SCHEDULED','IN_PROGRESS')
                 OR EXISTS (
                        SELECT 1 FROM HRMS.HR_TRAINING_TEST TT
                          JOIN HRMS.HR_TRAINING_TEST_ATTEMPT TA ON TA.TEST_ID = TT.ID
                         WHERE TT.CLASS_ID = C.ID
                           AND TA.STATUS = 'SUBMITTED'
                           AND TA.IS_GRADED = 0
                    )
               )
               AND ROWNUM = 1",
            r => 1, new OracleParameter("EMPCD", empcd));
        var isTeacher = rows.Any();

        _cache.Set(cacheKey, isTeacher, TimeSpan.FromMinutes(5));
        return isTeacher;
    }

    // Invalidate cache khi HR assign / remove teacher
    public void InvalidateActiveTeacher(string empcd)
    {
        if (!string.IsNullOrWhiteSpace(empcd))
        {
            _cache.Remove("training_active_teacher_" + empcd);
        }
    }
}
