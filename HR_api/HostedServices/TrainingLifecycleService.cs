using HR_api.Data;
using HR_api.Helpers;
using HR_api.Models.Training;
using HR_api.Services;
using Oracle.ManagedDataAccess.Client;

namespace HR_api.HostedServices;

// Cron 1 phút — auto-transition state machine:
//   • Session UPCOMING → ONGOING (SESSION_DATE = today AND SYSDATE >= START_TIME)
//   • Session ONGOING → COMPLETED (SYSDATE > END_TIME + 30min) → MERGE auto-absent §5.4
//   • Class SCHEDULED → IN_PROGRESS (START_DATE <= today)
//   • Class IN_PROGRESS → COMPLETED (END_DATE < today)
//   • Test PUBLISHED → OPEN (AVAILABLE_FROM <= SYSDATE)
//   • Test OPEN → CLOSED (AVAILABLE_TO < SYSDATE)
//   • Test attempt IN_PROGRESS → AUTO_SUBMITTED (SYSDATE > EFFECTIVE_DEADLINE)
//   • Auto-open recurring (mùng N mỗi tháng)
//   • Session reminders: 8h sáng + T-1h enqueue noti
//   • Teacher confirm reminder: 18h nhắc GV còn điểm danh chưa confirm trong ngày
//   • Tự chốt lớp (26/12/2026): 7h sáng, lớp COMPLETED đã kết thúc >= 2 ngày mà đủ điều kiện -> FinalizeClassAsync
public class TrainingLifecycleService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<TrainingLifecycleService> _log;

    public TrainingLifecycleService(IServiceScopeFactory scopeFactory, ILogger<TrainingLifecycleService> log)
    {
        _scopeFactory = scopeFactory;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        _log.LogInformation("TrainingLifecycleService started");
        while (!stop.IsCancellationRequested)
        {
            try { await TickAsync(stop); }
            catch (Exception ex) { _log.LogError(ex, "TrainingLifecycle tick failed"); }

            try { await Task.Delay(TimeSpan.FromMinutes(1), stop); }
            catch (TaskCanceledException) { break; }
        }
    }

    // Giờ DB (SYSDATE), không dùng giờ máy chạy app server — mọi query state-transition trong file
    // này đã đúng chuẩn so SYSDATE, nhưng 3 cổng giờ "chạy từ Xh trở đi" (SessionRemindersAsync,
    // TeacherConfirmRemindersAsync, AutoOpenRecurringAsync) lại dùng DateTime.Now.Hour — lệch múi
    // giờ/đồng hồ máy app là nhắc nhở/tự mở lớp tháng chạy sai giờ mà không có triệu chứng gì để
    // phát hiện (audit 2026-10-07, cùng loại bug với TestDo.cshtml dùng giờ thiết bị NV).
    private static async Task<DateTime> GetDbNowAsync(OracleService db) =>
        (await db.ExecuteQueryAsync("SELECT SYSDATE AS DB_NOW FROM DUAL",
            r => Convert.ToDateTime(r["DB_NOW"]))).First();

    private async Task TickAsync(CancellationToken stop)
    {
        using var scope = _scopeFactory.CreateScope();
        var sp   = scope.ServiceProvider;
        var db   = sp.GetRequiredService<OracleService>();
        var noti = sp.GetRequiredService<TrainingNotificationService>();
        var att  = sp.GetRequiredService<TrainingSessionService>();
        var test = sp.GetRequiredService<TrainingAttemptService>();
        var auth = sp.GetRequiredService<TrainingAuthHelper>();

        await TransitionSessionsAsync(db, noti, att, stop);
        await TransitionClassesAsync(db, auth, stop);
        await TransitionTestsAsync(db, stop);
        await test.AutoSubmitExpiredAsync();
        await SessionRemindersAsync(db, noti, stop);
        await TeacherConfirmRemindersAsync(db, noti, stop);
        await AutoOpenRecurringAsync(db, noti, sp.GetRequiredService<TrainingClassService>(), stop);
        await AutoFinalizeAsync(db, sp.GetRequiredService<TrainingCompletionService>(), stop);
    }

    // ═══════════════════════════════════════════════════════════════
    //  TỰ CHỐT LỚP (26/12/2026) — HR quên bấm "Chốt kết quả": 31 lớp (255 HV) kẹt chưa có chứng chỉ.
    //  Chạy 1 lần/ngày từ 7h sáng (giờ DB) — chốt xong có gửi thông báo kết quả, tránh đẩy lên điện thoại lúc nửa đêm. Chỉ chốt lớp COMPLETED, END_DATE <= hôm nay - 2, còn HV ENROLLED,
    //  và KHÔNG còn điều gì làm HV rớt oan — thiếu điều kiện nào thì bỏ qua, HR vẫn thấy ở "Chưa chốt chứng chỉ":
    //   - bài tự luận chưa chấm;
    //   - điểm danh GV chưa xác nhận (chỉ dòng đã xác nhận mới tính chuyên cần — KHÔNG tự coi "Có mặt" là đủ,
    //     GV đã có nhắc 18h hằng ngày);
    //   - lớp có bài thi (không tính nháp) mà chưa đặt bài cuối khoá -> điểm thi sẽ bị bỏ qua;
    //   - bài cuối khoá chưa có điểm đạt / HV chưa xếp nhóm (FinalizeClassAsync tự chặn, bắt lỗi bỏ qua).
    // ═══════════════════════════════════════════════════════════════
    private static DateTime _lastAutoFinalize = DateTime.MinValue;
    private const int AutoFinalizeAfterDays = 2;

    private async Task AutoFinalizeAsync(OracleService db, TrainingCompletionService completion, CancellationToken stop)
    {
        var now = await GetDbNowAsync(db);
        if (now.Hour < 7 || _lastAutoFinalize.Date == now.Date) return;
        _lastAutoFinalize = now;

        var candidates = await db.ExecuteQueryAsync($@"
            SELECT CL.ID, CL.CLASS_NAME,
                   (SELECT COUNT(*) FROM HRMS.HR_TRAINING_TEST_ATTEMPT A JOIN HRMS.HR_TRAINING_TEST T ON T.ID = A.TEST_ID
                     WHERE T.CLASS_ID = CL.ID AND NVL(A.IS_GRADED, 0) = 0 AND A.STATUS <> 'IN_PROGRESS') UNGRADED,
                   (SELECT COUNT(*) FROM HRMS.HR_TRAINING_ATTENDANCE A
                      JOIN HRMS.HR_TRAINING_SESSION S ON S.ID = A.SESSION_ID
                      JOIN HRMS.HR_TRAINING_ENROLLMENT E ON E.CLASS_ID = S.CLASS_ID AND E.EMPCD = A.EMPCD AND E.STATUS = 'ENROLLED'
                     WHERE S.CLASS_ID = CL.ID AND S.STATUS = 'COMPLETED' AND NVL(A.TEACHER_CONFIRMED, 0) = 0) UNCONFIRMED,
                   CASE WHEN CL.FINAL_TEST_ID IS NULL AND CO.COURSE_MODE <> 'EXPRESS'
                         AND EXISTS (SELECT 1 FROM HRMS.HR_TRAINING_TEST T WHERE T.CLASS_ID = CL.ID AND T.STATUS <> 'DRAFT')
                        THEN 1 ELSE 0 END NO_FINAL
              FROM HRMS.HR_TRAINING_CLASS CL
              JOIN HRMS.HR_TRAINING_COURSE CO ON CO.ID = CL.COURSE_ID
             WHERE CL.STATUS = 'COMPLETED'
               AND CL.END_DATE <= TRUNC(SYSDATE) - {AutoFinalizeAfterDays}
               AND EXISTS (SELECT 1 FROM HRMS.HR_TRAINING_ENROLLMENT E WHERE E.CLASS_ID = CL.ID AND E.STATUS = 'ENROLLED')
             ORDER BY CL.ID",
            r => new
            {
                ID          = Convert.ToInt32(r["ID"]),
                NAME        = r["CLASS_NAME"]?.ToString() ?? "",
                UNGRADED    = Convert.ToInt32(r["UNGRADED"]),
                UNCONFIRMED = Convert.ToInt32(r["UNCONFIRMED"]),
                NO_FINAL    = Convert.ToInt32(r["NO_FINAL"]) == 1,
            });

        foreach (var c in candidates)
        {
            if (stop.IsCancellationRequested) return;
            if (c.UNGRADED > 0 || c.UNCONFIRMED > 0 || c.NO_FINAL)
            {
                _log.LogInformation("Tự chốt: bỏ qua lớp {Id} {Name} — chưa chấm {U}, điểm danh chưa xác nhận {A}, thiếu bài cuối khoá {F}",
                    c.ID, c.NAME, c.UNGRADED, c.UNCONFIRMED, c.NO_FINAL);
                continue;
            }
            try
            {
                var r = await completion.FinalizeClassAsync(new FinalizeClassRequest { CLASS_ID = c.ID, LOGIN_USER = "SYSTEM" });
                _log.LogInformation("Tự chốt lớp {Id} {Name}: {Ok} đạt, {Fail} không đạt", c.ID, c.NAME, r.COMPLETED_COUNT, r.FAILED_COUNT);
            }
            catch (InvalidOperationException ex)
            {
                _log.LogInformation("Tự chốt: bỏ qua lớp {Id} {Name} — {Msg}", c.ID, c.NAME, ex.Message);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Tự chốt lớp {Id} lỗi", c.ID);
            }
        }
    }

    // ═══════════════════════════════════════════════════════════════
    //  SESSION
    // ═══════════════════════════════════════════════════════════════

    private async Task TransitionSessionsAsync(
        OracleService db, TrainingNotificationService noti, TrainingSessionService att, CancellationToken stop)
    {
        // UPCOMING → ONGOING: SESSION_DATE = today AND TO_CHAR(SYSDATE,'HH24MI') >= START_TIME.
        // CHỈ lớp đã công bố (SCHEDULED/IN_PROGRESS) — lớp DRAFT/OPEN_FOR_REGISTRATION còn là
        // nháp, buổi không được tự "diễn ra" (sẽ khóa mất nút sửa/xóa của HR).
        var toOngoing = await db.ExecuteQueryAsync(@"
            SELECT S.ID FROM HRMS.HR_TRAINING_SESSION S
              JOIN HRMS.HR_TRAINING_CLASS C ON C.ID = S.CLASS_ID
             WHERE S.STATUS = 'UPCOMING'
               AND S.SESSION_DATE = TRUNC(SYSDATE)
               AND TO_CHAR(SYSDATE,'HH24MI') >= S.START_TIME
               AND C.STATUS IN ('SCHEDULED','IN_PROGRESS')",
            r => Convert.ToInt32(r["ID"]));

        foreach (var id in toOngoing)
        {
            if (stop.IsCancellationRequested) return;
            var claimed = await db.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_TRAINING_SESSION
                   SET STATUS = 'ONGOING', UPDT_ID = 'SYSTEM'
                 WHERE ID = :ID AND STATUS = 'UPCOMING'",
                new OracleParameter("ID", id));
            if (claimed > 0) _log.LogInformation("Session {Id} → ONGOING", id);
        }

        // ONGOING → COMPLETED: SYSDATE > END_TIME + 30 min
        // END_TIME lưu HHMM string. Convert bằng TO_DATE(SESSION_DATE || END_TIME, 'YYYYMMDDHH24MI') + 30/1440.
        // Cùng filter lớp đã công bố — buổi lỡ ONGOING trong lớp nháp sẽ được HR sửa lại
        // (SaveAsync tự reset về UPCOMING), không complete + mark absent nhầm.
        var toCompleted = await db.ExecuteQueryAsync(@"
            SELECT S.ID, C.DELIVERY_MODE FROM HRMS.HR_TRAINING_SESSION S
              JOIN HRMS.HR_TRAINING_CLASS C ON C.ID = S.CLASS_ID
             WHERE S.STATUS = 'ONGOING'
               AND SYSDATE > TO_DATE(TO_CHAR(S.SESSION_DATE,'YYYYMMDD') || S.END_TIME, 'YYYYMMDDHH24MI')
                             + (30/1440)
               AND C.STATUS IN ('SCHEDULED','IN_PROGRESS')",
            r => new { ID = Convert.ToInt32(r["ID"]), DELIVERY_MODE = r["DELIVERY_MODE"]?.ToString() ?? "OFFLINE" });

        foreach (var s in toCompleted)
        {
            if (stop.IsCancellationRequested) return;
            var id = s.ID;
            var claimed = await db.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_TRAINING_SESSION
                   SET STATUS = 'COMPLETED', UPDT_ID = 'SYSTEM'
                 WHERE ID = :ID AND STATUS = 'ONGOING'",
                new OracleParameter("ID", id));
            if (claimed == 0) continue;

            _log.LogInformation("Session {Id} → COMPLETED", id);

            // Lớp ONLINE không điểm danh — không tạo dòng ABSENT vô nghĩa, cũng không nhắc gì thêm.
            if (s.DELIVERY_MODE == "ONLINE") continue;

            // Auto-mark absent + EXCUSED (§5.4 leave-aware). Idempotent MERGE.
            await att.AutoMarkAbsentAsync(id);

            // Enqueue TRAINING_ABSENT cho students bị ABSENT (không EXCUSED)
            var absentEmpcds = await db.ExecuteQueryAsync(@"
                SELECT A.EMPCD, TO_CHAR(S.SESSION_DATE,'DD/MM/YYYY') SD, CL.CLASS_NAME
                  FROM HRMS.HR_TRAINING_ATTENDANCE A
                  JOIN HRMS.HR_TRAINING_SESSION S ON S.ID = A.SESSION_ID
                  JOIN HRMS.HR_TRAINING_CLASS   CL ON CL.ID = S.CLASS_ID
                 WHERE A.SESSION_ID = :SID AND A.STATUS = 'ABSENT'",
                r => new
                {
                    EMPCD      = r["EMPCD"]?.ToString() ?? "",
                    SD         = r["SD"]?.ToString() ?? "",
                    CLASS_NAME = r["CLASS_NAME"]?.ToString() ?? "",
                }, new OracleParameter("SID", id));

            foreach (var row in absentEmpcds)
            {
                await noti.EnqueueAsync("TRAINING_ABSENT", row.EMPCD,
                    new Dictionary<string, string>
                    {
                        ["className"]   = row.CLASS_NAME,
                        ["sessionDate"] = row.SD,
                    }, sessionId: id);
            }
        }
    }

    // ═══════════════════════════════════════════════════════════════
    //  CLASS
    // ═══════════════════════════════════════════════════════════════

    private async Task TransitionClassesAsync(OracleService db, TrainingAuthHelper auth, CancellationToken stop)
    {
        // SCHEDULED → IN_PROGRESS
        var toRun = await db.ExecuteQueryAsync(@"
            SELECT ID FROM HRMS.HR_TRAINING_CLASS
             WHERE STATUS = 'SCHEDULED'
               AND START_DATE IS NOT NULL
               AND START_DATE <= TRUNC(SYSDATE)",
            r => Convert.ToInt32(r["ID"]));

        foreach (var id in toRun)
        {
            if (stop.IsCancellationRequested) return;
            var claimed = await db.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_TRAINING_CLASS
                   SET STATUS = 'IN_PROGRESS', UPDT_ID = 'SYSTEM'
                 WHERE ID = :ID AND STATUS = 'SCHEDULED'",
                new OracleParameter("ID", id));
            if (claimed > 0) _log.LogInformation("Class {Id} → IN_PROGRESS", id);
        }

        // IN_PROGRESS → COMPLETED
        var toDone = await db.ExecuteQueryAsync(@"
            SELECT ID FROM HRMS.HR_TRAINING_CLASS
             WHERE STATUS = 'IN_PROGRESS'
               AND END_DATE IS NOT NULL
               AND END_DATE < TRUNC(SYSDATE)",
            r => Convert.ToInt32(r["ID"]));

        foreach (var id in toDone)
        {
            if (stop.IsCancellationRequested) return;
            var claimed = await db.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_TRAINING_CLASS
                   SET STATUS = 'COMPLETED', UPDT_ID = 'SYSTEM'
                 WHERE ID = :ID AND STATUS = 'IN_PROGRESS'",
                new OracleParameter("ID", id));
            if (claimed > 0)
            {
                _log.LogInformation("Class {Id} → COMPLETED (HR bấm finalize để chốt criteria)", id);

                // §7.4 training_plan: Class → COMPLETED → invalidate cache IsActiveTeacherAsync cho
                // tất cả teacher của class (trước đây chỉ invalidate lúc assign/remove teacher —
                // cache tự hết hạn sau 5 phút nên tác động thấp, nhưng bổ sung cho đúng thiết kế).
                var teacherEmpcds = await db.ExecuteQueryAsync(
                    "SELECT EMPCD FROM HRMS.HR_TRAINING_CLASS_TEACHER WHERE CLASS_ID = :ID",
                    r => r["EMPCD"]?.ToString() ?? "",
                    new OracleParameter("ID", id));
                foreach (var empcd in teacherEmpcds)
                    auth.InvalidateActiveTeacher(empcd);
            }
        }
    }

    // ═══════════════════════════════════════════════════════════════
    //  TEST
    // ═══════════════════════════════════════════════════════════════

    private async Task TransitionTestsAsync(OracleService db, CancellationToken stop)
    {
        // PUBLISHED → OPEN
        var toOpen = await db.ExecuteQueryAsync(@"
            SELECT ID FROM HRMS.HR_TRAINING_TEST
             WHERE STATUS = 'PUBLISHED'
               AND AVAILABLE_FROM IS NOT NULL
               AND AVAILABLE_FROM <= SYSDATE",
            r => Convert.ToInt32(r["ID"]));
        foreach (var id in toOpen)
        {
            if (stop.IsCancellationRequested) return;
            var claimed = await db.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_TRAINING_TEST
                   SET STATUS = 'OPEN', UPDT_ID = 'SYSTEM'
                 WHERE ID = :ID AND STATUS = 'PUBLISHED'",
                new OracleParameter("ID", id));
            if (claimed > 0) _log.LogInformation("Test {Id} → OPEN", id);
        }

        // OPEN → CLOSED
        var toClose = await db.ExecuteQueryAsync(@"
            SELECT ID FROM HRMS.HR_TRAINING_TEST
             WHERE STATUS = 'OPEN'
               AND AVAILABLE_TO IS NOT NULL
               AND AVAILABLE_TO < SYSDATE",
            r => Convert.ToInt32(r["ID"]));
        foreach (var id in toClose)
        {
            if (stop.IsCancellationRequested) return;
            var claimed = await db.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_TRAINING_TEST
                   SET STATUS = 'CLOSED', UPDT_ID = 'SYSTEM'
                 WHERE ID = :ID AND STATUS = 'OPEN'",
                new OracleParameter("ID", id));
            if (claimed > 0) _log.LogInformation("Test {Id} → CLOSED", id);
        }
    }

    // ═══════════════════════════════════════════════════════════════
    //  SESSION REMINDERS (§13)
    //  - 8h sáng: gửi cho sessions hôm nay (STATUS UPCOMING/ONGOING)
    //  - T-1h: gửi trước khi session bắt đầu 60 phút
    //  Dedup bằng cách check đã có row trong queue chưa (same TEMPLATE_KEY + SESSION_ID + EMPCD).
    // ═══════════════════════════════════════════════════════════════

    private async Task SessionRemindersAsync(
        OracleService db, TrainingNotificationService noti, CancellationToken stop)
    {
        // TODAY reminder — chạy từ 8h sáng trở đi trong ngày. Idempotent qua AlreadyEnqueuedAsync
        // (dedup theo TEMPLATE_KEY + SESSION_ID). Server down lúc 8h vẫn catch up khi lên lại.
        var now = await GetDbNowAsync(db);
        if (now.Hour >= 8)
        {
            var todaySessions = await db.ExecuteQueryAsync(@"
                SELECT S.ID, S.CLASS_ID, S.GROUP_ID, S.TOPIC,
                       TO_CHAR(TO_DATE(S.START_TIME,'HH24MI'),'HH24:MI') START_HHMM,
                       CL.CLASS_NAME
                  FROM HRMS.HR_TRAINING_SESSION S
                  JOIN HRMS.HR_TRAINING_CLASS   CL ON CL.ID = S.CLASS_ID
                 WHERE S.SESSION_DATE = TRUNC(SYSDATE)
                   AND S.STATUS IN ('UPCOMING','ONGOING')
                   -- chỉ lớp đang chạy — lớp đã huỷ / nháp / đã xong không nhắc (rà soát 09/12/2026)
                   AND CL.STATUS IN ('SCHEDULED','IN_PROGRESS')
                   -- lớp ONLINE (buổi = video, giờ 0000-2359) không nhắc học lúc 00:00 (R23)
                   AND NVL(CL.DELIVERY_MODE,'OFFLINE') <> 'ONLINE'",
                r => new
                {
                    ID         = Convert.ToInt32(r["ID"]),
                    CLASS_ID   = Convert.ToInt32(r["CLASS_ID"]),
                    GROUP_ID   = r["GROUP_ID"] is DBNull ? (int?)null : Convert.ToInt32(r["GROUP_ID"]),
                    TOPIC      = r["TOPIC"]?.ToString() ?? "",
                    START_HHMM = r["START_HHMM"]?.ToString() ?? "",
                    CLASS_NAME = r["CLASS_NAME"]?.ToString() ?? "",
                });

            foreach (var s in todaySessions)
            {
                if (stop.IsCancellationRequested) return;
                if (await AlreadyEnqueuedAsync(db, "TRAINING_SESSION_TODAY", s.ID)) continue;

                await noti.EnqueueForClassEnrollmentsAsync(s.CLASS_ID, "TRAINING_SESSION_TODAY",
                    new Dictionary<string, string>
                    {
                        ["className"]    = s.CLASS_NAME,
                        ["sessionTopic"] = s.TOPIC,
                        ["startTime"]    = s.START_HHMM,
                    }, sessionGroupId: s.GROUP_ID, sessionId: s.ID);
            }
        }

        // T-1h reminder — session bắt đầu trong 55..65 phút tới
        var soonSessions = await db.ExecuteQueryAsync(@"
            SELECT S.ID, S.CLASS_ID, S.GROUP_ID, S.TOPIC,
                   TO_CHAR(TO_DATE(S.START_TIME,'HH24MI'),'HH24:MI') START_HHMM,
                   CL.CLASS_NAME
              FROM HRMS.HR_TRAINING_SESSION S
              JOIN HRMS.HR_TRAINING_CLASS   CL ON CL.ID = S.CLASS_ID
             WHERE S.STATUS = 'UPCOMING'
               AND CL.STATUS IN ('SCHEDULED','IN_PROGRESS')   -- lớp huỷ / nháp không nhắc
               AND NVL(CL.DELIVERY_MODE,'OFFLINE') <> 'ONLINE'  -- online: không có giờ học, khỏi nhắc lúc 23:00 hôm trước (R23)
               AND TO_DATE(TO_CHAR(S.SESSION_DATE,'YYYYMMDD') || S.START_TIME, 'YYYYMMDDHH24MI')
                   BETWEEN SYSDATE + (55/1440) AND SYSDATE + (65/1440)",
            r => new
            {
                ID         = Convert.ToInt32(r["ID"]),
                CLASS_ID   = Convert.ToInt32(r["CLASS_ID"]),
                GROUP_ID   = r["GROUP_ID"] is DBNull ? (int?)null : Convert.ToInt32(r["GROUP_ID"]),
                TOPIC      = r["TOPIC"]?.ToString() ?? "",
                START_HHMM = r["START_HHMM"]?.ToString() ?? "",
                CLASS_NAME = r["CLASS_NAME"]?.ToString() ?? "",
            });

        foreach (var s in soonSessions)
        {
            if (stop.IsCancellationRequested) return;
            if (await AlreadyEnqueuedAsync(db, "TRAINING_SESSION_SOON", s.ID)) continue;

            await noti.EnqueueForClassEnrollmentsAsync(s.CLASS_ID, "TRAINING_SESSION_SOON",
                new Dictionary<string, string>
                {
                    ["className"]    = s.CLASS_NAME,
                    ["sessionTopic"] = s.TOPIC,
                    ["startTime"]    = s.START_HHMM,
                }, sessionGroupId: s.GROUP_ID, sessionId: s.ID);
        }
    }

    // ═══════════════════════════════════════════════════════════════
    //  TEACHER CONFIRM REMINDER
    //  Buổi học COMPLETED trong ngày mà còn điểm danh TEACHER_CONFIRMED=0 sẽ bị
    //  TrainingCompletionService tính attendance = 0% cho những dòng đó → học viên rớt oan
    //  dù có đi học, chỉ vì GV quên bấm xác nhận (xem vụ Class 32/Session 60).
    //  Chạy từ 18h — dedup theo TEMPLATE_KEY + SESSION_ID (giống SessionRemindersAsync),
    //  nên mỗi session chỉ nhắc 1 lần/ngày dù tick chạy mỗi phút.
    // ═══════════════════════════════════════════════════════════════

    private async Task TeacherConfirmRemindersAsync(
        OracleService db, TrainingNotificationService noti, CancellationToken stop)
    {
        var now = await GetDbNowAsync(db);
        if (now.Hour < 18) return;

        var pendingSessions = await db.ExecuteQueryAsync(@"
            SELECT S.ID, S.CLASS_ID, S.GROUP_ID, S.TOPIC,
                   TO_CHAR(S.SESSION_DATE,'DD/MM/YYYY') SD,
                   CL.CLASS_NAME,
                   (SELECT COUNT(*) FROM HRMS.HR_TRAINING_ATTENDANCE A
                     WHERE A.SESSION_ID = S.ID AND A.TEACHER_CONFIRMED = 0) PENDING_CNT
              FROM HRMS.HR_TRAINING_SESSION S
              JOIN HRMS.HR_TRAINING_CLASS   CL ON CL.ID = S.CLASS_ID
             WHERE S.SESSION_DATE = TRUNC(SYSDATE)
               AND S.STATUS = 'COMPLETED'
               AND EXISTS (
                   SELECT 1 FROM HRMS.HR_TRAINING_ATTENDANCE A
                    WHERE A.SESSION_ID = S.ID AND A.TEACHER_CONFIRMED = 0)",
            r => new
            {
                ID          = Convert.ToInt32(r["ID"]),
                CLASS_ID    = Convert.ToInt32(r["CLASS_ID"]),
                GROUP_ID    = r["GROUP_ID"] is DBNull ? (int?)null : Convert.ToInt32(r["GROUP_ID"]),
                TOPIC       = r["TOPIC"]?.ToString() ?? "",
                SD          = r["SD"]?.ToString() ?? "",
                CLASS_NAME  = r["CLASS_NAME"]?.ToString() ?? "",
                PENDING_CNT = Convert.ToInt32(r["PENDING_CNT"]),
            });

        foreach (var s in pendingSessions)
        {
            if (stop.IsCancellationRequested) return;
            if (await AlreadyEnqueuedAsync(db, "TRAINING_TEACHER_CONFIRM_REMINDER", s.ID)) continue;

            // GV phụ trách session: GROUP_ID IS NULL trên HR_TRAINING_CLASS_TEACHER = dạy cả lớp
            // (luôn nhắc); nếu session có GROUP_ID thì thêm GV được gán đúng group đó. Nếu session
            // không có GROUP_ID (áp dụng cả lớp) thì nhắc luôn mọi GV của lớp.
            var teacherEmpcds = await db.ExecuteQueryAsync(@"
                SELECT DISTINCT EMPCD FROM HRMS.HR_TRAINING_CLASS_TEACHER
                 WHERE CLASS_ID = :CID
                   AND (:GID IS NULL OR GROUP_ID IS NULL OR GROUP_ID = :GID)",
                r => r["EMPCD"]?.ToString() ?? "",
                new OracleParameter("CID", s.CLASS_ID),
                new OracleParameter("GID", (object?)s.GROUP_ID ?? DBNull.Value));

            if (teacherEmpcds.Count == 0) continue;

            await noti.EnqueueBulkAsync("TRAINING_TEACHER_CONFIRM_REMINDER", teacherEmpcds,
                new Dictionary<string, string>
                {
                    ["className"]    = s.CLASS_NAME,
                    ["sessionTopic"] = s.TOPIC,
                    ["sessionDate"]  = s.SD,
                    ["pendingCount"] = s.PENDING_CNT.ToString(),
                }, classId: s.CLASS_ID, sessionId: s.ID);

            _log.LogInformation("Nhắc {N} GV xác nhận điểm danh Session {Id} (còn {P} chưa confirm)",
                teacherEmpcds.Count, s.ID, s.PENDING_CNT);
        }
    }

    private static async Task<bool> AlreadyEnqueuedAsync(OracleService db, string templateKey, int sessionId)
    {
        var cnt = (await db.ExecuteQueryAsync(@"
            SELECT COUNT(*) CNT FROM HRMS.HR_TRAINING_NOTI_QUEUE
             WHERE TEMPLATE_KEY = :TK AND RELATED_SESSION_ID = :SID",
            r => Convert.ToInt32(r["CNT"]),
            new OracleParameter("TK",  templateKey),
            new OracleParameter("SID", sessionId))).First();
        return cnt > 0;
    }

    // ═══════════════════════════════════════════════════════════════
    //  AUTO-OPEN RECURRING (§15b Cách 3)
    //  Mùng N mỗi tháng, tạo Class DRAFT + noti HR duyệt DS.
    //  Chỉ chạy đúng 1 lần / ngày (idempotent nhờ NOT EXISTS trong month).
    // ═══════════════════════════════════════════════════════════════

    private async Task AutoOpenRecurringAsync(
        OracleService db, TrainingNotificationService noti, TrainingClassService classSvc, CancellationToken stop)
    {
        // Chạy từ 6h sáng trở đi. Idempotent qua NOT EXISTS trong query — chỉ tạo Class 1 lần / tháng
        // cho mỗi Course. Server down lúc 6h vẫn catch up khi lên lại (trước 23:59 hôm đó).
        var now = await GetDbNowAsync(db);
        if (now.Hour < 6) return;

        var courses = await db.ExecuteQueryAsync(@"
            SELECT C.ID, C.TITLE, C.COURSE_MODE, C.DEFAULT_MIN_ATTEND_PCT
              FROM HRMS.HR_TRAINING_COURSE C
             WHERE C.IS_ACTIVE = 1
               AND C.AUTO_OPEN_MONTHLY = 1
               AND C.AUTO_OPEN_DAY = TO_NUMBER(TO_CHAR(SYSDATE,'DD'))
               AND NOT EXISTS (
                   SELECT 1 FROM HRMS.HR_TRAINING_CLASS CL
                    WHERE CL.COURSE_ID = C.ID
                      AND TRUNC(CL.START_DATE,'MM') = TRUNC(SYSDATE,'MM')
               )
               -- Chống trùng theo THÁNG TẠO: START_DATE = hôm nay + 3 nên mở ngày 28–31 thì START_DATE
               -- rơi sang tháng sau, điều kiện trên luôn đúng -> mỗi phút 1 lớp DRAFT mới (rà soát 09/12/2026).
               AND NOT EXISTS (
                   SELECT 1 FROM HRMS.HR_TRAINING_CLASS CL
                    WHERE CL.COURSE_ID = C.ID
                      AND CL.INST_ID = 'SYSTEM'
                      AND TRUNC(CL.INST_DT,'MM') = TRUNC(SYSDATE,'MM')
               )",
            r => new
            {
                ID      = Convert.ToInt32(r["ID"]),
                TITLE   = r["TITLE"]?.ToString() ?? "",
                MODE    = r["COURSE_MODE"]?.ToString() ?? "STANDARD",
                MIN_ATT = r["DEFAULT_MIN_ATTEND_PCT"] is DBNull ? 75m : Convert.ToDecimal(r["DEFAULT_MIN_ATTEND_PCT"]),
            });

        foreach (var c in courses)
        {
            if (stop.IsCancellationRequested) return;

            // Tạo Class DRAFT — HR duyệt DS + Publish sau
            var startDate = now.Date.AddDays(3);   // buffer 3 ngày HR duyệt DS (theo ngày DB, như điều kiện SYSDATE)
            var className = $"{Truncate(c.TITLE, 40)} K{now:MM/yyyy}";

            // HR chốt 10/12/2026: khoá THƯỜNG có lịch buổi mẫu -> tạo lớp y như HR bấm "Tạo lớp từ mẫu khoá"
            // (copy buổi theo DAY_OFFSET, END_DATE = buổi cuối, copy đề mẫu). INST_ID = 'SYSTEM' giữ nguyên
            // nên điều kiện chống trùng theo tháng ở trên vẫn đúng. Không có mẫu / khoá Học nhanh -> lớp trống như cũ.
            int newClassId;
            var hasTemplate = c.MODE != "EXPRESS" && (await db.ExecuteQueryAsync(
                "SELECT COUNT(*) N FROM HRMS.HR_TR_COURSE_SES_TMPL WHERE COURSE_ID = :CID",
                r => Convert.ToInt32(r["N"]), new OracleParameter("CID", c.ID))).First() > 0;
            if (hasTemplate)
            {
                newClassId = await classSvc.CloneFromCourseAsync(new CloneFromCourseRequest
                {
                    COURSE_ID = c.ID, CLASS_NAME = className, START_DATE = startDate, LOGIN_USER = "SYSTEM",
                });
            }
            else
            {
                var idParam = new OracleParameter("NEW_ID", OracleDbType.Int32)
                {
                    Direction = System.Data.ParameterDirection.Output
                };
                await db.ExecuteNonQueryAsync(@"
                    INSERT INTO HRMS.HR_TRAINING_CLASS
                        (COURSE_ID, CLASS_NAME, STATUS, REGISTRATION_MODE,
                         START_DATE, END_DATE, MIN_ATTENDANCE_PERCENT,
                         CLONED_FROM_TYPE, IS_EXPRESS, INST_ID)
                    VALUES
                        (:COID, :NAME, 'DRAFT', 'ASSIGNED',
                         :SD, :SD, :MIN,
                         'COURSE_TEMPLATE', :EXP, 'SYSTEM')
                    RETURNING ID INTO :NEW_ID",
                    new OracleParameter("COID", c.ID),
                    new OracleParameter("NAME", className),
                    new OracleParameter("SD",   startDate),
                    new OracleParameter("MIN",  c.MIN_ATT),
                    new OracleParameter("EXP",  c.MODE == "EXPRESS" ? 1 : 0),
                    idParam);
                // Output param là OracleDecimal — Convert.ToInt32 ném InvalidCast SAU khi đã INSERT, HR không bao giờ nhận noti
                newClassId = OracleService.ConvertToInt(idParam.Value);
            }
            _log.LogInformation("Auto-opened Class {Id} '{Name}' từ Course {CID} (mẫu buổi: {T})", newClassId, className, c.ID, hasTemplate);

            // Báo cho ĐÚNG bộ phận tạo khoá (HR chốt 10/12/2026): khoá của CSR -> CSR, của Lean -> Lean, của HR -> HR/Admin.
            // Cột CREATED_ROLE chưa có (chưa chạy script role tạo) thì coi như khoá HR như trước.
            var ownerRole = TrainingScopeHelper.RoleHr;
            if (await TrainingScopeHelper.IsAvailableAsync(db))
                ownerRole = (await db.ExecuteQueryAsync(
                    "SELECT NVL(CREATED_ROLE,'HR') R FROM HRMS.HR_TRAINING_COURSE WHERE ID = :ID",
                    r => r["R"]?.ToString() ?? TrainingScopeHelper.RoleHr, new OracleParameter("ID", c.ID))).FirstOrDefault()
                    ?? TrainingScopeHelper.RoleHr;
            var roles = ownerRole == TrainingScopeHelper.RoleHr ? new[] { "HR", "Admin" } : new[] { ownerRole };
            var hrRoleEmpcdSql = await HR_api.Helpers.DeptRoleHelper.EmpcdInRolesSqlAsync(db, roles);
            var hrs = await db.ExecuteQueryAsync($@"
                SELECT U.EMPCD FROM HRMS.HR_USERS U
                  LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = U.EMPCD
                 WHERE U.EMPCD IN ({hrRoleEmpcdSql})
                   AND U.IS_ACTIVE = 1
                   AND (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))",
                r => r["EMPCD"]?.ToString() ?? "");
            foreach (var hr in hrs)
            {
                await noti.EnqueueAsync("TRAINING_REGISTRATION_OPEN", hr,
                    new Dictionary<string, string>
                    {
                        ["className"]         = className,
                        ["registerDeadline"]  = "(chưa set)",
                    }, classId: newClassId);
            }
        }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s.Substring(0, max);
}
