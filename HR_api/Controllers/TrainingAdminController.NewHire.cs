using HR_api.Data;
using HR_api.Models.Training;
using Microsoft.AspNetCore.Mvc;
using Oracle.ManagedDataAccess.Client;

namespace HR_api.Controllers;

// "Lớp công nhân mới" 1 bước (26/12/2026). Data T12/2026: HR tạo tay mỗi ngày 1 lớp (~10 phút/lớp), học viên luôn là
// công nhân có ngày vào làm (ECM100.IGENTDAT) = ngày học, GV + buổi + đề y hệt hôm trước, 14/20 lớp quên đặt bài cuối khoá.
// Giờ: chọn ngày -> hệ thống gợi ý lớp mẫu (lớp gần nhất của khoá "CÔNG NHÂN MỚI"), khoá đúng tháng, danh sách công nhân
// vào làm hôm đó -> bấm Tạo: sao chép lớp mẫu (CloneFromClassAsync) + đổi khoá/giờ + đặt bài cuối khoá + Lên lịch học
// (báo học viên — user chốt "publish luôn") + xuất bản đề tới giờ kết thúc buổi.
public partial class TrainingAdminController
{
    private const string NewHireCourseLike = "%CÔNG NHÂN MỚI%";

    private OracleService NewHireDb => HttpContext.RequestServices.GetRequiredService<OracleService>();

    public class NewHireCreateRequest
    {
        public int          SOURCE_CLASS_ID { get; set; }
        public int          COURSE_ID       { get; set; }
        public string       CLASS_NAME      { get; set; } = "";
        public DateTime     SESSION_DATE    { get; set; }
        public string?      START_TIME      { get; set; }   // HHmm, trống = giữ giờ lớp mẫu
        public List<string> EMPCDS          { get; set; } = new();
        public string       LOGIN_USER      { get; set; } = "";
    }

    // GET /apiHR/TrainingAdmin/class/newhire-suggest?date=yyyy-MM-dd&login_user=
    [HttpGet("class/newhire-suggest")]
    public async Task<IActionResult> NewHireSuggest(string date, string login_user)
    {
        if (await RequireHrOrAdminAsync(login_user) is { } authFail) return authFail;
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var d))
            return Ok(new { success = false, message = "Ngày không hợp lệ" });
        var db = NewHireDb;

        // Khoá "công nhân mới" đang dùng (HR mỗi tháng 1 khoá) — mặc định khoá ghi đúng "THÁNG M/YYYY" của ngày học
        var courses = await db.ExecuteQueryAsync(@"
            SELECT ID, TITLE FROM HRMS.HR_TRAINING_COURSE
             WHERE IS_ACTIVE = 1 AND UPPER(TITLE) LIKE UPPER(:LK)
             ORDER BY ID DESC",
            r => new { ID = Convert.ToInt32(r["ID"]), TITLE = r["TITLE"]?.ToString() ?? "" },
            new OracleParameter("LK", NewHireCourseLike));
        string monthTag = $"THÁNG {d.Month}/{d.Year}", monthTag2 = $"THÁNG {d.Month:00}/{d.Year}";
        var monthCourse = courses.FirstOrDefault(c => c.TITLE.ToUpperInvariant().Contains(monthTag) || c.TITLE.ToUpperInvariant().Contains(monthTag2));

        // Lớp mẫu: lớp gần nhất (theo ngày học) của các khoá trên, sao chép được (SCHEDULED / COMPLETED)
        var tpl = (await db.ExecuteQueryAsync(@"
            SELECT * FROM (
                SELECT CL.ID, CL.CLASS_NAME, CL.COURSE_ID, TO_CHAR(CL.START_DATE,'YYYY-MM-DD') SD,
                       (SELECT MIN(S.START_TIME) FROM HRMS.HR_TRAINING_SESSION S WHERE S.CLASS_ID = CL.ID AND S.STATUS <> 'CANCELLED') ST,
                       (SELECT MAX(S.END_TIME)   FROM HRMS.HR_TRAINING_SESSION S WHERE S.CLASS_ID = CL.ID AND S.STATUS <> 'CANCELLED') ET,
                       (SELECT COUNT(*) FROM HRMS.HR_TRAINING_TEST T WHERE T.CLASS_ID = CL.ID AND T.IS_TEMPLATE = 0) NT
                  FROM HRMS.HR_TRAINING_CLASS CL
                  JOIN HRMS.HR_TRAINING_COURSE CO ON CO.ID = CL.COURSE_ID
                 WHERE UPPER(CO.TITLE) LIKE UPPER(:LK) AND CL.STATUS IN ('SCHEDULED','COMPLETED') AND NVL(CL.IS_EXPRESS, 0) = 0
                 ORDER BY CL.START_DATE DESC, CL.ID DESC)
             WHERE ROWNUM <= 10",
            r => new
            {
                ID = Convert.ToInt32(r["ID"]), CLASS_NAME = r["CLASS_NAME"]?.ToString() ?? "", COURSE_ID = Convert.ToInt32(r["COURSE_ID"]),
                START_DATE = r["SD"]?.ToString(), START_TIME = r["ST"] is DBNull ? null : r["ST"].ToString(),
                END_TIME = r["ET"] is DBNull ? null : r["ET"].ToString(), TEST_COUNT = Convert.ToInt32(r["NT"])
            }, new OracleParameter("LK", NewHireCourseLike))).ToList();

        var teachers = tpl.Count == 0 ? new() : await db.ExecuteQueryAsync(@"
            SELECT DISTINCT T.EMPCD, NVL(EC.CNAME, T.EMPCD) NM, T.IS_PRIMARY FROM HRMS.HR_TRAINING_CLASS_TEACHER T
              LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = T.EMPCD WHERE T.CLASS_ID = :CID ORDER BY T.IS_PRIMARY DESC",
            r => new { EMPCD = r["EMPCD"]?.ToString(), NAME = r["NM"]?.ToString(), IS_PRIMARY = Convert.ToInt32(r["IS_PRIMARY"]) == 1 },
            new OracleParameter("CID", tpl[0].ID));

        // Công nhân vào làm đúng ngày học; đánh dấu người đã có trong 1 lớp công nhân mới khác (chưa huỷ)
        var emps = await db.ExecuteQueryAsync(@"
            SELECT EC.EMPCD, EC.CNAME,
                   (SELECT MAX(CL.CLASS_NAME) FROM HRMS.HR_TRAINING_ENROLLMENT E
                      JOIN HRMS.HR_TRAINING_CLASS CL ON CL.ID = E.CLASS_ID
                      JOIN HRMS.HR_TRAINING_COURSE CO ON CO.ID = CL.COURSE_ID
                     WHERE E.EMPCD = EC.EMPCD AND UPPER(CO.TITLE) LIKE UPPER(:LK)
                       AND CL.STATUS <> 'CANCELLED' AND E.STATUS NOT IN ('DROPPED','REJECTED')) IN_CLASS
              FROM HRMS.ECM100 EC
             WHERE EC.IGENTDAT = :D AND EC.JEAJIKGB = 'Y'
             ORDER BY EC.EMPCD",
            r => new { EMPCD = r["EMPCD"]?.ToString(), NAME = r["CNAME"]?.ToString(), IN_CLASS = r["IN_CLASS"] is DBNull ? null : r["IN_CLASS"].ToString() },
            new OracleParameter("LK", NewHireCourseLike), new OracleParameter("D", d.ToString("yyyyMMdd")));

        // Lớp công nhân mới đã có đúng ngày này -> cảnh báo tạo trùng
        var sameDay = await db.ExecuteQueryAsync(@"
            SELECT CL.ID, CL.CLASS_NAME FROM HRMS.HR_TRAINING_CLASS CL JOIN HRMS.HR_TRAINING_COURSE CO ON CO.ID = CL.COURSE_ID
             WHERE UPPER(CO.TITLE) LIKE UPPER(:LK) AND CL.START_DATE = :D AND CL.STATUS <> 'CANCELLED'",
            r => new { ID = Convert.ToInt32(r["ID"]), CLASS_NAME = r["CLASS_NAME"]?.ToString() },
            new OracleParameter("LK", NewHireCourseLike), new OracleParameter("D", OracleDbType.Date) { Value = d.Date });

        return Ok(new
        {
            success = true,
            data = new
            {
                CLASS_NAME = $"Lớp Công Nhân Mới T{d.Month:00}.{d.Day:00}",
                COURSES = courses, COURSE_ID = monthCourse?.ID ?? (tpl.Count > 0 ? tpl[0].COURSE_ID : (int?)null),
                MONTH_COURSE_FOUND = monthCourse != null, MONTH_TAG = monthTag,
                TEMPLATES = tpl, TEACHERS = teachers, EMPLOYEES = emps, SAME_DAY = sameDay
            }
        });
    }

    // POST /apiHR/TrainingAdmin/class/newhire-create
    [HttpPost("class/newhire-create")]
    public async Task<IActionResult> NewHireCreate([FromBody] NewHireCreateRequest req)
    {
        if (await RequireHrOrAdminAsync(req.LOGIN_USER, classId: req.SOURCE_CLASS_ID) is { } authFail) return authFail;
        if (await RequireHrOrAdminAsync(req.LOGIN_USER, courseId: req.COURSE_ID) is { } authFail2) return authFail2;
        var db = NewHireDb;
        var date = req.SESSION_DATE.Date;
        var emps = (req.EMPCDS ?? new()).Select(e => e?.Trim() ?? "").Where(e => e.Length > 0).Distinct().ToList();
        if (date < DateTime.Today) return Ok(new { success = false, message = "Ngày học đã qua" });
        if (emps.Count == 0) return Ok(new { success = false, message = "Chưa chọn học viên nào" });
        if (string.IsNullOrWhiteSpace(req.CLASS_NAME)) return Ok(new { success = false, message = "Chưa nhập tên lớp" });
        if (req.START_TIME != null && !System.Text.RegularExpressions.Regex.IsMatch(req.START_TIME, @"^([01]\d|2[0-3])[0-5]\d$"))
            return Ok(new { success = false, message = "Giờ bắt đầu không hợp lệ" });

        // Mã NV phải có trong ERP
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in emps.Chunk(500))
        {
            var ps = chunk.Select((e, k) => new OracleParameter($"E{k}", e)).ToArray();
            foreach (var e in await db.ExecuteQueryAsync($"SELECT EMPCD FROM HRMS.ECM100 WHERE EMPCD IN ({string.Join(",", ps.Select(p => ":" + p.ParameterName))})",
                         r => r["EMPCD"].ToString()!, ps))
                known.Add(e);
        }
        var unknown = emps.Where(e => !known.Contains(e)).ToList();
        if (unknown.Count > 0) return Ok(new { success = false, message = "Không có mã NV: " + string.Join(", ", unknown.Take(10)) });

        int classId;
        try
        {
            classId = await _class.CloneFromClassAsync(new CloneFromClassRequest
            {
                SOURCE_CLASS_ID = req.SOURCE_CLASS_ID, CLASS_NAME = req.CLASS_NAME.Trim(), START_DATE = date, EMPCDS = emps, LOGIN_USER = req.LOGIN_USER
            });
        }
        catch (InvalidOperationException ex) { return Ok(new { success = false, message = ex.Message }); }

        var warns = new List<string>();
        // Khoá đúng tháng (lớp mẫu có thể thuộc khoá tháng trước)
        if (req.COURSE_ID > 0)
            await db.ExecuteNonQueryAsync("UPDATE HRMS.HR_TRAINING_CLASS SET COURSE_ID = :CO WHERE ID = :ID",
                new OracleParameter("CO", req.COURSE_ID), new OracleParameter("ID", classId));
        // Giờ bắt đầu khác lớp mẫu (lớp CN mới chỉ 1 buổi; giờ HHmm so chuỗi được) — chỉ đổi buổi kết thúc sau giờ đó
        if (!string.IsNullOrEmpty(req.START_TIME))
        {
            int n = await db.ExecuteNonQueryAsync("UPDATE HRMS.HR_TRAINING_SESSION SET START_TIME = :ST WHERE CLASS_ID = :ID AND END_TIME > :ST2",
                new OracleParameter("ST", req.START_TIME), new OracleParameter("ID", classId), new OracleParameter("ST2", req.START_TIME));
            if (n == 0) warns.Add("Giờ bắt đầu sau giờ kết thúc buổi học — giữ giờ của lớp mẫu.");
        }

        // Bài cuối khoá: lớp mẫu có thì CloneFromClassAsync đã chép; chưa có mà chỉ có 1 bài thi -> đặt luôn
        var tests = await db.ExecuteQueryAsync("SELECT ID FROM HRMS.HR_TRAINING_TEST WHERE CLASS_ID = :ID AND IS_TEMPLATE = 0 ORDER BY ID",
            r => Convert.ToInt32(r["ID"]), new OracleParameter("ID", classId));
        if (tests.Count == 1)
            await db.ExecuteNonQueryAsync("UPDATE HRMS.HR_TRAINING_CLASS SET FINAL_TEST_ID = :T WHERE ID = :ID AND FINAL_TEST_ID IS NULL",
                new OracleParameter("T", tests[0]), new OracleParameter("ID", classId));
        else if (tests.Count > 1)
        {
            var hasFinal = (await db.ExecuteQueryAsync("SELECT COUNT(*) N FROM HRMS.HR_TRAINING_CLASS WHERE ID = :ID AND FINAL_TEST_ID IS NOT NULL",
                r => Convert.ToInt32(r["N"]), new OracleParameter("ID", classId))).First() > 0;
            if (!hasFinal) warns.Add("Lớp có nhiều bài thi — vào Bài thi → Thêm → Đặt cuối khoá cho bài chính.");
        }
        else warns.Add("Lớp mẫu không có bài thi — lớp mới cũng chưa có bài thi.");

        // Lên lịch học -> báo học viên
        int notified = 0;
        try { notified = (await _class.FinalizeEnrollmentAsync(classId, req.LOGIN_USER)).NOTIFIED_COUNT; }
        catch (InvalidOperationException ex) { warns.Add("Chưa lên lịch học được: " + ex.Message); }

        // Xuất bản đề: mở từ bây giờ tới giờ kết thúc buổi cuối (không còn kịp thì tới hết ngày học)
        var endHhmm = (await db.ExecuteQueryAsync("SELECT MAX(END_TIME) ET FROM HRMS.HR_TRAINING_SESSION WHERE CLASS_ID = :ID",
            r => r["ET"] is DBNull ? null : r["ET"].ToString(), new OracleParameter("ID", classId))).FirstOrDefault() ?? "1700";
        var hm = endHhmm.Replace(":", "");
        var closeAt = hm.Length == 4 && int.TryParse(hm[..2], out var eh) && int.TryParse(hm[2..], out var em)
            ? date.AddHours(eh).AddMinutes(em) : date.AddHours(17);
        if (closeAt <= DateTime.Now.AddMinutes(30)) closeAt = date.AddDays(1).AddMinutes(-1);
        foreach (var t in tests)
        {
            try { await _test.PublishAsync(t, req.LOGIN_USER, DateTime.Now, closeAt); }
            catch (InvalidOperationException ex) { warns.Add($"Chưa xuất bản được bài thi #{t}: {ex.Message}"); }
        }

        return Ok(new { success = true, data = new { id = classId, notified, students = emps.Count, testOpenUntil = closeAt.ToString("HH:mm dd/MM"), warnings = warns } });
    }
}
