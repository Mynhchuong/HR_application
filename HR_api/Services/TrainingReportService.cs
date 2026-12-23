using HR_api.Data;
using HR_api.Models.Training;
using Oracle.ManagedDataAccess.Client;

namespace HR_api.Services;

// Reports §14. Excel export delegate to caller (ClosedXML ở HR_web).
public class TrainingReportService
{
    private readonly OracleService _db;

    public TrainingReportService(OracleService db) { _db = db; }

    // ═══════════════════════════════════════════════════════════════
    //  §14.1 REPORT CLASS — overview + histogram + per-group breakdown
    // ═══════════════════════════════════════════════════════════════

    public async Task<ReportClassModel?> GetClassReportAsync(int classId)
    {
        var meta = (await _db.ExecuteQueryAsync(@"
            SELECT CL.ID, CL.CLASS_NAME, CL.STATUS, CL.START_DATE, CL.END_DATE, CL.DELIVERY_MODE,
                   CO.TITLE COURSE_TITLE,
                   (SELECT EC.CNAME FROM HRMS.HR_TRAINING_CLASS_TEACHER T JOIN HRMS.ECM100 EC ON EC.EMPCD = T.EMPCD WHERE T.CLASS_ID = CL.ID AND T.IS_PRIMARY = 1 AND ROWNUM = 1) AS PRIMARY_TEACHER,
                   (SELECT COUNT(*) FROM HRMS.HR_TRAINING_SESSION S WHERE S.CLASS_ID = CL.ID) AS TOTAL_SESSIONS,
                   (SELECT COUNT(*) FROM HRMS.HR_TRAINING_SESSION S WHERE S.CLASS_ID = CL.ID AND S.STATUS = 'COMPLETED') AS COMPLETED_SESSIONS,
                   (SELECT COUNT(*) FROM HRMS.HR_TRAINING_TEST TT WHERE TT.CLASS_ID = CL.ID) AS TOTAL_TESTS
              FROM HRMS.HR_TRAINING_CLASS CL
              JOIN HRMS.HR_TRAINING_COURSE CO ON CO.ID = CL.COURSE_ID
             WHERE CL.ID = :ID",
            r => new
            {
                ID           = Convert.ToInt32(r["ID"]),
                NAME         = r["CLASS_NAME"]?.ToString() ?? "",
                ST           = r["STATUS"]?.ToString() ?? "",
                DM           = r["DELIVERY_MODE"]?.ToString(),
                COURSE       = r["COURSE_TITLE"]?.ToString() ?? "",
                START_DT     = r["START_DATE"] as DateTime?,
                END_DT       = r["END_DATE"] as DateTime?,
                TEACHER      = r["PRIMARY_TEACHER"]?.ToString(),
                TOT_SESS     = Convert.ToInt32(r["TOTAL_SESSIONS"]),
                COMP_SESS    = Convert.ToInt32(r["COMPLETED_SESSIONS"]),
                TOT_TESTS    = Convert.ToInt32(r["TOTAL_TESTS"])
            }, new OracleParameter("ID", classId))).FirstOrDefault();
        if (meta == null) return null;

        var counts = (await _db.ExecuteQueryAsync(@"
            SELECT
                SUM(CASE WHEN STATUS IN ('ENROLLED','COMPLETED','FAILED') THEN 1 ELSE 0 END) ENROLLED_CNT,   -- sĩ số: lớp chốt xong HV chuyển COMPLETED/FAILED (trước 23/12/2026 ra 0)
                SUM(CASE WHEN SOURCE = 'ASSIGNED'  AND STATUS <> 'REJECTED' THEN 1 ELSE 0 END) ASSIGNED_CNT,
                SUM(CASE WHEN SOURCE = 'SELF_REGISTER' AND STATUS <> 'REJECTED' THEN 1 ELSE 0 END) SELF_CNT,
                SUM(CASE WHEN STATUS = 'DROPPED'   THEN 1 ELSE 0 END) DROPPED_CNT,
                SUM(CASE WHEN STATUS = 'COMPLETED' THEN 1 ELSE 0 END) COMPLETED_CNT,
                SUM(CASE WHEN STATUS = 'FAILED'    THEN 1 ELSE 0 END) FAILED_CNT,
                SUM(CASE WHEN IS_CERTIFIED = 1     THEN 1 ELSE 0 END) CERT_CNT,
                CAST(SUM(CASE WHEN STATUS IN ('ENROLLED','COMPLETED','FAILED') AND ATT >= 100 THEN 1 ELSE 0 END) AS NUMBER(10)) EXC_ATT_CNT,
                CAST(SUM(CASE WHEN STATUS IN ('ENROLLED','COMPLETED','FAILED') AND ATT < 80 THEN 1 ELSE 0 END) AS NUMBER(10)) RISK_ATT_CNT,
                ROUND(AVG(ATT), 2) AVG_ATT,
                ROUND(AVG(FINAL_SCORE), 2) AVG_SC
              FROM (SELECT E.*, CASE WHEN CL.DELIVERY_MODE = 'ONLINE' THEN NULL ELSE E.ATTENDANCE_PERCENT END ATT
                      FROM HRMS.HR_TRAINING_ENROLLMENT E JOIN HRMS.HR_TRAINING_CLASS CL ON CL.ID = E.CLASS_ID)
             WHERE CLASS_ID = :CID",
            r => new
            {
                E = r["ENROLLED_CNT"]  is DBNull ? 0 : Convert.ToInt32(r["ENROLLED_CNT"]),
                A = r["ASSIGNED_CNT"]  is DBNull ? 0 : Convert.ToInt32(r["ASSIGNED_CNT"]),
                S = r["SELF_CNT"]      is DBNull ? 0 : Convert.ToInt32(r["SELF_CNT"]),
                D = r["DROPPED_CNT"]   is DBNull ? 0 : Convert.ToInt32(r["DROPPED_CNT"]),
                C = r["COMPLETED_CNT"] is DBNull ? 0 : Convert.ToInt32(r["COMPLETED_CNT"]),
                F = r["FAILED_CNT"]    is DBNull ? 0 : Convert.ToInt32(r["FAILED_CNT"]),
                CE= r["CERT_CNT"]      is DBNull ? 0 : Convert.ToInt32(r["CERT_CNT"]),
                EA= r["EXC_ATT_CNT"]   is DBNull ? 0 : Convert.ToInt32(r["EXC_ATT_CNT"]),
                RA= r["RISK_ATT_CNT"]  is DBNull ? 0 : Convert.ToInt32(r["RISK_ATT_CNT"]),
                AA= r["AVG_ATT"]       is DBNull ? (decimal?)null : Convert.ToDecimal(r["AVG_ATT"]),
                AS_ = r["AVG_SC"]      is DBNull ? (decimal?)null : Convert.ToDecimal(r["AVG_SC"]),
            }, new OracleParameter("CID", classId))).First();

        // Score histogram (5 buckets 0-2, 2-4, 4-6, 6-8, 8-10)
        var hist = await GetHistogramAsync(classId);

        // Retakes (Thi lại lần 1, 2, 3+)
        var retakes = (await _db.ExecuteQueryAsync(@"
            SELECT 
                SUM(CASE WHEN A.ATTEMPT_NO = 2 THEN 1 ELSE 0 END) R1,
                SUM(CASE WHEN A.ATTEMPT_NO = 3 THEN 1 ELSE 0 END) R2,
                SUM(CASE WHEN A.ATTEMPT_NO >= 4 THEN 1 ELSE 0 END) R3
              FROM HRMS.HR_TRAINING_TEST_ATTEMPT A
              JOIN HRMS.HR_TRAINING_TEST T ON T.ID = A.TEST_ID
             WHERE T.CLASS_ID = :CID",
            r => new
            {
                R1 = r["R1"] is DBNull ? 0 : Convert.ToInt32(r["R1"]),
                R2 = r["R2"] is DBNull ? 0 : Convert.ToInt32(r["R2"]),
                R3 = r["R3"] is DBNull ? 0 : Convert.ToInt32(r["R3"]),
            }, new OracleParameter("CID", classId))).First();

        // Per-group breakdown (nếu Class có group)
        var groups = await _db.ExecuteQueryAsync(@"
            SELECT G.ID GROUP_ID, G.GROUP_NAME,
                   COUNT(CASE WHEN E.STATUS IN ('ENROLLED','COMPLETED','FAILED') THEN 1 END) ENROLLED_CNT,
                   COUNT(CASE WHEN E.STATUS = 'COMPLETED' THEN 1 END) COMPLETED_CNT,
                   COUNT(CASE WHEN E.IS_CERTIFIED = 1     THEN 1 END) CERT_CNT,
                   ROUND(AVG(CASE WHEN CL.DELIVERY_MODE = 'ONLINE' THEN NULL ELSE E.ATTENDANCE_PERCENT END), 2) AVG_ATT
              FROM HRMS.HR_TRAINING_CLASS_GROUP G
              JOIN HRMS.HR_TRAINING_CLASS CL ON CL.ID = G.CLASS_ID
              LEFT JOIN HRMS.HR_TRAINING_ENROLLMENT E ON E.GROUP_ID = G.ID
             WHERE G.CLASS_ID = :CID
             GROUP BY G.ID, G.GROUP_NAME
             ORDER BY G.GROUP_NAME",
            r => new GroupBreakdown
            {
                GROUP_ID       = Convert.ToInt32(r["GROUP_ID"]),
                GROUP_NAME     = r["GROUP_NAME"]?.ToString() ?? "",
                ENROLLED       = Convert.ToInt32(r["ENROLLED_CNT"]),
                COMPLETED      = Convert.ToInt32(r["COMPLETED_CNT"]),
                CERTIFIED      = Convert.ToInt32(r["CERT_CNT"]),
                AVG_ATTENDANCE = r["AVG_ATT"] is DBNull ? null : Convert.ToDecimal(r["AVG_ATT"]),
            }, new OracleParameter("CID", classId));

        return new ReportClassModel
        {
            CLASS_ID              = meta.ID,
            CLASS_NAME            = meta.NAME,
            COURSE_TITLE          = meta.COURSE,
            CLASS_STATUS          = meta.ST,
            DELIVERY_MODE         = meta.DM,
            START_DATE            = meta.START_DT,
            END_DATE              = meta.END_DT,
            PRIMARY_TEACHER_NAME  = meta.TEACHER,
            TOTAL_SESSIONS        = meta.TOT_SESS,
            COMPLETED_SESSIONS   = meta.COMP_SESS,
            TOTAL_TESTS           = meta.TOT_TESTS,
            ENROLLED_COUNT        = counts.E,
            ASSIGNED_COUNT        = counts.A,
            SELF_REGISTER_COUNT   = counts.S,
            DROPPED_COUNT         = counts.D,
            COMPLETED_COUNT       = counts.C,
            FAILED_COUNT          = counts.F,
            CERTIFIED_COUNT       = counts.CE,
            RETAKE_1_COUNT        = retakes.R1,
            RETAKE_2_COUNT        = retakes.R2,
            RETAKE_3_COUNT        = retakes.R3,
            AVG_ATTENDANCE_PERCENT= counts.AA,
            AVG_FINAL_SCORE       = counts.AS_,
            EXCELLENT_ATTENDANCE_COUNT = counts.EA,
            AT_RISK_ATTENDANCE_COUNT   = counts.RA,
            SCORE_HISTOGRAM       = hist,
            GROUP_BREAKDOWN       = groups,
        };
    }

    // ═══════════════════════════════════════════════════════════════
    //  REPORT COURSE — bảng từng lớp thuộc khóa + 1 dòng tổng cộng cả khóa
    // ═══════════════════════════════════════════════════════════════

    public async Task<ReportCourseModel?> GetCourseReportAsync(int courseId)
    {
        var meta = (await _db.ExecuteQueryAsync(@"
            SELECT ID, TITLE FROM HRMS.HR_TRAINING_COURSE WHERE ID = :ID",
            r => new { ID = Convert.ToInt32(r["ID"]), TITLE = r["TITLE"]?.ToString() ?? "" },
            new OracleParameter("ID", courseId))).FirstOrDefault();
        if (meta == null) return null;

        // Từng lớp trong khóa — LEFT JOIN để lớp chưa có ai enroll vẫn hiện dòng (số 0), không bị mất khỏi báo cáo.
        var classes = await _db.ExecuteQueryAsync(@"
            SELECT CL.ID CLASS_ID, CL.CLASS_NAME, CL.STATUS,
                   SUM(CASE WHEN E.STATUS IN ('ENROLLED','COMPLETED','FAILED') THEN 1 ELSE 0 END) ENROLLED_CNT,
                   SUM(CASE WHEN E.SOURCE = 'ASSIGNED'  AND E.STATUS <> 'REJECTED' THEN 1 ELSE 0 END) ASSIGNED_CNT,
                   SUM(CASE WHEN E.SOURCE = 'SELF_REGISTER' AND E.STATUS <> 'REJECTED' THEN 1 ELSE 0 END) SELF_CNT,
                   SUM(CASE WHEN E.STATUS = 'DROPPED'   THEN 1 ELSE 0 END) DROPPED_CNT,
                   SUM(CASE WHEN E.STATUS = 'COMPLETED' THEN 1 ELSE 0 END) COMPLETED_CNT,
                   SUM(CASE WHEN E.STATUS = 'FAILED'    THEN 1 ELSE 0 END) FAILED_CNT,
                   SUM(CASE WHEN E.IS_CERTIFIED = 1     THEN 1 ELSE 0 END) CERT_CNT,
                   ROUND(AVG(CASE WHEN CL.DELIVERY_MODE = 'ONLINE' THEN NULL ELSE E.ATTENDANCE_PERCENT END), 2) AVG_ATT,
                   ROUND(AVG(E.FINAL_SCORE), 2) AVG_SC
              FROM HRMS.HR_TRAINING_CLASS CL
              LEFT JOIN HRMS.HR_TRAINING_ENROLLMENT E ON E.CLASS_ID = CL.ID
             WHERE CL.COURSE_ID = :CID
             GROUP BY CL.ID, CL.CLASS_NAME, CL.STATUS
             ORDER BY CL.CLASS_NAME",
            r => new ReportCourseClassRow
            {
                CLASS_ID              = Convert.ToInt32(r["CLASS_ID"]),
                CLASS_NAME            = r["CLASS_NAME"]?.ToString() ?? "",
                CLASS_STATUS          = r["STATUS"]?.ToString(),
                ENROLLED_COUNT        = r["ENROLLED_CNT"]  is DBNull ? 0 : Convert.ToInt32(r["ENROLLED_CNT"]),
                ASSIGNED_COUNT        = r["ASSIGNED_CNT"]  is DBNull ? 0 : Convert.ToInt32(r["ASSIGNED_CNT"]),
                SELF_REGISTER_COUNT   = r["SELF_CNT"]      is DBNull ? 0 : Convert.ToInt32(r["SELF_CNT"]),
                DROPPED_COUNT         = r["DROPPED_CNT"]   is DBNull ? 0 : Convert.ToInt32(r["DROPPED_CNT"]),
                COMPLETED_COUNT       = r["COMPLETED_CNT"] is DBNull ? 0 : Convert.ToInt32(r["COMPLETED_CNT"]),
                FAILED_COUNT          = r["FAILED_CNT"]    is DBNull ? 0 : Convert.ToInt32(r["FAILED_CNT"]),
                CERTIFIED_COUNT       = r["CERT_CNT"]      is DBNull ? 0 : Convert.ToInt32(r["CERT_CNT"]),
                AVG_ATTENDANCE_PERCENT= r["AVG_ATT"] is DBNull ? (decimal?)null : Convert.ToDecimal(r["AVG_ATT"]),
                AVG_FINAL_SCORE       = r["AVG_SC"]  is DBNull ? (decimal?)null : Convert.ToDecimal(r["AVG_SC"]),
            }, new OracleParameter("CID", courseId));

        // Tổng cộng cả khóa — tính lại AVG trên TOÀN BỘ enrollment của khóa (không phải trung bình
        // cộng các AVG từng lớp, vì các lớp có thể lệch sĩ số nên trung bình-của-trung-bình sẽ sai).
        var total = (await _db.ExecuteQueryAsync(@"
            SELECT
                SUM(CASE WHEN E.STATUS IN ('ENROLLED','COMPLETED','FAILED') THEN 1 ELSE 0 END) ENROLLED_CNT,
                SUM(CASE WHEN E.SOURCE = 'ASSIGNED'  AND E.STATUS <> 'REJECTED' THEN 1 ELSE 0 END) ASSIGNED_CNT,
                SUM(CASE WHEN E.SOURCE = 'SELF_REGISTER' AND E.STATUS <> 'REJECTED' THEN 1 ELSE 0 END) SELF_CNT,
                SUM(CASE WHEN E.STATUS = 'DROPPED'   THEN 1 ELSE 0 END) DROPPED_CNT,
                SUM(CASE WHEN E.STATUS = 'COMPLETED' THEN 1 ELSE 0 END) COMPLETED_CNT,
                SUM(CASE WHEN E.STATUS = 'FAILED'    THEN 1 ELSE 0 END) FAILED_CNT,
                SUM(CASE WHEN E.IS_CERTIFIED = 1     THEN 1 ELSE 0 END) CERT_CNT,
                ROUND(AVG(CASE WHEN CL.DELIVERY_MODE = 'ONLINE' THEN NULL ELSE E.ATTENDANCE_PERCENT END), 2) AVG_ATT,
                ROUND(AVG(E.FINAL_SCORE), 2) AVG_SC
              FROM HRMS.HR_TRAINING_ENROLLMENT E
              JOIN HRMS.HR_TRAINING_CLASS CL ON CL.ID = E.CLASS_ID
             WHERE CL.COURSE_ID = :CID",
            r => new ReportCourseClassRow
            {
                CLASS_ID              = null,
                CLASS_NAME            = "TỔNG CỘNG",
                CLASS_STATUS          = null,
                ENROLLED_COUNT        = r["ENROLLED_CNT"]  is DBNull ? 0 : Convert.ToInt32(r["ENROLLED_CNT"]),
                ASSIGNED_COUNT        = r["ASSIGNED_CNT"]  is DBNull ? 0 : Convert.ToInt32(r["ASSIGNED_CNT"]),
                SELF_REGISTER_COUNT   = r["SELF_CNT"]      is DBNull ? 0 : Convert.ToInt32(r["SELF_CNT"]),
                DROPPED_COUNT         = r["DROPPED_CNT"]   is DBNull ? 0 : Convert.ToInt32(r["DROPPED_CNT"]),
                COMPLETED_COUNT       = r["COMPLETED_CNT"] is DBNull ? 0 : Convert.ToInt32(r["COMPLETED_CNT"]),
                FAILED_COUNT          = r["FAILED_CNT"]    is DBNull ? 0 : Convert.ToInt32(r["FAILED_CNT"]),
                CERTIFIED_COUNT       = r["CERT_CNT"]      is DBNull ? 0 : Convert.ToInt32(r["CERT_CNT"]),
                AVG_ATTENDANCE_PERCENT= r["AVG_ATT"] is DBNull ? (decimal?)null : Convert.ToDecimal(r["AVG_ATT"]),
                AVG_FINAL_SCORE       = r["AVG_SC"]  is DBNull ? (decimal?)null : Convert.ToDecimal(r["AVG_SC"]),
            }, new OracleParameter("CID", courseId))).First();

        // Danh sách học viên đậu (COMPLETED) / rớt (FAILED) cộng dồn cả khóa — kèm dept/line/work + lớp đã học.
        async Task<List<ReportCourseStudentRow>> GetStudentsByStatusAsync(string status) => await _db.ExecuteQueryAsync(@"
            SELECT E.EMPCD, CL.CLASS_NAME,
                   (SELECT CNAME FROM HRMS.ECM100 WHERE EMPCD = E.EMPCD AND ROWNUM = 1) AS EMP_NAME,
                   (SELECT B.DEPTNM FROM HRMS.ECM100 EX JOIN HRMS.EAM410 B
                      ON B.DEPTCD = EX.DEPTCD AND B.LINECD = EX.LINECD AND B.WORKCD = EX.WORKCD
                    WHERE EX.EMPCD = E.EMPCD AND ROWNUM = 1) AS DEPT_NAME,
                   (SELECT B.TEAMNM FROM HRMS.ECM100 EX JOIN HRMS.EAM410 B
                      ON B.DEPTCD = EX.DEPTCD AND B.LINECD = EX.LINECD AND B.WORKCD = EX.WORKCD
                    WHERE EX.EMPCD = E.EMPCD AND ROWNUM = 1) AS LINE_NAME,
                   (SELECT B.WORKNM FROM HRMS.ECM100 EX JOIN HRMS.EAM410 B
                      ON B.DEPTCD = EX.DEPTCD AND B.LINECD = EX.LINECD AND B.WORKCD = EX.WORKCD
                    WHERE EX.EMPCD = E.EMPCD AND ROWNUM = 1) AS WORK_NAME
              FROM HRMS.HR_TRAINING_ENROLLMENT E
              JOIN HRMS.HR_TRAINING_CLASS CL ON CL.ID = E.CLASS_ID
             WHERE CL.COURSE_ID = :CID AND E.STATUS = :STATUS
             ORDER BY CL.CLASS_NAME, E.EMPCD",
            r => new ReportCourseStudentRow
            {
                EMPCD      = r["EMPCD"]?.ToString() ?? "",
                EMP_NAME   = r["EMP_NAME"] as string,
                CLASS_NAME = r["CLASS_NAME"]?.ToString() ?? "",
                DEPT_NAME  = r["DEPT_NAME"] as string,
                LINE_NAME  = r["LINE_NAME"] as string,
                WORK_NAME  = r["WORK_NAME"] as string,
            },
            new OracleParameter("CID", courseId),
            new OracleParameter("STATUS", status));

        var passed = await GetStudentsByStatusAsync("COMPLETED");
        var failed = await GetStudentsByStatusAsync("FAILED");

        return new ReportCourseModel
        {
            COURSE_ID       = meta.ID,
            COURSE_TITLE    = meta.TITLE,
            CLASSES         = classes,
            TOTAL           = total,
            PASSED_STUDENTS = passed,
            FAILED_STUDENTS = failed,
        };
    }

    // Histogram điểm final test (§14.1). Chia theo % của MAX_SCORE — 5 buckets 20% mỗi bucket.
    private async Task<List<ScoreBucket>> GetHistogramAsync(int classId)
    {
        var rows = await _db.ExecuteQueryAsync(@"
            SELECT A.SCORE, A.MAX_SCORE
              FROM HRMS.HR_TRAINING_TEST_ATTEMPT A
              JOIN HRMS.HR_TRAINING_TEST T ON T.ID = A.TEST_ID
              JOIN HRMS.HR_TRAINING_CLASS CL ON CL.ID = T.CLASS_ID
             WHERE CL.ID = :CID
               AND CL.FINAL_TEST_ID = T.ID
               AND A.IS_GRADED = 1
               AND A.SCORE IS NOT NULL",
            r => new
            {
                SC = Convert.ToDecimal(r["SCORE"]),
                MX = r["MAX_SCORE"] is DBNull ? 0m : Convert.ToDecimal(r["MAX_SCORE"]),
            }, new OracleParameter("CID", classId));

        var buckets = new int[5];   // 0-2, 2-4, 4-6, 6-8, 8-10 (scaled to 10)
        foreach (var r in rows)
        {
            var pct = r.MX > 0 ? (r.SC / r.MX) * 10m : 0m;
            var idx = pct >= 10m ? 4 : (int)Math.Floor((double)pct / 2);
            if (idx < 0) idx = 0;
            if (idx > 4) idx = 4;
            buckets[idx]++;
        }

        var labels = new[] { "0-2", "2-4", "4-6", "6-8", "8-10" };
        return labels.Select((l, i) => new ScoreBucket { LABEL = l, COUNT = buckets[i] }).ToList();
    }

    // ═══════════════════════════════════════════════════════════════
    //  §14.2 REPORT ATTENDANCE — matrix EMPCD × Session (group filtered)
    // ═══════════════════════════════════════════════════════════════

    public async Task<ReportAttendanceMatrix> GetAttendanceMatrixAsync(int classId)
    {
        // Lớp ONLINE không điểm danh (xem hết video mới được thi) → không tính / không ghi % chuyên cần.
        // Trước 23/12/2026 trang này ghi 0% vào ENROLLMENT → chứng chỉ online in "Chuyên cần 0.0%".
        bool isOnline = (await _db.ExecuteQueryAsync(
            "SELECT DELIVERY_MODE FROM HRMS.HR_TRAINING_CLASS WHERE ID = :CID",
            r => r["DELIVERY_MODE"]?.ToString(), new OracleParameter("CID", classId))).FirstOrDefault() == "ONLINE";
        var sessions = await _db.ExecuteQueryAsync(@"
            SELECT S.ID, S.SESSION_NO, S.SESSION_DATE, S.TOPIC, S.STATUS,
                   S.GROUP_ID, G.GROUP_NAME
              FROM HRMS.HR_TRAINING_SESSION S
              LEFT JOIN HRMS.HR_TRAINING_CLASS_GROUP G ON G.ID = S.GROUP_ID
             WHERE S.CLASS_ID = :CID
             ORDER BY S.SESSION_DATE, S.START_TIME",
            r => new AttendanceMatrixSession
            {
                SESSION_ID     = Convert.ToInt32(r["ID"]),
                SESSION_NO     = Convert.ToInt32(r["SESSION_NO"]),
                SESSION_DATE   = Convert.ToDateTime(r["SESSION_DATE"]),
                TOPIC          = r["TOPIC"] as string,
                SESSION_STATUS = r["STATUS"]?.ToString() ?? "",
                GROUP_ID       = r["GROUP_ID"] is DBNull ? null : Convert.ToInt32(r["GROUP_ID"]),
                GROUP_NAME     = r["GROUP_NAME"] as string,
            }, new OracleParameter("CID", classId));

        var studentRows = await _db.ExecuteQueryAsync(@"
            SELECT E.EMPCD, EC.CNAME EMP_NAME, E.GROUP_ID, G.GROUP_NAME, E.ATTENDANCE_PERCENT
              FROM HRMS.HR_TRAINING_ENROLLMENT E
              LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = E.EMPCD
              LEFT JOIN HRMS.HR_TRAINING_CLASS_GROUP G ON G.ID = E.GROUP_ID
             WHERE E.CLASS_ID = :CID
               AND E.STATUS IN ('ENROLLED','COMPLETED','FAILED','DROPPED')
             ORDER BY E.EMPCD",
            r => new
            {
                EMPCD   = r["EMPCD"]?.ToString() ?? "",
                NAME    = r["EMP_NAME"] as string,
                GID     = r["GROUP_ID"] is DBNull ? (int?)null : Convert.ToInt32(r["GROUP_ID"]),
                GNAME   = r["GROUP_NAME"] as string,
                ATT_PCT = r["ATTENDANCE_PERCENT"] is DBNull ? (decimal?)null : Convert.ToDecimal(r["ATTENDANCE_PERCENT"]),
            }, new OracleParameter("CID", classId));

        // Fetch all attendance rows once (avoid N+1) — kèm CHECKIN_TIME để biết dòng nào do học viên
        // TỰ bấm điểm danh qua app (khác với giáo viên chọn giùm), phục vụ minh bạch/công bằng khi tra soát.
        var attendances = await _db.ExecuteQueryAsync(@"
            SELECT A.SESSION_ID, A.EMPCD, A.STATUS, A.CHECKIN_TIME, A.TEACHER_CONFIRMED
              FROM HRMS.HR_TRAINING_ATTENDANCE A
              JOIN HRMS.HR_TRAINING_SESSION S ON S.ID = A.SESSION_ID
             WHERE S.CLASS_ID = :CID",
            r => new
            {
                SID       = Convert.ToInt32(r["SESSION_ID"]),
                EMPCD     = r["EMPCD"]?.ToString() ?? "",
                ST        = r["STATUS"]?.ToString() ?? "",
                SELF_CI   = r["CHECKIN_TIME"] != DBNull.Value,
                CONFIRMED = r["TEACHER_CONFIRMED"] is DBNull ? 0 : Convert.ToInt32(r["TEACHER_CONFIRMED"]),
            }, new OracleParameter("CID", classId));
        var byKey = attendances.ToDictionary(a => (a.SID, a.EMPCD), a => a.ST);
        var selfCheckinByKey = attendances.ToDictionary(a => (a.SID, a.EMPCD), a => a.SELF_CI);
        var confirmedByKey = attendances.ToDictionary(a => (a.SID, a.EMPCD), a => a.CONFIRMED == 1);

        var students = new List<AttendanceMatrixStudent>();
        foreach (var s in studentRows)
        {
            var m = new AttendanceMatrixStudent
            {
                EMPCD      = s.EMPCD,
                EMP_NAME   = s.NAME,
                GROUP_ID   = s.GID,
                GROUP_NAME = s.GNAME,
            };

            int totalHeldSessions = 0;
            int presentSessions = 0;

            foreach (var sess in sessions)
            {
                // Session không thuộc scope học viên (khác group + session không phải global) → ""
                if (sess.GROUP_ID.HasValue && sess.GROUP_ID != s.GID)
                {
                    m.STATUS_PER_SESSION[sess.SESSION_ID] = "";
                    m.SELF_CHECKIN_PER_SESSION[sess.SESSION_ID] = false;
                    continue;
                }

                var status = byKey.TryGetValue((sess.SESSION_ID, s.EMPCD), out var stVal) ? stVal : "";
                m.STATUS_PER_SESSION[sess.SESSION_ID] = status;
                m.SELF_CHECKIN_PER_SESSION[sess.SESSION_ID] =
                    selfCheckinByKey.TryGetValue((sess.SESSION_ID, s.EMPCD), out var ci) && ci;

                // Đếm số buổi đã diễn ra hoặc đã có điểm danh cho học viên này
                if (!string.IsNullOrEmpty(status) || sess.SESSION_STATUS == "COMPLETED")
                {
                    totalHeldSessions++;
                    // Chỉ tính "có mặt" khi GV đã xác nhận (TEACHER_CONFIRMED=1) — khớp đúng công thức
                    // ComputeAttendancePercentAsync dùng lúc chốt lớp. Tự điểm danh qua app chưa được
                    // GV xác nhận KHÔNG được tính là có mặt, tránh HR thấy % chuyên cần ảo cao hơn thật.
                    bool isConfirmed = confirmedByKey.TryGetValue((sess.SESSION_ID, s.EMPCD), out var cf) && cf;
                    if (isConfirmed && (status == "PRESENT" || status == "LATE" || status == "EXCUSED"))
                    {
                        presentSessions++;
                    }
                }
            }

            // Tính tỷ lệ % điểm danh thời gian thực:
            // 1. Nếu đã có buổi học diễn ra (totalHeldSessions > 0), tính % = (số buổi có mặt / tổng số buổi đã học) * 100%.
            // 2. Nếu chưa có buổi nào diễn ra nhưng DB đã có lưu ATTENDANCE_PERCENT, dùng DB value.
            if (isOnline)
            {
                m.ATTENDANCE_PERCENT = null;
                students.Add(m);
                continue;
            }
            if (totalHeldSessions > 0)
            {
                m.ATTENDANCE_PERCENT = Math.Round((decimal)presentSessions * 100m / totalHeldSessions, 1);
            }
            else if (s.ATT_PCT.HasValue)
            {
                m.ATTENDANCE_PERCENT = s.ATT_PCT.Value;
            }
            else
            {
                m.ATTENDANCE_PERCENT = 0m;
            }

            // Đồng bộ lại ATTENDANCE_PERCENT vào DB HR_TRAINING_ENROLLMENT nếu có thay đổi hoặc đang NULL
            if (!s.ATT_PCT.HasValue || s.ATT_PCT.Value != m.ATTENDANCE_PERCENT)
            {
                await _db.ExecuteNonQueryAsync(@"
                    UPDATE HRMS.HR_TRAINING_ENROLLMENT
                       SET ATTENDANCE_PERCENT = :ATT
                     WHERE CLASS_ID = :CID AND EMPCD = :EMP",
                    new OracleParameter("ATT", m.ATTENDANCE_PERCENT ?? 0m),
                    new OracleParameter("CID", classId),
                    new OracleParameter("EMP", m.EMPCD));
            }

            students.Add(m);
        }

        return new ReportAttendanceMatrix { SESSIONS = sessions, STUDENTS = students, IS_ONLINE = isOnline };
    }

    // ═══════════════════════════════════════════════════════════════
    //  §14.3 REPORT TEST — scores + top 5 wrong questions
    // ═══════════════════════════════════════════════════════════════

    // Màn hình kết quả TRỰC TIẾP (18/12/2026, user): GV mở trang chiếu lên màn hình, học viên nộp bài là hiện ngay —
    // họ tên, số thẻ, ảnh, điểm 8/10, giờ hoàn thành; làm lại thì ghi "Lần 2". Chỉ đọc. Trang web hỏi lại mỗi 3 giây.
    public async Task<object?> GetTestLiveAsync(int testId)
    {
        var meta = (await _db.ExecuteQueryAsync(@"
            SELECT T.ID, T.TITLE, T.PASS_SCORE, T.STATUS, T.CLASS_ID, C.CLASS_NAME, T.AVAILABLE_FROM, T.AVAILABLE_TO, T.DURATION_MINUTES,
                   (SELECT COUNT(*) FROM HRMS.HR_TRAINING_ENROLLMENT E
                     WHERE E.CLASS_ID = T.CLASS_ID AND E.STATUS IN ('ENROLLED','COMPLETED','FAILED')) ENROLLED
              FROM HRMS.HR_TRAINING_TEST T
              LEFT JOIN HRMS.HR_TRAINING_CLASS C ON C.ID = T.CLASS_ID
             WHERE T.ID = :ID",
            r => new
            {
                ID         = Convert.ToInt32(r["ID"]),
                TITLE      = r["TITLE"]?.ToString() ?? "",
                PASS_SCORE = r["PASS_SCORE"] is DBNull ? (decimal?)null : Convert.ToDecimal(r["PASS_SCORE"]),
                STATUS     = r["STATUS"]?.ToString() ?? "",
                CLASS_ID   = r["CLASS_ID"] is DBNull ? (int?)null : Convert.ToInt32(r["CLASS_ID"]),
                CLASS_NAME = r["CLASS_NAME"] as string,
                ENROLLED   = Convert.ToInt32(r["ENROLLED"]),
                AVAILABLE_FROM   = r["AVAILABLE_FROM"] as DateTime?,   // giờ mở bài — hiện trên màn hình để so với giờ nộp
                AVAILABLE_TO     = r["AVAILABLE_TO"]   as DateTime?,
                DURATION_MINUTES = r["DURATION_MINUTES"] is DBNull ? (int?)null : Convert.ToInt32(r["DURATION_MINUTES"]),
            }, new OracleParameter("ID", testId))).FirstOrDefault();
        if (meta == null) return null;

        var items = await _db.ExecuteQueryAsync(@"
            SELECT A.ID, A.EMPCD, EC.CNAME EMP_NAME, A.ATTEMPT_NO, A.SCORE, A.MAX_SCORE, A.IS_PASS, A.IS_GRADED, A.START_DT, A.SUBMIT_DT
              FROM HRMS.HR_TRAINING_TEST_ATTEMPT A
              LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = A.EMPCD
             WHERE A.TEST_ID = :TID AND A.SUBMIT_DT IS NOT NULL
             ORDER BY A.SUBMIT_DT DESC, A.ID DESC",
            r => new
            {
                ID         = Convert.ToInt64(r["ID"]),
                EMPCD      = r["EMPCD"]?.ToString() ?? "",
                EMP_NAME   = r["EMP_NAME"] as string,
                ATTEMPT_NO = r["ATTEMPT_NO"] is DBNull ? 1 : Convert.ToInt32(r["ATTEMPT_NO"]),
                SCORE      = r["SCORE"]     is DBNull ? (decimal?)null : Convert.ToDecimal(r["SCORE"]),
                MAX_SCORE  = r["MAX_SCORE"] is DBNull ? (decimal?)null : Convert.ToDecimal(r["MAX_SCORE"]),
                IS_PASS    = r["IS_PASS"]   is DBNull ? (int?)null : Convert.ToInt32(r["IS_PASS"]),
                IS_GRADED  = r["IS_GRADED"] is DBNull || Convert.ToInt32(r["IS_GRADED"]) == 1,
                START_DT   = r["START_DT"]  as DateTime?,
                SUBMIT_DT  = r["SUBMIT_DT"] as DateTime?,
            }, new OracleParameter("TID", testId));

        return new { TEST = meta, ITEMS = items };
    }

    public async Task<ReportTestModel?> GetTestReportAsync(int testId)
    {
        var meta = (await _db.ExecuteQueryAsync(@"
            SELECT ID, TITLE, PASS_SCORE FROM HRMS.HR_TRAINING_TEST WHERE ID = :ID",
            r => new
            {
                ID    = Convert.ToInt32(r["ID"]),
                TITLE = r["TITLE"]?.ToString() ?? "",
                PASS  = r["PASS_SCORE"] is DBNull ? (decimal?)null : Convert.ToDecimal(r["PASS_SCORE"]),
            }, new OracleParameter("ID", testId))).FirstOrDefault();
        if (meta == null) return null;

        var attempts = await _db.ExecuteQueryAsync(@"
            SELECT A.EMPCD, EC.CNAME EMP_NAME, A.ATTEMPT_NO, A.SCORE, A.MAX_SCORE, A.IS_PASS, A.STATUS, A.SUBMIT_DT,
                   (SELECT COUNT(*) FROM HRMS.HR_TRAINING_RETAKE_GRANT G
                     WHERE G.TEST_ID = A.TEST_ID AND G.EMPCD = A.EMPCD AND G.STATUS = 'PENDING') AS PENDING_GRANT_CNT
              FROM HRMS.HR_TRAINING_TEST_ATTEMPT A
              LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = A.EMPCD
             WHERE A.TEST_ID = :TID
             ORDER BY A.EMPCD, A.ATTEMPT_NO",
            r => new TestScoreItem
            {
                EMPCD      = r["EMPCD"]?.ToString() ?? "",
                EMP_NAME   = r["EMP_NAME"] as string,
                ATTEMPT_NO = Convert.ToInt32(r["ATTEMPT_NO"]),
                SCORE      = r["SCORE"]     is DBNull ? null : Convert.ToDecimal(r["SCORE"]),
                MAX_SCORE  = r["MAX_SCORE"] is DBNull ? null : Convert.ToDecimal(r["MAX_SCORE"]),
                IS_PASS    = r["IS_PASS"]   is DBNull ? null : Convert.ToInt32(r["IS_PASS"]),
                STATUS     = r["STATUS"]?.ToString() ?? "",
                SUBMIT_DT  = r["SUBMIT_DT"] as DateTime?,
                HAS_PENDING_GRANT = Convert.ToInt32(r["PENDING_GRANT_CNT"]) > 0,
            }, new OracleParameter("TID", testId));

        // Mọi câu có người làm (chỉ tính auto-grade SINGLE/MULTI/YESNO/DROPDOWN), kèm chi tiết TỪNG
        // học viên sai câu nào — query 1 lần lấy hết rồi group ở C# (tránh N+1 theo từng câu hỏi).
        // Sai = POINTS_AWARDED = 0 (chấm auto set 0 nếu wrong).
        var wrongDetailRows = await _db.ExecuteQueryAsync(@"
            SELECT Q.ID QID, Q.QUESTION_TEXT, Q.QUESTION_TYPE, AT.EMPCD, EC.CNAME EMP_NAME, AT.ATTEMPT_NO,
                   CASE WHEN NVL(AN.POINTS_AWARDED,0) = 0 THEN 1 ELSE 0 END IS_WRONG
              FROM HRMS.HR_TRAINING_TEST_QUESTION Q
              JOIN HRMS.HR_TRAINING_TEST_ANSWER AN ON AN.QUESTION_ID = Q.ID
              JOIN HRMS.HR_TRAINING_TEST_ATTEMPT AT ON AT.ID = AN.ATTEMPT_ID
              LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = AT.EMPCD
             WHERE Q.TEST_ID = :TID
               AND Q.QUESTION_TYPE <> 'TEXT'",
            r => new
            {
                QID        = Convert.ToInt32(r["QID"]),
                QTEXT      = r["QUESTION_TEXT"]?.ToString() ?? "",
                QTYPE      = r["QUESTION_TYPE"]?.ToString() ?? "",
                EMPCD      = r["EMPCD"]?.ToString() ?? "",
                EMP_NAME   = r["EMP_NAME"] as string,
                ATTEMPT_NO = Convert.ToInt32(r["ATTEMPT_NO"]),
                IS_WRONG   = Convert.ToInt32(r["IS_WRONG"]) == 1,
            }, new OracleParameter("TID", testId));

        var topWrong = wrongDetailRows
            .GroupBy(x => new { x.QID, x.QTEXT, x.QTYPE })
            .Select(g => new TestWrongItem
            {
                QUESTION_ID   = g.Key.QID,
                QUESTION_TEXT = g.Key.QTEXT,
                QUESTION_TYPE = g.Key.QTYPE,
                ATTEMPT_COUNT = g.Count(),
                WRONG_COUNT   = g.Count(x => x.IS_WRONG),
                WRONG_PERCENT = g.Count() > 0 ? Math.Round(100m * g.Count(x => x.IS_WRONG) / g.Count(), 2) : 0,
                WRONG_STUDENTS = g.Where(x => x.IS_WRONG)
                                  .Select(x => new WrongStudentItem { EMPCD = x.EMPCD, EMP_NAME = x.EMP_NAME, ATTEMPT_NO = x.ATTEMPT_NO })
                                  .OrderBy(x => x.EMPCD)
                                  .ToList(),
            })
            .Where(x => x.WRONG_COUNT > 0)
            .OrderByDescending(x => x.WRONG_COUNT)
            .ThenByDescending(x => x.ATTEMPT_COUNT)
            .ToList();

        // Toàn bộ đáp án của mọi học viên (kể cả câu đúng, kể cả TEXT tự luận) — cho giảng viên
        // xuất Excel xem hết chứ không chỉ câu sai như TOP_WRONG_QUESTIONS.
        var optionRows = await _db.ExecuteQueryAsync(@"
            SELECT O.ID OID, O.OPTION_TEXT
              FROM HRMS.HR_TRAINING_TEST_OPTION O
              JOIN HRMS.HR_TRAINING_TEST_QUESTION Q ON Q.ID = O.QUESTION_ID
             WHERE Q.TEST_ID = :TID",
            r => new { OID = Convert.ToInt32(r["OID"]), TEXT = r["OPTION_TEXT"]?.ToString() ?? "" },
            new OracleParameter("TID", testId));
        var optionTextById = optionRows.ToDictionary(o => o.OID, o => o.TEXT);

        var allAnswerRows = await _db.ExecuteQueryAsync(@"
            SELECT Q.ID QID, Q.QUESTION_TEXT, Q.QUESTION_TYPE, Q.DISPLAY_ORDER,
                   AT.EMPCD, EC.CNAME EMP_NAME, AT.ATTEMPT_NO,
                   AN.ANSWER_OPTION_IDS, AN.ANSWER_TEXT,
                   CASE WHEN Q.QUESTION_TYPE <> 'TEXT' AND NVL(AN.POINTS_AWARDED,0) = 0 THEN 1 ELSE 0 END IS_WRONG
              FROM HRMS.HR_TRAINING_TEST_QUESTION Q
              JOIN HRMS.HR_TRAINING_TEST_ANSWER AN ON AN.QUESTION_ID = Q.ID
              JOIN HRMS.HR_TRAINING_TEST_ATTEMPT AT ON AT.ID = AN.ATTEMPT_ID
              LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = AT.EMPCD
             WHERE Q.TEST_ID = :TID",
            r => new
            {
                QID        = Convert.ToInt32(r["QID"]),
                QTEXT      = r["QUESTION_TEXT"]?.ToString() ?? "",
                QTYPE      = r["QUESTION_TYPE"]?.ToString() ?? "",
                ORD        = Convert.ToInt32(r["DISPLAY_ORDER"]),
                EMPCD      = r["EMPCD"]?.ToString() ?? "",
                EMP_NAME   = r["EMP_NAME"] as string,
                ATTEMPT_NO = Convert.ToInt32(r["ATTEMPT_NO"]),
                OPT_IDS    = r["ANSWER_OPTION_IDS"] as string,
                TEXT_VAL   = r["ANSWER_TEXT"] as string,
                IS_WRONG   = Convert.ToInt32(r["IS_WRONG"]) == 1,
            }, new OracleParameter("TID", testId));

        var allAnswers = allAnswerRows
            .Select(x =>
            {
                string display;
                List<string> selectedTexts = new();
                if (x.QTYPE == "TEXT")
                {
                    display = x.TEXT_VAL ?? "";
                }
                else
                {
                    var ids = (x.OPT_IDS ?? "")
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    selectedTexts = ids
                        .Select(s => int.TryParse(s, out var oid) && optionTextById.TryGetValue(oid, out var t) ? t : null)
                        .Where(t => t != null)
                        .Select(t => t!)
                        .ToList();
                    display = string.Join(" + ", selectedTexts);
                }
                return new TestAllAnswerItem
                {
                    QUESTION_ID    = x.QID,
                    QUESTION_TEXT  = x.QTEXT,
                    QUESTION_TYPE  = x.QTYPE,
                    DISPLAY_ORDER  = x.ORD,
                    EMPCD          = x.EMPCD,
                    EMP_NAME       = x.EMP_NAME,
                    SELECTED_OPTION_TEXTS = selectedTexts,
                    ATTEMPT_NO     = x.ATTEMPT_NO,
                    ANSWER_DISPLAY = display,
                    IS_WRONG       = x.IS_WRONG,
                };
            })
            .OrderBy(x => x.DISPLAY_ORDER).ThenBy(x => x.EMPCD).ThenBy(x => x.ATTEMPT_NO)
            .ToList();

        var scores = attempts.Where(a => a.SCORE.HasValue).Select(a => a.SCORE!.Value).ToList();
        // Đếm ĐẬU/RỚT theo học viên duy nhất (không đếm trùng khi có nhiều lần thi do được cấp
        // thi lại) — đậu nếu có ÍT NHẤT 1 lần thi IS_PASS=1 (điểm cao nhất tính).
        var byStudent = attempts.GroupBy(a => a.EMPCD).ToList();
        return new ReportTestModel
        {
            TEST_ID      = meta.ID,
            TEST_TITLE   = meta.TITLE,
            PASS_SCORE   = meta.PASS,
            ATTEMPT_COUNT= attempts.Count,
            PASS_COUNT   = byStudent.Count(g => g.Any(a => a.IS_PASS == 1)),
            FAIL_COUNT   = byStudent.Count(g => g.All(a => a.IS_PASS != 1) && g.Any(a => a.IS_PASS != null)),
            RETAKE_1_COUNT = attempts.Count(a => a.ATTEMPT_NO == 2),
            RETAKE_2_COUNT = attempts.Count(a => a.ATTEMPT_NO == 3),
            RETAKE_3_COUNT = attempts.Count(a => a.ATTEMPT_NO >= 4),
            AVG_SCORE    = scores.Count > 0 ? Math.Round(scores.Average(), 2) : null,
            MAX_SCORE    = scores.Count > 0 ? scores.Max() : null,
            MIN_SCORE    = scores.Count > 0 ? scores.Min() : null,
            SCORES       = attempts,
            TOP_WRONG_QUESTIONS = topWrong,
            ALL_ANSWERS  = allAnswers,
        };
    }
}
