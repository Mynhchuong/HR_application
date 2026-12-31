using Microsoft.AspNetCore.Mvc;
using Oracle.ManagedDataAccess.Client;
using HR_api.Data;
using HR_api.Models.GatePass;
using HR_api.Models.Leave;
using HR_api.Services;
using System.Data;

namespace HR_api.Controllers;

[ApiController]
[Route("apiHR/[controller]")]
public class GatePassController : ControllerBase
{
    private readonly OracleService _oracleService;
    private readonly NotificationService _notiSvc;
    private readonly ShiftLookupService _shiftLookup;
    private readonly HomeSummaryService _homeSummarySvc;
    private readonly ApprovalConfigService _approvalConfig;

    public GatePassController(OracleService oracleService, NotificationService notiSvc,
                              ShiftLookupService shiftLookup, HomeSummaryService homeSummarySvc,
                              ApprovalConfigService approvalConfig)
    {
        _oracleService  = oracleService;
        _notiSvc        = notiSvc;
        _shiftLookup    = shiftLookup;
        _homeSummarySvc = homeSummarySvc;
        _approvalConfig = approvalConfig;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // GET /apiHR/GatePass/shift-info?empcd=&reg_date=
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("shift-info")]
    public async Task<IActionResult> GetShiftInfo(string empcd, string? reg_date = null)
    {
        try
        {
            if (string.IsNullOrEmpty(empcd))
                return Ok(new { success = false, message = "Thiếu mã nhân viên" });

            GpShiftInfoModel? info;
            if (string.IsNullOrEmpty(reg_date))
            {
                info = await _shiftLookup.GetTodayShiftAsync(empcd);
            }
            else
            {
                DateTime regDate = DateTime.TryParse(reg_date, out var _rd) ? _rd : DateTime.Today;
                info = await _shiftLookup.GetShiftForDateAsync(empcd, regDate);
            }

            return Ok(new { success = true, data = info });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // Ca đêm qua nửa đêm: giờ kết thúc (HHMI) nhỏ hơn giờ bắt đầu — vd D5 2200 → 0600
    private static bool IsNightShift(string? stime, string? etime)
        => !string.IsNullOrWhiteSpace(stime) && !string.IsNullOrWhiteSpace(etime)
           && string.CompareOrdinal(etime.Replace(":", "").Trim(), stime.Replace(":", "").Trim()) < 0;

    // Giờ bắt đầu ca đêm (ca qua nửa đêm) trong ngày ca của phiếu, NULL nếu không phải ca đêm. Phiếu lưu theo NGÀY CA nên
    // "ca 19/12 ra 05:00" thực ra là 05:00 sáng 20/12 — web dùng cột này hiện rõ "05:00 · sáng 20/12" (gpClock trong
    // time-picker-helper.js); trước đây hiện "05:00 19/12" làm quản lý tưởng đăng ký sai (vụ 23031708, 21/12/2026).
    private const string NightStimeCol = @"(SELECT MAX(CASE WHEN S.ETIME < S.STIME THEN S.STIME END)
                                FROM HRMS.EBM300 E JOIN HRMS.EBM100 S ON S.SHIFTCD = E.SHIFTCD
                               WHERE E.EMPCD = GP.EMPCD AND E.DAT = TRUNC(NVL(GP.OUT_TIME, GP.IN_TIME))) NIGHT_STIME";

    // ─────────────────────────────────────────────────────────────────────────
    // POST /apiHR/GatePass/submit
    // ─────────────────────────────────────────────────────────────────────────
    [HttpPost("submit")]
    public async Task<IActionResult> Submit([FromBody] GpSubmitRequest model)
    {
        try
        {
            if (model == null || string.IsNullOrEmpty(model.EMPCD))
                return Ok(new { success = false, message = "Thiếu mã nhân viên" });

            if (string.IsNullOrEmpty(model.GP_TYPE))
                return Ok(new { success = false, message = "Thiếu loại gate pass" });

            if (!DateTime.TryParse(model.REG_DATE, out DateTime regDate))
                return Ok(new { success = false, message = "Ngày không hợp lệ" });

            var outTime = ParseDateTime(regDate, model.OUT_TIME);
            var inTime  = ParseDateTime(regDate, model.IN_TIME);

            // Ca đêm qua nửa đêm (vd ra cổng 23:30, vào lại 00:30 hôm sau): OUT_TIME/IN_TIME cùng
            // anchor 1 regDate nên IN_TIME parse ra SỚM hơn OUT_TIME — cộng thêm 1 ngày cho IN_TIME
            // khi phát hiện bị "lùi" ngày so với OUT_TIME (giống lỗi ca đêm đã fix bên OT).
            if (outTime.HasValue && inTime.HasValue && inTime.Value < outTime.Value)
                inTime = inTime.Value.AddDays(1);

            // Validate time fields theo GP_TYPE
            if (model.GP_TYPE == "IN" && inTime == null)
                return Ok(new { success = false, message = "Vui lòng nhập giờ đến thực tế" });
            if (model.GP_TYPE == "OUT" && outTime == null)
                return Ok(new { success = false, message = "Vui lòng nhập giờ ra sớm" });
            if (model.GP_TYPE == "MID" && (outTime == null || inTime == null))
                return Ok(new { success = false, message = "Vui lòng nhập đầy đủ giờ ra và giờ vào" });

            // Lấy thông tin nhân viên từ ECM100
            var empRows = await _oracleService.ExecuteQueryAsync(
                "SELECT CNAME FROM HRMS.ECM100 WHERE EMPCD = :EMPCD AND ROWNUM = 1",
                r => r["CNAME"]?.ToString(),
                new OracleParameter("EMPCD", model.EMPCD));

            string empName = empRows.FirstOrDefault() ?? "";

            // Insert HR_REQUEST (trigger sẽ tự tạo REQUEST_ID)
            await _oracleService.ExecuteNonQueryAsync(@"
                INSERT INTO HRMS.HR_REQUEST (REQUEST_TYPE, EMPCD, EMP_NAME, REQUEST_DATE, STATUS, CREATED_BY, CREATED_DATE)
                VALUES ('GATEPASS', :EMPCD, :EMP_NAME, SYSDATE, 'PENDING', :EMPCD1, SYSDATE)",
                new OracleParameter("EMPCD",     model.EMPCD),
                new OracleParameter("EMP_NAME",  empName),
                new OracleParameter("EMPCD1",    model.EMPCD));

            // Lấy REQUEST_ID vừa tạo
            var reqIds = await _oracleService.ExecuteQueryAsync(@"
                SELECT REQUEST_ID FROM (
                    SELECT REQUEST_ID FROM HRMS.HR_REQUEST
                    WHERE EMPCD = :EMPCD AND REQUEST_TYPE = 'GATEPASS' AND TRUNC(CREATED_DATE) = TRUNC(SYSDATE)
                    ORDER BY CREATED_DATE DESC
                ) WHERE ROWNUM = 1",
                r => r["REQUEST_ID"]?.ToString(),
                new OracleParameter("EMPCD", model.EMPCD));

            if (reqIds.Count == 0 || string.IsNullOrEmpty(reqIds[0]))
                return Ok(new { success = false, message = "Lỗi tạo REQUEST_ID" });

            string requestId = reqIds[0]!;

            // Insert HR_GATEPASS_REQUEST
            await _oracleService.ExecuteNonQueryAsync(@"
                INSERT INTO HRMS.HR_GATEPASS_REQUEST (REQUEST_ID, EMPCD, GP_TYPE, OUT_TIME, IN_TIME, REASON, CREATED_DATE)
                VALUES (:REQUEST_ID, :EMPCD, :GP_TYPE, :OUT_TIME, :IN_TIME, :REASON, SYSDATE)",
                new OracleParameter("REQUEST_ID", requestId),
                new OracleParameter("EMPCD",      model.EMPCD),
                new OracleParameter("GP_TYPE",    model.GP_TYPE),
                new OracleParameter("OUT_TIME",   (object?)outTime ?? DBNull.Value),
                new OracleParameter("IN_TIME",    (object?)inTime  ?? DBNull.Value),
                new OracleParameter("REASON",     (object?)model.REASON ?? DBNull.Value));

            string gpTypeName = model.GP_TYPE switch
            {
                "IN"  => "Vào cổng",
                "OUT" => "Ra cổng",
                "MID" => "Ra/Vào giữa ca",
                _     => model.GP_TYPE
            };
            _notiSvc.GatePassSubmitted(model.EMPCD, empName, gpTypeName);

            return Ok(new { success = true, message = "Đăng ký Gate Pass thành công", request_id = requestId });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // GET /apiHR/GatePass/my-requests?empcd=&page=&page_size=
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("my-requests")]
    public async Task<IActionResult> GetMyRequests(string empcd, int page = 1, int page_size = 20, string? date_from = null, string? date_to = null)
    {
        try
        {
            if (string.IsNullOrEmpty(empcd))
                return Ok(new { success = false, message = "Thiếu mã nhân viên" });

            int offset = (page - 1) * page_size;
            int maxRn  = offset + page_size;

            DateTime dfrom = (!string.IsNullOrEmpty(date_from) && DateTime.TryParse(date_from, out var _df)) ? _df : DateTime.Today.AddMonths(-1);
            DateTime dto   = (!string.IsNullOrEmpty(date_to)   && DateTime.TryParse(date_to,   out var _dt)) ? _dt : DateTime.Today;

            string dateFilter = " AND TRUNC(NVL(GP.OUT_TIME, GP.IN_TIME)) BETWEEN :D_FROM AND :D_TO";

            string countSql = @"
                SELECT COUNT(*) CNT
                FROM HRMS.HR_GATEPASS_REQUEST GP
                JOIN HRMS.HR_REQUEST R ON R.REQUEST_ID = GP.REQUEST_ID
                WHERE GP.EMPCD = :EMPCD" + dateFilter;

            var totalRows = await _oracleService.ExecuteQueryAsync(countSql,
                r => Convert.ToInt32(r["CNT"]),
                new OracleParameter("EMPCD",  empcd),
                new OracleParameter("D_FROM", dfrom.Date),
                new OracleParameter("D_TO",   dto.Date));

            int total = totalRows.FirstOrDefault();

            string dataSql = @"
                SELECT * FROM (
                    SELECT T.*, ROW_NUMBER() OVER (ORDER BY T.CREATED_DATE DESC) RN
                    FROM (
                        SELECT GP.REQUEST_ID, GP.GP_TYPE, GP.OUT_TIME, GP.IN_TIME, GP.REASON, " + NightStimeCol + @",
                               R.STATUS, R.REMARK, GP.CREATED_DATE,
                               R.FINAL_APPROVER, AP.CNAME APPROVER_NAME, R.FINAL_DATE
                        FROM HRMS.HR_GATEPASS_REQUEST GP
                        JOIN HRMS.HR_REQUEST R  ON R.REQUEST_ID = GP.REQUEST_ID
                        LEFT JOIN HRMS.ECM100 AP ON AP.EMPCD    = R.FINAL_APPROVER
                        WHERE GP.EMPCD = :EMPCD1" + dateFilter.Replace(":D_FROM", ":D_FROM1").Replace(":D_TO", ":D_TO1") + @"
                    ) T
                ) WHERE RN > :R_MIN AND RN <= :R_MAX";

            var list = await _oracleService.ExecuteQueryAsync(dataSql, r => new GpMyRequestModel
            {
                REQUEST_ID     = r["REQUEST_ID"]?.ToString() ?? "",
                GP_TYPE        = r["GP_TYPE"]?.ToString(),
                OUT_TIME       = r["OUT_TIME"]    == DBNull.Value ? null : Convert.ToDateTime(r["OUT_TIME"]),
                NIGHT_STIME = r["NIGHT_STIME"] == DBNull.Value ? null : r["NIGHT_STIME"].ToString(),
                IN_TIME        = r["IN_TIME"]     == DBNull.Value ? null : Convert.ToDateTime(r["IN_TIME"]),
                REASON         = r["REASON"]?.ToString(),
                REMARK         = r["REMARK"]?.ToString(),
                STATUS         = r["STATUS"]?.ToString(),
                CREATED_DATE   = r["CREATED_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["CREATED_DATE"]),
                IS_EDITABLE    = (r["STATUS"]?.ToString() ?? "PENDING") == "PENDING",
                FINAL_APPROVER = r["FINAL_APPROVER"]?.ToString(),
                APPROVER_NAME  = r["APPROVER_NAME"]?.ToString(),
                FINAL_DATE     = r["FINAL_DATE"]   == DBNull.Value ? null : Convert.ToDateTime(r["FINAL_DATE"])
            },
            new OracleParameter("EMPCD1",  empcd),
            new OracleParameter("D_FROM1", dfrom.Date),
            new OracleParameter("D_TO1",   dto.Date),
            new OracleParameter("R_MIN",   offset),
            new OracleParameter("R_MAX",   maxRn));

            return Ok(new
            {
                success     = true,
                total,
                page,
                page_size,
                total_pages = page_size > 0 ? (int)Math.Ceiling((double)total / page_size) : 0,
                data        = list
            });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // PUT /apiHR/GatePass/update
    // ─────────────────────────────────────────────────────────────────────────
    [HttpPut("update")]
    public async Task<IActionResult> Update([FromBody] GpUpdateRequest model)
    {
        try
        {
            if (model == null || string.IsNullOrEmpty(model.REQUEST_ID) || string.IsNullOrEmpty(model.EMPCD))
                return Ok(new { success = false, message = "Thiếu thông tin cập nhật" });

            // Kiểm tra trạng thái — chỉ cho phép sửa khi PENDING
            var statusRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT R.STATUS FROM HRMS.HR_REQUEST R
                JOIN HRMS.HR_GATEPASS_REQUEST GP ON GP.REQUEST_ID = R.REQUEST_ID
                WHERE R.REQUEST_ID = :REQUEST_ID AND GP.EMPCD = :EMPCD AND ROWNUM = 1",
                r => r["STATUS"]?.ToString(),
                new OracleParameter("REQUEST_ID", model.REQUEST_ID),
                new OracleParameter("EMPCD",      model.EMPCD));

            if (statusRows.Count == 0)
                return Ok(new { success = false, message = "Không tìm thấy yêu cầu" });

            if (statusRows[0] != "PENDING")
                return Ok(new { success = false, message = "Chỉ có thể sửa yêu cầu đang chờ duyệt" });

            // Tính lại thời gian từ GP_TYPE và time strings
            // Lấy ngày gốc từ record hiện tại
            var dateRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT NVL(OUT_TIME, IN_TIME) REG_DT FROM HRMS.HR_GATEPASS_REQUEST
                WHERE REQUEST_ID = :REQUEST_ID AND ROWNUM = 1",
                r => r["REG_DT"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["REG_DT"]),
                new OracleParameter("REQUEST_ID", model.REQUEST_ID));

            DateTime regDate = dateRows.FirstOrDefault()?.Date ?? DateTime.Today;
            var outTime = ParseDateTime(regDate, model.OUT_TIME);
            var inTime  = ParseDateTime(regDate, model.IN_TIME);

            // Ca đêm qua nửa đêm (vd ra cổng 23:30, vào lại 00:30 hôm sau): OUT_TIME/IN_TIME cùng
            // anchor 1 regDate nên IN_TIME parse ra SỚM hơn OUT_TIME — cộng thêm 1 ngày cho IN_TIME
            // khi phát hiện bị "lùi" ngày so với OUT_TIME (giống lỗi ca đêm đã fix bên OT).
            if (outTime.HasValue && inTime.HasValue && inTime.Value < outTime.Value)
                inTime = inTime.Value.AddDays(1);

            await _oracleService.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_GATEPASS_REQUEST
                SET GP_TYPE = :GP_TYPE, OUT_TIME = :OUT_TIME, IN_TIME = :IN_TIME, REASON = :REASON,
                    UPDATED_BY = :UPDATED_BY, UPDATED_DATE = SYSDATE
                WHERE REQUEST_ID = :REQUEST_ID AND EMPCD = :EMPCD",
                new OracleParameter("GP_TYPE",     model.GP_TYPE),
                new OracleParameter("OUT_TIME",    (object?)outTime ?? DBNull.Value),
                new OracleParameter("IN_TIME",     (object?)inTime  ?? DBNull.Value),
                new OracleParameter("REASON",      (object?)model.REASON ?? DBNull.Value),
                new OracleParameter("UPDATED_BY",  model.EMPCD),
                new OracleParameter("REQUEST_ID",  model.REQUEST_ID),
                new OracleParameter("EMPCD",       model.EMPCD));

            await _oracleService.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_REQUEST SET UPDATED_BY = :EMPCD, UPDATED_DATE = SYSDATE
                WHERE REQUEST_ID = :REQUEST_ID",
                new OracleParameter("EMPCD",      model.EMPCD),
                new OracleParameter("REQUEST_ID", model.REQUEST_ID));

            return Ok(new { success = true, message = "Cập nhật Gate Pass thành công" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // DELETE /apiHR/GatePass/delete?request_id=&empcd=
    // ─────────────────────────────────────────────────────────────────────────
    [HttpDelete("delete")]
    public async Task<IActionResult> Delete(string request_id, string empcd)
    {
        try
        {
            if (string.IsNullOrEmpty(request_id) || string.IsNullOrEmpty(empcd))
                return Ok(new { success = false, message = "Thiếu thông tin xoá" });

            var statusRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT R.STATUS FROM HRMS.HR_REQUEST R
                JOIN HRMS.HR_GATEPASS_REQUEST GP ON GP.REQUEST_ID = R.REQUEST_ID
                WHERE R.REQUEST_ID = :REQUEST_ID AND GP.EMPCD = :EMPCD AND ROWNUM = 1",
                r => r["STATUS"]?.ToString(),
                new OracleParameter("REQUEST_ID", request_id),
                new OracleParameter("EMPCD",      empcd));

            if (statusRows.Count == 0)
                return Ok(new { success = false, message = "Không tìm thấy yêu cầu" });

            if (statusRows[0] != "PENDING")
                return Ok(new { success = false, message = "Chỉ có thể xoá yêu cầu đang chờ duyệt" });

            // Chặn xoá nếu Gate Pass này do hệ thống tự tạo kèm 1 đơn Công tác (CT) — NV dễ tưởng
            // nhầm là phiếu dư/trùng rồi xoá, khiến đơn CT mất luôn quyền ra cổng dù đơn vẫn còn đó
            // (bug thật đã xảy ra 2026-09-21, VD NV 26040602). Muốn hủy phải hủy đơn Công tác.
            var ctLinkRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT COUNT(*) CNT FROM HRMS.HR_LEAVE_REQUEST
                WHERE GP_REQUEST_ID = :REQUEST_ID OR GP_REQUEST_ID_RETURN = :REQUEST_ID",
                r => Convert.ToInt32(r["CNT"]),
                new OracleParameter("REQUEST_ID", request_id));
            if (ctLinkRows.FirstOrDefault() > 0)
                return Ok(new { success = false, message = "Gate Pass này tự động tạo theo đơn Công tác — muốn hủy vui lòng hủy đơn Công tác, không xoá trực tiếp ở đây." });

            await _oracleService.ExecuteNonQueryAsync(@"
                DELETE FROM HRMS.HR_GATEPASS_REQUEST WHERE REQUEST_ID = :REQUEST_ID AND EMPCD = :EMPCD",
                new OracleParameter("REQUEST_ID", request_id),
                new OracleParameter("EMPCD",      empcd));

            await _oracleService.ExecuteNonQueryAsync(@"
                DELETE FROM HRMS.HR_REQUEST WHERE REQUEST_ID = :REQUEST_ID AND EMPCD = :EMPCD",
                new OracleParameter("REQUEST_ID", request_id),
                new OracleParameter("EMPCD",      empcd));

            return Ok(new { success = true, message = "Đã xoá yêu cầu Gate Pass" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // GET /apiHR/GatePass/supervisor?supervisor_empcd=&status=&search=&...&page=
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("supervisor")]
    public async Task<IActionResult> GetSupervisorList(
        string  supervisor_empcd,
        string? status    = null,
        string? search    = null,
        string? dept_id   = null,
        string? line_id   = null,
        string? work_id   = null,
        string? date_from = null,
        string? date_to   = null,
        int     page      = 1,
        int     page_size = 50)
    {
        try
        {
            if (!Helpers.OTScopeFilterHelper.IsAuthorized(supervisor_empcd))
                return Ok(new { success = false, message = "Chưa đăng nhập" });

            var hasSvScope = await _oracleService.ExecuteQueryAsync(
                "SELECT COUNT(*) CNT FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :SE AND ROWNUM = 1",
                r => Convert.ToInt32(r["CNT"]),
                new OracleParameter("SE", supervisor_empcd));

            if (hasSvScope.FirstOrDefault() == 0)
                return Ok(new { success = false, message = "Bạn chưa được phân quyền bộ phận, vui lòng liên hệ phòng Nhân sự" });

            var scopeFilter = Helpers.OTScopeFilterHelper.ForScopeByTuple(supervisor_empcd, empAlias: "EC", prefix: "SV");

            int offset = (page - 1) * page_size;
            int maxRn  = offset + page_size;

            DateTime dfrom = (!string.IsNullOrEmpty(date_from) && DateTime.TryParse(date_from, out var _df)) ? _df : DateTime.Today;
            DateTime dto   = (!string.IsNullOrEmpty(date_to)   && DateTime.TryParse(date_to,   out var _dt)) ? _dt : DateTime.Today;

            string fromSql = @"
                FROM HRMS.HR_GATEPASS_REQUEST GP
                JOIN HRMS.HR_REQUEST R  ON R.REQUEST_ID  = GP.REQUEST_ID
                JOIN HRMS.ECM100    EC  ON EC.EMPCD       = GP.EMPCD
                LEFT JOIN HRMS.EAM410   B  ON B.DEPTCD = EC.DEPTCD AND B.LINECD = EC.LINECD AND B.WORKCD = EC.WORKCD
                LEFT JOIN HRMS.HR_USERS UR ON UR.EMPCD   = GP.EMPCD
                LEFT JOIN HRMS.HR_ROLES RR ON RR.ID       = UR.ROLE_ID
                LEFT JOIN HRMS.ECM100   AP ON AP.EMPCD   = R.FINAL_APPROVER";

            string whereSql = @"
                WHERE (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                  AND GP.EMPCD <> :SELF_EMP   -- phiếu của chính mình do cấp trên duyệt (26/12/2026)
                  AND (TRUNC(NVL(GP.OUT_TIME, GP.IN_TIME)) BETWEEN :D_FROM AND :D_TO
                       -- HR mở ký lại: phiếu qua ngày vẫn hiện ở mọi ngày lọc tới khi ký xong / hết hạn
                       OR (R.STATUS = 'PENDING' AND GP.REAPPROVE_UNTIL >= TRUNC(SYSDATE))
                       -- Ca đêm qua nửa đêm (ca 3: 22h 12/12 – 6h 13/12): phiếu ngày ca hôm qua còn chờ duyệt vẫn hiện ở danh sách hôm nay
                       OR (R.STATUS = 'PENDING' AND :D_TO >= :D_TODAY AND TRUNC(NVL(GP.OUT_TIME, GP.IN_TIME)) = :D_TODAY - 1
                           AND (SELECT CASE WHEN MAX(S.ETIME) < MAX(S.STIME) THEN 1 ELSE 0 END FROM HRMS.EBM300 E JOIN HRMS.EBM100 S ON S.SHIFTCD = E.SHIFTCD
                         WHERE E.EMPCD = GP.EMPCD AND E.DAT = TRUNC(NVL(GP.OUT_TIME, GP.IN_TIME))) = 1))
                  " + scopeFilter.SqlClause + @"
                  AND (:ST_FLAG   IS NULL OR R.STATUS        = :ST_VAL)
                  AND (:SRCH_FLAG IS NULL OR UPPER(GP.EMPCD) LIKE :SRCH_VAL)
                  AND (:DPT_FLAG  IS NULL OR EC.DEPTCD       = :DPT_VAL)
                  AND (:LN_FLAG   IS NULL OR EC.LINECD        = :LN_VAL)
                  AND (:WK_FLAG   IS NULL OR EC.WORKCD        = :WK_VAL)";

            var baseParams = new List<OracleParameter>
            {
                new OracleParameter("SELF_EMP",  OracleDbType.Varchar2) { Value = supervisor_empcd },
                new OracleParameter("D_FROM",    OracleDbType.Date)     { Value = dfrom },
                new OracleParameter("D_TO",      OracleDbType.Date)     { Value = dto },
                // "hôm nay" theo giờ API (đồng hồ DB đang chậm ~6-7 phút) — khớp hạn duyệt ca đêm ở Approve
                new OracleParameter("D_TODAY",   OracleDbType.Date)     { Value = DateTime.Today },
                new OracleParameter("ST_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(status)  ? null : "Y") ?? DBNull.Value },
                new OracleParameter("ST_VAL",    OracleDbType.Varchar2) { Value = (object?)status  ?? DBNull.Value },
                new OracleParameter("SRCH_FLAG", OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(search)  ? null : "Y") ?? DBNull.Value },
                new OracleParameter("SRCH_VAL",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(search)  ? null : "%" + search.ToUpper() + "%") ?? DBNull.Value },
                new OracleParameter("DPT_FLAG",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(dept_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("DPT_VAL",   OracleDbType.Varchar2) { Value = (object?)dept_id ?? DBNull.Value },
                new OracleParameter("LN_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(line_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("LN_VAL",    OracleDbType.Varchar2) { Value = (object?)line_id ?? DBNull.Value },
                new OracleParameter("WK_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(work_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("WK_VAL",    OracleDbType.Varchar2) { Value = (object?)work_id ?? DBNull.Value },
            };
            baseParams.AddRange(scopeFilter.Params);

            string sqlSummary = @"
                SELECT COUNT(*) TOTAL,
                       SUM(CASE WHEN R.STATUS = 'PENDING'  THEN 1 ELSE 0 END) PENDING,
                       SUM(CASE WHEN R.STATUS = 'APPROVED' THEN 1 ELSE 0 END) APPROVED,
                       SUM(CASE WHEN R.STATUS = 'REJECTED' THEN 1 ELSE 0 END) REJECTED
                " + fromSql + whereSql;

            var summaryRows = await _oracleService.ExecuteQueryAsync(sqlSummary, r => new GpSummary
            {
                TOTAL    = r["TOTAL"]    == DBNull.Value ? 0 : Convert.ToInt32(r["TOTAL"]),
                PENDING  = r["PENDING"]  == DBNull.Value ? 0 : Convert.ToInt32(r["PENDING"]),
                APPROVED = r["APPROVED"] == DBNull.Value ? 0 : Convert.ToInt32(r["APPROVED"]),
                REJECTED = r["REJECTED"] == DBNull.Value ? 0 : Convert.ToInt32(r["REJECTED"])
            }, baseParams.Select(p => (OracleParameter)p.Clone()).ToArray());

            var summary = summaryRows.FirstOrDefault() ?? new GpSummary();

            if (summary.TOTAL == 0)
                return Ok(new { success = true, summary, total = 0, page, page_size, total_pages = 0, data = new List<GpListModel>() });

            string sqlData = @"
                SELECT /*+ FIRST_ROWS(" + page_size + @") */ * FROM (
                    SELECT T.*, ROW_NUMBER() OVER (ORDER BY CASE WHEN T.STATUS = 'PENDING' AND T.REAPPROVE_UNTIL >= TRUNC(SYSDATE) THEN -1 WHEN T.STATUS = 'PENDING' THEN 0 ELSE 1 END,
                                                             T.CREATED_DATE DESC,
                                                             T.EMPCD) RN
                    FROM (
                        SELECT GP.REQUEST_ID, GP.EMPCD, EC.CNAME EMP_NAME,
                               EC.DEPTCD DEPT_ID, B.DEPTNM DEPT_NAME,
                               EC.LINECD LINE_ID, B.TEAMNM LINE_NAME,
                               EC.WORKCD WORK_ID, B.WORKNM WORK_NAME,
                               GP.GP_TYPE, GP.OUT_TIME, GP.IN_TIME, GP.REASON, " + NightStimeCol + @",
                               R.STATUS, GP.CREATED_DATE,
                               R.FINAL_APPROVER, AP.CNAME APPROVER_NAME, R.FINAL_DATE, R.REMARK,
                               RR.ROLE_NAME REQUESTER_ROLE, GP.REAPPROVE_UNTIL,
                               (SELECT CASE WHEN MAX(S.ETIME) < MAX(S.STIME) THEN 1 ELSE 0 END FROM HRMS.EBM300 E JOIN HRMS.EBM100 S ON S.SHIFTCD = E.SHIFTCD
                         WHERE E.EMPCD = GP.EMPCD AND E.DAT = TRUNC(NVL(GP.OUT_TIME, GP.IN_TIME))) NIGHT_SHIFT
                        " + fromSql + whereSql + @"
                    ) T
                ) WHERE RN > :R_MIN AND RN <= :R_MAX";

            var dataParams = baseParams.Select(p => (OracleParameter)p.Clone()).ToList();
            dataParams.Add(new OracleParameter("R_MIN", offset));
            dataParams.Add(new OracleParameter("R_MAX", maxRn));

            var list = await _oracleService.ExecuteQueryAsync(sqlData, r => new GpListModel
            {
                REQUEST_ID     = r["REQUEST_ID"]?.ToString()  ?? "",
                EMPCD          = r["EMPCD"]?.ToString()        ?? "",
                EMP_NAME       = r["EMP_NAME"]?.ToString(),
                DEPT_ID        = r["DEPT_ID"]?.ToString(),
                DEPT_NAME      = r["DEPT_NAME"]?.ToString(),
                LINE_ID        = r["LINE_ID"]?.ToString(),
                LINE_NAME      = r["LINE_NAME"]?.ToString(),
                WORK_ID        = r["WORK_ID"]?.ToString(),
                WORK_NAME      = r["WORK_NAME"]?.ToString(),
                GP_TYPE        = r["GP_TYPE"]?.ToString(),
                OUT_TIME       = r["OUT_TIME"]     == DBNull.Value ? null : Convert.ToDateTime(r["OUT_TIME"]),
                NIGHT_STIME = r["NIGHT_STIME"] == DBNull.Value ? null : r["NIGHT_STIME"].ToString(),
                IN_TIME        = r["IN_TIME"]      == DBNull.Value ? null : Convert.ToDateTime(r["IN_TIME"]),
                REASON         = r["REASON"]?.ToString(),
                STATUS         = r["STATUS"]?.ToString(),
                CREATED_DATE   = r["CREATED_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["CREATED_DATE"]),
                FINAL_APPROVER = r["FINAL_APPROVER"]?.ToString(),
                APPROVER_NAME  = r["APPROVER_NAME"]?.ToString(),
                FINAL_DATE     = r["FINAL_DATE"]   == DBNull.Value ? null : Convert.ToDateTime(r["FINAL_DATE"]),
                REMARK         = r["REMARK"]?.ToString(),
                REQUESTER_ROLE = r["REQUESTER_ROLE"]?.ToString(),
                REAPPROVE_UNTIL = r["STATUS"]?.ToString() == "PENDING" && r["REAPPROVE_UNTIL"] != DBNull.Value
                                  && Convert.ToDateTime(r["REAPPROVE_UNTIL"]).Date >= DateTime.Today
                                  ? Convert.ToDateTime(r["REAPPROVE_UNTIL"]) : null,
                NIGHT_SHIFT    = r["NIGHT_SHIFT"] != DBNull.Value && Convert.ToInt32(r["NIGHT_SHIFT"]) == 1
            }, dataParams.ToArray());

            return Ok(new
            {
                success     = true,
                summary,
                total       = summary.TOTAL,
                page,
                page_size,
                total_pages = page_size > 0 ? (int)Math.Ceiling((double)summary.TOTAL / page_size) : 0,
                data        = list
            });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // POST /apiHR/GatePass/approve
    // ─────────────────────────────────────────────────────────────────────────
    [HttpPost("approve")]
    public async Task<IActionResult> Approve([FromBody] GpApproveRequest model)
    {
        try
        {
            if (model == null || string.IsNullOrEmpty(model.REQUEST_ID) || string.IsNullOrEmpty(model.APPROVER_EMPCD))
                return Ok(new { success = false, message = "Thiếu thông tin duyệt" });

            // Chặn duyệt trực tiếp nếu Gate Pass này do hệ thống tự tạo kèm 1 đơn Công tác (CT) —
            // duyệt ở đây chỉ flip HR_GATEPASS_REQUEST/gọi SP_INSERT_GATE_PASS (ghi nhận ra/vào cổng
            // thật), KHÔNG chạy SP_015_NEW để ghi nhận "vắng vì công tác" (logic đó chỉ có trong
            // LeaveController.Approve()) — quản lý vào đây duyệt nhầm thì đơn CT coi như chưa duyệt
            // dù phiếu ra cổng đã APPROVED (feedback HR thật, 2026-10-10). Cùng pattern đã áp dụng
            // cho Delete()/AdminDeleteGp() bên dưới.
            var ctLinkRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT COUNT(*) CNT FROM HRMS.HR_LEAVE_REQUEST
                WHERE GP_REQUEST_ID = :REQUEST_ID OR GP_REQUEST_ID_RETURN = :REQUEST_ID",
                r => Convert.ToInt32(r["CNT"]),
                new OracleParameter("REQUEST_ID", model.REQUEST_ID));
            if (ctLinkRows.FirstOrDefault() > 0)
                return Ok(new { success = false, message = "Gate Pass này tự động tạo theo đơn Công tác — vui lòng duyệt đơn Công tác trong mục Nghỉ phép, không duyệt trực tiếp ở đây." });

            // Phân cấp: Supervisor(2)→Worker(1), Manager(3)→Supervisor, Expat(4)→Manager, Admin(99)→tất cả
            var approverRoleRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT RR.ROLE_NAME FROM HRMS.HR_USERS U
                LEFT JOIN HRMS.HR_ROLES RR ON RR.ID = U.ROLE_ID
                WHERE U.EMPCD = :EMPCD AND ROWNUM = 1",
                r => r["ROLE_NAME"]?.ToString(),
                new OracleParameter("EMPCD", model.APPROVER_EMPCD));

            string? approverRole = approverRoleRows.FirstOrDefault();

            if (!await _approvalConfig.HasApprovalPermissionAsync(approverRole))
                return Ok(new { success = false, message = "Bạn không có quyền phê duyệt Gate Pass" });

            // Lấy EMPCD + role của người gửi phiếu
            var requestInfoRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT GP.EMPCD, RR.ROLE_NAME REQ_ROLE, TRUNC(NVL(GP.OUT_TIME, GP.IN_TIME)) GP_DATE, GP.REAPPROVE_UNTIL
                FROM HRMS.HR_GATEPASS_REQUEST GP
                LEFT JOIN HRMS.HR_USERS UR ON UR.EMPCD = GP.EMPCD
                LEFT JOIN HRMS.HR_ROLES RR ON RR.ID = UR.ROLE_ID
                WHERE GP.REQUEST_ID = :REQUEST_ID AND ROWNUM = 1",
                r => new { Empcd = r["EMPCD"]?.ToString(), Role = r["REQ_ROLE"]?.ToString(),
                           GpDate = r["GP_DATE"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["GP_DATE"]),
                           Reapprove = r["REAPPROVE_UNTIL"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["REAPPROVE_UNTIL"]) },
                new OracleParameter("REQUEST_ID", model.REQUEST_ID));

            var requestInfo = requestInfoRows.FirstOrDefault();
            if (requestInfo == null)
                return Ok(new { success = false, message = "Không tìm thấy yêu cầu" });

            // Qua ngày ra cổng thì không duyệt được nữa — giống đơn nghỉ (user 07/12/2026); HR "Yêu cầu ký lại" còn hạn thì cho duyệt.
            // Ca đêm qua nửa đêm (D0 / D5 / K3 — giờ kết thúc < giờ bắt đầu): ngày ca 12/12 kéo tới 6h 13/12 -> duyệt được
            // hết ngày 13/12 (ngày ca kết thúc), như ca ngày duyệt được hết ngày ca kết thúc (sửa 17/12/2026, HR báo).
            bool nightYesterday = false;
            if (requestInfo.GpDate != null && requestInfo.GpDate.Value.Date == DateTime.Today.AddDays(-1) && requestInfo.Empcd != null)
                nightYesterday = (await _shiftLookup.GetShiftForDateAsync(requestInfo.Empcd, requestInfo.GpDate.Value.Date)) is { } sh
                                 && IsNightShift(sh.STIME, sh.ETIME);
            if (requestInfo.GpDate != null && requestInfo.GpDate.Value.Date < DateTime.Today && !nightYesterday && !(requestInfo.Reapprove?.Date >= DateTime.Today))
                return Ok(new { success = false, message = $"Phiếu ra cổng ngày {requestInfo.GpDate:dd/MM/yyyy} đã qua, không thể duyệt. Nhờ HR \"Yêu cầu ký lại\" hoặc từ chối phiếu này." });

            // Không được tự duyệt phiếu của mình
            if (requestInfo.Empcd == model.APPROVER_EMPCD)
                return Ok(new { success = false, message = "Lời nhắn: Hãy liên hệ quản lý cấp cao hơn để được phê duyệt" });

            // Phân cấp: người duyệt phải ở cấp cao hơn người gửi
            if (!await _approvalConfig.CanApproveAsync(approverRole, requestInfo.Role))
                return Ok(new { success = false, message = $"Phiếu này cần {await _approvalConfig.RequiredApproverNameAsync(requestInfo.Role)} phê duyệt." });

            // Single PL/SQL block: UPDATE + SP_INSERT_GATE_PASS atomically.
            // If SP raises exception the whole block fails → no autocommit → UPDATE rolled back.
            string plsql = @"
DECLARE
    v_rows    NUMBER;
    v_nls_fmt VARCHAR2(100);
    v_empcd   HRMS.HR_REQUEST.EMPCD%TYPE;
    v_gp_type HRMS.HR_GATEPASS_REQUEST.GP_TYPE%TYPE;
    v_out_dt  HRMS.HR_GATEPASS_REQUEST.OUT_TIME%TYPE;
    v_in_dt   HRMS.HR_GATEPASS_REQUEST.IN_TIME%TYPE;
    v_dat     VARCHAR2(8);
    v_timeout VARCHAR2(4);
    v_timein  VARCHAR2(4);
BEGIN
    SELECT VALUE INTO v_nls_fmt FROM NLS_SESSION_PARAMETERS WHERE PARAMETER = 'NLS_DATE_FORMAT';
    EXECUTE IMMEDIATE 'ALTER SESSION SET NLS_DATE_FORMAT = ''YYYYMMDD''';

    UPDATE HRMS.HR_REQUEST
    SET STATUS = 'APPROVED', FINAL_APPROVER = :APPROVER, FINAL_DATE = SYSDATE,
        REMARK = :REMARK_VAL, UPDATED_BY = :APPROVER, UPDATED_DATE = SYSDATE
    WHERE REQUEST_ID = :REQUEST_ID AND STATUS = 'PENDING';

    v_rows := SQL%ROWCOUNT;
    :ROW_COUNT := v_rows;

    IF v_rows > 0 THEN
        SELECT R.EMPCD, G.GP_TYPE, G.OUT_TIME, G.IN_TIME
        INTO v_empcd, v_gp_type, v_out_dt, v_in_dt
        FROM HRMS.HR_REQUEST R
        JOIN HRMS.HR_GATEPASS_REQUEST G ON G.REQUEST_ID = R.REQUEST_ID
        WHERE R.REQUEST_ID = :REQUEST_ID;

        -- lấy ngày thực tế từ OUT_TIME/IN_TIME, không phải ngày tạo đơn
        v_dat     := COALESCE(TO_CHAR(v_out_dt, 'YYYYMMDD'), TO_CHAR(v_in_dt, 'YYYYMMDD'));
        v_timeout := CASE WHEN v_out_dt IS NOT NULL THEN TO_CHAR(v_out_dt, 'HH24MI') ELSE NULL END;
        v_timein  := CASE WHEN v_in_dt  IS NOT NULL THEN TO_CHAR(v_in_dt,  'HH24MI') ELSE NULL END;

        HRMS.SP_INSERT_GATE_PASS(
            P_EMPCD       => v_empcd,
            P_DAT         => v_dat,
            P_TYPE        => v_gp_type,
            P_TIMEIN      => v_timein,
            P_TIMEOUT     => v_timeout,
            P_INID        => :APPROVER,
            P_APPROVED_ID => :APPROVER
        );

        :EMP_CD := v_empcd;
    END IF;

    EXECUTE IMMEDIATE 'ALTER SESSION SET NLS_DATE_FORMAT = ''' || v_nls_fmt || '''';
EXCEPTION WHEN OTHERS THEN
    EXECUTE IMMEDIATE 'ALTER SESSION SET NLS_DATE_FORMAT = ''' || v_nls_fmt || '''';
    RAISE;
END;";

            var pApprover  = new OracleParameter("APPROVER",   model.APPROVER_EMPCD);
            var pRemark    = new OracleParameter("REMARK_VAL", (object?)model.COMMENT ?? DBNull.Value);
            var pReqId     = new OracleParameter("REQUEST_ID", model.REQUEST_ID);
            var pRowCount  = new OracleParameter("ROW_COUNT",  OracleDbType.Int32)
                             { Direction = ParameterDirection.Output };
            var pEmpCd     = new OracleParameter("EMP_CD",     OracleDbType.Varchar2, 20)
                             { Direction = ParameterDirection.Output };

            await _oracleService.ExecuteNonQueryAsync(plsql, pApprover, pRemark, pReqId, pRowCount, pEmpCd);

            int rows = pRowCount.Value is Oracle.ManagedDataAccess.Types.OracleDecimal od ? (int)od.Value : 0;

            if (rows == 0)
                return Ok(new { success = false, message = "Không tìm thấy hoặc đã được xử lý rồi" });

            string? empCd = pEmpCd.Value?.ToString();
            if (!string.IsNullOrEmpty(empCd) && empCd != "null")
            {
                _notiSvc.GatePassApproved(empCd, model.APPROVER_EMPCD);
            }

            _homeSummarySvc.InvalidateFor(model.APPROVER_EMPCD);
            return Ok(new { success = true, message = "Đã duyệt Gate Pass" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // POST /apiHR/GatePass/reject
    // ─────────────────────────────────────────────────────────────────────────
    [HttpPost("reject")]
    public async Task<IActionResult> Reject([FromBody] GpApproveRequest model)
    {
        try
        {
            if (model == null || string.IsNullOrEmpty(model.REQUEST_ID) || string.IsNullOrEmpty(model.APPROVER_EMPCD))
                return Ok(new { success = false, message = "Thiếu thông tin từ chối" });

            // Chặn từ chối trực tiếp nếu Gate Pass này tự tạo theo đơn Công tác — xem comment ở
            // Approve() phía trên, cùng lý do: xử lý ở đây không đồng bộ được với đơn CT.
            var ctLinkRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT COUNT(*) CNT FROM HRMS.HR_LEAVE_REQUEST
                WHERE GP_REQUEST_ID = :REQUEST_ID OR GP_REQUEST_ID_RETURN = :REQUEST_ID",
                r => Convert.ToInt32(r["CNT"]),
                new OracleParameter("REQUEST_ID", model.REQUEST_ID));
            if (ctLinkRows.FirstOrDefault() > 0)
                return Ok(new { success = false, message = "Gate Pass này tự động tạo theo đơn Công tác — vui lòng xử lý đơn Công tác trong mục Nghỉ phép, không duyệt/từ chối trực tiếp ở đây." });

            // Phân cấp từ chối — cùng quy tắc như approve
            var rejectRoleRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT RR.ROLE_NAME FROM HRMS.HR_USERS U
                LEFT JOIN HRMS.HR_ROLES RR ON RR.ID = U.ROLE_ID
                WHERE U.EMPCD = :EMPCD AND ROWNUM = 1",
                r => r["ROLE_NAME"]?.ToString(),
                new OracleParameter("EMPCD", model.APPROVER_EMPCD));

            string? rejectRole = rejectRoleRows.FirstOrDefault();

            if (!await _approvalConfig.HasApprovalPermissionAsync(rejectRole))
                return Ok(new { success = false, message = "Bạn không có quyền từ chối Gate Pass" });

            var rejectInfoRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT GP.EMPCD, RR.ROLE_NAME REQ_ROLE
                FROM HRMS.HR_GATEPASS_REQUEST GP
                LEFT JOIN HRMS.HR_USERS UR ON UR.EMPCD = GP.EMPCD
                LEFT JOIN HRMS.HR_ROLES RR ON RR.ID = UR.ROLE_ID
                WHERE GP.REQUEST_ID = :REQUEST_ID AND ROWNUM = 1",
                r => new { Empcd = r["EMPCD"]?.ToString(), Role = r["REQ_ROLE"]?.ToString() },
                new OracleParameter("REQUEST_ID", model.REQUEST_ID));

            var rejectInfo = rejectInfoRows.FirstOrDefault();
            if (rejectInfo == null)
                return Ok(new { success = false, message = "Không tìm thấy yêu cầu" });

            if (rejectInfo.Empcd == model.APPROVER_EMPCD)
                return Ok(new { success = false, message = "Lời nhắn: Hãy liên hệ quản lý cấp cao hơn để được phê duyệt" });

            if (!await _approvalConfig.CanApproveAsync(rejectRole, rejectInfo.Role))
                return Ok(new { success = false, message = $"Phiếu này cần {await _approvalConfig.RequiredApproverNameAsync(rejectInfo.Role)} xử lý." });

            int rows = await _oracleService.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_REQUEST
                SET STATUS = 'REJECTED', FINAL_APPROVER = :APPROVER, FINAL_DATE = SYSDATE,
                    REMARK = :REMARK_VAL, UPDATED_BY = :APPROVER1, UPDATED_DATE = SYSDATE
                WHERE REQUEST_ID = :REQUEST_ID AND STATUS = 'PENDING'",
                new OracleParameter("APPROVER",   model.APPROVER_EMPCD),
                new OracleParameter("REMARK_VAL", (object?)model.COMMENT ?? DBNull.Value),
                new OracleParameter("APPROVER1",  model.APPROVER_EMPCD),
                new OracleParameter("REQUEST_ID", model.REQUEST_ID));

            if (rows == 0)
                return Ok(new { success = false, message = "Không tìm thấy hoặc đã được xử lý rồi" });

            var empRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT R.EMPCD FROM HRMS.HR_REQUEST R WHERE R.REQUEST_ID = :REQUEST_ID AND ROWNUM = 1",
                r => r["EMPCD"]?.ToString(),
                new OracleParameter("REQUEST_ID", model.REQUEST_ID));

            if (empRows.Count > 0 && !string.IsNullOrEmpty(empRows[0]))
            {
                _notiSvc.GatePassRejected(empRows[0], model.APPROVER_EMPCD);
            }

            _homeSummarySvc.InvalidateFor(model.APPROVER_EMPCD);
            return Ok(new { success = true, message = "Đã từ chối Gate Pass" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // GET /apiHR/GatePass/clerk?clerk_empcd=&status=&search=&...&page=
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("clerk")]
    public async Task<IActionResult> GetClerkList(
        string  clerk_empcd,
        string? status    = null,
        string? search    = null,
        string? dept_id   = null,
        string? line_id   = null,
        string? work_id   = null,
        string? date_from = null,
        string? date_to   = null,
        int     page      = 1,
        int     page_size = 50)
    {
        try
        {
            if (string.IsNullOrEmpty(clerk_empcd))
                return Ok(new { success = false, message = "Thiếu mã clerk" });

            var hasClerkScope = await _oracleService.ExecuteQueryAsync(
                "SELECT COUNT(*) CNT FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :CE AND ROWNUM = 1",
                r => Convert.ToInt32(r["CNT"]),
                new OracleParameter("CE", clerk_empcd));

            if (hasClerkScope.FirstOrDefault() == 0)
                return Ok(new { success = false, message = "Không tìm thấy thông tin clerk" });

            var clerkFilter = Helpers.OTScopeFilterHelper.ForScopeByTuple(clerk_empcd, empAlias: "EC", prefix: "CK");

            int offset = (page - 1) * page_size;
            int maxRn  = offset + page_size;

            DateTime dfrom = (!string.IsNullOrEmpty(date_from) && DateTime.TryParse(date_from, out var _df)) ? _df : DateTime.Today;
            DateTime dto   = (!string.IsNullOrEmpty(date_to)   && DateTime.TryParse(date_to,   out var _dt)) ? _dt : DateTime.Today;

            string fromSql = @"
                FROM HRMS.HR_GATEPASS_REQUEST GP
                JOIN HRMS.HR_REQUEST R  ON R.REQUEST_ID  = GP.REQUEST_ID
                JOIN HRMS.ECM100    EC  ON EC.EMPCD       = GP.EMPCD
                LEFT JOIN HRMS.EAM410 B  ON B.DEPTCD = EC.DEPTCD AND B.LINECD = EC.LINECD AND B.WORKCD = EC.WORKCD
                LEFT JOIN HRMS.ECM100    AP ON AP.EMPCD = R.FINAL_APPROVER
                LEFT JOIN HRMS.HR_USERS  UR ON UR.EMPCD = GP.EMPCD
                LEFT JOIN HRMS.HR_ROLES  RR ON RR.ID    = UR.ROLE_ID";

            string whereSql = @"
                WHERE (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                  AND TRUNC(NVL(GP.OUT_TIME, GP.IN_TIME)) BETWEEN :D_FROM AND :D_TO
                  " + clerkFilter.SqlClause + @"
                  AND (:ST_FLAG   IS NULL OR R.STATUS        = :ST_VAL)
                  AND (:SRCH_FLAG IS NULL OR UPPER(GP.EMPCD) LIKE :SRCH_VAL)
                  AND (:DPT_FLAG  IS NULL OR EC.DEPTCD       = :DPT_VAL)
                  AND (:LN_FLAG   IS NULL OR EC.LINECD        = :LN_VAL)
                  AND (:WK_FLAG   IS NULL OR EC.WORKCD        = :WK_VAL)";

            var baseParams = new List<OracleParameter>
            {
                new OracleParameter("D_FROM",    OracleDbType.Date)     { Value = dfrom },
                new OracleParameter("D_TO",      OracleDbType.Date)     { Value = dto },
                new OracleParameter("ST_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(status)  ? null : "Y") ?? DBNull.Value },
                new OracleParameter("ST_VAL",    OracleDbType.Varchar2) { Value = (object?)status  ?? DBNull.Value },
                new OracleParameter("SRCH_FLAG", OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(search)  ? null : "Y") ?? DBNull.Value },
                new OracleParameter("SRCH_VAL",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(search)  ? null : "%" + search.ToUpper() + "%") ?? DBNull.Value },
                new OracleParameter("DPT_FLAG",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(dept_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("DPT_VAL",   OracleDbType.Varchar2) { Value = (object?)dept_id ?? DBNull.Value },
                new OracleParameter("LN_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(line_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("LN_VAL",    OracleDbType.Varchar2) { Value = (object?)line_id ?? DBNull.Value },
                new OracleParameter("WK_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(work_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("WK_VAL",    OracleDbType.Varchar2) { Value = (object?)work_id ?? DBNull.Value },
            };
            baseParams.AddRange(clerkFilter.Params);

            string sqlSummary = @"
                SELECT COUNT(*) TOTAL,
                       SUM(CASE WHEN R.STATUS = 'PENDING'  THEN 1 ELSE 0 END) PENDING,
                       SUM(CASE WHEN R.STATUS = 'APPROVED' THEN 1 ELSE 0 END) APPROVED,
                       SUM(CASE WHEN R.STATUS = 'REJECTED' THEN 1 ELSE 0 END) REJECTED
                " + fromSql + whereSql;

            var summaryRows = await _oracleService.ExecuteQueryAsync(sqlSummary, r => new GpSummary
            {
                TOTAL    = r["TOTAL"]    == DBNull.Value ? 0 : Convert.ToInt32(r["TOTAL"]),
                PENDING  = r["PENDING"]  == DBNull.Value ? 0 : Convert.ToInt32(r["PENDING"]),
                APPROVED = r["APPROVED"] == DBNull.Value ? 0 : Convert.ToInt32(r["APPROVED"]),
                REJECTED = r["REJECTED"] == DBNull.Value ? 0 : Convert.ToInt32(r["REJECTED"])
            }, baseParams.Select(p => (OracleParameter)p.Clone()).ToArray());

            var summary = summaryRows.FirstOrDefault() ?? new GpSummary();

            if (summary.TOTAL == 0)
                return Ok(new { success = true, summary, total = 0, page, page_size, total_pages = 0, data = new List<GpListModel>() });

            string sqlData = @"
                SELECT /*+ FIRST_ROWS(" + page_size + @") */ * FROM (
                    SELECT T.*, ROW_NUMBER() OVER (ORDER BY CASE WHEN T.STATUS = 'PENDING' THEN 0 ELSE 1 END,
                                                             T.CREATED_DATE DESC,
                                                             T.EMPCD) RN
                    FROM (
                        SELECT GP.REQUEST_ID, GP.EMPCD, EC.CNAME EMP_NAME,
                               EC.DEPTCD DEPT_ID, B.DEPTNM DEPT_NAME,
                               EC.LINECD LINE_ID, B.TEAMNM LINE_NAME,
                               EC.WORKCD WORK_ID, B.WORKNM WORK_NAME,
                               GP.GP_TYPE, GP.OUT_TIME, GP.IN_TIME, GP.REASON, " + NightStimeCol + @",
                               R.STATUS, GP.CREATED_DATE,
                               R.FINAL_APPROVER, AP.CNAME APPROVER_NAME, R.FINAL_DATE, R.REMARK,
                               RR.ROLE_NAME REQUESTER_ROLE
                        " + fromSql + whereSql + @"
                    ) T
                ) WHERE RN > :R_MIN AND RN <= :R_MAX";

            var dataParams = baseParams.Select(p => (OracleParameter)p.Clone()).ToList();
            dataParams.Add(new OracleParameter("R_MIN", offset));
            dataParams.Add(new OracleParameter("R_MAX", maxRn));

            var list = await _oracleService.ExecuteQueryAsync(sqlData, r => new GpListModel
            {
                REQUEST_ID   = r["REQUEST_ID"]?.ToString()  ?? "",
                EMPCD        = r["EMPCD"]?.ToString()        ?? "",
                EMP_NAME     = r["EMP_NAME"]?.ToString(),
                DEPT_ID      = r["DEPT_ID"]?.ToString(),
                DEPT_NAME    = r["DEPT_NAME"]?.ToString(),
                LINE_ID      = r["LINE_ID"]?.ToString(),
                LINE_NAME    = r["LINE_NAME"]?.ToString(),
                WORK_ID      = r["WORK_ID"]?.ToString(),
                WORK_NAME    = r["WORK_NAME"]?.ToString(),
                GP_TYPE      = r["GP_TYPE"]?.ToString(),
                OUT_TIME     = r["OUT_TIME"]     == DBNull.Value ? null : Convert.ToDateTime(r["OUT_TIME"]),
                NIGHT_STIME = r["NIGHT_STIME"] == DBNull.Value ? null : r["NIGHT_STIME"].ToString(),
                IN_TIME      = r["IN_TIME"]      == DBNull.Value ? null : Convert.ToDateTime(r["IN_TIME"]),
                REASON       = r["REASON"]?.ToString(),
                STATUS       = r["STATUS"]?.ToString(),
                CREATED_DATE   = r["CREATED_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["CREATED_DATE"]),
                FINAL_APPROVER = r["FINAL_APPROVER"]?.ToString(),
                APPROVER_NAME  = r["APPROVER_NAME"]?.ToString(),
                FINAL_DATE     = r["FINAL_DATE"]   == DBNull.Value ? null : Convert.ToDateTime(r["FINAL_DATE"]),
                REMARK         = r["REMARK"]?.ToString(),
                REQUESTER_ROLE = r["REQUESTER_ROLE"]?.ToString()
            }, dataParams.ToArray());

            return Ok(new
            {
                success     = true,
                summary,
                total       = summary.TOTAL,
                page,
                page_size,
                total_pages = page_size > 0 ? (int)Math.Ceiling((double)summary.TOTAL / page_size) : 0,
                data        = list
            });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // GET /apiHR/GatePass/hr?status=&search=&...&page=  (toàn công ty, HR only)
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("hr")]
    public async Task<IActionResult> GetHRList(
        string? status    = null,
        string? search    = null,
        string? dept_id   = null,
        string? line_id   = null,
        string? work_id   = null,
        string? date_from = null,
        string? date_to   = null,
        int     page      = 1,
        int     page_size = 50)
    {
        try
        {
            int offset = (page - 1) * page_size;
            int maxRn  = offset + page_size;

            DateTime dfrom = (!string.IsNullOrEmpty(date_from) && DateTime.TryParse(date_from, out var _df)) ? _df : DateTime.Today;
            DateTime dto   = (!string.IsNullOrEmpty(date_to)   && DateTime.TryParse(date_to,   out var _dt)) ? _dt : DateTime.Today;

            string fromSql = @"
                FROM HRMS.HR_GATEPASS_REQUEST GP
                JOIN HRMS.HR_REQUEST R  ON R.REQUEST_ID  = GP.REQUEST_ID
                JOIN HRMS.ECM100    EC  ON EC.EMPCD       = GP.EMPCD
                LEFT JOIN HRMS.EAM410 B  ON B.DEPTCD = EC.DEPTCD AND B.LINECD = EC.LINECD AND B.WORKCD = EC.WORKCD
                LEFT JOIN HRMS.ECM100    AP ON AP.EMPCD = R.FINAL_APPROVER
                LEFT JOIN HRMS.HR_USERS  UR ON UR.EMPCD = GP.EMPCD
                LEFT JOIN HRMS.HR_ROLES  RR ON RR.ID    = UR.ROLE_ID";

            string whereSql = @"
                WHERE (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                  AND TRUNC(NVL(GP.OUT_TIME, GP.IN_TIME)) BETWEEN :D_FROM AND :D_TO
                  AND (:ST_FLAG   IS NULL OR R.STATUS        = :ST_VAL)
                  AND (:SRCH_FLAG IS NULL OR UPPER(GP.EMPCD) LIKE :SRCH_VAL)
                  AND (:DPT_FLAG  IS NULL OR EC.DEPTCD       = :DPT_VAL)
                  AND (:LN_FLAG   IS NULL OR EC.LINECD        = :LN_VAL)
                  AND (:WK_FLAG   IS NULL OR EC.WORKCD        = :WK_VAL)";

            var baseParams = new List<OracleParameter>
            {
                new OracleParameter("D_FROM",    OracleDbType.Date)     { Value = dfrom },
                new OracleParameter("D_TO",      OracleDbType.Date)     { Value = dto },
                new OracleParameter("ST_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(status)  ? null : "Y") ?? DBNull.Value },
                new OracleParameter("ST_VAL",    OracleDbType.Varchar2) { Value = (object?)status  ?? DBNull.Value },
                new OracleParameter("SRCH_FLAG", OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(search)  ? null : "Y") ?? DBNull.Value },
                new OracleParameter("SRCH_VAL",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(search)  ? null : "%" + search.ToUpper() + "%") ?? DBNull.Value },
                new OracleParameter("DPT_FLAG",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(dept_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("DPT_VAL",   OracleDbType.Varchar2) { Value = (object?)dept_id ?? DBNull.Value },
                new OracleParameter("LN_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(line_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("LN_VAL",    OracleDbType.Varchar2) { Value = (object?)line_id ?? DBNull.Value },
                new OracleParameter("WK_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(work_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("WK_VAL",    OracleDbType.Varchar2) { Value = (object?)work_id ?? DBNull.Value },
            };

            string sqlSummary = @"
                SELECT COUNT(*) TOTAL,
                       SUM(CASE WHEN R.STATUS = 'PENDING'  THEN 1 ELSE 0 END) PENDING,
                       SUM(CASE WHEN R.STATUS = 'APPROVED' THEN 1 ELSE 0 END) APPROVED,
                       SUM(CASE WHEN R.STATUS = 'REJECTED' THEN 1 ELSE 0 END) REJECTED
                " + fromSql + whereSql;

            var summaryRows = await _oracleService.ExecuteQueryAsync(sqlSummary, r => new GpSummary
            {
                TOTAL    = r["TOTAL"]    == DBNull.Value ? 0 : Convert.ToInt32(r["TOTAL"]),
                PENDING  = r["PENDING"]  == DBNull.Value ? 0 : Convert.ToInt32(r["PENDING"]),
                APPROVED = r["APPROVED"] == DBNull.Value ? 0 : Convert.ToInt32(r["APPROVED"]),
                REJECTED = r["REJECTED"] == DBNull.Value ? 0 : Convert.ToInt32(r["REJECTED"])
            }, baseParams.Select(p => (OracleParameter)p.Clone()).ToArray());

            var summary = summaryRows.FirstOrDefault() ?? new GpSummary();

            if (summary.TOTAL == 0)
                return Ok(new { success = true, summary, total = 0, page, page_size, total_pages = 0, data = new List<GpListModel>() });

            string sqlData = @"
                SELECT /*+ FIRST_ROWS(" + page_size + @") */ * FROM (
                    SELECT T.*, ROW_NUMBER() OVER (ORDER BY CASE WHEN T.STATUS = 'PENDING' THEN 0 ELSE 1 END,
                                                             T.CREATED_DATE DESC,
                                                             T.EMPCD) RN
                    FROM (
                        SELECT GP.REQUEST_ID, GP.EMPCD, EC.CNAME EMP_NAME,
                               EC.DEPTCD DEPT_ID, B.DEPTNM DEPT_NAME,
                               EC.LINECD LINE_ID, B.TEAMNM LINE_NAME,
                               EC.WORKCD WORK_ID, B.WORKNM WORK_NAME,
                               GP.GP_TYPE, GP.OUT_TIME, GP.IN_TIME, GP.REASON, " + NightStimeCol + @",
                               R.STATUS, GP.CREATED_DATE,
                               R.FINAL_APPROVER, AP.CNAME APPROVER_NAME, R.FINAL_DATE, R.REMARK,
                               RR.ROLE_NAME REQUESTER_ROLE
                        " + fromSql + whereSql + @"
                    ) T
                ) WHERE RN > :R_MIN AND RN <= :R_MAX";

            var dataParams = baseParams.Select(p => (OracleParameter)p.Clone()).ToList();
            dataParams.Add(new OracleParameter("R_MIN", offset));
            dataParams.Add(new OracleParameter("R_MAX", maxRn));

            var list = await _oracleService.ExecuteQueryAsync(sqlData, r => new GpListModel
            {
                REQUEST_ID   = r["REQUEST_ID"]?.ToString()  ?? "",
                EMPCD        = r["EMPCD"]?.ToString()        ?? "",
                EMP_NAME     = r["EMP_NAME"]?.ToString(),
                DEPT_ID      = r["DEPT_ID"]?.ToString(),
                DEPT_NAME    = r["DEPT_NAME"]?.ToString(),
                LINE_ID      = r["LINE_ID"]?.ToString(),
                LINE_NAME    = r["LINE_NAME"]?.ToString(),
                WORK_ID      = r["WORK_ID"]?.ToString(),
                WORK_NAME    = r["WORK_NAME"]?.ToString(),
                GP_TYPE      = r["GP_TYPE"]?.ToString(),
                OUT_TIME     = r["OUT_TIME"]     == DBNull.Value ? null : Convert.ToDateTime(r["OUT_TIME"]),
                NIGHT_STIME = r["NIGHT_STIME"] == DBNull.Value ? null : r["NIGHT_STIME"].ToString(),
                IN_TIME      = r["IN_TIME"]      == DBNull.Value ? null : Convert.ToDateTime(r["IN_TIME"]),
                REASON       = r["REASON"]?.ToString(),
                STATUS       = r["STATUS"]?.ToString(),
                CREATED_DATE   = r["CREATED_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["CREATED_DATE"]),
                FINAL_APPROVER = r["FINAL_APPROVER"]?.ToString(),
                APPROVER_NAME  = r["APPROVER_NAME"]?.ToString(),
                FINAL_DATE     = r["FINAL_DATE"]   == DBNull.Value ? null : Convert.ToDateTime(r["FINAL_DATE"]),
                REMARK         = r["REMARK"]?.ToString(),
                REQUESTER_ROLE = r["REQUESTER_ROLE"]?.ToString()
            }, dataParams.ToArray());

            return Ok(new
            {
                success     = true,
                summary,
                total       = summary.TOTAL,
                page,
                page_size,
                total_pages = page_size > 0 ? (int)Math.Ceiling((double)summary.TOTAL / page_size) : 0,
                data        = list
            });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // GET /apiHR/GatePass/admin-confirmed-gp
    [HttpGet("admin-confirmed-gp")]
    public async Task<IActionResult> GetAdminConfirmedGp(
        string? dept_id = null, string? line_id = null, string? work_id = null,
        string? date_from = null, string? date_to = null,
        int page = 1, int page_size = 50)
    {
        try
        {
            DateTime? dFrom = null, dTo = null;
            if (!string.IsNullOrEmpty(date_from) && DateTime.TryParse(date_from, out var df)) dFrom = df;
            if (!string.IsNullOrEmpty(date_to)   && DateTime.TryParse(date_to,   out var dt)) dTo   = dt;

            const string baseSql = @"
                SELECT R.REQUEST_ID, GP.EMPCD, EC.CNAME EMP_NAME,
                       EC.DEPTCD DEPT_ID, B.DEPTNM DEPT_NAME,
                       EC.LINECD LINE_ID, B.TEAMNM LINE_NAME,
                       EC.WORKCD WORK_ID, B.WORKNM WORK_NAME,
                       GP.GP_TYPE, GP.OUT_TIME, GP.IN_TIME, GP.REASON, " + NightStimeCol + @",
                       R.STATUS, R.FINAL_DATE, R.FINAL_APPROVER, R.CREATED_DATE, GP.REAPPROVE_UNTIL,
                       COUNT(*) OVER () TOTAL_CNT
                FROM HRMS.HR_REQUEST R
                JOIN HRMS.HR_GATEPASS_REQUEST GP ON GP.REQUEST_ID = R.REQUEST_ID
                JOIN HRMS.ECM100 EC               ON EC.EMPCD     = GP.EMPCD
                LEFT JOIN HRMS.EAM410 B           ON B.DEPTCD = EC.DEPTCD AND B.LINECD = EC.LINECD AND B.WORKCD = EC.WORKCD
                WHERE R.STATUS != 'REJECTED'
                  AND (:DPT_FLAG IS NULL OR EC.DEPTCD = :DPT_VAL)
                  AND (:LN_FLAG  IS NULL OR EC.LINECD = :LN_VAL)
                  AND (:WK_FLAG  IS NULL OR EC.WORKCD = :WK_VAL)
                  AND (:FR_FLAG  IS NULL OR TRUNC(NVL(GP.OUT_TIME, GP.IN_TIME)) >= :FR_VAL)
                  AND (:TO_FLAG  IS NULL OR TRUNC(NVL(GP.OUT_TIME, GP.IN_TIME)) <= :TO_VAL)";

            OracleParameter[] MakePs() => new[]
            {
                new OracleParameter("DPT_FLAG", (object?)(dept_id != null ? "Y" : null) ?? DBNull.Value),
                new OracleParameter("DPT_VAL",  (object?)dept_id ?? DBNull.Value),
                new OracleParameter("LN_FLAG",  (object?)(line_id != null ? "Y" : null) ?? DBNull.Value),
                new OracleParameter("LN_VAL",   (object?)line_id ?? DBNull.Value),
                new OracleParameter("WK_FLAG",  (object?)(work_id != null ? "Y" : null) ?? DBNull.Value),
                new OracleParameter("WK_VAL",   (object?)work_id ?? DBNull.Value),
                new OracleParameter("FR_FLAG",  (object?)(dFrom != null ? "Y" : null) ?? DBNull.Value),
                new OracleParameter("FR_VAL",   (object?)dFrom ?? DBNull.Value),
                new OracleParameter("TO_FLAG",  (object?)(dTo   != null ? "Y" : null) ?? DBNull.Value),
                new OracleParameter("TO_VAL",   (object?)dTo   ?? DBNull.Value),
            };

            // Tổng số dòng lấy bằng COUNT(*) OVER() ngay trong câu dữ liệu — trước chạy riêng 1 câu COUNT quét lại y hệt (31/12/2026, tăng tốc trang Theo Dõi Yêu Cầu)
            int total = 0;
            var dataPs = MakePs().ToList();
            dataPs.Add(new OracleParameter("P_END",   page * page_size));
            dataPs.Add(new OracleParameter("P_START", (page - 1) * page_size));

            var rows = await _oracleService.ExecuteQueryAsync($@"
                SELECT * FROM (
                    SELECT A.*, ROWNUM RN
                    FROM ({baseSql} ORDER BY NVL(R.FINAL_DATE, R.CREATED_DATE) DESC) A
                    WHERE ROWNUM <= :P_END
                ) WHERE RN > :P_START",
                r => new
                {
                    TOTAL_CNT      = Convert.ToInt32(r["TOTAL_CNT"]),
                    REQUEST_ID     = r["REQUEST_ID"]?.ToString() ?? "",
                    EMPCD          = r["EMPCD"]?.ToString() ?? "",
                    EMP_NAME       = r["EMP_NAME"]?.ToString(),
                    DEPT_ID        = r["DEPT_ID"]?.ToString(),
                    DEPT_NAME      = r["DEPT_NAME"]?.ToString(),
                    LINE_ID        = r["LINE_ID"]?.ToString(),
                    LINE_NAME      = r["LINE_NAME"]?.ToString(),
                    WORK_ID        = r["WORK_ID"]?.ToString(),
                    WORK_NAME      = r["WORK_NAME"]?.ToString(),
                    GP_TYPE        = r["GP_TYPE"]?.ToString(),
                    OUT_TIME       = r["OUT_TIME"]     == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["OUT_TIME"]),
                    NIGHT_STIME = r["NIGHT_STIME"] == DBNull.Value ? null : r["NIGHT_STIME"].ToString(),
                    IN_TIME        = r["IN_TIME"]      == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["IN_TIME"]),
                    REASON         = r["REASON"]?.ToString(),
                    STATUS         = r["STATUS"]?.ToString(),
                    FINAL_DATE     = r["FINAL_DATE"]   == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["FINAL_DATE"]),
                    FINAL_APPROVER = r["FINAL_APPROVER"]?.ToString(),
                    CREATED_DATE   = r["CREATED_DATE"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["CREATED_DATE"]),
                    REAPPROVE_UNTIL = r["REAPPROVE_UNTIL"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["REAPPROVE_UNTIL"]),
                }, dataPs.ToArray());
            total = rows.FirstOrDefault()?.TOTAL_CNT ?? 0;
            if (total == 0)
                return Ok(new { success = true, total = 0, page, page_size, total_pages = 0, data = Array.Empty<object>() });

            // Chờ duyệt mà đã qua ngày ra cổng (hạn HR mở ký lại cũng hết) -> HR bấm "Yêu cầu ký lại".
            // Ca đêm qua nửa đêm của hôm qua: quản lý còn duyệt được hết hôm nay -> chưa tính quá hạn (khớp Approve, 18/12/2026)
            var nightYesterday = new HashSet<string>();
            foreach (var x in rows.Where(x => x.STATUS == "PENDING" && (x.OUT_TIME ?? x.IN_TIME)?.Date == DateTime.Today.AddDays(-1)))
                if (!string.IsNullOrEmpty(x.EMPCD) && await _shiftLookup.GetShiftForDateAsync(x.EMPCD, DateTime.Today.AddDays(-1)) is { } sh && IsNightShift(sh.STIME, sh.ETIME))
                    nightYesterday.Add(x.REQUEST_ID);
            var data = rows.Select(x =>
            {
                var d = (x.OUT_TIME ?? x.IN_TIME)?.Date;
                bool late = x.STATUS == "PENDING" && d != null && d < DateTime.Today && !nightYesterday.Contains(x.REQUEST_ID);
                bool reopened = x.REAPPROVE_UNTIL?.Date >= DateTime.Today;
                return new { x.REQUEST_ID, x.EMPCD, x.EMP_NAME, x.DEPT_ID, x.DEPT_NAME, x.LINE_ID, x.LINE_NAME, x.WORK_ID, x.WORK_NAME,
                             x.GP_TYPE, x.OUT_TIME, x.IN_TIME, x.NIGHT_STIME, x.REASON, x.STATUS, x.FINAL_DATE, x.FINAL_APPROVER, x.CREATED_DATE, x.REAPPROVE_UNTIL,
                             APPROVE_EXPIRED = late && !reopened, REAPPROVE_OPEN = late && reopened };
            }).ToList();

            return Ok(new { success = true, total, page, page_size, total_pages = (int)Math.Ceiling((double)total / page_size), data });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // POST /apiHR/GatePass/admin-reapprove — HR mở ký lại 3 ngày cho phiếu CHỜ DUYỆT đã qua ngày (giống Leave/admin-reapprove)
    [HttpPost("admin-reapprove")]
    public async Task<IActionResult> AdminReapprove([FromBody] AdminBulkDeleteRequest model)
    {
        try
        {
            var ids = (model?.REQUEST_IDS ?? new()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().Take(500).ToList();
            if (ids.Count == 0) return Ok(new { success = false, message = "Chưa chọn phiếu" });
            int days = LeaveController.ReapproveDays;
            int n = await _oracleService.ExecuteNonQueryAsync($@"
                UPDATE HRMS.HR_GATEPASS_REQUEST GP SET REAPPROVE_UNTIL = TRUNC(SYSDATE) + {days}, REAPPROVE_BY = :A, REAPPROVE_DT = SYSDATE
                 WHERE GP.REQUEST_ID IN ({string.Join(",", ids.Select((_, i) => ":ID" + i))})
                   AND TRUNC(NVL(GP.OUT_TIME, GP.IN_TIME)) < TRUNC(SYSDATE)
                   AND EXISTS (SELECT 1 FROM HRMS.HR_REQUEST R WHERE R.REQUEST_ID = GP.REQUEST_ID AND R.STATUS = 'PENDING')",
                new[] { new OracleParameter("A", model!.ACTOR_EMPCD ?? "") }.Concat(ids.Select((id, i) => new OracleParameter("ID" + i, id))).ToArray());
            if (n == 0) return Ok(new { success = false, message = "Không có phiếu nào chờ duyệt đã qua ngày trong các phiếu đã chọn" });
            int skip = ids.Count - n;
            return Ok(new { success = true, total = n,
                message = $"Đã mở ký lại {n} phiếu tới hết ngày {DateTime.Today.AddDays(days):dd/MM/yyyy}" + (skip > 0 ? $" — bỏ qua {skip} phiếu không phải chờ duyệt quá ngày" : "") });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // POST /apiHR/GatePass/admin-delete-gp
    [HttpPost("admin-delete-gp")]
    public async Task<IActionResult> AdminDeleteGp([FromBody] AdminBulkDeleteRequest model)
    {
        if (model.REQUEST_IDS == null || model.REQUEST_IDS.Count == 0)
            return Ok(new { success = false, message = "Không có phiếu nào được chọn" });
        try
        {
            // HR được xoá như Admin (user chốt 2026-11-16). Lấy CẢ role chính lẫn role phòng ban:
            // có người role chính là Manager nhưng DEPT_ROLE_ID = HR (vd 18042301) — chỉ xét role
            // chính thì họ vẫn bị chặn, lệch với tầng web vốn dùng HasAnyRole (xét cả hai).
            var roleRows = await _oracleService.ExecuteQueryAsync(
                @"SELECT RR.ROLE_NAME AS R1, DR.ROLE_NAME AS R2
                    FROM HRMS.HR_USERS U
                    LEFT JOIN HRMS.HR_ROLES      RR ON RR.ID = U.ROLE_ID
                    LEFT JOIN HRMS.HR_DEPT_ROLES DR ON DR.ID = U.DEPT_ROLE_ID
                   WHERE U.EMPCD = :EMPCD AND ROWNUM = 1",
                r => (r["R1"]?.ToString() ?? "") + "|" + (r["R2"]?.ToString() ?? ""),
                new OracleParameter("EMPCD", model.ACTOR_EMPCD));
            var actorRoles = (roleRows.FirstOrDefault() ?? "").Split('|');
            if (!actorRoles.Contains("Admin") && !actorRoles.Contains("HR"))
                return Ok(new { success = false, message = "Chỉ Admin hoặc HR mới có quyền xóa" });

            // Mỗi lần gọi ExecuteQueryAsync/ExecuteNonQueryAsync phải dùng OracleParameter MỚI —
            // ODP.NET không cho 1 object OracleParameter tham gia 2 OracleCommand khác nhau (ném
            // ORA-50030 "OracleParameter object is already contained in a collection"). Bug có sẵn
            // từ trước (phát hiện 2026-10-13 khi soát lại lỗi y hệt ở Leave/AdminDeleteLeaves): dùng
            // lại chung 1 mảng idParams cho cả SELECT lẫn DELETE bên dưới.
            OracleParameter[] MakeIdParams() => model.REQUEST_IDS.Select((id, i) => new OracleParameter($"ID{i}", id)).ToArray();
            var placeholders = string.Join(",", model.REQUEST_IDS.Select((_, i) => $":ID{i}"));

            // Chặn xoá Gate Pass đang bị 1 đơn Công tác (CT) tham chiếu — cùng lý do với Delete() tự
            // phục vụ phía trên (bug thật 2026-09-21). Admin muốn hủy phải hủy đơn Công tác.
            var ctLinkedRows = await _oracleService.ExecuteQueryAsync($@"
                SELECT COUNT(*) CNT FROM HRMS.HR_LEAVE_REQUEST
                WHERE GP_REQUEST_ID IN ({placeholders}) OR GP_REQUEST_ID_RETURN IN ({placeholders})",
                r => Convert.ToInt32(r["CNT"]),
                MakeIdParams());
            if (ctLinkedRows.FirstOrDefault() > 0)
                return Ok(new { success = false, message = "Có phiếu đang tự động gắn với 1 đơn Công tác — muốn hủy vui lòng hủy đơn Công tác thay vì xóa trực tiếp ở đây." });

            var deletedCount = new OracleParameter("DELETED_COUNT", OracleDbType.Int32) { Direction = System.Data.ParameterDirection.Output };

            await _oracleService.ExecuteNonQueryAsync($@"
                BEGIN
                    DELETE FROM HRMS.HR_GATEPASS_REQUEST WHERE REQUEST_ID IN ({placeholders});
                    DELETE FROM HRMS.HR_REQUEST            WHERE REQUEST_ID IN ({placeholders}) AND REQUEST_TYPE = 'GATEPASS';
                    :DELETED_COUNT := SQL%ROWCOUNT;
                    COMMIT;
                END;", MakeIdParams().Append(deletedCount).ToArray());

            int total = int.Parse(deletedCount.Value?.ToString() ?? "0");
            return Ok(new { success = true, message = $"Đã xóa {total} phiếu ra/vào cổng khỏi hệ thống", total_deleted = total });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Helper: parse "HH:mm" + date → DateTime
    // ─────────────────────────────────────────────────────────────────────────
    private static DateTime? ParseDateTime(DateTime regDate, string? timeStr)
    {
        if (string.IsNullOrEmpty(timeStr)) return null;
        var parts = timeStr.Split(':');
        if (parts.Length == 2 && int.TryParse(parts[0], out int h) && int.TryParse(parts[1], out int m))
            return regDate.Date.AddHours(h).AddMinutes(m);
        return null;
    }
}
