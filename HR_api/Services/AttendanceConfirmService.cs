using HR_api.Data;
using HR_api.Helpers;
using HR_api.Models.AttendanceConfirm;
using Oracle.ManagedDataAccess.Client;

namespace HR_api.Services;

// Xác nhận chấm công thiếu — nguồn phát hiện: HRMS.ADD_TIME (ERP, chỉ SELECT).
// QUAN TRỌNG: tín hiệu "thiếu" là cột REASON IS NOT NULL, KHÔNG phải TIME_IN/TIME_OUT IS NULL —
// HR (IN_ID) đã tự tay điền sẵn giờ mặc định (= giờ ca chuẩn) cho phía thiếu trước khi lưu, nên 2
// cột này hầu như không bao giờ NULL thật (xác nhận thực tế trên DB 2026-09-18). Xem ClassifyReason
// để biết REASON nào ứng với thiếu IN/OUT/cả hai, và phía nào trong TIME_IN/TIME_OUT là giờ quẹt
// thẻ thật (đáng tin) vs giờ giả (cần NV xác nhận lại).
// 2 bước: NV khai giờ vào/ra thực tế (PENDING_WORKER -> PENDING_MANAGER) -> quản lý theo
// dept/line/work của NV (hoặc Admin/HR) xem, có thể sửa, ghi chú, rồi chốt (CONFIRMED/REJECTED).
// Trạng thái lưu ở HRMS.HR_ATT_CONFIRM (app tự quản) — KHÔNG ghi ngược vào ADD_TIME.
public class AttendanceConfirmService
{
    // REASON là text tự do HR gõ tay suốt nhiều năm (142k dòng, 142 giá trị khác nhau — đủ kiểu note
    // như "may sai gio", "wfh", "bu TC"...) — CHỈ 3 giá trị này là case cần app xử lý (theo yêu cầu
    // 2026-09-18); "New Commer (not In Out)" và "Delete Time In or Time Out" KHÔNG thuộc luồng xác
    // nhận này dù cũng phổ biến. So sánh UPPER+TRIM để bắt được lỗi gõ hoa/thường (đã thấy thực tế có
    // "Not Time in"/"Not Time out" viết sai) mà không vơ nhầm các note tự do khác.
    private const string ValidReasonSqlFilter =
        "UPPER(TRIM(A.REASON)) IN ('NOT TIME IN','NOT TIME OUT','NOT TIME IN AND NOT TIME OUT')";

    // Đi CÔNG TÁC ĐÃ DUYỆT thì không cần chấm công (yêu cầu 2026-11-25) — loại ngày có công tác ở ERP (EFM410
    // LEAVECD='CT', HR nhập thẳng) HOẶC đơn công tác trên app đã duyệt / được sắp lịch (APPROVED/ASSIGNED). Đơn đang chờ
    // duyệt vẫn phải khai (user chốt: "công tác duyệt rồi"); duyệt xong thì ngày đó tự biến mất vì danh sách tính sống.
    // Dữ liệu thật 01/09–25/11/2026: 14 ngày công tác đã duyệt đang nằm trong danh sách xác nhận.
    // Dùng alias A = HRMS.ADD_TIME. Public để HomeMyCalendarService dùng chung.
    public const string NotBusinessTripSqlFilter = @"
              AND NOT EXISTS (SELECT 1 FROM HRMS.EFM410 CTL WHERE CTL.EMPCD = A.EMPCD AND CTL.FR_DAT = TRUNC(A.DAT) AND CTL.LEAVECD = 'CT')
              AND NOT EXISTS (SELECT 1 FROM HRMS.HR_LEAVE_REQUEST CTQ JOIN HRMS.HR_REQUEST CTR ON CTR.REQUEST_ID = CTQ.REQUEST_ID
                               WHERE CTQ.EMPCD = A.EMPCD AND CTQ.LEAVE_TYPE = 'CT' AND CTR.STATUS IN ('APPROVED','ASSIGNED')
                                 AND TRUNC(A.DAT) BETWEEN TRUNC(CTQ.FROM_DATE) AND TRUNC(CTQ.TO_DATE))";

    /// <summary>Ngày <paramref name="workDate"/> nhân viên có đi công tác ĐÃ DUYỆT không (ERP hoặc đơn app APPROVED/ASSIGNED).</summary>
    public async Task<bool> IsBusinessTripAsync(string empcd, DateTime workDate)
    {
        var n = await _oracleService.ExecuteQueryAsync(@"
            SELECT (SELECT COUNT(*) FROM HRMS.EFM410 L WHERE L.EMPCD = :E1 AND L.FR_DAT = :D1 AND L.LEAVECD = 'CT')
                 + (SELECT COUNT(*) FROM HRMS.HR_LEAVE_REQUEST Q JOIN HRMS.HR_REQUEST R ON R.REQUEST_ID = Q.REQUEST_ID
                     WHERE Q.EMPCD = :E2 AND Q.LEAVE_TYPE = 'CT' AND R.STATUS IN ('APPROVED','ASSIGNED')
                       AND :D2 BETWEEN TRUNC(Q.FROM_DATE) AND TRUNC(Q.TO_DATE)) AS C
              FROM DUAL",
            r => Convert.ToInt32(r["C"]),
            new OracleParameter("E1", empcd), new OracleParameter("D1", OracleDbType.Date) { Value = workDate.Date },
            new OracleParameter("E2", empcd), new OracleParameter("D2", OracleDbType.Date) { Value = workDate.Date });
        return n.FirstOrDefault() > 0;
    }

    // Cùng logic với ClassifyReason (C#) nhưng viết dạng SQL để lọc được trực tiếp trong WHERE.
    private const string MissingTypeSqlExpr =
        "CASE WHEN UPPER(TRIM(A.REASON)) = 'NOT TIME IN' THEN 'IN' WHEN UPPER(TRIM(A.REASON)) = 'NOT TIME OUT' THEN 'OUT' ELSE 'BOTH' END";

    private readonly OracleService _oracleService;
    private readonly ShiftLookupService _shiftLookup;
    private readonly NotificationService _notiSvc;
    private readonly NotificationHelper _notiHelper;
    private readonly AttendanceConfirmLogHelper _log;
    private readonly ApprovalConfigService _approvalConfig;

    public AttendanceConfirmService(
        OracleService oracleService,
        ShiftLookupService shiftLookup,
        NotificationService notiSvc,
        NotificationHelper notiHelper,
        AttendanceConfirmLogHelper log,
        ApprovalConfigService approvalConfig)
    {
        _oracleService = oracleService;
        _shiftLookup   = shiftLookup;
        _notiSvc       = notiSvc;
        _notiHelper    = notiHelper;
        _log           = log;
        _approvalConfig = approvalConfig;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Danh sách "cần xác nhận" — join live ADD_TIME + ECM100/EAM410 + LEFT JOIN HR_ATT_CONFIRM.
    // callerEmpCd rỗng/Admin-HR => không áp scope (nhìn hết, có thể lọc thêm bằng dept/line/work).
    // Quản lý thường => bắt buộc có scope tuple qua HR_USERS_DEPT (giống OT/Leave).
    // ─────────────────────────────────────────────────────────────────────────
    public async Task<AttendanceMissingListResponse> GetMissingListAsync(
        string callerEmpCd, bool isAdminOrHr,
        string? deptId, string? lineId, string? workId, string? search,
        DateTime fromDate, DateTime toDate, string? status, string? missingType,
        int page, int pageSize, string? view = null)
    {
        // Ép trần "hôm qua" bất kể FE truyền gì lên — dữ liệu ADD_TIME hôm nay chưa chốt (xem ghi
        // chú ở SubmitWorkerConfirmAsync), loại hẳn khỏi danh sách được khai/duyệt (yêu cầu 2026-09-22).
        var yesterday = DateTime.Today.AddDays(-1);
        if (toDate.Date > yesterday) toDate = yesterday;
        // Chỉ true khi caller là quản lý thật (Supervisor+), KHÔNG phải Admin/HR — Admin/HR chỉ xem/
        // xuất Excel/gửi nhắc, không tự bấm Xác nhận thay (yêu cầu HR 2026-09-18).
        // Phạm vi theo HR_USERS_DEPT giống Home (24/12/2026): người có vai phòng HR nhưng vai chính là quản lý
        // (vd 18042301 DeputyManager) trước đây bị coi là HR → thấy cả công ty + mất nút Xác nhận.
        var mainRole = await GetRoleNameAsync(callerEmpCd);
        isAdminOrHr = await SeesWholeCompanyAsync(callerEmpCd, isAdminOrHr, mainRole, view);
        // Trang HR (view=hr) chỉ xem / nhắc / làm lại — không bao giờ có nút Xác nhận.
        bool canConfirm = view != "hr" && mainRole is not ("Admin" or "HR") && await _approvalConfig.HasApprovalPermissionAsync(mainRole);

        OTScopeFilterHelper.FilterResult? scopeFilter = null;
        if (!isAdminOrHr)
        {
            var hasScope = await _oracleService.ExecuteQueryAsync(
                "SELECT COUNT(*) CNT FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :SE AND ROWNUM = 1",
                r => Convert.ToInt32(r["CNT"]),
                new OracleParameter("SE", callerEmpCd));
            if (hasScope.FirstOrDefault() == 0)
                return new AttendanceMissingListResponse
                {
                    success = true, total = 0, page = page, page_size = pageSize, total_pages = 0,
                    message = "Chưa được phân quyền bộ phận"
                };
            scopeFilter = OTScopeFilterHelper.ForScopeByTuple(callerEmpCd, empAlias: "B", prefix: "SC");
        }

        int offset = (page - 1) * pageSize;
        int maxRn  = offset + pageSize;
        string searchPattern = string.IsNullOrEmpty(search) ? "%" : "%" + search.ToUpper() + "%";

        // MISSING = ERP thiếu, chưa từng có ai khởi tạo record app. Còn lại lấy CONFIRM_STATUS của app.
        const string statusExpr = "NVL(CF.CONFIRM_STATUS, 'MISSING')";

        string fromSql = @"
            FROM (SELECT * FROM HRMS.ADD_TIME WHERE DAT BETWEEN :D_FROM AND :D_TO) A
            JOIN HRMS.ECM100 B ON B.EMPCD = A.EMPCD
            JOIN HRMS.EAM410 C ON C.DEPTCD = B.DEPTCD AND C.LINECD = B.LINECD AND C.WORKCD = B.WORKCD
            LEFT JOIN HRMS.EBM100 S ON S.SHIFTCD = A.SHIFTCD
            LEFT JOIN HRMS.HR_ATT_CONFIRM CF ON CF.EMPCD = A.EMPCD AND TRUNC(CF.WORK_DATE) = TRUNC(A.DAT)";

        string whereSql = @"
            WHERE " + ValidReasonSqlFilter + NotBusinessTripSqlFilter + @"
              AND (B.RETDAT IS NULL OR B.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
              AND (:DID_FLAG IS NULL OR B.DEPTCD = :DID_VAL)
              AND (:LID_FLAG IS NULL OR B.LINECD = :LID_VAL)
              AND (:WID_FLAG IS NULL OR B.WORKCD = :WID_VAL)
              AND (:S_FLAG   IS NULL OR UPPER(A.EMPCD) LIKE :S_VAL)
              AND (:ST_FLAG  IS NULL OR (" + statusExpr + @") = :ST_VAL)
              AND (:MT_FLAG  IS NULL OR (" + MissingTypeSqlExpr + @") = :MT_VAL)
              " + (scopeFilter?.SqlClause ?? "")
              // Quản lý có phạm vi gồm cả tổ của chính mình: đơn tự khai của mình KHÔNG hiện / không đếm badge (không tự duyệt được,
              // phải chờ cấp trên) — báo lỗi thật 24/12/2026 (15090709 Manager thấy số 1 ở menu). Trang HR (xem toàn công ty) vẫn thấy.
              + (scopeFilter != null ? " AND A.EMPCD <> :SELF_EMP" : "");

        var baseParams = new List<OracleParameter>
        {
            new OracleParameter("D_FROM",  OracleDbType.Date)     { Value = fromDate.Date },
            new OracleParameter("D_TO",    OracleDbType.Date)     { Value = toDate.Date },
            new OracleParameter("DID_FLAG",OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(deptId) ? null : "Y") ?? DBNull.Value },
            new OracleParameter("DID_VAL", OracleDbType.Varchar2) { Value = (object?)deptId ?? DBNull.Value },
            new OracleParameter("LID_FLAG",OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(lineId) ? null : "Y") ?? DBNull.Value },
            new OracleParameter("LID_VAL", OracleDbType.Varchar2) { Value = (object?)lineId ?? DBNull.Value },
            new OracleParameter("WID_FLAG",OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(workId) ? null : "Y") ?? DBNull.Value },
            new OracleParameter("WID_VAL", OracleDbType.Varchar2) { Value = (object?)workId ?? DBNull.Value },
            new OracleParameter("S_FLAG",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(search) ? null : "Y") ?? DBNull.Value },
            new OracleParameter("S_VAL",   OracleDbType.Varchar2) { Value = searchPattern },
            new OracleParameter("ST_FLAG", OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(status) ? null : "Y") ?? DBNull.Value },
            new OracleParameter("ST_VAL",  OracleDbType.Varchar2) { Value = (object?)status ?? DBNull.Value },
            new OracleParameter("MT_FLAG", OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(missingType) ? null : "Y") ?? DBNull.Value },
            new OracleParameter("MT_VAL",  OracleDbType.Varchar2) { Value = (object?)missingType ?? DBNull.Value },
        };
        if (scopeFilter != null) { baseParams.AddRange(scopeFilter.Params); baseParams.Add(new OracleParameter("SELF_EMP", callerEmpCd)); }

        string sqlSummary = @"
            SELECT COUNT(*) TOTAL,
                   SUM(CASE WHEN (" + statusExpr + @") = 'MISSING'         THEN 1 ELSE 0 END) MISSING,
                   SUM(CASE WHEN (" + statusExpr + @") = 'PENDING_WORKER'  THEN 1 ELSE 0 END) PENDING_WORKER,
                   SUM(CASE WHEN (" + statusExpr + @") = 'PENDING_MANAGER' THEN 1 ELSE 0 END) PENDING_MANAGER,
                   SUM(CASE WHEN (" + statusExpr + @") = 'CONFIRMED'       THEN 1 ELSE 0 END) CONFIRMED
            " + fromSql + whereSql;

        var summaryRows = await _oracleService.ExecuteQueryAsync(sqlSummary, r => new
        {
            TOTAL           = r["TOTAL"] == DBNull.Value ? 0 : Convert.ToInt32(r["TOTAL"]),
            MISSING         = r["MISSING"] == DBNull.Value ? 0 : Convert.ToInt32(r["MISSING"]),
            PENDING_WORKER  = r["PENDING_WORKER"]  == DBNull.Value ? 0 : Convert.ToInt32(r["PENDING_WORKER"]),
            PENDING_MANAGER = r["PENDING_MANAGER"] == DBNull.Value ? 0 : Convert.ToInt32(r["PENDING_MANAGER"]),
            CONFIRMED       = r["CONFIRMED"] == DBNull.Value ? 0 : Convert.ToInt32(r["CONFIRMED"]),
        }, baseParams.Select(p => (OracleParameter)p.Clone()).ToArray());

        var summary = summaryRows.FirstOrDefault() ?? new { TOTAL = 0, MISSING = 0, PENDING_WORKER = 0, PENDING_MANAGER = 0, CONFIRMED = 0 };

        if (summary.TOTAL == 0)
            return new AttendanceMissingListResponse { success = true, summary = summary, total = 0, page = page, page_size = pageSize, total_pages = 0, can_confirm = canConfirm };

        string sqlData = @"
            SELECT * FROM (
                SELECT T.*, ROW_NUMBER() OVER (
                    ORDER BY DECODE(CONFIRM_STATUS,'MISSING',1,'PENDING_MANAGER',2,'PENDING_WORKER',3,4),
                             -- Sort theo role NV giống hệt Leave approval (yêu cầu 2026-09-22) — role
                             -- cao hơn (Expat/Manager/...) nổi lên trước trong list quản lý/Expat xác nhận.
                             CASE WHEN T.EMP_ROLE = 'Expat'         THEN 1
                                  WHEN T.EMP_ROLE = 'Manager'       THEN 2
                                  WHEN T.EMP_ROLE = 'DeputyManager' THEN 3
                                  WHEN T.EMP_ROLE = 'Supervisor'    THEN 4
                                  WHEN T.EMP_ROLE = 'HR'            THEN 5
                                  WHEN T.EMP_ROLE = 'Clerk'         THEN 6
                                  WHEN T.EMP_ROLE = 'Employee'      THEN 7
                                  ELSE 8 END,
                             DEPT_ID, EMPCD, WORK_DATE) RN
                FROM (
                    SELECT A.EMPCD, B.CNAME EMP_NAME, TO_CHAR(A.DAT,'YYYY-MM-DD') WORK_DATE,
                           B.DEPTCD DEPT_ID, C.DEPTNM DEPT_NAME, B.LINECD LINE_ID, C.TEAMNM LINE_NAME,
                           B.WORKCD WORK_ID, C.WORKNM WORK_NAME, RR2.ROLE_NAME EMP_ROLE,
                           -- ADD_TIME.TIME_IN/TIME_OUT HẦU NHƯ KHÔNG BAO GIỜ NULL — HR đã tự điền sẵn
                           -- giờ mặc định (giờ ca chuẩn) cho phía thiếu trước khi lưu. REASON mới là
                           -- tín hiệu thật; chỉ tin giờ ERP ở phía REASON xác nhận là giờ quẹt thẻ thật.
                           CASE WHEN UPPER(TRIM(A.REASON)) = 'NOT TIME OUT' THEN A.TIME_IN  ELSE NULL END ERP_TIME_IN,
                           CASE WHEN UPPER(TRIM(A.REASON)) = 'NOT TIME IN'  THEN A.TIME_OUT ELSE NULL END ERP_TIME_OUT,
                           A.SHIFTCD, S.STIME, S.ETIME, A.REASON, A.OVER_TIME,
                           CF.ID CONFIRM_ID, (" + statusExpr + @") CONFIRM_STATUS,
                           CF.WORKER_TIME_IN, CF.WORKER_TIME_OUT, CF.CONFIRM_TIME_IN, CF.CONFIRM_TIME_OUT,
                           CF.SHIFT_TYPE, CF.WORKER_NOTE, CF.NOTE, CF.REQUESTED_BY, CF.REQUESTED_DATE,
                           CF.CONFIRMED_BY, CF.CONFIRMED_DATE, CB.CNAME CONFIRMED_BY_NAME,
                           OT.OT_BEFORE, OT.OT_BEFORE_TIME, OT.OT_AFTER, OT.OT_AFTER_TIME
                    " + fromSql + @"
                    LEFT JOIN HRMS.ECM100 CB ON CB.EMPCD = CF.CONFIRMED_BY
                    -- Role NV — chỉ để sort list giống Leave, không phục vụ phân quyền gì khác ở đây.
                    LEFT JOIN HRMS.HR_USERS UR2 ON UR2.EMPCD = A.EMPCD
                    LEFT JOIN HRMS.HR_ROLES RR2 ON RR2.ID    = UR2.ROLE_ID
                    -- Tăng ca thật (log ERP) — dùng để nới trần/sàn giờ chọn khi quản lý xác nhận
                    -- và cảnh báo ""có tăng ca chưa chấm công"" (yêu cầu 2026-09-22, case thật
                    -- 26072207 21/9: quên bấm giờ ra + tăng ca sau ca 1 giờ, list trước đây không
                    -- biết có OT nên trần giờ ra bị chặn sai ở đúng giờ ca, không cho cộng thêm OT).
                    LEFT JOIN (
                        SELECT EMPCD, DAT,
                               MAX(OT_BEFORE) OT_BEFORE, MAX(OT_BEFORE_TIME) OT_BEFORE_TIME,
                               MAX(OT_AFTER)  OT_AFTER,  MAX(OT_AFTER_TIME)  OT_AFTER_TIME
                        FROM (
                            SELECT EMPCD, DAT, OT_BEFORE, OT_BEFORE_TIME, OT_AFTER, OT_AFTER_TIME
                            FROM HRMS.EBM300 WHERE DAT BETWEEN :D_FROM AND :D_TO
                            UNION ALL
                            SELECT EMPCD, DAT, OT_BEFORE, OT_BEFORE_TIME, OT_AFTER, OT_AFTER_TIME
                            FROM HRMS.EBM300_WAIT WHERE DAT BETWEEN :D_FROM AND :D_TO
                        )
                        GROUP BY EMPCD, DAT
                    ) OT ON OT.EMPCD = A.EMPCD AND TRUNC(OT.DAT) = TRUNC(A.DAT)
                    " + whereSql + @"
                ) T
            ) WHERE RN > :R_MIN AND RN <= :R_MAX
            ORDER BY RN";

        var dataParams = baseParams.Select(p => (OracleParameter)p.Clone()).ToList();
        dataParams.Add(new OracleParameter("R_MIN", offset));
        dataParams.Add(new OracleParameter("R_MAX", maxRn));

        var rows = await _oracleService.ExecuteQueryAsync(sqlData, r =>
        {
            string? erpIn  = FmtTime(r["ERP_TIME_IN"]);
            string? erpOut = FmtTime(r["ERP_TIME_OUT"]);
            string missingType = erpIn == null && erpOut == null ? "BOTH" : erpIn == null ? "IN" : "OUT";
            var (shiftStime, shiftEtime, isNight) = ComputeShiftDisplay(r["STIME"], r["ETIME"]);

            // Tăng ca thật live từ EBM300/EBM300_WAIT (join OT ở trên) — CF.SHIFT_TYPE chỉ có khi
            // NV đã khai (bước 1), MISSING/chưa khai thì CF null nên phải tính sống ở đây, không thì
            // quản lý xác nhận sẽ không biết NV có tăng ca để nới trần/sàn giờ chọn cho đúng (case
            // thật 26072207 21/9: quên giờ ra + tăng ca sau ca 1 giờ).
            string? otBeforeFlag = r["OT_BEFORE"]?.ToString();
            decimal otBeforeHours = r["OT_BEFORE_TIME"] == DBNull.Value ? 0m : Convert.ToDecimal(r["OT_BEFORE_TIME"]);
            string? otAfterFlag  = r["OT_AFTER"]?.ToString();
            decimal otAfterHours  = r["OT_AFTER_TIME"]  == DBNull.Value ? 0m : Convert.ToDecimal(r["OT_AFTER_TIME"]);
            bool hasOtBefore = otBeforeFlag == "Y" || otBeforeHours > 0;
            bool hasOtAfter  = !hasOtBefore && (otAfterFlag == "Y" || otAfterHours > 0);
            string liveShiftType = hasOtBefore ? "OT_BEFORE" : hasOtAfter ? "OT_AFTER" : "REGULAR";

            // Gợi ý giờ mặc định = giờ ca + tăng ca thật (giống hệt công thức ở GetMyDayAsync) — để
            // FE (modal xác nhận) nới đúng trần/sàn thay vì chặn cứng ở giờ ca gốc.
            string? suggestedIn = null, suggestedOut = null;
            string workDateCompact = (r["WORK_DATE"]?.ToString() ?? "").Replace("-", "");
            if (erpIn == null && !string.IsNullOrEmpty(shiftStime) &&
                DateTime.TryParseExact(workDateCompact + shiftStime.Replace(":", ""), "yyyyMMddHHmm", null,
                    System.Globalization.DateTimeStyles.None, out var baseIn))
            {
                if (hasOtBefore && otBeforeHours > 0) baseIn = baseIn.AddHours((double)-otBeforeHours);
                suggestedIn = baseIn.ToString("HH:mm");
            }
            if (erpOut == null && !string.IsNullOrEmpty(shiftEtime) &&
                DateTime.TryParseExact(workDateCompact + shiftEtime.Replace(":", ""), "yyyyMMddHHmm", null,
                    System.Globalization.DateTimeStyles.None, out var baseOut))
            {
                if (isNight) baseOut = baseOut.AddDays(1);
                if (hasOtAfter && otAfterHours > 0) baseOut = baseOut.AddHours((double)otAfterHours);
                suggestedOut = baseOut.ToString("HH:mm");
            }

            return new AttendanceMissingItem
            {
                EMPCD            = r["EMPCD"]?.ToString() ?? "",
                EMP_NAME         = r["EMP_NAME"]?.ToString(),
                WORK_DATE        = r["WORK_DATE"]?.ToString() ?? "",
                DEPT_ID          = r["DEPT_ID"]?.ToString(),
                DEPT_NAME        = r["DEPT_NAME"]?.ToString(),
                LINE_ID          = r["LINE_ID"]?.ToString(),
                LINE_NAME        = r["LINE_NAME"]?.ToString(),
                WORK_ID          = r["WORK_ID"]?.ToString(),
                WORK_NAME        = r["WORK_NAME"]?.ToString(),
                ERP_TIME_IN      = erpIn,
                ERP_TIME_OUT     = erpOut,
                SUGGESTED_TIME_IN  = suggestedIn,
                SUGGESTED_TIME_OUT = suggestedOut,
                MISSING_TYPE     = missingType,
                SHIFT_CD         = r["SHIFTCD"]?.ToString(),
                SHIFT_STIME      = shiftStime,
                SHIFT_ETIME      = shiftEtime,
                IS_NIGHT_SHIFT   = isNight,
                REASON           = r["REASON"]?.ToString(),
                OVER_TIME        = r["OVER_TIME"] == DBNull.Value ? null : Convert.ToDecimal(r["OVER_TIME"]),
                CONFIRM_ID       = r["CONFIRM_ID"] == DBNull.Value ? null : Convert.ToInt32(r["CONFIRM_ID"]),
                CONFIRM_STATUS   = r["CONFIRM_STATUS"]?.ToString(),
                WORKER_TIME_IN   = FmtTime(r["WORKER_TIME_IN"]),
                WORKER_TIME_OUT  = FmtTime(r["WORKER_TIME_OUT"]),
                CONFIRM_TIME_IN  = FmtTime(r["CONFIRM_TIME_IN"]),
                CONFIRM_TIME_OUT = FmtTime(r["CONFIRM_TIME_OUT"]),
                WORKER_OUT_NEXT_DAY  = IsNextDayOut(r["WORK_DATE"], r["WORKER_TIME_IN"], r["WORKER_TIME_OUT"]),
                CONFIRM_OUT_NEXT_DAY = IsNextDayOut(r["WORK_DATE"], r["CONFIRM_TIME_IN"], r["CONFIRM_TIME_OUT"]),
                CONFIRM_OUT_FULL     = r["CONFIRM_TIME_OUT"] is DateTime cofull ? cofull.ToString("dd/MM/yyyy HH:mm") : null,
                // Luôn ưu tiên live detect (OT_BEFORE_HOURS/OT_AFTER_HOURS bên dưới cũng luôn live) —
                // storedShiftType có thể lỗi thời nếu HR_ATT_CONFIRM được tạo (request-confirm) TRƯỚC
                // khi log tăng ca được duyệt trên ERP, làm badge "Tăng ca" không hiện dù giờ đã có log
                // (bug thật phát hiện 2026-10-22, case NV 26041602 21/10 — OT duyệt trễ 1 ngày).
                SHIFT_TYPE       = liveShiftType,
                OT_BEFORE_HOURS  = hasOtBefore ? otBeforeHours : (decimal?)null,
                OT_AFTER_HOURS   = hasOtAfter  ? otAfterHours  : (decimal?)null,
                WORKER_NOTE      = r["WORKER_NOTE"]?.ToString(),
                NOTE             = r["NOTE"]?.ToString(),
                REQUESTED_BY     = r["REQUESTED_BY"]?.ToString(),
                REQUESTED_DATE   = r["REQUESTED_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["REQUESTED_DATE"]).ToString("dd/MM/yyyy HH:mm"),
                CONFIRMED_BY     = r["CONFIRMED_BY"]?.ToString(),
                CONFIRMED_BY_NAME= r["CONFIRMED_BY_NAME"]?.ToString(),
                CONFIRMED_DATE   = r["CONFIRMED_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["CONFIRMED_DATE"]).ToString("dd/MM/yyyy HH:mm"),
                TOTAL_COUNT      = summary.TOTAL
            };
        }, dataParams.ToArray());

        // Giờ ra cổng cho các dòng thiếu giờ ra (1 lần truy vấn cho cả trang)
        static DateTime? Ymd(string v) => DateTime.TryParseExact(v, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var d) ? d : null;
        var needGp = rows.Where(x => x.ERP_TIME_OUT == null && Ymd(x.WORK_DATE) != null).ToList();
        if (needGp.Count > 0)
        {
            var dates = needGp.Select(x => Ymd(x.WORK_DATE)!.Value).ToList();
            var gp = await GetGatePassOutTimesAsync(needGp.Select(x => x.EMPCD), dates.Min(), dates.Max());
            foreach (var x in needGp)
                if (gp.TryGetValue((x.EMPCD, x.WORK_DATE), out var t)) x.GATEPASS_TIME_OUT = t;
        }

        return new AttendanceMissingListResponse
        {
            success     = true,
            summary     = summary,
            total       = summary.TOTAL,
            page        = page,
            page_size   = pageSize,
            total_pages = pageSize > 0 ? (int)Math.Ceiling((double)summary.TOTAL / pageSize) : 0,
            can_confirm = canConfirm,
            data        = rows
        };
    }

    // ─────────────────────────────────────────────────────────────────────────
    // HR/Admin đã gửi "xác nhận bổ sung" tăng ca (HR_OT_REQUEST.CONFIRM_STATUS='SUPP_PEND') cho NV —
    // Clerk/Supervisor/DeputyManager/Manager cần thấy trong đúng scope dept/line/work của mình để biết
    // mà nhắc NV (yêu cầu HR 2026-09-30). Chỉ đọc, không thao tác — NV vẫn tự ký ở OtConfirmForm.
    // Cùng logic tính hạn 3 ngày với GetOTToday/GetOTHRDetail (HR_api/Controllers/OTController.cs).
    public async Task<OtSuppPendingListResponse> GetSuppPendingOtAsync(
        string callerEmpCd, bool isAdminOrHr,
        string? deptId = null, string? lineId = null, string? workId = null, string? search = null,
        DateTime? fromDate = null, DateTime? toDate = null, string? view = null)
    {
        isAdminOrHr = await SeesWholeCompanyAsync(callerEmpCd, isAdminOrHr, await GetRoleNameAsync(callerEmpCd), view);
        OTScopeFilterHelper.FilterResult? scopeFilter = null;
        if (!isAdminOrHr)
        {
            var hasScope = await _oracleService.ExecuteQueryAsync(
                "SELECT COUNT(*) CNT FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :SE AND ROWNUM = 1",
                r => Convert.ToInt32(r["CNT"]),
                new OracleParameter("SE", callerEmpCd));
            if (hasScope.FirstOrDefault() == 0)
                return new OtSuppPendingListResponse { success = true, message = "Chưa được phân quyền bộ phận" };
            scopeFilter = OTScopeFilterHelper.ForScopeByTuple(callerEmpCd, empAlias: "EC", prefix: "SC");
        }

        // Cùng bộ lọc dept/line/work/search với bảng chính (GetMissingListAsync) — trước đây danh
        // sách này luôn lấy TOÀN BỘ không lọc gì, bị chèn chung vào bảng khiến filter trông như hỏng
        // (yêu cầu/bug báo 2026-10-01: lọc Bộ Phận=P1 vẫn thấy dòng của bộ phận khác).
        string searchPattern = string.IsNullOrEmpty(search) ? "%" : "%" + search.ToUpper() + "%";

        // FIX 2026-10-01: trước đây lọc theo SUPP_REQUESTED_DATE >= SYSDATE-30 (ngày HR GỬI yêu cầu),
        // hoàn toàn KHÔNG LIÊN QUAN tới khoảng ngày (date_from/date_to) người dùng chọn ở bảng chính
        // (bảng chính lọc theo ADD_TIME.DAT = ngày công thiếu thật). 2 nguồn dữ liệu khác nhau
        // (ADD_TIME vs HR_OT_REQUEST) bị gộp chung 1 gridview nhưng không JOIN/lọc theo cùng 1 mốc
        // ngày — gây hiện tượng summary bảng chính = 0 (không có công thiếu trong khoảng ngày chọn)
        // trong khi 2 chip ký bổ sung vẫn ra số (vì chúng tự lấy 30 ngày riêng, không theo filter ngày
        // UI). Sửa: lọc theo R.WORK_DATE (ngày tăng ca thật) nằm trong CHÍNH khoảng date_from/date_to
        // mà người dùng đang chọn — khớp đúng ngữ nghĩa "cùng 1 khoảng ngày" với bảng chính.
        // SUPP_REQUESTED_DATE KHÔNG bị xoá khi NV ký xong (RetryAsUpdateAsync chỉ UPDATE
        // CONFIRM_STATUS/OT_HOURS/CONFIRM_DATE) — vẫn dùng cột này để nhận diện "đã từng là yêu cầu
        // ký bổ sung" (IS NOT NULL) dù giờ đã CONFIRMED; hạn 3 ngày của case PENDING vẫn tính từ đây.
        string sql = @"
            SELECT R.EMPCD, EC.CNAME EMP_NAME, B.DEPTNM, B.TEAMNM, B.WORKNM,
                   R.WORK_DATE, R.OT_HOURS, R.SUPP_REQUESTED_DATE, R.CONFIRM_STATUS, R.CONFIRM_DATE
            FROM HRMS.HR_OT_REQUEST R
            JOIN HRMS.ECM100 EC ON EC.EMPCD = R.EMPCD
            LEFT JOIN HRMS.EAM410 B ON B.DEPTCD = EC.DEPTCD AND B.LINECD = EC.LINECD AND B.WORKCD = EC.WORKCD
            WHERE R.SUPP_REQUESTED_DATE IS NOT NULL
              AND R.CONFIRM_STATUS IN ('SUPP_PEND','CONFIRMED')
              AND (:DF_FLAG IS NULL OR R.WORK_DATE >= :DF_VAL)
              AND (:DT_FLAG IS NULL OR R.WORK_DATE <= :DT_VAL)
              AND (:DID_FLAG IS NULL OR EC.DEPTCD = :DID_VAL)
              AND (:LID_FLAG IS NULL OR EC.LINECD = :LID_VAL)
              AND (:WID_FLAG IS NULL OR EC.WORKCD = :WID_VAL)
              AND (:S_FLAG   IS NULL OR UPPER(R.EMPCD) LIKE :S_VAL)
              " + (scopeFilter?.SqlClause ?? "") + @"
            ORDER BY R.SUPP_REQUESTED_DATE DESC";

        var pars = new List<OracleParameter>
        {
            new OracleParameter("DF_FLAG",  OracleDbType.Varchar2) { Value = (object?)(fromDate.HasValue ? "Y" : null) ?? DBNull.Value },
            new OracleParameter("DF_VAL",   OracleDbType.Date)     { Value = (object?)fromDate?.Date ?? DBNull.Value },
            new OracleParameter("DT_FLAG",  OracleDbType.Varchar2) { Value = (object?)(toDate.HasValue ? "Y" : null) ?? DBNull.Value },
            new OracleParameter("DT_VAL",   OracleDbType.Date)     { Value = (object?)toDate?.Date ?? DBNull.Value },
            new OracleParameter("DID_FLAG", OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(deptId) ? null : "Y") ?? DBNull.Value },
            new OracleParameter("DID_VAL",  OracleDbType.Varchar2) { Value = (object?)deptId ?? DBNull.Value },
            new OracleParameter("LID_FLAG", OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(lineId) ? null : "Y") ?? DBNull.Value },
            new OracleParameter("LID_VAL",  OracleDbType.Varchar2) { Value = (object?)lineId ?? DBNull.Value },
            new OracleParameter("WID_FLAG", OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(workId) ? null : "Y") ?? DBNull.Value },
            new OracleParameter("WID_VAL",  OracleDbType.Varchar2) { Value = (object?)workId ?? DBNull.Value },
            new OracleParameter("S_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(search) ? null : "Y") ?? DBNull.Value },
            new OracleParameter("S_VAL",    OracleDbType.Varchar2) { Value = searchPattern },
        };
        if (scopeFilter != null) pars.AddRange(scopeFilter.Params);

        var rows = await _oracleService.ExecuteQueryAsync(sql, r => new
        {
            Empcd       = r["EMPCD"]?.ToString() ?? "",
            EmpName     = r["EMP_NAME"]?.ToString(),
            DeptName    = r["DEPTNM"]?.ToString(),
            LineName    = r["TEAMNM"]?.ToString(),
            WorkName    = r["WORKNM"]?.ToString(),
            WorkDate    = r["WORK_DATE"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["WORK_DATE"]),
            OtHours     = r["OT_HOURS"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(r["OT_HOURS"]),
            SuppRequestedDate = r["SUPP_REQUESTED_DATE"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["SUPP_REQUESTED_DATE"]),
            ConfirmStatus = r["CONFIRM_STATUS"]?.ToString(),
            ConfirmDate   = r["CONFIRM_DATE"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["CONFIRM_DATE"])
        }, pars.ToArray());

        var now = DateTime.Now;
        var data = new List<OtSuppPendingItem>();
        foreach (var x in rows)
        {
            if (x.ConfirmStatus == "SUPP_PEND")
            {
                // Vẫn chờ NV ký — chỉ hiện khi còn trong hạn 3 ngày, giống logic cũ.
                if (!x.SuppRequestedDate.HasValue || now > x.SuppRequestedDate.Value.AddDays(3)) continue;
                data.Add(new OtSuppPendingItem
                {
                    EMPCD = x.Empcd, EMP_NAME = x.EmpName, DEPT_NAME = x.DeptName,
                    LINE_NAME = x.LineName, WORK_NAME = x.WorkName,
                    WORK_DATE = x.WorkDate?.ToString("yyyy-MM-dd") ?? "",
                    OT_HOURS = x.OtHours,
                    SUPP_DEADLINE = x.SuppRequestedDate!.Value.AddDays(3).ToString("yyyy-MM-dd"),
                    STATUS = "PENDING"
                });
            }
            else if (x.ConfirmStatus == "CONFIRMED")
            {
                // NV đã tự bổ sung ký xong — vẫn cho thấy (yêu cầu 2026-10-01), không giới hạn 3 ngày
                // vì việc đã xong rồi, chỉ cần biết lịch sử trong 30 ngày gần nhất.
                data.Add(new OtSuppPendingItem
                {
                    EMPCD = x.Empcd, EMP_NAME = x.EmpName, DEPT_NAME = x.DeptName,
                    LINE_NAME = x.LineName, WORK_NAME = x.WorkName,
                    WORK_DATE = x.WorkDate?.ToString("yyyy-MM-dd") ?? "",
                    OT_HOURS = x.OtHours,
                    SUPP_DEADLINE = x.SuppRequestedDate!.Value.AddDays(3).ToString("yyyy-MM-dd"),
                    STATUS = "DONE",
                    CONFIRMED_DATE = x.ConfirmDate?.ToString("yyyy-MM-dd HH:mm")
                });
            }
        }

        return new OtSuppPendingListResponse { success = true, data = data };
    }

    // Clerk/Supervisor/DeputyManager/Manager (hoặc Admin/HR) bấm "Nhắc xác nhận" từ danh sách trên —
    // gửi lại ĐÚNG thông báo OT_SUPP_REQUEST cho NV, KHÔNG đụng SUPP_REQUESTED_DATE nên hạn 3 ngày
    // giữ nguyên (chỉ nhắc, không gia hạn). Quản lý thường bị chặn scope giống ManagerConfirmAsync.
    public async Task<SimpleApiResponse> RemindSuppOtAsync(string actorEmpcd, bool isAdminOrHr, string empcd, DateTime workDate, string? view = null)
    {
        isAdminOrHr = await SeesWholeCompanyAsync(actorEmpcd, isAdminOrHr, await GetRoleNameAsync(actorEmpcd), view);
        if (!isAdminOrHr)
        {
            bool inScope = (await _oracleService.ExecuteQueryAsync(@"
                SELECT 1 X FROM HRMS.ECM100 EC
                WHERE EC.EMPCD = :TARGET
                  AND (EC.DEPTCD, EC.LINECD, EC.WORKCD) IN (
                      SELECT DEPTCD, LINECD, WORKCD FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :ACTOR)
                  AND ROWNUM = 1",
                r => 1,
                new OracleParameter("TARGET", empcd),
                new OracleParameter("ACTOR", actorEmpcd))).Any();
            if (!inScope) return new SimpleApiResponse { success = false, message = "Bạn không thuộc phạm vi quản lý của nhân viên này" };
        }

        var pending = (await _oracleService.ExecuteQueryAsync(
            "SELECT SUPP_REQUESTED_DATE FROM HRMS.HR_OT_REQUEST WHERE EMPCD = :E AND WORK_DATE = :WD AND CONFIRM_STATUS = 'SUPP_PEND' AND ROWNUM = 1",
            r => r["SUPP_REQUESTED_DATE"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["SUPP_REQUESTED_DATE"]),
            new OracleParameter("E", empcd), new OracleParameter("WD", workDate))).FirstOrDefault();

        if (pending == null) return new SimpleApiResponse { success = false, message = "NV đã xác nhận rồi hoặc yêu cầu đã hết hạn" };

        _notiSvc.OTSupplementRequested(empcd, actorEmpcd, workDate);
        return new SimpleApiResponse { success = true, message = "Đã gửi nhắc xác nhận" };
    }

    // ─────────────────────────────────────────────────────────────────────────
    // NV xem lại chính ngày của mình (WorkerForm) — KHÔNG áp scope quản lý (ai cũng được xem
    // ngày của chính mình, không cần HR_USERS_DEPT).
    // ─────────────────────────────────────────────────────────────────────────
    public async Task<AttendanceMissingItem?> GetMyDayAsync(string empcd, DateTime workDate)
    {
        const string sql = @"
            SELECT A.EMPCD, B.CNAME EMP_NAME, TO_CHAR(A.DAT,'YYYY-MM-DD') WORK_DATE,
                   B.DEPTCD DEPT_ID, C.DEPTNM DEPT_NAME, B.LINECD LINE_ID, C.TEAMNM LINE_NAME,
                   B.WORKCD WORK_ID, C.WORKNM WORK_NAME,
                   CASE WHEN UPPER(TRIM(A.REASON)) = 'NOT TIME OUT' THEN A.TIME_IN  ELSE NULL END ERP_TIME_IN,
                   CASE WHEN UPPER(TRIM(A.REASON)) = 'NOT TIME IN'  THEN A.TIME_OUT ELSE NULL END ERP_TIME_OUT,
                   A.SHIFTCD, S.STIME, S.ETIME, A.REASON, A.OVER_TIME,
                   CF.ID CONFIRM_ID, NVL(CF.CONFIRM_STATUS,'MISSING') CONFIRM_STATUS,
                   CF.WORKER_TIME_IN, CF.WORKER_TIME_OUT, CF.CONFIRM_TIME_IN, CF.CONFIRM_TIME_OUT,
                   CF.SHIFT_TYPE, CF.WORKER_NOTE, CF.NOTE, CF.REQUESTED_BY, CF.REQUESTED_DATE, CF.CONFIRMED_BY, CF.CONFIRMED_DATE
            FROM HRMS.ADD_TIME A
            JOIN HRMS.ECM100 B ON B.EMPCD = A.EMPCD
            JOIN HRMS.EAM410 C ON C.DEPTCD = B.DEPTCD AND C.LINECD = B.LINECD AND C.WORKCD = B.WORKCD
            LEFT JOIN HRMS.EBM100 S ON S.SHIFTCD = A.SHIFTCD
            LEFT JOIN HRMS.HR_ATT_CONFIRM CF ON CF.EMPCD = A.EMPCD AND TRUNC(CF.WORK_DATE) = TRUNC(A.DAT)
            WHERE A.EMPCD = :EMPCD AND TRUNC(A.DAT) = :WORK_DATE AND " + ValidReasonSqlFilter + NotBusinessTripSqlFilter + @" AND ROWNUM = 1";

        var rows = await _oracleService.ExecuteQueryAsync(sql, r =>
        {
            string? erpIn  = FmtTime(r["ERP_TIME_IN"]);
            string? erpOut = FmtTime(r["ERP_TIME_OUT"]);
            var (shiftStime, shiftEtime, isNight) = ComputeShiftDisplay(r["STIME"], r["ETIME"]);
            return new AttendanceMissingItem
            {
                EMPCD            = r["EMPCD"]?.ToString() ?? "",
                EMP_NAME         = r["EMP_NAME"]?.ToString(),
                WORK_DATE        = r["WORK_DATE"]?.ToString() ?? "",
                DEPT_ID          = r["DEPT_ID"]?.ToString(),
                DEPT_NAME        = r["DEPT_NAME"]?.ToString(),
                LINE_ID          = r["LINE_ID"]?.ToString(),
                LINE_NAME        = r["LINE_NAME"]?.ToString(),
                WORK_ID          = r["WORK_ID"]?.ToString(),
                WORK_NAME        = r["WORK_NAME"]?.ToString(),
                ERP_TIME_IN      = erpIn,
                ERP_TIME_OUT     = erpOut,
                MISSING_TYPE     = erpIn == null && erpOut == null ? "BOTH" : erpIn == null ? "IN" : "OUT",
                SHIFT_CD         = r["SHIFTCD"]?.ToString(),
                SHIFT_STIME      = shiftStime,
                SHIFT_ETIME      = shiftEtime,
                IS_NIGHT_SHIFT   = isNight,
                REASON           = r["REASON"]?.ToString(),
                OVER_TIME        = r["OVER_TIME"] == DBNull.Value ? null : Convert.ToDecimal(r["OVER_TIME"]),
                CONFIRM_ID       = r["CONFIRM_ID"] == DBNull.Value ? null : Convert.ToInt32(r["CONFIRM_ID"]),
                CONFIRM_STATUS   = r["CONFIRM_STATUS"]?.ToString(),
                WORKER_TIME_IN   = FmtTime(r["WORKER_TIME_IN"]),
                WORKER_TIME_OUT  = FmtTime(r["WORKER_TIME_OUT"]),
                CONFIRM_TIME_IN  = FmtTime(r["CONFIRM_TIME_IN"]),
                CONFIRM_TIME_OUT = FmtTime(r["CONFIRM_TIME_OUT"]),
                WORKER_OUT_NEXT_DAY  = IsNextDayOut(r["WORK_DATE"], r["WORKER_TIME_IN"], r["WORKER_TIME_OUT"]),
                CONFIRM_OUT_NEXT_DAY = IsNextDayOut(r["WORK_DATE"], r["CONFIRM_TIME_IN"], r["CONFIRM_TIME_OUT"]),
                CONFIRM_OUT_FULL     = r["CONFIRM_TIME_OUT"] is DateTime cofull ? cofull.ToString("dd/MM/yyyy HH:mm") : null,
                SHIFT_TYPE       = r["SHIFT_TYPE"]?.ToString(),
                WORKER_NOTE      = r["WORKER_NOTE"]?.ToString(),
                NOTE             = r["NOTE"]?.ToString(),
                REQUESTED_BY     = r["REQUESTED_BY"]?.ToString(),
                CONFIRMED_BY     = r["CONFIRMED_BY"]?.ToString(),
            };
        },
        new OracleParameter("EMPCD", empcd),
        new OracleParameter("WORK_DATE", workDate.Date));

        var item = rows.FirstOrDefault();
        if (item == null) return null;

        // Luôn auto-detect live từ ERP, KHÔNG giữ lại SHIFT_TYPE cũ trên HR_ATT_CONFIRM — record có
        // thể được tạo (request-confirm) TRƯỚC khi log tăng ca được duyệt trên ERP, giữ giá trị cũ
        // sẽ làm badge "Tăng ca" không hiện dù giờ ERP đã có log (bug thật 2026-10-22, case NV
        // 26041602 21/10 — OT duyệt trễ 1 ngày, cùng gốc với GetMissingListAsync).
        var (shiftType, otBeforeHours, otAfterHours) = await GetShiftTypeInfoAsync(empcd, workDate);
        item.SHIFT_TYPE = shiftType;
        // Số giờ tăng ca thật (yêu cầu 2026-09-22: hiện rõ "tăng ca mấy giờ" cho công nhân tự khai,
        // không chỉ quản lý/HR/Clerk/Expat/Admin bên list mới thấy).
        if (shiftType == "OT_BEFORE" && otBeforeHours > 0) item.OT_BEFORE_HOURS = otBeforeHours;
        if (shiftType == "OT_AFTER"  && otAfterHours  > 0) item.OT_AFTER_HOURS  = otAfterHours;

        // Gợi ý giờ mặc định = giờ ca làm việc (STIME/ETIME), cộng thêm giờ tăng ca trước/sau nếu
        // ERP có log — NV chỉ cần xác nhận thay vì gõ tay từ đầu (yêu cầu 2026-09-18).
        if (item.ERP_TIME_IN == null && !string.IsNullOrEmpty(item.SHIFT_STIME) &&
            DateTime.TryParseExact(workDate.ToString("yyyyMMdd") + item.SHIFT_STIME.Replace(":", ""), "yyyyMMddHHmm", null,
                System.Globalization.DateTimeStyles.None, out var baseIn))
        {
            if (shiftType == "OT_BEFORE" && otBeforeHours > 0) baseIn = baseIn.AddHours((double)-otBeforeHours);
            item.SUGGESTED_TIME_IN = baseIn.ToString("HH:mm");
        }
        if (item.ERP_TIME_OUT == null && !string.IsNullOrEmpty(item.SHIFT_ETIME) &&
            DateTime.TryParseExact(workDate.ToString("yyyyMMdd") + item.SHIFT_ETIME.Replace(":", ""), "yyyyMMddHHmm", null,
                System.Globalization.DateTimeStyles.None, out var baseOut))
        {
            if (item.IS_NIGHT_SHIFT) baseOut = baseOut.AddDays(1);
            if (shiftType == "OT_AFTER" && otAfterHours > 0) baseOut = baseOut.AddHours((double)otAfterHours);
            item.SUGGESTED_TIME_OUT = baseOut.ToString("HH:mm");
        }
        if (item.ERP_TIME_OUT == null)
        {
            var gp = await GetGatePassOutTimesAsync(new[] { empcd }, workDate.Date, workDate.Date);
            if (gp.TryGetValue((empcd, workDate.ToString("yyyy-MM-dd")), out var gpOut)) item.GATEPASS_TIME_OUT = gpOut;
        }

        return item;
    }

    // Đơn RA CỔNG loại "OUT" (ra về luôn, không quay lại) ĐÃ DUYỆT → giờ ra thật của NV hôm đó. HR 24/12/2026:
    // NV quên quẹt ra mà có đơn ra cổng thì lấy giờ ra cổng (case 26042018 21/12: ca D1 + tăng ca 3h, về 18:30).
    private async Task<Dictionary<(string, string), string>> GetGatePassOutTimesAsync(IEnumerable<string> empcds, DateTime from, DateTime to)
    {
        var res = new Dictionary<(string, string), string>();
        var list = empcds.Where(e => !string.IsNullOrWhiteSpace(e)).Distinct().ToList();
        for (int i = 0; i < list.Count; i += 500)
        {
            var chunk = list.Skip(i).Take(500).ToList();
            var ps = new List<OracleParameter>
            {
                new("D_FROM", OracleDbType.Date) { Value = from.Date },
                new("D_TO",   OracleDbType.Date) { Value = to.Date.AddDays(1) },
            };
            var names = chunk.Select((e, k) => { ps.Add(new OracleParameter("E" + k, e)); return ":E" + k; });
            var rows = await _oracleService.ExecuteQueryAsync($@"
                SELECT R.EMPCD, G.OUT_TIME
                  FROM HRMS.HR_GATEPASS_REQUEST G
                  JOIN HRMS.HR_REQUEST R ON R.REQUEST_ID = G.REQUEST_ID
                 WHERE R.STATUS = 'APPROVED' AND G.GP_TYPE = 'OUT' AND G.OUT_TIME IS NOT NULL
                   AND G.OUT_TIME >= :D_FROM AND G.OUT_TIME < :D_TO
                   AND R.EMPCD IN ({string.Join(",", names)})
                 ORDER BY G.OUT_TIME",
                r => (E: r["EMPCD"]?.ToString() ?? "", T: Convert.ToDateTime(r["OUT_TIME"])), ps.ToArray());
            foreach (var x in rows) res[(x.E, x.T.ToString("yyyy-MM-dd"))] = x.T.ToString("HH:mm");   // nhiều đơn → lấy đơn muộn nhất
        }
        return res;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Các ngày công nhân CẦN tự khai/khai lại (MISSING/PENDING_WORKER/REJECTED) — nguồn cho badge
    // menu sidebar + list gợi ý ngày trên WorkerForm (không cần scope quản lý, chỉ đúng chính NV).
    // ─────────────────────────────────────────────────────────────────────────
    // Chỉ lấy trong tháng hiện tại (yêu cầu 2026-09-21) — trước đây lookback 60 ngày dồn quá nhiều
    // ngày cũ vào danh sách gợi ý, công nhân nhấn không hết.
    public async Task<List<MyPendingDayItem>> GetMyPendingDaysAsync(string empcd)
    {
        if (string.IsNullOrEmpty(empcd)) return new();

        const string sql = @"
            SELECT TO_CHAR(A.DAT,'YYYY-MM-DD') WORK_DATE,
                   NVL(CF.CONFIRM_STATUS,'MISSING') CONFIRM_STATUS,
                   A.REASON
            FROM HRMS.ADD_TIME A
            LEFT JOIN HRMS.HR_ATT_CONFIRM CF ON CF.EMPCD = A.EMPCD AND TRUNC(CF.WORK_DATE) = TRUNC(A.DAT)
            WHERE A.EMPCD = :EMPCD
              AND A.DAT BETWEEN :D_FROM AND :D_TO
              AND " + ValidReasonSqlFilter + NotBusinessTripSqlFilter + @"
              AND NVL(CF.CONFIRM_STATUS,'MISSING') IN ('MISSING','PENDING_WORKER','REJECTED')
            ORDER BY A.DAT DESC";

        var today = DateTime.Today;
        // Chỉ lấy tới hôm qua — dữ liệu ADD_TIME hôm nay chưa chốt (xem ghi chú ở
        // SubmitWorkerConfirmAsync), chưa nên gợi ý công nhân khai ngay.
        var yesterday    = today.AddDays(-1);
        var startOfMonth = new DateTime(today.Year, today.Month, 1);
        // Ngày 1 đầu tháng: "hôm qua" rơi vào tháng trước, startOfMonth > yesterday sẽ ra khoảng
        // rỗng — lùi D_FROM về đúng "hôm qua" để không mất ngày đó khỏi gợi ý.
        var dFrom = yesterday < startOfMonth ? yesterday : startOfMonth;
        return await _oracleService.ExecuteQueryAsync(sql, r =>
        {
            var (inMissing, outMissing) = ClassifyReason(r["REASON"]?.ToString());
            return new MyPendingDayItem
            {
                WORK_DATE      = r["WORK_DATE"]?.ToString() ?? "",
                CONFIRM_STATUS = r["CONFIRM_STATUS"]?.ToString() ?? "MISSING",
                MISSING_TYPE   = inMissing && outMissing ? "BOTH" : inMissing ? "IN" : "OUT"
            };
        },
        new OracleParameter("EMPCD",  empcd),
        new OracleParameter("D_FROM", dFrom),
        new OracleParameter("D_TO",   yesterday));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Bước 1 — công nhân khai giờ vào/ra thực tế (tự khởi tạo từ lịch Home, hoặc sau khi
    // được HR/Clerk/Admin gửi yêu cầu — record đã tồn tại ở PENDING_WORKER).
    // ─────────────────────────────────────────────────────────────────────────
    public async Task<AttendanceConfirmActionResult> SubmitWorkerConfirmAsync(WorkerSubmitRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.EMPCD) ||
            !DateTime.TryParseExact(req.WORK_DATE, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var workDate))
            return Fail(req.EMPCD, req.WORK_DATE, "Thông tin không hợp lệ");

        if (string.IsNullOrEmpty(req.TIME_IN) && string.IsNullOrEmpty(req.TIME_OUT))
            return Fail(req.EMPCD, req.WORK_DATE, "Vui lòng nhập ít nhất 1 giờ vào/ra");

        // HR yêu cầu 05/12/2026: BẮT BUỘC ghi chú (lý do thiếu chấm công) — tối thiểu 3 ký tự để khỏi gõ "." cho qua
        if ((req.NOTE ?? "").Trim().Length < 3)
            return Fail(req.EMPCD, req.WORK_DATE, "Vui lòng nhập ghi chú (lý do thiếu chấm công)");

        // HR yêu cầu 2026-09-22: dữ liệu ADD_TIME của HÔM NAY chưa chốt — buổi sáng bên chấm công tự
        // thêm vân tay tạm cho người xin vào trễ + người quên thật để kịp báo cáo 10h, qua sáng hôm
        // sau mới gỡ cờ và đồng bộ lại vân tay thật. Nên chỉ cho khai/duyệt từ hôm qua trở về trước,
        // tránh công nhân xác nhận nhầm 1 giờ tạm rồi tối đó ERP đổi lại giờ thật gây lệch dữ liệu.
        if (workDate.Date >= DateTime.Today)
            return Fail(req.EMPCD, req.WORK_DATE, "Dữ liệu chấm công hôm nay chưa chốt (ERP đồng bộ lại vân tay vào sáng hôm sau) — vui lòng xác nhận từ ngày mai trở đi");

        if (await IsBusinessTripAsync(req.EMPCD, workDate))
            return Fail(req.EMPCD, req.WORK_DATE, "Ngày này bạn đi công tác — không cần xác nhận chấm công");

        var shift = await _shiftLookup.GetShiftForDateAsync(req.EMPCD, workDate);
        bool isNightShift = shift != null && int.TryParse(shift.STIME, out var st) && int.TryParse(shift.ETIME, out var et) && st > et;

        // Loại ca + số giờ tăng ca tự detect từ log trên ERP (EBM300/EBM300_WAIT.OT_BEFORE/OT_AFTER)
        // — KHÔNG để công nhân tự chọn, tránh chọn sai (yêu cầu 2026-09-18: "có tăng ca là có log
        // trên ERP, check thôi chứ đâu cần công nhân chọn").
        var (shiftType, otBeforeHours, otAfterHours) = await GetShiftTypeInfoAsync(req.EMPCD, workDate);

        DateTime? timeIn  = CombineTime(workDate, req.TIME_IN);
        DateTime? timeOut = CombineTime(workDate, req.TIME_OUT);
        // Giờ ra bé hơn giờ vào = ra qua nửa đêm hôm sau — ca đêm HOẶC ca ngày tăng ca qua 0h (D1 14:00-22:00
        // + 3h → ra 01:00). Trước 24/12/2026 chỉ áp ca đêm nên "13:45 → 00:00" bị hiểu là 00:00 CÙNG ngày.
        if (timeIn.HasValue && timeOut.HasValue && timeOut < timeIn)
            timeOut = timeOut.Value.AddDays(1);

        var boundErr = await ValidateTimeBoundsAsync(req.EMPCD, workDate, shift, isNightShift, shiftType, otBeforeHours, otAfterHours, timeIn, timeOut);
        if (boundErr != null) return Fail(req.EMPCD, req.WORK_DATE, boundErr);

        var existing = (await _oracleService.ExecuteQueryAsync(
            "SELECT ID, CONFIRM_STATUS FROM HRMS.HR_ATT_CONFIRM WHERE EMPCD = :E AND TRUNC(WORK_DATE) = :WD AND ROWNUM = 1",
            r => new { ID = Convert.ToInt32(r["ID"]), STATUS = r["CONFIRM_STATUS"]?.ToString() },
            new OracleParameter("E", req.EMPCD), new OracleParameter("WD", workDate.Date))).FirstOrDefault();

        int confirmId;
        string? oldStatus = existing?.STATUS;

        if (existing == null)
        {
            var outIdParam = new OracleParameter("OUT_ID", OracleDbType.Decimal, System.Data.ParameterDirection.Output);
            await _oracleService.ExecuteNonQueryAsync(@"
                INSERT INTO HRMS.HR_ATT_CONFIRM
                    (EMPCD, WORK_DATE, SHIFT_CD, SHIFT_TYPE, WORKER_TIME_IN, WORKER_TIME_OUT, WORKER_NOTE, CONFIRM_STATUS, INST_ID)
                VALUES
                    (:EMPCD, :WORK_DATE, :SHIFT_CD, :SHIFT_TYPE, :TIME_IN, :TIME_OUT, :WNOTE, 'PENDING_MANAGER', :EMPCD2)
                RETURNING ID INTO :OUT_ID",
                new OracleParameter("EMPCD",      req.EMPCD),
                new OracleParameter("WORK_DATE",  workDate.Date),
                new OracleParameter("SHIFT_CD",   (object?)shift?.SHIFTCD ?? DBNull.Value),
                new OracleParameter("SHIFT_TYPE", shiftType),
                new OracleParameter("TIME_IN",    (object?)timeIn  ?? DBNull.Value),
                new OracleParameter("TIME_OUT",   (object?)timeOut ?? DBNull.Value),
                new OracleParameter("WNOTE",      (object?)req.NOTE ?? DBNull.Value),
                new OracleParameter("EMPCD2",     req.EMPCD),
                outIdParam);
            confirmId = outIdParam.Value is Oracle.ManagedDataAccess.Types.OracleDecimal od && !od.IsNull ? decimal.ToInt32(od.Value) : 0;
        }
        else
        {
            if (existing.STATUS == "CONFIRMED")
                return Fail(req.EMPCD, req.WORK_DATE, "Ngày này đã được xác nhận rồi");

            confirmId = existing.ID;
            await _oracleService.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_ATT_CONFIRM
                   SET SHIFT_CD = :SHIFT_CD, SHIFT_TYPE = :SHIFT_TYPE,
                       WORKER_TIME_IN = :TIME_IN, WORKER_TIME_OUT = :TIME_OUT, WORKER_NOTE = :WNOTE,
                       CONFIRM_STATUS = 'PENDING_MANAGER', UPDT_ID = :EMPCD
                 WHERE ID = :ID",
                new OracleParameter("SHIFT_CD",   (object?)shift?.SHIFTCD ?? DBNull.Value),
                new OracleParameter("SHIFT_TYPE", shiftType),
                new OracleParameter("TIME_IN",    (object?)timeIn  ?? DBNull.Value),
                new OracleParameter("TIME_OUT",   (object?)timeOut ?? DBNull.Value),
                new OracleParameter("WNOTE",      (object?)req.NOTE ?? DBNull.Value),
                new OracleParameter("EMPCD",      req.EMPCD),
                new OracleParameter("ID",         confirmId));
        }

        _log.Log(AttendanceConfirmLogHelper.LogAction.WORKER_SUBMIT, confirmId, req.EMPCD, workDate,
            oldStatus, "PENDING_MANAGER", $"NV khai {req.TIME_IN}-{req.TIME_OUT}", req.EMPCD);

        _notiSvc.AttendanceConfirmSubmitted(req.EMPCD, req.EMPCD, workDate);   // thông báo dùng số thẻ, không cần tra tên

        return new AttendanceConfirmActionResult { EMPCD = req.EMPCD, WORK_DATE = req.WORK_DATE, OK = true, MESSAGE = "Đã gửi khai báo, chờ quản lý xác nhận" };
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Bước 2 — CHỈ quản lý đúng scope dept/line/work của NV mới được xác nhận (yêu cầu HR
    // 2026-09-18: "hr không có thao tác, chỉ công nhân + quản lý mới đúng quy trình"). Admin/HR
    // KHÔNG còn được xác nhận thay nữa — chỉ xem danh sách/xuất Excel/gửi nhắc (RequestConfirmBulkAsync).
    // ─────────────────────────────────────────────────────────────────────────
    public async Task<AttendanceConfirmActionResult> ManagerConfirmAsync(ManagerConfirmRequest req)
    {
        var existing = (await _oracleService.ExecuteQueryAsync(
            "SELECT ID, EMPCD, WORK_DATE, CONFIRM_STATUS FROM HRMS.HR_ATT_CONFIRM WHERE ID = :ID AND ROWNUM = 1",
            r => new
            {
                ID       = Convert.ToInt32(r["ID"]),
                EMPCD    = r["EMPCD"]?.ToString() ?? "",
                WorkDate = Convert.ToDateTime(r["WORK_DATE"]),
                STATUS   = r["CONFIRM_STATUS"]?.ToString()
            },
            new OracleParameter("ID", req.CONFIRM_ID))).FirstOrDefault();

        if (existing == null) return Fail("", null, "Không tìm thấy yêu cầu xác nhận");
        if (existing.STATUS == "PENDING_WORKER") return Fail(existing.EMPCD, null, "Nhân viên chưa khai giờ, chưa thể xác nhận");
        if (await IsBusinessTripAsync(existing.EMPCD, existing.WorkDate))
            return Fail(existing.EMPCD, null, "Ngày này nhân viên đi công tác — không cần xác nhận chấm công");

        bool inScope = (await _oracleService.ExecuteQueryAsync(@"
            SELECT 1 X FROM HRMS.ECM100 EC
            WHERE EC.EMPCD = :TARGET
              AND (EC.DEPTCD, EC.LINECD, EC.WORKCD) IN (
                  SELECT DEPTCD, LINECD, WORKCD FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :ACTOR)
              AND ROWNUM = 1",
            r => 1,
            new OracleParameter("TARGET", existing.EMPCD),
            new OracleParameter("ACTOR", req.ACTOR_EMPCD))).Any();

        if (!inScope) return Fail(existing.EMPCD, null, "Bạn không thuộc phạm vi quản lý của nhân viên này");

        var actorRole = await GetRoleNameAsync(req.ACTOR_EMPCD);
        if (!await _approvalConfig.HasApprovalPermissionAsync(actorRole))
            return Fail(existing.EMPCD, null, "Bạn không có quyền xác nhận");

        // Áp cùng rule phân cấp role với Leave/GatePass (yêu cầu 2026-09-21) — trước đây chỉ check
        // scope dept + level ≥ Supervisor, KHÔNG so role người xác nhận với role NV, nên 1 Supervisor
        // cùng scope vẫn xác nhận được cho cả Manager dù đáng lẽ phải là Expat/Admin mới đúng.
        var requesterRole = await GetRoleNameAsync(existing.EMPCD);
        if (!await _approvalConfig.CanApproveAsync(actorRole, requesterRole))
            return Fail(existing.EMPCD, null, $"Yêu cầu này cần {await _approvalConfig.RequiredApproverNameAsync(requesterRole)} xác nhận.");

        string newStatus = req.STATUS == "REJECTED" ? "REJECTED" : "CONFIRMED";

        // Từ chối bắt buộc có ghi chú để công nhân biết lý do — chặn thật ở đây, không chỉ validate
        // phía FE (yêu cầu 2026-09-22).
        if (newStatus == "REJECTED" && string.IsNullOrWhiteSpace(req.NOTE))
            return Fail(existing.EMPCD, null, "Vui lòng nhập lý do từ chối để nhân viên biết");

        DateTime? timeIn  = CombineTime(existing.WorkDate, req.TIME_IN);
        DateTime? timeOut = CombineTime(existing.WorkDate, req.TIME_OUT);
        if (timeIn.HasValue && timeOut.HasValue && timeOut < timeIn) timeOut = timeOut.Value.AddDays(1);

        // Chốt giờ (CONFIRMED) cũng phải trong ca + tăng ca thật trên ERP — giờ này là căn cứ tính công/lương
        if (newStatus == "CONFIRMED")
        {
            var shiftC = await _shiftLookup.GetShiftForDateAsync(existing.EMPCD, existing.WorkDate);
            bool nightC = shiftC != null && int.TryParse(shiftC.STIME, out var stc) && int.TryParse(shiftC.ETIME, out var etc) && stc > etc;
            var (stC, obC, oaC) = await GetShiftTypeInfoAsync(existing.EMPCD, existing.WorkDate);
            var errC = await ValidateTimeBoundsAsync(existing.EMPCD, existing.WorkDate, shiftC, nightC, stC, obC, oaC, timeIn, timeOut);
            if (errC != null) return Fail(existing.EMPCD, null, errC);
        }

        await _oracleService.ExecuteNonQueryAsync(@"
            UPDATE HRMS.HR_ATT_CONFIRM
               SET CONFIRM_TIME_IN = :TIME_IN, CONFIRM_TIME_OUT = :TIME_OUT, NOTE = :NOTE,
                   CONFIRM_STATUS = :STATUS, CONFIRMED_BY = :ACTOR, CONFIRMED_DATE = SYSDATE, UPDT_ID = :ACTOR2
             WHERE ID = :ID",
            new OracleParameter("TIME_IN",  (object?)timeIn  ?? DBNull.Value),
            new OracleParameter("TIME_OUT", (object?)timeOut ?? DBNull.Value),
            new OracleParameter("NOTE",     (object?)req.NOTE ?? DBNull.Value),
            new OracleParameter("STATUS",   newStatus),
            new OracleParameter("ACTOR",    req.ACTOR_EMPCD),
            new OracleParameter("ACTOR2",   req.ACTOR_EMPCD),
            new OracleParameter("ID",       req.CONFIRM_ID));

        _log.Log(newStatus == "CONFIRMED" ? AttendanceConfirmLogHelper.LogAction.MANAGER_CONFIRM : AttendanceConfirmLogHelper.LogAction.MANAGER_REJECT,
            req.CONFIRM_ID, existing.EMPCD, existing.WorkDate, existing.STATUS, newStatus, req.NOTE, req.ACTOR_EMPCD);

        _notiSvc.AttendanceConfirmResult(existing.EMPCD, req.ACTOR_EMPCD, existing.WorkDate, newStatus);

        return new AttendanceConfirmActionResult
        {
            EMPCD = existing.EMPCD, WORK_DATE = existing.WorkDate.ToString("yyyy-MM-dd"), OK = true,
            MESSAGE = newStatus == "CONFIRMED" ? "Đã xác nhận" : "Đã từ chối"
        };
    }

    // ─────────────────────────────────────────────────────────────────────────
    // HR/Admin yêu cầu làm lại 1 bản ghi ĐÃ CONFIRMED (NV khai sai hoặc quản lý xác nhận nhầm, phát
    // hiện sau khi đã chốt) — hoặc ĐANG CHỜ QUẢN LÝ (PENDING_MANAGER): HR thấy NV khai sai thì yêu cầu làm lại
    // ngay, không phải chờ quản lý xác nhận xong (yêu cầu HR 22/12/2026) — tái dùng trạng thái REJECTED sẵn có (SubmitWorkerAsync chỉ chặn resubmit
    // khi status = CONFIRMED, cho qua khi REJECTED), KHÔNG thêm trạng thái mới (yêu cầu HR 2026-10-07).
    // NV tự khai lại từ đầu, quản lý PHẢI xác nhận lại qua đúng quy trình cũ — không tự CONFIRMED.
    // ─────────────────────────────────────────────────────────────────────────
    public async Task<AttendanceConfirmActionResult> HrRequestRedoAsync(int confirmId, string actorEmpcd, string note)
    {
        if (!await IsAdminOrHRAsync(actorEmpcd))
            return Fail("", null, "Chỉ Admin/HR được yêu cầu làm lại");
        if (string.IsNullOrWhiteSpace(note))
            return Fail("", null, "Vui lòng nhập lý do yêu cầu làm lại");

        var existing = (await _oracleService.ExecuteQueryAsync(
            "SELECT ID, EMPCD, WORK_DATE, CONFIRM_STATUS FROM HRMS.HR_ATT_CONFIRM WHERE ID = :ID AND ROWNUM = 1",
            r => new
            {
                EMPCD    = r["EMPCD"]?.ToString() ?? "",
                WorkDate = Convert.ToDateTime(r["WORK_DATE"]),
                STATUS   = r["CONFIRM_STATUS"]?.ToString()
            },
            new OracleParameter("ID", confirmId))).FirstOrDefault();

        if (existing != null && await IsBusinessTripAsync(existing.EMPCD, existing.WorkDate))
            return Fail(existing.EMPCD, null, "Ngày này nhân viên đi công tác — không cần làm lại xác nhận chấm công");

        if (existing == null) return Fail("", null, "Không tìm thấy bản ghi");
        if (existing.STATUS is not ("CONFIRMED" or "PENDING_MANAGER"))
            return Fail(existing.EMPCD, null, "Chỉ áp dụng cho bản ghi nhân viên đã khai (đang chờ quản lý hoặc đã xác nhận)");

        await _oracleService.ExecuteNonQueryAsync(@"
            UPDATE HRMS.HR_ATT_CONFIRM
               SET CONFIRM_STATUS = 'REJECTED', NOTE = :NOTE, CONFIRMED_BY = :ACTOR, CONFIRMED_DATE = SYSDATE, UPDT_ID = :ACTOR2
             WHERE ID = :ID AND CONFIRM_STATUS IN ('CONFIRMED', 'PENDING_MANAGER')",
            new OracleParameter("NOTE", note), new OracleParameter("ACTOR", actorEmpcd),
            new OracleParameter("ACTOR2", actorEmpcd), new OracleParameter("ID", confirmId));

        _log.Log(AttendanceConfirmLogHelper.LogAction.HR_REOPEN, confirmId, existing.EMPCD, existing.WorkDate,
            existing.STATUS, "REJECTED", $"HR yêu cầu làm lại: {note}", actorEmpcd);

        _notiSvc.AttendanceConfirmHrReopened(existing.EMPCD, actorEmpcd, existing.WorkDate, note);

        return new AttendanceConfirmActionResult
        {
            EMPCD = existing.EMPCD, WORK_DATE = existing.WorkDate.ToString("yyyy-MM-dd"), OK = true,
            MESSAGE = "Đã yêu cầu làm lại"
        };
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Admin/HR/Clerk gửi yêu cầu xác nhận tới 1 NV cho 1 ngày thiếu chấm công.
    // Mirror OTController.RequestSuppOneAsync — KHÔNG đụng ERP.
    // ─────────────────────────────────────────────────────────────────────────
    public async Task<AttendanceConfirmResponse> RequestConfirmBulkAsync(List<RequestConfirmRequest> items)
    {
        var res = new AttendanceConfirmResponse { success = true };
        foreach (var it in items)
        {
            if (string.IsNullOrWhiteSpace(it.EMPCD) ||
                !DateTime.TryParseExact(it.WORK_DATE, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var workDate))
            {
                res.failed++;
                res.results.Add(new AttendanceConfirmActionResult { EMPCD = it.EMPCD, WORK_DATE = it.WORK_DATE, OK = false, MESSAGE = "Thông tin không hợp lệ" });
                continue;
            }
            await RequestConfirmOneAsync(it.EMPCD.Trim(), workDate, it.ACTOR_EMPCD, res);
        }
        res.message = $"Gửi yêu cầu xác nhận: OK {res.processed}, Bỏ qua {res.skipped}, Lỗi {res.failed}";
        return res;
    }

    private async Task RequestConfirmOneAsync(string empcd, DateTime workDate, string actorEmpCd, AttendanceConfirmResponse res)
    {
        try
        {
            // Dữ liệu ADD_TIME của hôm nay chưa chốt (xem ghi chú ở SubmitWorkerConfirmAsync) — HR/
            // Clerk không gửi yêu cầu xác nhận cho ngày hôm nay được.
            if (workDate.Date >= DateTime.Today)
            {
                res.failed++;
                res.results.Add(new AttendanceConfirmActionResult { EMPCD = empcd, WORK_DATE = workDate.ToString("yyyy-MM-dd"), OK = false, MESSAGE = "Dữ liệu hôm nay chưa chốt, chưa thể gửi yêu cầu xác nhận" });
                return;
            }

            if (await IsBusinessTripAsync(empcd, workDate))
            {
                res.failed++;
                res.results.Add(new AttendanceConfirmActionResult { EMPCD = empcd, WORK_DATE = workDate.ToString("yyyy-MM-dd"), OK = false, MESSAGE = "Ngày này nhân viên đi công tác — không cần xác nhận chấm công" });
                return;
            }

            // REASON là tín hiệu thật (xem ClassifyReason) — ADD_TIME.TIME_IN/TIME_OUT hầu như
            // không bao giờ NULL vì HR đã tự điền giờ mặc định cho phía thiếu trước khi lưu.
            var erpReason = (await _oracleService.ExecuteQueryAsync(
                "SELECT REASON FROM HRMS.ADD_TIME WHERE EMPCD = :E AND TRUNC(DAT) = :WD AND ROWNUM = 1",
                r => r["REASON"]?.ToString(),
                new OracleParameter("E", empcd), new OracleParameter("WD", workDate.Date))).FirstOrDefault();
            var (reasonInMissing, reasonOutMissing) = ClassifyReason(erpReason);

            if (!reasonInMissing && !reasonOutMissing)
            {
                res.failed++;
                res.results.Add(new AttendanceConfirmActionResult { EMPCD = empcd, WORK_DATE = workDate.ToString("yyyy-MM-dd"), OK = false, MESSAGE = "Ngày này không thiếu chấm công trên ERP" });
                return;
            }

            var existing = (await _oracleService.ExecuteQueryAsync(
                "SELECT ID, CONFIRM_STATUS FROM HRMS.HR_ATT_CONFIRM WHERE EMPCD = :E AND TRUNC(WORK_DATE) = :WD AND ROWNUM = 1",
                r => new { ID = Convert.ToInt32(r["ID"]), STATUS = r["CONFIRM_STATUS"]?.ToString() },
                new OracleParameter("E", empcd), new OracleParameter("WD", workDate.Date))).FirstOrDefault();

            if (existing != null)
            {
                res.skipped++;
                res.results.Add(new AttendanceConfirmActionResult
                {
                    EMPCD = empcd, WORK_DATE = workDate.ToString("yyyy-MM-dd"), OK = false, SKIPPED = true,
                    MESSAGE = existing.STATUS == "CONFIRMED" ? "Đã xác nhận rồi" : "Đã có yêu cầu đang chờ xử lý"
                });
                return;
            }

            var shift = await _shiftLookup.GetShiftForDateAsync(empcd, workDate);
            var outIdParam = new OracleParameter("OUT_ID", OracleDbType.Decimal, System.Data.ParameterDirection.Output);
            await _oracleService.ExecuteNonQueryAsync(@"
                INSERT INTO HRMS.HR_ATT_CONFIRM
                    (EMPCD, WORK_DATE, SHIFT_CD, CONFIRM_STATUS, REQUESTED_BY, REQUESTED_DATE, INST_ID)
                VALUES
                    (:EMPCD, :WORK_DATE, :SHIFT_CD, 'PENDING_WORKER', :REQBY, SYSDATE, :REQBY2)
                RETURNING ID INTO :OUT_ID",
                new OracleParameter("EMPCD",     empcd),
                new OracleParameter("WORK_DATE", workDate.Date),
                new OracleParameter("SHIFT_CD",  (object?)shift?.SHIFTCD ?? DBNull.Value),
                new OracleParameter("REQBY",     actorEmpCd),
                new OracleParameter("REQBY2",    actorEmpCd),
                outIdParam);
            int confirmId = outIdParam.Value is Oracle.ManagedDataAccess.Types.OracleDecimal od && !od.IsNull ? decimal.ToInt32(od.Value) : 0;

            _log.Log(AttendanceConfirmLogHelper.LogAction.REQUEST_SENT, confirmId, empcd, workDate, null, "PENDING_WORKER", null, actorEmpCd);
            _notiSvc.AttendanceConfirmRequested(empcd, actorEmpCd, workDate);

            res.processed++;
            res.results.Add(new AttendanceConfirmActionResult { EMPCD = empcd, WORK_DATE = workDate.ToString("yyyy-MM-dd"), OK = true, MESSAGE = "Đã gửi yêu cầu xác nhận" });
        }
        catch (Exception ex)
        {
            res.failed++;
            res.results.Add(new AttendanceConfirmActionResult { EMPCD = empcd, WORK_DATE = workDate.ToString("yyyy-MM-dd"), OK = false, MESSAGE = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Helpers
    // ─────────────────────────────────────────────────────────────────────────
    // Xem TOÀN CÔNG TY khi: vai CHÍNH là HR / Admin (nhân viên phòng nhân sự — dù có dòng HR_USERS_DEPT để duyệt việc
    // khác), hoặc chỉ có vai phòng HR/Admin mà KHÔNG được gán phòng ban nào. Vai chính là quản lý / thư ký kèm vai phòng
    // HR/Admin -> theo đúng phòng ban được gán (như Home). 24/12/2026: bản đầu bắt cả HR vai chính theo phạm vi -> 3 HR
    // (24120401, 15101601, 20072702) chỉ còn thấy vài tổ, không thấy 26042018.
    // view: 24/12/2026 tách 2 trang — "hr" (AttendanceConfirm/Hr) = toàn công ty cho ai có vai HR/Admin (chính hoặc
    // phòng); "mgr" (AttendanceConfirm/Index) = luôn theo HR_USERS_DEPT; bỏ trống = quy tắc cũ (trang Expat, badge).
    private async Task<bool> SeesWholeCompanyAsync(string callerEmpCd, bool isAdminOrHr, string? mainRole, string? view = null)
    {
        if (!isAdminOrHr) return false;
        if (view == "hr") return true;
        if (view == "mgr") return false;
        if (mainRole is "Admin" or "HR") return true;
        var cnt = await _oracleService.ExecuteQueryAsync(
            "SELECT COUNT(*) CNT FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :SE AND ROWNUM = 1",
            r => Convert.ToInt32(r["CNT"]), new OracleParameter("SE", callerEmpCd));
        return cnt.FirstOrDefault() == 0;
    }

    public async Task<bool> IsAdminOrHRAsync(string? empCd)
    {
        // Role chính HOẶC role dept (HR/Admin) — sau khi đổi 9 người HR về Worker vẫn phải nhận là HR.
        return await DeptRoleHelper.HasAnyRoleAsync(_oracleService, empCd, "Admin", "HR");
    }

    private async Task<string?> GetRoleNameAsync(string? empCd)
    {
        if (string.IsNullOrEmpty(empCd)) return null;
        var roleRows = await _oracleService.ExecuteQueryAsync(@"
            SELECT RR.ROLE_NAME FROM HRMS.HR_USERS U
            LEFT JOIN HRMS.HR_ROLES RR ON RR.ID = U.ROLE_ID
            WHERE U.EMPCD = :EMPCD AND ROWNUM = 1",
            r => r["ROLE_NAME"]?.ToString(),
            new OracleParameter("EMPCD", empCd));
        return roleRows.FirstOrDefault();
    }

    private static DateTime? CombineTime(DateTime date, string? hhmm)
    {
        if (string.IsNullOrWhiteSpace(hhmm)) return null;
        hhmm = hhmm.Trim();
        if (TimeSpan.TryParse(hhmm, out var ts)) return date.Date.Add(ts);
        if (hhmm.Length == 4 && int.TryParse(hhmm, out _))
            return DateTime.ParseExact(date.ToString("yyyyMMdd") + hhmm, "yyyyMMddHHmm", null);
        return null;
    }

    // ADD_TIME.TIME_IN/TIME_OUT có thể là DATE (timestamp) hoặc VARCHAR2 (HHmm) tuỳ cấu hình ERP —
    // xử lý cả 2 dạng để không phụ thuộc kiểu cột thật.
    // Giờ khai / giờ chốt phải nằm trong ca + tăng ca thật trên ERP (dùng chung cho NV khai VÀ quản lý chốt —
    // trước 24/12/2026 quản lý chốt không bị kiểm phía server). Trả câu báo lỗi, null = hợp lệ.
    private async Task<string?> ValidateTimeBoundsAsync(string empcd, DateTime workDate, HR_api.Models.GatePass.GpShiftInfoModel? shift, bool isNightShift,
        string shiftType, decimal otBeforeHours, decimal otAfterHours, DateTime? timeIn, DateTime? timeOut)
    {
        // Chặn giờ không hợp lý so với ca làm việc thật trên ERP — vd ca hành chính 7h30 mà khai
        // giờ vào 7h25 là sai (không có log tăng ca trước ca thì không được vào sớm hơn giờ ca).
        // Chỉ áp cho phía ERP đang thật sự thiếu — phía ERP đã có sẵn (REASON không chỉ ra) thì tin
        // theo ERP, không so lại. Dựa vào REASON (ClassifyReason), KHÔNG dựa TIME_IN/TIME_OUT IS
        // NULL — ADD_TIME hầu như luôn có sẵn giờ (HR đã điền mặc định giờ ca cho phía thiếu).
        var erpReasonRow = (await _oracleService.ExecuteQueryAsync(
            "SELECT REASON FROM HRMS.ADD_TIME WHERE EMPCD = :E AND TRUNC(DAT) = :WD AND ROWNUM = 1",
            r => r["REASON"]?.ToString(),
            new OracleParameter("E", empcd), new OracleParameter("WD", workDate.Date))).FirstOrDefault();
        var (erpInMissing, erpOutMissing) = ClassifyReason(erpReasonRow);

        if (erpInMissing && timeIn.HasValue && shift != null && int.TryParse(shift.STIME, out _) &&
            DateTime.TryParseExact(workDate.ToString("yyyyMMdd") + shift.STIME.PadLeft(4, '0'), "yyyyMMddHHmm", null,
                System.Globalization.DateTimeStyles.None, out var minIn))
        {
            if (shiftType == "OT_BEFORE" && otBeforeHours > 0) minIn = minIn.AddHours((double)-otBeforeHours);
            if (timeIn.Value < minIn)
                return $"Giờ vào không được sớm hơn {minIn:HH:mm}" + (shiftType == "OT_BEFORE" ? " (đã cộng giờ tăng ca trước ca theo ERP)" : " (giờ bắt đầu ca làm việc theo ERP)");
        }
        if (erpOutMissing && timeOut.HasValue && shift != null && int.TryParse(shift.ETIME, out _) &&
            DateTime.TryParseExact(workDate.ToString("yyyyMMdd") + shift.ETIME.PadLeft(4, '0'), "yyyyMMddHHmm", null,
                System.Globalization.DateTimeStyles.None, out var maxOut))
        {
            if (isNightShift) maxOut = maxOut.AddDays(1);
            if (shiftType == "OT_AFTER" && otAfterHours > 0) maxOut = maxOut.AddHours((double)otAfterHours);
            if (timeOut.Value > maxOut)
                return $"Giờ ra không được muộn hơn {maxOut:HH:mm}" + (shiftType == "OT_AFTER" ? " (đã cộng giờ tăng ca sau ca theo ERP)" : " (giờ kết thúc ca làm việc theo ERP)");
        }
        return null;
    }

    // Giờ ra nằm ở ngày sau ngày công: ngày lưu > ngày công, hoặc (bản khai cũ trước 24/12/2026 lưu nhầm cùng ngày)
    // giờ ra < giờ vào. WORK_DATE ở các câu SELECT là chuỗi 'YYYY-MM-DD'.
    private static bool IsNextDayOut(object workDate, object inVal, object outVal)
    {
        if (outVal is not DateTime o) return false;
        if (inVal is DateTime i && o < i) return true;
        return DateTime.TryParseExact(workDate?.ToString(), "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var wd)
            && o.Date > wd.Date;
    }

    private static string? FmtTime(object val)
    {
        if (val == null || val == DBNull.Value) return null;
        if (val is DateTime dt) return dt.ToString("HH:mm");
        var s = val.ToString()?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        if (s.Length == 4 && s.All(char.IsDigit)) return s.Insert(2, ":");
        if (DateTime.TryParse(s, out var parsed)) return parsed.ToString("HH:mm");
        return s;
    }

    // ADD_TIME.REASON là text tự do HR gõ tay suốt nhiều năm (142k dòng, 142 giá trị khác nhau, đủ
    // kiểu note như "may sai gio", "wfh"...) — CHỈ 3 giá trị dưới đây là case app xử lý (yêu cầu
    // 2026-09-18); "New Commer (not In Out)" và "Delete Time In or Time Out" tuy cũng phổ biến nhưng
    // KHÔNG thuộc luồng xác nhận này. So sánh UPPER+TRIM để bắt lỗi gõ hoa/thường (thực tế có "Not
    // Time in"/"Not Time out" viết sai) — khớp ValidReasonSqlFilter dùng lọc ở SQL. TIME_IN/TIME_OUT
    // hầu như không bao giờ NULL vì HR đã tự điền giờ mặc định (giờ ca chuẩn) cho phía thiếu trước
    // khi lưu — REASON mới là tín hiệu thật để biết phía nào là giờ giả cần NV xác nhận lại.
    private static (bool inMissing, bool outMissing) ClassifyReason(string? reason) => reason?.Trim().ToUpperInvariant() switch
    {
        "NOT TIME IN"                  => (true, false),
        "NOT TIME OUT"                 => (false, true),
        "NOT TIME IN AND NOT TIME OUT" => (true, true),
        _                              => (false, false) // gồm cả null, New Commer, Delete..., và mọi note tự do khác
    };

    // Tự detect loại ca + số giờ tăng ca từ log thật trên ERP (EBM300/EBM300_WAIT.OT_BEFORE/OT_AFTER)
    // — cùng cách OTController xác định OT_TYPE. KHÔNG hỏi công nhân vì dễ chọn sai, ERP đã có sẵn log.
    private async Task<(string ShiftType, decimal OtBeforeHours, decimal OtAfterHours)> GetShiftTypeInfoAsync(string empcd, DateTime workDate)
    {
        var rows = await _oracleService.ExecuteQueryAsync(@"
            SELECT MAX(OT_BEFORE) OT_BEFORE, MAX(OT_BEFORE_TIME) OT_BEFORE_TIME,
                   MAX(OT_AFTER)  OT_AFTER,  MAX(OT_AFTER_TIME)  OT_AFTER_TIME
            FROM (
                SELECT OT_BEFORE, OT_BEFORE_TIME, OT_AFTER, OT_AFTER_TIME
                FROM HRMS.EBM300 WHERE EMPCD = :E1 AND DAT = :D1
                UNION ALL
                SELECT OT_BEFORE, OT_BEFORE_TIME, OT_AFTER, OT_AFTER_TIME
                FROM HRMS.EBM300_WAIT WHERE EMPCD = :E2 AND DAT = :D2
            )",
            r => new
            {
                OT_BEFORE      = r["OT_BEFORE"]?.ToString(),
                OT_BEFORE_TIME = r["OT_BEFORE_TIME"] == DBNull.Value ? 0m : Convert.ToDecimal(r["OT_BEFORE_TIME"]),
                OT_AFTER       = r["OT_AFTER"]?.ToString(),
                OT_AFTER_TIME  = r["OT_AFTER_TIME"]  == DBNull.Value ? 0m : Convert.ToDecimal(r["OT_AFTER_TIME"]),
            },
            new OracleParameter("E1", empcd), new OracleParameter("D1", workDate.Date),
            new OracleParameter("E2", empcd), new OracleParameter("D2", workDate.Date));

        var row = rows.FirstOrDefault();
        if (row == null) return ("REGULAR", 0m, 0m);
        if (row.OT_BEFORE == "Y" || row.OT_BEFORE_TIME > 0) return ("OT_BEFORE", row.OT_BEFORE_TIME, 0m);
        if (row.OT_AFTER  == "Y" || row.OT_AFTER_TIME  > 0) return ("OT_AFTER", 0m, row.OT_AFTER_TIME);
        return ("REGULAR", 0m, 0m);
    }

    // EBM100.STIME/ETIME lưu dạng chuỗi HHmm — tự phát hiện ca đêm (STIME > ETIME), cùng logic với
    // ShiftLookupService/GpRequestForm để hiển thị đúng badge "(ca đêm)" cho NV khi khai giờ.
    private static (string? stime, string? etime, bool isNight) ComputeShiftDisplay(object stimeRaw, object etimeRaw)
    {
        string? stime = FmtTime(stimeRaw);
        string? etime = FmtTime(etimeRaw);
        bool isNight = stimeRaw != null && stimeRaw != DBNull.Value && etimeRaw != null && etimeRaw != DBNull.Value
            && int.TryParse(stimeRaw.ToString(), out var st) && int.TryParse(etimeRaw.ToString(), out var et) && st > et;
        return (stime, etime, isNight);
    }

    private static AttendanceConfirmActionResult Fail(string empcd, string? workDate, string message)
        => new() { EMPCD = empcd, WORK_DATE = workDate, OK = false, MESSAGE = message };

    // Lịch sử đổi CONFIRM_STATUS (HR_ATT_CONFIRM_LOG) cho 1 NV/1 ngày — mirror OTController.GetOtLog.
    // callerEmpCd đã được xác định quyền (Admin/HR/Clerk đúng scope) ở controller trước khi gọi.
    public async Task<List<AttConfirmLogEntry>> GetLogAsync(string empcd, DateTime workDate)
    {
        return await _oracleService.ExecuteQueryAsync(
            @"SELECT L.ACTION, L.OLD_STATUS, L.NEW_STATUS, L.DETAIL, L.ACTOR_EMPCD, L.INST_DT,
                     EC.CNAME ACTOR_NAME
              FROM HRMS.HR_ATT_CONFIRM_LOG L
              LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = L.ACTOR_EMPCD
              WHERE L.EMPCD = :EMPCD AND L.WORK_DATE = :WORK_DATE
              ORDER BY L.INST_DT, L.ID",
            r => new AttConfirmLogEntry
            {
                ACTION      = r["ACTION"]?.ToString() ?? "",
                OLD_STATUS  = r["OLD_STATUS"] == DBNull.Value ? null : r["OLD_STATUS"]?.ToString(),
                NEW_STATUS  = r["NEW_STATUS"] == DBNull.Value ? null : r["NEW_STATUS"]?.ToString(),
                DETAIL      = r["DETAIL"] == DBNull.Value ? null : r["DETAIL"]?.ToString(),
                ACTOR_EMPCD = r["ACTOR_EMPCD"] == DBNull.Value ? null : r["ACTOR_EMPCD"]?.ToString(),
                ACTOR_NAME  = r["ACTOR_NAME"] == DBNull.Value ? null : r["ACTOR_NAME"]?.ToString(),
                INST_DT     = Convert.ToDateTime(r["INST_DT"])
            },
            new OracleParameter("EMPCD", empcd),
            new OracleParameter("WORK_DATE", workDate));
    }

    // Clerk/Supervisor/Manager chỉ xem log của NV thuộc đúng scope (DEPTCD,LINECD,WORKCD) của mình.
    public async Task<bool> IsInCallerScopeAsync(string callerEmpCd, string targetEmpCd)
    {
        var scopeFilter = Helpers.OTScopeFilterHelper.ForScopeByTuple(callerEmpCd, prefix: "LOGSC");
        var rows = await _oracleService.ExecuteQueryAsync(
            $@"SELECT COUNT(*) CNT FROM HRMS.ECM100 EC
              WHERE EC.EMPCD = :TARGET
                {scopeFilter.SqlClause}
                AND ROWNUM = 1",
            r => Convert.ToInt32(r["CNT"]),
            new[] { new OracleParameter("TARGET", targetEmpCd) }.Concat(scopeFilter.Params).ToArray());
        return rows.FirstOrDefault() > 0;
    }
}
