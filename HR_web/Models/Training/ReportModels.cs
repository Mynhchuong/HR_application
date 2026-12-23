namespace HR_web.Models.Training;

// Mirror của HR_api Models/Training/ReportModels.cs — nhận từ API

public class ReportClassModel
{
    public int    CLASS_ID { get; set; }
    public string? DELIVERY_MODE { get; set; }   // ONLINE: không điểm danh → chuyên cần để trống
    public string CLASS_NAME { get; set; } = "";
    public string COURSE_TITLE { get; set; } = "";
    public string? CLASS_STATUS { get; set; }
    public DateTime? START_DATE { get; set; }
    public DateTime? END_DATE { get; set; }
    public string? PRIMARY_TEACHER_NAME { get; set; }
    public int    TOTAL_SESSIONS { get; set; }
    public int    COMPLETED_SESSIONS { get; set; }
    public int    TOTAL_TESTS { get; set; }

    public int    ENROLLED_COUNT { get; set; }
    public int    ASSIGNED_COUNT { get; set; }
    public int    SELF_REGISTER_COUNT { get; set; }
    public int    DROPPED_COUNT { get; set; }
    public int    COMPLETED_COUNT { get; set; }
    public int    FAILED_COUNT { get; set; }
    public int    CERTIFIED_COUNT { get; set; }
    public int    RETAKE_1_COUNT { get; set; }
    public int    RETAKE_2_COUNT { get; set; }
    public int    RETAKE_3_COUNT { get; set; }

    public decimal? AVG_ATTENDANCE_PERCENT { get; set; }
    public decimal? AVG_FINAL_SCORE { get; set; }
    public int    EXCELLENT_ATTENDANCE_COUNT { get; set; }
    public int    AT_RISK_ATTENDANCE_COUNT { get; set; }
    public List<ScoreBucket> SCORE_HISTOGRAM { get; set; } = new();
    public List<GroupBreakdown> GROUP_BREAKDOWN { get; set; } = new();
}
public class ScoreBucket { public string LABEL { get; set; } = ""; public int COUNT { get; set; } }
public class GroupBreakdown
{
    public int?   GROUP_ID { get; set; }
    public string GROUP_NAME { get; set; } = "";
    public int    ENROLLED { get; set; }
    public int    COMPLETED { get; set; }
    public int    CERTIFIED { get; set; }
    public decimal? AVG_ATTENDANCE { get; set; }
}

// Report cấp Khóa học — bảng liệt kê từng lớp thuộc khóa + 1 dòng tổng cộng cộng dồn cả khóa.
public class ReportCourseModel
{
    public int    COURSE_ID { get; set; }
    public string COURSE_TITLE { get; set; } = "";
    public List<ReportCourseClassRow> CLASSES { get; set; } = new();
    public ReportCourseClassRow TOTAL { get; set; } = new();
    public List<ReportCourseStudentRow> PASSED_STUDENTS { get; set; } = new();
    public List<ReportCourseStudentRow> FAILED_STUDENTS { get; set; } = new();
}

public class ReportCourseStudentRow
{
    public string  EMPCD      { get; set; } = "";
    public string? EMP_NAME   { get; set; }
    public string? DEPT_NAME  { get; set; }
    public string? LINE_NAME  { get; set; }
    public string? WORK_NAME  { get; set; }
    public string  CLASS_NAME { get; set; } = "";
}

public class ReportCourseClassRow
{
    public int?    CLASS_ID { get; set; }
    public string  CLASS_NAME { get; set; } = "";
    public string? CLASS_STATUS { get; set; }
    public int     ENROLLED_COUNT { get; set; }
    public int     ASSIGNED_COUNT { get; set; }
    public int     SELF_REGISTER_COUNT { get; set; }
    public int     DROPPED_COUNT { get; set; }
    public int     COMPLETED_COUNT { get; set; }
    public int     FAILED_COUNT { get; set; }
    public int     CERTIFIED_COUNT { get; set; }
    public decimal? AVG_ATTENDANCE_PERCENT { get; set; }
    public decimal? AVG_FINAL_SCORE { get; set; }
}

public class ReportCourseResponse { public bool success { get; set; } public string? message { get; set; } public ReportCourseModel? data { get; set; } }

public class ReportAttendanceMatrix
{
    public List<AttendanceMatrixSession> SESSIONS { get; set; } = new();
    public List<AttendanceMatrixStudent> STUDENTS { get; set; } = new();
    public bool IS_ONLINE { get; set; }   // lớp online không điểm danh → % chuyên cần để trống
}
public class AttendanceMatrixSession
{
    public int    SESSION_ID { get; set; }
    public int    SESSION_NO { get; set; }
    public DateTime SESSION_DATE { get; set; }
    public string? TOPIC { get; set; }
    public string SESSION_STATUS { get; set; } = "";
    public int?   GROUP_ID { get; set; }
    public string? GROUP_NAME { get; set; }
}
public class AttendanceMatrixStudent
{
    public string EMPCD { get; set; } = "";
    public string? EMP_NAME { get; set; }
    public int?   GROUP_ID { get; set; }
    public string? GROUP_NAME { get; set; }
    public decimal? ATTENDANCE_PERCENT { get; set; }
    public Dictionary<string, string> STATUS_PER_SESSION { get; set; } = new();
    // JSON deserialize sẽ decode int keys → string. Convert khi query.
    public Dictionary<string, bool> SELF_CHECKIN_PER_SESSION { get; set; } = new();
}

public class ReportTestModel
{
    public int    TEST_ID { get; set; }
    public string TEST_TITLE { get; set; } = "";
    public decimal? PASS_SCORE { get; set; }
    public int    ATTEMPT_COUNT { get; set; }
    public int    PASS_COUNT { get; set; }
    public int    FAIL_COUNT { get; set; }
    public int    RETAKE_1_COUNT { get; set; }
    public int    RETAKE_2_COUNT { get; set; }
    public int    RETAKE_3_COUNT { get; set; }
    public decimal? AVG_SCORE { get; set; }
    public decimal? MAX_SCORE { get; set; }
    public decimal? MIN_SCORE { get; set; }
    public List<TestScoreItem>  SCORES { get; set; } = new();
    public List<TestWrongItem>  TOP_WRONG_QUESTIONS { get; set; } = new();
    public List<TestAllAnswerItem> ALL_ANSWERS { get; set; } = new();
}
public class TestScoreItem
{
    public string EMPCD { get; set; } = "";
    public string? EMP_NAME { get; set; }
    public int    ATTEMPT_NO { get; set; } = 1;
    public decimal? SCORE { get; set; }
    public decimal? MAX_SCORE { get; set; }
    public int?   IS_PASS { get; set; }
    public string STATUS { get; set; } = "";
    public DateTime? SUBMIT_DT { get; set; }
}
public class TestWrongItem
{
    public int    QUESTION_ID { get; set; }
    public string QUESTION_TEXT { get; set; } = "";
    public string QUESTION_TYPE { get; set; } = "";
    public int    ATTEMPT_COUNT { get; set; }
    public int    WRONG_COUNT { get; set; }
    public decimal WRONG_PERCENT { get; set; }
    public List<WrongStudentItem> WRONG_STUDENTS { get; set; } = new();
}
public class WrongStudentItem
{
    public string EMPCD { get; set; } = "";
    public string? EMP_NAME { get; set; }
    public int    ATTEMPT_NO { get; set; }
}

public class TestAllAnswerItem
{
    public int    QUESTION_ID { get; set; }
    public string QUESTION_TEXT { get; set; } = "";
    public string QUESTION_TYPE { get; set; } = "";
    public int    DISPLAY_ORDER { get; set; }
    public string EMPCD { get; set; } = "";
    public string? EMP_NAME { get; set; }
    public int    ATTEMPT_NO { get; set; }
    public string ANSWER_DISPLAY { get; set; } = "";
    public bool   IS_WRONG { get; set; }
    public List<string> SELECTED_OPTION_TEXTS { get; set; } = new();
}

// §14.4 Satisfaction
public class ReviewReportModel
{
    public int    CLASS_ID { get; set; }
    public int    RESPONSE_COUNT { get; set; }
    public decimal? AVG_CONTENT { get; set; }
    public decimal? AVG_ORGANIZATION { get; set; }
    public List<TeacherAggregateModel> TEACHER_AGGREGATES { get; set; } = new();
    public List<string> FEEDBACK_LIST { get; set; } = new();
}
public class TeacherAggregateModel
{
    public string TEACHER_EMPCD { get; set; } = "";
    public string? TEACHER_NAME { get; set; }
    public decimal AVG_RATING { get; set; }
    public int COUNT { get; set; }
}

// Response wrappers
public class ReportClassResponse   { public bool success { get; set; } public string? message { get; set; } public ReportClassModel? data { get; set; } }
public class AttendanceResponse    { public bool success { get; set; } public string? message { get; set; } public ReportAttendanceMatrix? data { get; set; } }
public class ReportTestResponse    { public bool success { get; set; } public string? message { get; set; } public ReportTestModel? data { get; set; } }
public class ReviewReportResponse  { public bool success { get; set; } public string? message { get; set; } public ReviewReportModel? data { get; set; } }

// Danh sách học viên FAILED + lý do rớt cụ thể (tab Tổng quan Lớp học)
public class FailedStudentModel
{
    public string  EMPCD { get; set; } = "";
    public string? EMP_NAME { get; set; }
    public decimal? ATTENDANCE_PERCENT { get; set; }
    public decimal? FINAL_SCORE { get; set; }
    public int     PASSED { get; set; }
    public string? FAIL_REASON { get; set; }
}
public class FailedStudentsResponse { public bool success { get; set; } public string? message { get; set; } public List<FailedStudentModel>? data { get; set; } }

// Class list dropdown (reuse)
public class ClassListItem
{
    public int    ID { get; set; }
    public string CLASS_NAME { get; set; } = "";
    public string? STATUS { get; set; }
    public string? COURSE_TITLE { get; set; }
    public DateTime? START_DATE { get; set; }
    public DateTime? END_DATE { get; set; }
}
public class ClassListResponse { public bool success { get; set; } public List<ClassListItem>? data { get; set; } }
