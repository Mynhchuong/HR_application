using Microsoft.AspNetCore.Mvc;
using Oracle.ManagedDataAccess.Client;
using HR_api.Data;
using HR_api.Helpers;
using HR_api.Models.OT;
using HR_api.Services;
using System.Collections.Concurrent;
using System.Data;

namespace HR_api.Controllers;

[ApiController]
[Route("apiHR/[controller]")]
public class OTController : ControllerBase
{
    private readonly OracleService _oracleService;
    private readonly NotificationService _notiSvc;
    private readonly OtLogHelper _otLog;
    private readonly ApprovalConfigService _approvalConfig;

    // Khoá song song theo (EMPCD|WORK_DATE) chống double-click race khi ConfirmOT
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _confirmLocks = new();

    public OTController(OracleService oracleService, NotificationService notiSvc, OtLogHelper otLog, ApprovalConfigService approvalConfig)
    {
        _oracleService = oracleService;
        _notiSvc = notiSvc;
        _otLog = otLog;
        _approvalConfig = approvalConfig;
    }

    // GET /apiHR/OT/pending-comp-time — NV mở OtConfirmForm mặc định chỉ thấy đúng 1 ngày (work_date,
    // mặc định hôm nay). Nếu HR gắn cờ COMP_TIME_REQUIRED cho 1 ngày TRONG QUÁ KHỨ (vd hôm nay không
    // có tăng ca nhưng ngày 9/9 có), NV sẽ không bao giờ thấy được nếu không tự gõ đúng ngày đó —
    // endpoint này trả về ngày gần nhất còn cờ để OtConfirmForm.cshtml gắn link "Xem ngay".
    [HttpGet("pending-comp-time")]
    public async Task<IActionResult> GetPendingCompTime(string empcd)
    {
        try
        {
            if (string.IsNullOrEmpty(empcd))
                return Ok(new { success = true, work_date = (string?)null });

            var rows = await _oracleService.ExecuteQueryAsync(
                @"SELECT WORK_DATE FROM (
                    SELECT WORK_DATE FROM HRMS.HR_OT_REQUEST
                     WHERE EMPCD = :E AND COMP_TIME_REQUIRED = 1
                     ORDER BY WORK_DATE DESC
                  ) WHERE ROWNUM = 1",
                r => Convert.ToDateTime(r["WORK_DATE"]),
                new OracleParameter("E", empcd));

            return Ok(new { success = true, work_date = rows.Count > 0 ? rows[0].ToString("yyyy-MM-dd") : null });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    [HttpGet("today")]
    public async Task<IActionResult> GetOTToday(string empcd, string? work_date = null)
    {
        try
        {
            if (string.IsNullOrEmpty(empcd))
                return Ok(new { success = false, message = "Thiếu mã nhân viên" });

            DateTime workDate = (!string.IsNullOrEmpty(work_date) && DateTime.TryParse(work_date, out var _wd)) ? _wd : DateTime.Today;

            // statusExpr: xem giải thích ở GetOTHRDetail — CONFIRMED/REJECTED của app ưu tiên,
            // fallback qua EBM300.SIGNED_STATUS (ERP) khi app chưa có bản ghi (chỉ đọc, không ghi).
            // Quan trọng ở màn hình tự ký: tránh hiện nút "Xác nhận" cho ca đã được ký ở ERP.
            const string statusExpr = "CASE WHEN R.CONFIRM_STATUS IN ('CONFIRMED','REJECTED') THEN R.CONFIRM_STATUS " +
                                       "WHEN E.SIGNED_STATUS = 'Y' THEN 'CONFIRMED' ELSE 'PENDING' END";

            string sql = @"
                SELECT E.EMPCD, E.DAT WORK_DATE, E.OVER_TIME OT_HOURS,
                       -- ERP đôi khi chỉ set OT_xxx_TIME (giờ) mà quên bật cờ OT_xxx='Y' (thấy qua
                       -- thực tế: OT_AFTER_TIME=1 nhưng OT_AFTER='N') — suy ra cờ hiệu quả từ chính
                       -- số giờ để không mất buổi trước/sau tăng ca. E ở đây là cột thường (đã
                       -- GROUP BY xong) nên CASE so sánh trực tiếp, không đụng aggregate function.
                       CASE WHEN E.OT_BEFORE = 'Y' OR NVL(E.OT_BEFORE_TIME,0) > 0 THEN 'Y' ELSE 'N' END OT_BEFORE,
                       E.OT_BEFORE_TIME,
                       CASE WHEN E.OT_AFTER  = 'Y' OR NVL(E.OT_AFTER_TIME,0)  > 0 THEN 'Y' ELSE 'N' END OT_AFTER,
                       E.OT_AFTER_TIME, E.OT_REST,
                       CASE WHEN E.OT_BEFORE = 'Y' OR E.OT_AFTER = 'Y'
                              OR NVL(E.OT_BEFORE_TIME,0) > 0 OR NVL(E.OT_AFTER_TIME,0) > 0 THEN 'Y' ELSE 'N' END HAS_OT,
                       -- Ca đêm (STIME > ETIME, vd 22:00→06:00): buổi tăng ca SAU giờ diễn ra ở
                       -- NGÀY HÔM SAU ngày E.DAT (E.DAT lưu theo ngày ca bắt đầu) — phải +1 ngày,
                       -- nếu không giờ mở khoá xác nhận sẽ tính sai sớm hơn thực tế 24 tiếng.
                       CASE WHEN E.OT_BEFORE = 'Y' OR NVL(E.OT_BEFORE_TIME,0) > 0 THEN TO_DATE(TO_CHAR(E.DAT,'YYYYMMDD') || S.STIME,'YYYYMMDDHH24MI') - E.OT_BEFORE_TIME / 24
                            WHEN E.OT_AFTER = 'Y' OR NVL(E.OT_AFTER_TIME,0) > 0 THEN TO_DATE(TO_CHAR(E.DAT,'YYYYMMDD') || S.ETIME,'YYYYMMDDHH24MI')
                                 + CASE WHEN TO_NUMBER(S.STIME) > TO_NUMBER(S.ETIME) THEN 1 ELSE 0 END
                       END START_OT,
                       CASE WHEN E.OT_AFTER = 'Y' OR NVL(E.OT_AFTER_TIME,0) > 0 THEN TO_DATE(TO_CHAR(E.DAT,'YYYYMMDD') || S.ETIME,'YYYYMMDDHH24MI')
                                 + CASE WHEN TO_NUMBER(S.STIME) > TO_NUMBER(S.ETIME) THEN 1 ELSE 0 END
                                 + E.OT_AFTER_TIME / 24
                            WHEN E.OT_BEFORE = 'Y' OR NVL(E.OT_BEFORE_TIME,0) > 0 THEN TO_DATE(TO_CHAR(E.DAT,'YYYYMMDD') || S.STIME,'YYYYMMDDHH24MI')
                       END END_OT,
                       -- Giờ tan ca hôm đó (ca đêm STIME>ETIME → tan ca ngày hôm sau). Mốc khoá
                       -- xác nhận cho tăng ca TRƯỚC ca (cho phép xác nhận suốt ca).
                       TO_DATE(TO_CHAR(E.DAT,'YYYYMMDD') || S.ETIME,'YYYYMMDDHH24MI')
                         + CASE WHEN TO_NUMBER(S.STIME) > TO_NUMBER(S.ETIME) THEN 1 ELSE 0 END SHIFT_END,
                       (" + statusExpr + @") CONFIRM_STATUS, R.CONFIRM_DATE, R.OT_HOURS CONFIRMED_OT_HOURS,
                       R.OT_START CONF_OT_START, R.OT_END CONF_OT_END, R.REQUEST_ID,
                       R.CONFIRM_STATUS RAW_CONFIRM_STATUS, R.SUPP_REQUESTED_DATE, R.COMP_TIME_REQUIRED,
                       NVL((SELECT SUM(NVL(T_ROT,0)+NVL(T_OT,0)) FROM HRMS.EBM200 WHERE EMPCD = :EMPCD AND TO_CHAR(DAT,'YYYYIW') = TO_CHAR(SYSDATE,'YYYYIW') AND DAT <= SYSDATE), 0) SUM_WEEK,
                       NVL((SELECT SUM(NVL(T_ROT,0)+NVL(T_OT,0)) FROM HRMS.EBM200 WHERE EMPCD = :EMPCD AND DAT BETWEEN TRUNC(SYSDATE,'MM') AND SYSDATE), 0) SUM_MONTH,
                       NVL((SELECT SUM(NVL(T_ROT,0)+NVL(T_OT,0)) FROM HRMS.EBM200 WHERE EMPCD = :EMPCD AND DAT BETWEEN TO_DATE(TO_CHAR(SYSDATE,'YYYY')||'0101','YYYYMMDD') AND SYSDATE), 0) SUM_YEAR
                FROM (SELECT * FROM (
                      SELECT EMPCD,DAT,SHIFTCD,MAX(OVER_TIME)OVER_TIME,MAX(OT_BEFORE)OT_BEFORE,
                             MAX(OT_BEFORE_TIME)OT_BEFORE_TIME, MAX(OT_AFTER)OT_AFTER, MAX(OT_AFTER_TIME)OT_AFTER_TIME, MAX(OT_REST)OT_REST, MAX(SIGNED_STATUS)SIGNED_STATUS,
                             -- ORA-00935 (group function nested too deeply): ORDER BY lặp lại MAX(...)
                             -- khi bị SELECT * FROM(...) WHERE ROWNUM=1 bọc ngoài sẽ báo lỗi này —
                             -- phải tách ra thành 1 cột alias rồi ORDER BY theo alias, không lặp MAX().
                             -- Suy ra cờ hiệu quả từ OT_xxx_TIME khi ERP quên bật cờ OT_xxx='Y'
                             -- (phải KHỚP với PICK_PRI ở GetOtWindowAsync, nếu không 2 hàm chọn khác ca).
                             CASE WHEN MAX(OT_BEFORE) = 'Y' OR MAX(OT_AFTER) = 'Y'
                                    OR NVL(MAX(OT_BEFORE_TIME),0) > 0 OR NVL(MAX(OT_AFTER_TIME),0) > 0
                                  THEN 0 ELSE 1 END PICK_PRI
                      FROM (
                      SELECT EMPCD, DAT, SHIFTCD, OVER_TIME, OT_BEFORE, OT_BEFORE_TIME, OT_AFTER, OT_AFTER_TIME, OT_REST, SIGNED_STATUS
                      FROM HRMS.EBM300 WHERE DAT = :WORK_DATE AND EMPCD = :EMPCD1
                      UNION ALL
                      SELECT EMPCD, DAT, SHIFTCD, OVER_TIME, OT_BEFORE, OT_BEFORE_TIME, OT_AFTER, OT_AFTER_TIME, OT_REST, SIGNED_STATUS
                      FROM HRMS.EBM300_WAIT WHERE DAT = :WORK_DATE2 AND EMPCD = :EMPCD2)
                      WHERE NVL(OVER_TIME, 0) > 0
                        -- Loại SHIFTCD không còn trong EBM100 TRƯỚC khi chọn ca, nếu không
                        -- ca chết sẽ được chọn rồi rớt ở INNER JOIN → mất luôn kết quả
                        AND SHIFTCD IN (SELECT SHIFTCD FROM HRMS.EBM100)
                      GROUP BY EMPCD,DAT,SHIFTCD
                      -- NV có 2 ca/ngày: chọn deterministic ca có cờ OT trước, rồi theo SHIFTCD
                      -- (ROWNUM=1 không ORDER BY sẽ lấy ca ngẫu nhiên)
                      ORDER BY PICK_PRI, SHIFTCD)
                      WHERE ROWNUM = 1) E
                JOIN HRMS.EBM100 S ON S.SHIFTCD = E.SHIFTCD
                -- Dedup HR_OT_REQUEST: có thể còn dòng trùng legacy cho cùng NV+ngày → nếu không
                -- lọc, LEFT JOIN nở nhiều dòng rồi WHERE ROWNUM=1 bên ngoài chọn ngẫu nhiên (có
                -- thể trúng dòng giữ trạng thái cũ). Lấy dòng CONFIRM_DATE mới nhất.
                LEFT JOIN " + DedupOtRequest(":WORK_DATE3", "EMPCD") + @" R ON R.EMPCD = E.EMPCD
                WHERE ROWNUM = 1
                ";

            var result = await _oracleService.ExecuteQueryAsync(sql, r =>
            {
                var erpHours       = r["OT_HOURS"]           == DBNull.Value ? (decimal?)null : Convert.ToDecimal(r["OT_HOURS"]);
                var confirmedHours = r["CONFIRMED_OT_HOURS"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(r["CONFIRMED_OT_HOURS"]);
                bool hoursUpdated  = confirmedHours.HasValue && erpHours.HasValue && confirmedHours != erpHours;

                // Ghi vào "Lịch sử đổi ý" ngay khi phát hiện ERP đổi số giờ OT sau khi NV đã ký (yêu
                // cầu HR 2026-09-30: "để ý người ta hay đổi quá") — phát hiện tại đây vì NV đang mở
                // đúng trang OtConfirmForm nên gần như chắc chắn bắt được ngay khi vừa xảy ra.
                if (hoursUpdated)
                {
                    var reqIdForLog = r["REQUEST_ID"]?.ToString();
                    if (!string.IsNullOrEmpty(reqIdForLog))
                        _otLog.LogPlanChanged(reqIdForLog, empcd, workDate, confirmedHours, erpHours);
                }
                DateTime? startOt  = r["START_OT"] == DBNull.Value ? null : Convert.ToDateTime(r["START_OT"]);
                DateTime? shiftEnd = r["SHIFT_END"] == DBNull.Value ? null : Convert.ToDateTime(r["SHIFT_END"]);
                DateTime? endOt    = r["END_OT"]   == DBNull.Value ? null : Convert.ToDateTime(r["END_OT"]);

                // Kế hoạch OT đổi khung giờ sau khi NV đã ký (vd sáng 06:30-07:30 -> chiều 16:30-17:30):
                // so mốc đã ký (R.OT_START/OT_END) với khung ERP hiện tại → bắt ký lại (PENDING).
                // Chỉ xét khi bản ghi đã ký có enrich OT_START/OT_END (bỏ qua dòng legacy NULL).
                DateTime? confOtStart = r["CONF_OT_START"] == DBNull.Value ? null : Convert.ToDateTime(r["CONF_OT_START"]);
                DateTime? confOtEnd   = r["CONF_OT_END"]   == DBNull.Value ? null : Convert.ToDateTime(r["CONF_OT_END"]);
                string M(DateTime? d) => d?.ToString("yyyyMMddHHmm") ?? "";
                bool windowChanged = confOtStart.HasValue && confOtEnd.HasValue
                    && (M(confOtStart) != M(startOt) || M(confOtEnd) != M(endOt));

                string confirmStatus = (hoursUpdated || windowChanged)
                    ? "PENDING" : (r["CONFIRM_STATUS"]?.ToString() ?? "PENDING");

                // Xác nhận bổ sung (HR yêu cầu 2026-09-12): Admin gửi yêu cầu cho NV có OT ngày quá
                // khứ chưa kịp tự ký (CONFIRM_STATUS='SUPP_PEND' + SUPP_REQUESTED_DATE), hạn 3 ngày
                // kể từ lúc gửi. RAW_CONFIRM_STATUS (khác CONFIRM_STATUS đã qua statusExpr ở trên,
                // vốn gộp SUPP_PEND vào 'PENDING') mới giữ được giá trị gốc để nhận diện case này.
                DateTime? suppRequestedDate = r["SUPP_REQUESTED_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["SUPP_REQUESTED_DATE"]);
                string? rawConfirmStatus = r["RAW_CONFIRM_STATUS"] == DBNull.Value ? null : r["RAW_CONFIRM_STATUS"]?.ToString();
                DateTime? suppDeadline = suppRequestedDate?.AddDays(3);
                bool isSupplement = rawConfirmStatus == "SUPP_PEND" && suppDeadline.HasValue && DateTime.Now <= suppDeadline.Value;

                // Mốc khoá chỉnh sửa:
                //  - Tăng ca SAU ca : tới giờ OT bắt đầu (tránh đổi ý sau khi OT đã chạy).
                //  - Tăng ca TRƯỚC ca: tới HẾT GIỜ LÀM của ca hôm đó — OT trước ca sáng sớm,
                //    NV hay bấm không kịp nên cho xác nhận suốt ca.
                bool isBeforeOt = r["OT_BEFORE"]?.ToString() == "Y";
                DateTime? lockAt = isBeforeOt ? shiftEnd : startOt;
                bool isEditable = (workDate.Date >= DateTime.Today.Date
                    && (!lockAt.HasValue || DateTime.Now < lockAt.Value))
                    || isSupplement;

                return new OTTodayModel
                {
                    EMPCD          = r["EMPCD"]?.ToString() ?? string.Empty,
                    WORK_DATE      = r["WORK_DATE"]   == DBNull.Value ? null : Convert.ToDateTime(r["WORK_DATE"]),
                    OT_HOURS       = erpHours,
                    OT_BEFORE      = r["OT_BEFORE"]?.ToString(),
                    OT_BEFORE_TIME = r["OT_BEFORE_TIME"]?.ToString(),
                    OT_AFTER       = r["OT_AFTER"]?.ToString(),
                    OT_AFTER_TIME  = r["OT_AFTER_TIME"]?.ToString(),
                    OT_REST        = r["OT_REST"]?.ToString(),
                    HAS_OT         = r["HAS_OT"]?.ToString(),
                    START_OT       = startOt,
                    END_OT         = endOt,
                    SHIFT_END      = shiftEnd,
                    CONFIRM_STATUS = confirmStatus,
                    CONFIRM_DATE   = r["CONFIRM_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["CONFIRM_DATE"]),
                    SUM_WEEK       = Convert.ToDecimal(r["SUM_WEEK"]),
                    SUM_MONTH      = Convert.ToDecimal(r["SUM_MONTH"]),
                    SUM_YEAR       = Convert.ToDecimal(r["SUM_YEAR"]),
                    IS_EDITABLE    = isEditable,
                    HOURS_UPDATED  = hoursUpdated,
                    PREV_OT_HOURS  = hoursUpdated ? confirmedHours : null,
                    IS_SUPPLEMENT  = isSupplement,
                    SUPP_DEADLINE  = isSupplement ? suppDeadline : null,
                    COMP_TIME_REQUIRED = r["COMP_TIME_REQUIRED"] != DBNull.Value && Convert.ToInt32(r["COMP_TIME_REQUIRED"]) == 1
                };
            },
            new OracleParameter("EMPCD", empcd),
            new OracleParameter("WORK_DATE", workDate),
            new OracleParameter("EMPCD1", empcd),
            new OracleParameter("WORK_DATE2", workDate),
            new OracleParameter("EMPCD2", empcd),
            new OracleParameter("WORK_DATE3", workDate));

            if (result.Count == 0)
                return Ok(new { success = true, data = (object?)null, message = "Không có kế hoạch tăng ca trong ngày này" });

            return Ok(new { success = true, data = result[0] });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    [HttpPost("confirm")]
    public async Task<IActionResult> ConfirmOT([FromBody] OTConfirmRequest model)
    {
        if (model == null || string.IsNullOrEmpty(model.EMPCD))
            return Ok(new { success = false, message = "Thiếu mã nhân viên" });

        DateTime workDate = (!string.IsNullOrEmpty(model.WORK_DATE) && DateTime.TryParse(model.WORK_DATE, out var _wd2)) ? _wd2 : DateTime.Today;

        if (model.CONFIRM_STATUS != "CONFIRMED" && model.CONFIRM_STATUS != "REJECTED")
            return Ok(new { success = false, message = "Trạng thái không hợp lệ" });

        // Xác nhận bổ sung (HR yêu cầu 2026-09-12): nếu record đang ở CONFIRM_STATUS='SUPP_PEND'
        // (Admin đã gửi yêu cầu xác nhận bổ sung cho OT ngày quá khứ) và còn trong hạn 3 ngày kể từ
        // SUPP_REQUESTED_DATE, bỏ qua mốc khoá giờ thông thường bên dưới (ngày đã qua nên lockAt bình
        // thường luôn nằm trong quá khứ) và chỉ cho phép Đồng ý — không cho Từ chối (việc đã xảy ra rồi).
        var suppRow = (await _oracleService.ExecuteQueryAsync(
            "SELECT CONFIRM_STATUS, SUPP_REQUESTED_DATE FROM HRMS.HR_OT_REQUEST WHERE EMPCD = :EMPCD AND WORK_DATE = :WORK_DATE AND ROWNUM = 1",
            r => new {
                CONFIRM_STATUS      = r["CONFIRM_STATUS"]?.ToString(),
                SUPP_REQUESTED_DATE = r["SUPP_REQUESTED_DATE"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["SUPP_REQUESTED_DATE"])
            },
            new OracleParameter("EMPCD", model.EMPCD),
            new OracleParameter("WORK_DATE", workDate))).FirstOrDefault();

        bool isSupplementPending = suppRow?.CONFIRM_STATUS == "SUPP_PEND"
            && suppRow.SUPP_REQUESTED_DATE.HasValue
            && DateTime.Now <= suppRow.SUPP_REQUESTED_DATE.Value.AddDays(3);

        if (isSupplementPending && model.CONFIRM_STATUS != "CONFIRMED")
            return Ok(new { success = false, message = "Yêu cầu xác nhận bổ sung chỉ có thể Đồng ý, không thể Từ chối" });

        // Mốc khoá xác nhận/đổi ý (kiểm tra lại ở server, phòng client gửi request trễ):
        //  - Tăng ca SAU ca : khoá khi tới giờ OT bắt đầu (như cũ).
        //  - Tăng ca TRƯỚC ca: khoá khi HẾT GIỜ LÀM của ca hôm đó (giờ tan ca) — vì OT trước ca
        //    diễn ra sáng sớm (vd 5h30), NV hay bấm không kịp; cho phép xác nhận trong suốt ca.
        // otWindow cũng được dùng để set OT_TYPE/OT_START/OT_END khi lưu HR_OT_REQUEST bên dưới.
        var otWindow = await GetOtWindowAsync(model.EMPCD, workDate);
        DateTime? lockAt = otWindow.Type == "BEFORE" ? otWindow.ShiftEnd : otWindow.Start;
        if (!isSupplementPending && lockAt.HasValue && DateTime.Now >= lockAt.Value)
            return Ok(new { success = false, message = otWindow.Type == "BEFORE"
                ? "Đã hết giờ làm việc, không thể xác nhận hoặc đổi ý tăng ca nữa"
                : "Đã tới giờ tăng ca, không thể xác nhận hoặc đổi ý nữa" });

        // Không tính được mốc khoá (ca lỗi / đã bị xoá khỏi ERP) + ngày đã qua → chặn cho chắc,
        // đối xứng với IS_EDITABLE ở GetOTToday. Ca đêm vẫn qua được vì lockAt có giá trị.
        if (!isSupplementPending && !lockAt.HasValue && workDate.Date < DateTime.Today)
            return Ok(new { success = false, message = "Không thể xác nhận tăng ca cho ngày này" });

        var lockKey = $"{model.EMPCD}|{workDate:yyyyMMdd}";
        var sem = _confirmLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
        await sem.WaitAsync();
        try
        {
            string sqlCheckERP = @"
                SELECT COUNT(*) CNT FROM (SELECT EMPCD FROM HRMS.EBM300      WHERE DAT = :WORK_DATE  AND EMPCD = :EMPCD  AND OVER_TIME IS NOT NULL AND OVER_TIME > 0
                                          UNION ALL
                                          SELECT EMPCD FROM HRMS.EBM300_WAIT WHERE DAT = :WORK_DATE2 AND EMPCD = :EMPCD1 AND OVER_TIME IS NOT NULL AND OVER_TIME > 0)";

            var hasOT = await _oracleService.ExecuteQueryAsync(sqlCheckERP, r => Convert.ToInt32(r["CNT"]),
                new OracleParameter("WORK_DATE", workDate),
                new OracleParameter("WORK_DATE2", workDate),
                new OracleParameter("EMPCD", model.EMPCD),
                new OracleParameter("EMPCD1", model.EMPCD));

            if (hasOT.Count == 0 || hasOT[0] == 0)
                return Ok(new { success = false, message = "Không có kế hoạch tăng ca trong ngày này" });

            // Bước 1: Kiểm tra xem HR_OT_REQUEST đã có dòng cho EMPCD + WORK_DATE chưa
            string sqlGetExisting = "SELECT REQUEST_ID, CONFIRM_STATUS, OT_HOURS, OT_START, OT_END FROM HRMS.HR_OT_REQUEST WHERE EMPCD = :EMPCD AND WORK_DATE = :WORK_DATE AND ROWNUM = 1";
            var existingRows = await _oracleService.ExecuteQueryAsync(sqlGetExisting, r => new {
                REQUEST_ID     = r["REQUEST_ID"]?.ToString(),
                CONFIRM_STATUS = r["CONFIRM_STATUS"]?.ToString(),
                OT_HOURS       = r["OT_HOURS"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(r["OT_HOURS"]),
                OT_START       = r["OT_START"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["OT_START"]),
                OT_END         = r["OT_END"]   == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["OT_END"])
            },
                new OracleParameter("EMPCD", model.EMPCD),
                new OracleParameter("WORK_DATE", workDate));

            if (existingRows.Count > 0 && existingRows[0] != null)
            {
                // Đã có trong HR_OT_REQUEST → nếu đổi trạng thái / số giờ / khung giờ thì UPDATE tại chỗ
                var existing = existingRows[0];
                // existing.OT_HOURS có thể NULL do bản ghi cũ — khi client gửi số giờ mới thì vẫn
                // coi là đổi (null != value) để UPDATE bù giờ, giúp dữ liệu tự lành dần.
                bool hoursChanged = model.OT_HOURS.HasValue && existing.OT_HOURS != model.OT_HOURS;

                // Kế hoạch OT đổi khung giờ (vd sáng -> chiều) sau khi đã ký → phải UPDATE lại
                // OT_TYPE/OT_START/OT_END, nếu không GetOTToday cứ báo PENDING mãi.
                static string M(DateTime? d) => d?.ToString("yyyyMMddHHmm") ?? "";
                bool windowChanged = existing.OT_START.HasValue && existing.OT_END.HasValue
                    && (M(existing.OT_START) != M(otWindow.Start) || M(existing.OT_END) != M(otWindow.End));

                if (existing.CONFIRM_STATUS != model.CONFIRM_STATUS || hoursChanged || windowChanged)
                {
                    // Đổi ý/đổi giờ/đổi khung: UPDATE tại chỗ thay vì DELETE + INSERT lại — tránh cửa sổ
                    // mất chữ ký nếu app/DB chết giữa 2 bước (không có transaction bao ngoài).
                    return await RetryAsUpdateAsync(model, workDate, otWindow);
                }
                else
                {
                    string msgSame = model.CONFIRM_STATUS == "CONFIRMED" ? "Bạn đã xác nhận tăng ca ngày này rồi" : "Bạn đã từ chối tăng ca ngày này rồi";
                    return Ok(new { success = true, message = msgSame, request_id = existing.REQUEST_ID });
                }
            }

            // Bước 2: HR_OT_REQUEST chưa có → INSERT qua procedure (transaction an toàn)
            string requestId = DateTime.Now.ToString("yyyyMMddHHmmss") + model.EMPCD;

            var pResult  = new OracleParameter("P_RESULT",  OracleDbType.Int32)          { Direction = System.Data.ParameterDirection.Output };
            var pMessage = new OracleParameter("P_MESSAGE", OracleDbType.Varchar2, 500)  { Direction = System.Data.ParameterDirection.Output };

            try
            {
                await _oracleService.ExecuteProcedureAsync("HRMS.SP_OT_CONFIRM_INSERT",
                    new OracleParameter("P_REQUEST_ID",     requestId),
                    new OracleParameter("P_EMPCD",          model.EMPCD),
                    new OracleParameter("P_WORK_DATE",      workDate),
                    new OracleParameter("P_OT_HOURS",       (object?)model.OT_HOURS ?? DBNull.Value),
                    new OracleParameter("P_CONFIRM_STATUS", model.CONFIRM_STATUS),
                    pResult,
                    pMessage);
            }
            catch (OracleException ex) when (ex.Number == 1)
            {
                // ORA-00001: race lost — request khác đã INSERT trước. Re-select rồi UPDATE.
                return await RetryAsUpdateAsync(model, workDate, otWindow);
            }

            if (int.Parse(pResult.Value?.ToString() ?? "0") != 0)
            {
                // SP_OT_CONFIRM_INSERT có thể return code lỗi nếu nó tự catch ORA-00001 bên trong
                if ((pMessage.Value?.ToString() ?? "").Contains("ORA-00001", StringComparison.OrdinalIgnoreCase))
                    return await RetryAsUpdateAsync(model, workDate, otWindow);
                return Ok(new { success = false, message = $"Lỗi hệ thống, vui lòng thử lại. ({pMessage.Value})" });
            }

            // SP báo thành công không đồng nghĩa dòng chắc chắn đã persist — xác minh lại bằng
            // SELECT độc lập trước khi đụng ERP (tránh case ERP đã ký mà MySamho không có data).
            if (!await VerifyRequestPersistedAsync(requestId, model.CONFIRM_STATUS))
            {
                string retryRequestId = requestId + "R";
                var pResult2  = new OracleParameter("P_RESULT",  OracleDbType.Int32)          { Direction = System.Data.ParameterDirection.Output };
                var pMessage2 = new OracleParameter("P_MESSAGE", OracleDbType.Varchar2, 500)  { Direction = System.Data.ParameterDirection.Output };

                try
                {
                    await _oracleService.ExecuteProcedureAsync("HRMS.SP_OT_CONFIRM_INSERT",
                        new OracleParameter("P_REQUEST_ID",     retryRequestId),
                        new OracleParameter("P_EMPCD",          model.EMPCD),
                        new OracleParameter("P_WORK_DATE",      workDate),
                        new OracleParameter("P_OT_HOURS",       (object?)model.OT_HOURS ?? DBNull.Value),
                        new OracleParameter("P_CONFIRM_STATUS", model.CONFIRM_STATUS),
                        pResult2,
                        pMessage2);
                }
                catch (OracleException ex) when (ex.Number == 1)
                {
                    return await RetryAsUpdateAsync(model, workDate, otWindow);
                }

                if (int.Parse(pResult2.Value?.ToString() ?? "0") != 0)
                {
                    // Giống lần insert đầu: SP có thể tự bắt ORA-00001 nội bộ thay vì ném exception
                    if ((pMessage2.Value?.ToString() ?? "").Contains("ORA-00001", StringComparison.OrdinalIgnoreCase))
                        return await RetryAsUpdateAsync(model, workDate, otWindow);
                    return Ok(new { success = false, message = $"Lỗi hệ thống, vui lòng thử lại. ({pMessage2.Value})" });
                }

                if (!await VerifyRequestPersistedAsync(retryRequestId, model.CONFIRM_STATUS))
                    return Ok(new { success = false, message = "Lỗi hệ thống, vui lòng thử lại." });

                requestId = retryRequestId;
            }

            await EnrichOtRequestAsync(requestId, otWindow);
            await UpdateErpSignedAsync(model.EMPCD, workDate, model.CONFIRM_STATUS);

            _otLog.Log(OtLogHelper.LogAction.INS, requestId, model.EMPCD, workDate,
                null, model.CONFIRM_STATUS, null, model.OT_HOURS, model.EMPCD);

            string msg = model.CONFIRM_STATUS == "CONFIRMED" ? "Xác nhận tăng ca thành công" : "Từ chối tăng ca thành công";
            return Ok(new { success = true, message = msg, request_id = requestId });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = $"Lỗi hệ thống, vui lòng thử lại. ({ex.Message})" });
        }
        finally
        {
            sem.Release();
        }
    }

    // Khi INSERT thua race (đã có dòng cho EMPCD+WORK_DATE), re-select và UPDATE
    // theo intent mới của user. Dùng chung cho cả 2 path: OracleException ORA-00001
    // và SP_OT_CONFIRM_INSERT trả về P_MESSAGE chứa ORA-00001.
    private async Task<IActionResult> RetryAsUpdateAsync(OTConfirmRequest model, DateTime workDate, OtWindowInfo otWindow)
    {
        var existingRow = (await _oracleService.ExecuteQueryAsync(
            "SELECT REQUEST_ID, CONFIRM_STATUS, OT_HOURS FROM HRMS.HR_OT_REQUEST WHERE EMPCD = :EMPCD AND WORK_DATE = :WORK_DATE AND ROWNUM = 1",
            r => new {
                REQUEST_ID     = r["REQUEST_ID"]?.ToString(),
                CONFIRM_STATUS = r["CONFIRM_STATUS"]?.ToString(),
                OT_HOURS       = r["OT_HOURS"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(r["OT_HOURS"])
            },
            new OracleParameter("EMPCD", model.EMPCD),
            new OracleParameter("WORK_DATE", workDate))).FirstOrDefault();

        var existing = existingRow?.REQUEST_ID;
        if (string.IsNullOrEmpty(existing))
            return Ok(new { success = false, message = "Lỗi hệ thống, vui lòng thử lại." });

        // UPDATE theo EMPCD + WORK_DATE (không theo REQUEST_ID đơn lẻ): nếu còn dòng trùng
        // legacy cho cùng NV+ngày thì tất cả cùng về trạng thái mới, không sót dòng giữ
        // chữ ký cũ cho các query join theo EMPCD đọc trúng.
        string sqlUpdateStatus =
            "UPDATE HRMS.HR_OT_REQUEST SET CONFIRM_STATUS = :CONFIRM_STATUS, OT_HOURS = :OT_HOURS, CONFIRM_DATE = SYSDATE WHERE EMPCD = :EMPCD AND WORK_DATE = :WORK_DATE";

        await _oracleService.ExecuteNonQueryAsync(sqlUpdateStatus,
            new OracleParameter("CONFIRM_STATUS", model.CONFIRM_STATUS),
            new OracleParameter("OT_HOURS", (object?)model.OT_HOURS ?? DBNull.Value),
            new OracleParameter("EMPCD", model.EMPCD),
            new OracleParameter("WORK_DATE", workDate));

        // Xác minh UPDATE có thực sự áp dụng — thử lại 1 lần nếu chưa khớp, tránh case
        // ERP đã ký mà MySamho lại giữ trạng thái cũ.
        if (!await VerifyRequestPersistedAsync(existing, model.CONFIRM_STATUS!))
        {
            await _oracleService.ExecuteNonQueryAsync(sqlUpdateStatus,
                new OracleParameter("CONFIRM_STATUS", model.CONFIRM_STATUS),
                new OracleParameter("OT_HOURS", (object?)model.OT_HOURS ?? DBNull.Value),
                new OracleParameter("EMPCD", model.EMPCD),
                new OracleParameter("WORK_DATE", workDate));

            if (!await VerifyRequestPersistedAsync(existing, model.CONFIRM_STATUS!))
                return Ok(new { success = false, message = "Lỗi hệ thống, vui lòng thử lại." });
        }

        await _oracleService.ExecuteNonQueryAsync(
            @"UPDATE HRMS.HR_REQUEST SET STATUS = :STATUS, UPDATED_BY = :EMPCD, UPDATED_DATE = SYSDATE
              WHERE REQUEST_ID IN (SELECT REQUEST_ID FROM HRMS.HR_OT_REQUEST WHERE EMPCD = :EMPCD AND WORK_DATE = :WORK_DATE)",
            new OracleParameter("STATUS", model.CONFIRM_STATUS),
            new OracleParameter("EMPCD", model.EMPCD),
            new OracleParameter("WORK_DATE", workDate));

        // Enrich OT_TYPE/OT_START/OT_END cho mọi dòng của NV+ngày (cùng lý do trên)
        await _oracleService.ExecuteNonQueryAsync(
            "UPDATE HRMS.HR_OT_REQUEST SET OT_TYPE = :T, OT_START = :S, OT_END = :E WHERE EMPCD = :EMPCD AND WORK_DATE = :WORK_DATE",
            new OracleParameter("T", (object?)otWindow.Type  ?? DBNull.Value),
            new OracleParameter("S", (object?)otWindow.Start ?? DBNull.Value),
            new OracleParameter("E", (object?)otWindow.End   ?? DBNull.Value),
            new OracleParameter("EMPCD", model.EMPCD),
            new OracleParameter("WORK_DATE", workDate));
        await UpdateErpSignedAsync(model.EMPCD, workDate, model.CONFIRM_STATUS!);

        _otLog.Log(OtLogHelper.LogAction.UPD, existing, model.EMPCD, workDate,
            existingRow?.CONFIRM_STATUS, model.CONFIRM_STATUS, existingRow?.OT_HOURS, model.OT_HOURS, model.EMPCD);

        string msg = model.CONFIRM_STATUS == "CONFIRMED" ? "Xác nhận tăng ca thành công" : "Từ chối tăng ca thành công";
        return Ok(new { success = true, message = msg, request_id = existing });
    }

    // SP báo P_RESULT=0 không đảm bảo dòng thật sự nằm trong DB (transaction lệch pha,
    // SP nuốt exception nội bộ...) — verify độc lập trước khi ghi ERP SIGNED_STATUS.
    private async Task<bool> VerifyRequestPersistedAsync(string requestId, string confirmStatus)
    {
        var rows = await _oracleService.ExecuteQueryAsync(
            "SELECT CONFIRM_STATUS FROM HRMS.HR_OT_REQUEST WHERE REQUEST_ID = :R AND ROWNUM = 1",
            r => r["CONFIRM_STATUS"]?.ToString(),
            new OracleParameter("R", requestId));

        return rows.Count > 0 && rows[0] == confirmStatus;
    }

    // Set OT_TYPE/OT_START/OT_END (đang luôn NULL vì SP_OT_CONFIRM_INSERT không nhận các cột này)
    // để có dữ liệu đối chiếu với ERP.
    private async Task EnrichOtRequestAsync(string requestId, OtWindowInfo window)
    {
        await _oracleService.ExecuteNonQueryAsync(
            "UPDATE HRMS.HR_OT_REQUEST SET OT_TYPE = :T, OT_START = :S, OT_END = :E WHERE REQUEST_ID = :R",
            new OracleParameter("T", (object?)window.Type  ?? DBNull.Value),
            new OracleParameter("S", (object?)window.Start ?? DBNull.Value),
            new OracleParameter("E", (object?)window.End   ?? DBNull.Value),
            new OracleParameter("R", requestId));
    }

    private record OtWindowInfo(string? Type, DateTime? Start, DateTime? End, DateTime? ShiftEnd);

    // Derived table HR_OT_REQUEST đã DEDUP theo NV(+giờ) cho 1 ngày. Bảng còn dòng trùng legacy
    // (RetryAsUpdateAsync chỉ UPDATE đồng loạt chứ không xoá) — nếu LEFT JOIN thẳng thì COUNT(*)
    // ở summary bị phồng và list ra dòng kép ở các màn HR/Clerk/Supervisor. Lấy dòng mới nhất.
    // dateParam: tên bind param ngày (vd ":W_DATE3"). partitionCols: "EMPCD" (admin, match EMPCD)
    // hoặc "EMPCD, NVL(OT_HOURS,0)" (match cả số giờ).
    private static string DedupOtRequest(string dateParam, string partitionCols) => $@"(
        SELECT EMPCD, WORK_DATE, OT_HOURS, CONFIRM_STATUS, CONFIRM_DATE, REQUEST_ID,
               OT_TYPE, OT_START, OT_END, SUPP_REQUESTED_DATE, COMP_TIME_REQUIRED FROM (
            SELECT EMPCD, WORK_DATE, OT_HOURS, CONFIRM_STATUS, CONFIRM_DATE, REQUEST_ID,
                   OT_TYPE, OT_START, OT_END, SUPP_REQUESTED_DATE, COMP_TIME_REQUIRED,
                   ROW_NUMBER() OVER (PARTITION BY {partitionCols}
                                      ORDER BY CONFIRM_DATE DESC NULLS LAST, REQUEST_ID DESC) RN
            FROM HRMS.HR_OT_REQUEST WHERE WORK_DATE = {dateParam}
        ) WHERE RN = 1
    )";

    // Như DedupOtRequest nhưng theo KHOẢNG ngày (HR xem nhiều ngày — 10/12/2026): partition thêm WORK_DATE để mỗi
    // NV mỗi ngày giữ 1 dòng; nơi JOIN phải khớp cả R.WORK_DATE = OT.DAT.
    private static string DedupOtRequestRange(string fromParam, string toParam, string partitionCols) => $@"(
        SELECT EMPCD, WORK_DATE, OT_HOURS, CONFIRM_STATUS, CONFIRM_DATE, REQUEST_ID,
               OT_TYPE, OT_START, OT_END, SUPP_REQUESTED_DATE, COMP_TIME_REQUIRED FROM (
            SELECT EMPCD, WORK_DATE, OT_HOURS, CONFIRM_STATUS, CONFIRM_DATE, REQUEST_ID,
                   OT_TYPE, OT_START, OT_END, SUPP_REQUESTED_DATE, COMP_TIME_REQUIRED,
                   ROW_NUMBER() OVER (PARTITION BY WORK_DATE, {partitionCols}
                                      ORDER BY CONFIRM_DATE DESC NULLS LAST, REQUEST_ID DESC) RN
            FROM HRMS.HR_OT_REQUEST WHERE WORK_DATE BETWEEN {fromParam} AND {toParam}
        ) WHERE RN = 1
    )";

    // Tính khung giờ tăng ca từ ERP (EBM300/EBM300_WAIT + EBM100) — cùng công thức với GetOTToday.
    private async Task<OtWindowInfo> GetOtWindowAsync(string empcd, DateTime workDate)
    {
        string sql = @"
            SELECT (CASE WHEN E.OT_BEFORE = 'Y' OR NVL(E.OT_BEFORE_TIME,0) > 0 THEN 'Y' ELSE 'N' END) OT_BEFORE,
                   (CASE WHEN E.OT_AFTER  = 'Y' OR NVL(E.OT_AFTER_TIME,0)  > 0 THEN 'Y' ELSE 'N' END) OT_AFTER,
                   -- Ca đêm (STIME > ETIME): tăng ca SAU giờ rơi vào ngày hôm sau E.DAT — +1 ngày.
                   -- Suy ra cờ hiệu quả từ OT_xxx_TIME khi ERP quên bật cờ OT_xxx='Y' (xem GetOTToday).
                   CASE WHEN E.OT_BEFORE = 'Y' OR NVL(E.OT_BEFORE_TIME,0) > 0 THEN TO_DATE(TO_CHAR(E.DAT,'YYYYMMDD') || S.STIME,'YYYYMMDDHH24MI') - E.OT_BEFORE_TIME / 24
                        WHEN E.OT_AFTER  = 'Y' OR NVL(E.OT_AFTER_TIME,0)  > 0 THEN TO_DATE(TO_CHAR(E.DAT,'YYYYMMDD') || S.ETIME,'YYYYMMDDHH24MI')
                             + CASE WHEN TO_NUMBER(S.STIME) > TO_NUMBER(S.ETIME) THEN 1 ELSE 0 END
                   END START_OT,
                   CASE WHEN E.OT_AFTER  = 'Y' OR NVL(E.OT_AFTER_TIME,0)  > 0 THEN TO_DATE(TO_CHAR(E.DAT,'YYYYMMDD') || S.ETIME,'YYYYMMDDHH24MI')
                             + CASE WHEN TO_NUMBER(S.STIME) > TO_NUMBER(S.ETIME) THEN 1 ELSE 0 END
                             + E.OT_AFTER_TIME / 24
                        WHEN E.OT_BEFORE = 'Y' OR NVL(E.OT_BEFORE_TIME,0) > 0 THEN TO_DATE(TO_CHAR(E.DAT,'YYYYMMDD') || S.STIME,'YYYYMMDDHH24MI')
                   END END_OT,
                   -- Giờ tan ca của ca hôm đó (ca đêm STIME>ETIME thì tan ca ở ngày hôm sau).
                   -- Dùng làm mốc khoá xác nhận cho tăng ca TRƯỚC ca.
                   TO_DATE(TO_CHAR(E.DAT,'YYYYMMDD') || S.ETIME,'YYYYMMDDHH24MI')
                     + CASE WHEN TO_NUMBER(S.STIME) > TO_NUMBER(S.ETIME) THEN 1 ELSE 0 END SHIFT_END
            FROM (SELECT * FROM (
                  SELECT EMPCD, DAT, SHIFTCD,
                         MAX(OT_BEFORE) OT_BEFORE, MAX(OT_BEFORE_TIME) OT_BEFORE_TIME,
                         MAX(OT_AFTER) OT_AFTER, MAX(OT_AFTER_TIME) OT_AFTER_TIME,
                         -- ORA-00935: ORDER BY không được lặp lại MAX(...) khi bị SELECT * FROM(...)
                         -- WHERE ROWNUM=1 bọc ngoài — tách ra alias rồi ORDER BY theo alias (xem GetOTToday).
                         CASE WHEN MAX(OT_BEFORE) = 'Y' OR MAX(OT_AFTER) = 'Y'
                                OR NVL(MAX(OT_BEFORE_TIME),0) > 0 OR NVL(MAX(OT_AFTER_TIME),0) > 0
                              THEN 0 ELSE 1 END PICK_PRI
                  FROM (SELECT EMPCD, DAT, SHIFTCD, OT_BEFORE, OT_BEFORE_TIME, OT_AFTER, OT_AFTER_TIME FROM HRMS.EBM300      WHERE DAT = :WORK_DATE  AND EMPCD = :EMPCD  AND OVER_TIME IS NOT NULL AND OVER_TIME > 0
                        UNION ALL
                        SELECT EMPCD, DAT, SHIFTCD, OT_BEFORE, OT_BEFORE_TIME, OT_AFTER, OT_AFTER_TIME FROM HRMS.EBM300_WAIT WHERE DAT = :WORK_DATE2 AND EMPCD = :EMPCD1 AND OVER_TIME IS NOT NULL AND OVER_TIME > 0)
                  WHERE SHIFTCD IN (SELECT SHIFTCD FROM HRMS.EBM100)
                  GROUP BY EMPCD, DAT, SHIFTCD
                  -- Cùng thứ tự ưu tiên với GetOTToday để khung giờ khoá khớp đúng ca đang hiển thị
                  ORDER BY PICK_PRI, SHIFTCD)
                  WHERE ROWNUM = 1) E
            JOIN HRMS.EBM100 S ON S.SHIFTCD = E.SHIFTCD";

        var rows = await _oracleService.ExecuteQueryAsync(sql, r =>
        {
            string? type = r["OT_BEFORE"]?.ToString() == "Y" ? "BEFORE" : (r["OT_AFTER"]?.ToString() == "Y" ? "AFTER" : null);
            DateTime? start = r["START_OT"] == DBNull.Value ? null : Convert.ToDateTime(r["START_OT"]);
            DateTime? end   = r["END_OT"]   == DBNull.Value ? null : Convert.ToDateTime(r["END_OT"]);
            DateTime? shiftEnd = r["SHIFT_END"] == DBNull.Value ? null : Convert.ToDateTime(r["SHIFT_END"]);
            return new OtWindowInfo(type, start, end, shiftEnd);
        },
            new OracleParameter("WORK_DATE", workDate),
            new OracleParameter("EMPCD", empcd),
            new OracleParameter("WORK_DATE2", workDate),
            new OracleParameter("EMPCD1", empcd));

        return rows.FirstOrDefault() ?? new OtWindowInfo(null, null, null, null);
    }

    private async Task UpdateErpSignedAsync(string empcd, DateTime workDate, string confirmStatus)
    {
        string signed = confirmStatus == "CONFIRMED" ? "Y" : "N";

        await _oracleService.ExecuteNonQueryAsync(
            "UPDATE HRMS.EBM300 SET SIGNED_STATUS = :SIGNED, SIGNED_LOG = SYSDATE WHERE EMPCD = :EMPCD AND DAT = :WORK_DATE",
            new OracleParameter("SIGNED", signed),
            new OracleParameter("EMPCD", empcd),
            new OracleParameter("WORK_DATE", workDate));

        await _oracleService.ExecuteNonQueryAsync(
            "UPDATE HRMS.EBM300_WAIT SET SIGNED_STATUS = :SIGNED, SIGNED_LOG = SYSDATE WHERE EMPCD = :EMPCD AND DAT = :WORK_DATE",
            new OracleParameter("SIGNED", signed),
            new OracleParameter("EMPCD", empcd),
            new OracleParameter("WORK_DATE", workDate));
    }

    [HttpGet("clerk")]
    public async Task<IActionResult> GetOTClerk(string clerk_empcd, string? work_date = null,
        string? status = null, string? search = null,
        string? dept_id = null, string? line_id = null, string? work_id = null,
        int page = 1, int page_size = 100)
    {
        try
        {
            if (string.IsNullOrEmpty(clerk_empcd)) return Ok(new { success = false, message = "Thiếu mã clerk" });

            DateTime workDate = (!string.IsNullOrEmpty(work_date) && DateTime.TryParse(work_date, out var _wd)) ? _wd : DateTime.Today;
            int offset = (page - 1) * page_size;
            int maxRn  = offset + page_size;

            var hasClerkScope = await _oracleService.ExecuteQueryAsync(
                "SELECT COUNT(*) CNT FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :CE AND ROWNUM = 1",
                r => Convert.ToInt32(r["CNT"]),
                new OracleParameter("CE", clerk_empcd));

            if (hasClerkScope.FirstOrDefault() == 0)
                return Ok(new { success = false, message = "Không tìm thấy thông tin clerk" });

            // Filter exact (DEPTCD, LINECD, WORKCD) tuple — tránh false-positive khi code bị reuse
            var clerkFilter = Helpers.OTScopeFilterHelper.ForScopeByTuple(clerk_empcd, prefix: "CK");

            string withSql = @"
                WITH OT_BASE AS (
                    SELECT /*+ MATERIALIZE */ EMPCD, DAT, SHIFTCD,
                           MAX(OVER_TIME)      OT_HOURS,
                           -- ERP đôi khi chỉ set OT_xxx_TIME mà quên bật cờ OT_xxx='Y' — suy ra
                           -- cờ hiệu quả từ số giờ để không mất buổi trước/sau tăng ca (xem GetOTToday).
                           CASE WHEN MAX(OT_BEFORE)='Y' OR NVL(MAX(OT_BEFORE_TIME),0)>0 THEN 'Y' ELSE 'N' END OT_BEFORE,
                           MAX(OT_BEFORE_TIME) OT_BEFORE_TIME,
                           CASE WHEN MAX(OT_AFTER)='Y'  OR NVL(MAX(OT_AFTER_TIME),0)>0  THEN 'Y' ELSE 'N' END OT_AFTER,
                           MAX(OT_AFTER_TIME)  OT_AFTER_TIME,
                           MAX(SIGNED_STATUS)  SIGNED_STATUS
                    FROM (
                        SELECT EMPCD, DAT, SHIFTCD, OVER_TIME, OT_BEFORE, OT_BEFORE_TIME, OT_AFTER, OT_AFTER_TIME, SIGNED_STATUS
                        FROM HRMS.EBM300      WHERE DAT = :WORK_DATE
                        UNION ALL
                        SELECT EMPCD, DAT, SHIFTCD, OVER_TIME, OT_BEFORE, OT_BEFORE_TIME, OT_AFTER, OT_AFTER_TIME, SIGNED_STATUS
                        FROM HRMS.EBM300_WAIT WHERE DAT = :WORK_DATE2
                    )
                    GROUP BY EMPCD, DAT, SHIFTCD
                )";

            // statusExpr: xem giải thích ở GetOTHRDetail — CONFIRMED/REJECTED của app ưu tiên,
            // fallback qua EBM300.SIGNED_STATUS (ERP) khi app chưa có bản ghi (chỉ đọc, không ghi).
            const string statusExpr = "CASE WHEN R.CONFIRM_STATUS IN ('CONFIRMED','REJECTED') THEN R.CONFIRM_STATUS " +
                                       "WHEN OT.SIGNED_STATUS = 'Y' THEN 'CONFIRMED' ELSE 'PENDING' END";

            string fromSql = @"
                FROM OT_BASE OT
                JOIN HRMS.ECM100 EC ON EC.EMPCD  = OT.EMPCD
                JOIN HRMS.EBM100 S  ON S.SHIFTCD = OT.SHIFTCD
                LEFT JOIN HRMS.EAM410        B ON B.DEPTCD = EC.DEPTCD AND B.LINECD = EC.LINECD AND B.WORKCD = EC.WORKCD
                LEFT JOIN " + DedupOtRequest(":WORK_DATE3", "EMPCD, NVL(OT_HOURS,0)") + @" R
                       ON R.EMPCD = OT.EMPCD AND NVL(R.OT_HOURS,0) = NVL(OT.OT_HOURS,0)
                LEFT JOIN HRMS.HR_USERS      UR ON UR.EMPCD = OT.EMPCD
                LEFT JOIN HRMS.HR_ROLES      RR ON RR.ID    = UR.ROLE_ID
                LEFT JOIN (
                    SELECT EMPCD, COUNT(*) CHANGE_COUNT
                    FROM HRMS.HR_OT_LOG
                    WHERE WORK_DATE = :WORK_DATE4 AND ACTION IN ('UPD','PLAN_CHG')
                    GROUP BY EMPCD
                ) LG ON LG.EMPCD = OT.EMPCD";

            string whereSql = @"
                WHERE (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                  AND NVL(OT.OT_HOURS, 0) > 0
                  " + clerkFilter.SqlClause + @"
                  AND (:ST_FLAG IS NULL OR (" + statusExpr + @") = :ST_VAL)
                  AND (:SRCH_FLAG IS NULL OR UPPER(EC.EMPCD) LIKE :SRCH_VAL1)
                  AND (:DPT_FLAG IS NULL OR EC.DEPTCD = :DPT_VAL)
                  AND (:LN_FLAG IS NULL OR EC.LINECD = :LN_VAL)
                  AND (:WK_FLAG IS NULL OR EC.WORKCD = :WK_VAL)";

            var baseParams = new List<OracleParameter>
            {
                new OracleParameter("WORK_DATE",  OracleDbType.Date) { Value = workDate },
                new OracleParameter("WORK_DATE2", OracleDbType.Date) { Value = workDate },
                new OracleParameter("WORK_DATE3", OracleDbType.Date) { Value = workDate },
                new OracleParameter("WORK_DATE4", OracleDbType.Date) { Value = workDate },
                new OracleParameter("ST_FLAG",    OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(status) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("ST_VAL",     OracleDbType.Varchar2) { Value = (object?)status ?? DBNull.Value },
                new OracleParameter("SRCH_FLAG",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(search) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("SRCH_VAL1",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(search) ? null : "%" + search.ToUpper() + "%") ?? DBNull.Value },
                new OracleParameter("DPT_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(dept_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("DPT_VAL",    OracleDbType.Varchar2) { Value = (object?)dept_id ?? DBNull.Value },
                new OracleParameter("LN_FLAG",    OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(line_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("LN_VAL",     OracleDbType.Varchar2) { Value = (object?)line_id ?? DBNull.Value },
                new OracleParameter("WK_FLAG",    OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(work_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("WK_VAL",     OracleDbType.Varchar2) { Value = (object?)work_id ?? DBNull.Value }
            };
            baseParams.AddRange(clerkFilter.Params);

            // 1. Summary COUNT
            string sqlSummary = withSql + @"
                SELECT COUNT(*) TOTAL,
                       SUM(CASE WHEN (" + statusExpr + @") = 'PENDING'   THEN 1 ELSE 0 END) PENDING,
                       SUM(CASE WHEN (" + statusExpr + @") = 'CONFIRMED' THEN 1 ELSE 0 END) CONFIRMED,
                       SUM(CASE WHEN (" + statusExpr + @") = 'REJECTED'  THEN 1 ELSE 0 END) REJECTED
                " + fromSql + whereSql;

            var summaryRows = await _oracleService.ExecuteQueryAsync(sqlSummary, r => new OTClerkSummary
            {
                TOTAL     = r["TOTAL"]     == DBNull.Value ? 0 : Convert.ToInt32(r["TOTAL"]),
                PENDING   = r["PENDING"]   == DBNull.Value ? 0 : Convert.ToInt32(r["PENDING"]),
                CONFIRMED = r["CONFIRMED"] == DBNull.Value ? 0 : Convert.ToInt32(r["CONFIRMED"]),
                REJECTED  = r["REJECTED"]  == DBNull.Value ? 0 : Convert.ToInt32(r["REJECTED"])
            }, baseParams.Select(p => (OracleParameter)p.Clone()).ToArray());

            var summary = summaryRows.FirstOrDefault() ?? new OTClerkSummary();
            summary.IS_DONE = summary.PENDING == 0;

            if (summary.TOTAL == 0)
                return Ok(new { success = true, summary, total = 0, page, page_size, total_pages = 0, data = new List<OTClerkModel>() });

            // 2. Paged data
            string sqlData = withSql + @"
                SELECT /*+ FIRST_ROWS(" + page_size + @") */ * FROM (
                    SELECT T.*, ROW_NUMBER() OVER (ORDER BY T.CONFIRM_STATUS,
                                                             CASE WHEN T.REQUESTER_ROLE = 'Expat' THEN 1 WHEN T.REQUESTER_ROLE = 'Manager' THEN 2 WHEN T.REQUESTER_ROLE = 'DeputyManager' THEN 3 WHEN T.REQUESTER_ROLE = 'Supervisor' THEN 4 WHEN T.REQUESTER_ROLE = 'HR' THEN 5 WHEN T.REQUESTER_ROLE = 'Clerk' THEN 6 WHEN T.REQUESTER_ROLE = 'Employee' THEN 7 ELSE 8 END,
                                                             T.LINE_ID, T.EMPCD) RN
                    FROM (
                        SELECT OT.EMPCD, EC.CNAME EMP_NAME, EC.DEPTCD DEPT_ID, B.DEPTNM DEPT_NAME,
                               EC.LINECD LINE_ID, B.TEAMNM LINE_NAME, EC.WORKCD WORK_ID, B.WORKNM WORK_NAME,
                               OT.OT_HOURS, OT.OT_BEFORE, OT.OT_BEFORE_TIME, OT.OT_AFTER, OT.OT_AFTER_TIME,
                               S.STIME, S.ETIME, (" + statusExpr + @") CONFIRM_STATUS, R.CONFIRM_DATE,
                               RR.ROLE_NAME REQUESTER_ROLE, NVL(LG.CHANGE_COUNT,0) CHANGE_COUNT
                        " + fromSql + whereSql + @"
                    ) T
                ) WHERE RN > :R_MIN AND RN <= :R_MAX";

            var dataParams = baseParams.Select(p => (OracleParameter)p.Clone()).ToList();
            dataParams.Add(new OracleParameter("R_MIN", offset));
            dataParams.Add(new OracleParameter("R_MAX", maxRn));

            var list = await _oracleService.ExecuteQueryAsync(sqlData, r =>
            {
                var model = new OTClerkModel
                {
                    CHANGE_COUNT   = r["CHANGE_COUNT"] == DBNull.Value ? 0 : Convert.ToInt32(r["CHANGE_COUNT"]),
                    EMPCD          = r["EMPCD"]?.ToString() ?? string.Empty,
                    EMP_NAME       = r["EMP_NAME"]?.ToString(),
                    DEPT_ID        = r["DEPT_ID"]?.ToString(),
                    DEPT_NAME      = r["DEPT_NAME"]?.ToString(),
                    LINE_ID        = r["LINE_ID"]?.ToString(),
                    LINE_NAME      = r["LINE_NAME"]?.ToString(),
                    WORK_ID        = r["WORK_ID"]?.ToString(),
                    WORK_NAME      = r["WORK_NAME"]?.ToString(),
                    OT_HOURS       = r["OT_HOURS"]       == DBNull.Value ? null : Convert.ToDecimal(r["OT_HOURS"]),
                    OT_BEFORE      = r["OT_BEFORE"]?.ToString(),
                    OT_BEFORE_TIME = r["OT_BEFORE_TIME"]?.ToString(),
                    OT_AFTER       = r["OT_AFTER"]?.ToString(),
                    OT_AFTER_TIME  = r["OT_AFTER_TIME"]?.ToString(),
                    CONFIRM_STATUS = r["CONFIRM_STATUS"]?.ToString(),
                    CONFIRM_DATE   = r["CONFIRM_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["CONFIRM_DATE"])
                };
                try
                {
                    DateTime baseDate = workDate;
                    string sTime = (r["STIME"]?.ToString() ?? "0000").PadLeft(4, '0');
                    string eTime = (r["ETIME"]?.ToString() ?? "0000").PadLeft(4, '0');
                    // Ca đêm (STIME > ETIME): tăng ca SAU giờ rơi vào ngày hôm sau workDate.
                    bool isNightShift = int.Parse(sTime) > int.Parse(eTime);
                    if (model.OT_AFTER == "Y")
                    {
                        var otAfterDate = isNightShift ? baseDate.AddDays(1) : baseDate;
                        model.START_OT = DateTime.ParseExact(otAfterDate.ToString("yyyyMMdd") + eTime, "yyyyMMddHHmm", null);
                        model.END_OT   = model.START_OT.Value.AddHours((double)(model.OT_HOURS ?? 0));
                    }
                    else if (model.OT_BEFORE == "Y")
                    {
                        model.END_OT   = DateTime.ParseExact(baseDate.ToString("yyyyMMdd") + sTime, "yyyyMMddHHmm", null);
                        model.START_OT = model.END_OT.Value.AddHours(-(double)(model.OT_HOURS ?? 0));
                    }
                }
                catch { }
                return model;
            }, dataParams.ToArray());

            return Ok(new { success = true, summary, total = summary.TOTAL, page, page_size,
                            total_pages = page_size > 0 ? (int)Math.Ceiling((double)summary.TOTAL / page_size) : 0,
                            data = list });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    [HttpGet("hr/summary")]
    public async Task<IActionResult> GetOTHRSummary(string? work_date = null, string? dept_id = null, string? actor_empcd = null)
    {
        try
        {
            // Chặn 2 lớp giống admin bulk: [Authorize(Roles)] ở HR_web + check role thật trong DB
            // ở đây, vì ai gọi thẳng apiHR sẽ bỏ qua được lớp web.
            if (!await IsAdminOrHRAsync(actor_empcd))
                return Ok(new { success = false, message = "Bạn không có quyền xem dữ liệu này" });

            DateTime workDate = (!string.IsNullOrEmpty(work_date) && DateTime.TryParse(work_date, out var _wd)) ? _wd : DateTime.Today;

            // statusExpr: xem giải thích ở GetOTHRDetail — CONFIRMED/REJECTED của app ưu tiên,
            // fallback qua EBM300.SIGNED_STATUS (ERP) khi app chưa có bản ghi (chỉ đọc, không ghi).
            const string statusExpr = "CASE WHEN R.CONFIRM_STATUS IN ('CONFIRMED','REJECTED') THEN R.CONFIRM_STATUS " +
                                       "WHEN OT.SIGNED_STATUS = 'Y' THEN 'CONFIRMED' ELSE 'PENDING' END";

            string sql = @"
                WITH OT AS (
                    -- Group theo EMPCD + SHIFTCD giống hr/detail để 2 màn hình đếm khớp nhau
                    -- (NV có 2 ca/ngày sẽ ra 2 dòng ở detail — summary phải đếm 2 tương ứng)
                    SELECT EMPCD, SHIFTCD, MAX(OVER_TIME) OT_HOURS, MAX(OT_BEFORE) OT_BEFORE, MAX(OT_AFTER) OT_AFTER, MAX(SIGNED_STATUS) SIGNED_STATUS
                    FROM (
                        SELECT EMPCD, SHIFTCD, OVER_TIME, OT_BEFORE, OT_AFTER, SIGNED_STATUS FROM HRMS.EBM300      WHERE DAT = :WORK_DATE
                        UNION ALL
                        SELECT EMPCD, SHIFTCD, OVER_TIME, OT_BEFORE, OT_AFTER, SIGNED_STATUS FROM HRMS.EBM300_WAIT WHERE DAT = :WORK_DATE2
                    )
                    GROUP BY EMPCD, SHIFTCD
                )
                SELECT
                    EC.DEPTCD                                                                 DEPT_ID,
                    MAX(B.DEPTNM)                                                              DEPT_NAME,
                    COUNT(*)                                                                    TOTAL,
                    SUM(CASE WHEN (" + statusExpr + @") = 'CONFIRMED' THEN 1 ELSE 0 END)         CONFIRMED,
                    SUM(CASE WHEN (" + statusExpr + @") = 'REJECTED'  THEN 1 ELSE 0 END)         REJECTED,
                    SUM(CASE WHEN (" + statusExpr + @") = 'PENDING'   THEN 1 ELSE 0 END)         PENDING,
                    CASE WHEN SUM(CASE WHEN (" + statusExpr + @") = 'PENDING' THEN 1 ELSE 0 END) = 0
                         THEN 'DONE' ELSE 'IN_PROGRESS' END                                     STATUS
                FROM OT
                JOIN      HRMS.ECM100        EC ON EC.EMPCD  = OT.EMPCD
                JOIN      HRMS.EBM100         S ON S.SHIFTCD = OT.SHIFTCD
                LEFT JOIN HRMS.EAM410         B ON B.DEPTCD = EC.DEPTCD AND B.LINECD = EC.LINECD AND B.WORKCD = EC.WORKCD
                LEFT JOIN " + DedupOtRequest(":WORK_DATE3", "EMPCD, NVL(OT_HOURS,0)") + @" R
                       ON R.EMPCD = OT.EMPCD AND NVL(R.OT_HOURS,0) = NVL(OT.OT_HOURS,0)
                WHERE (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                  AND NVL(OT.OT_HOURS, 0) > 0
                  AND (:DEPT_ID IS NULL OR EC.DEPTCD = :DEPT_ID2)
                GROUP BY EC.DEPTCD
                ORDER BY STATUS, EC.DEPTCD";

            var result = await _oracleService.ExecuteQueryAsync(sql, r => new OTHRSummaryModel
            {
                DEPT_ID   = r["DEPT_ID"]?.ToString(),
                DEPT_NAME = r["DEPT_NAME"]?.ToString(),
                TOTAL     = Convert.ToInt32(r["TOTAL"]),
                CONFIRMED = Convert.ToInt32(r["CONFIRMED"]),
                REJECTED  = Convert.ToInt32(r["REJECTED"]),
                PENDING   = Convert.ToInt32(r["PENDING"]),
                STATUS    = r["STATUS"]?.ToString()
            },
            new OracleParameter("WORK_DATE",  workDate),
            new OracleParameter("WORK_DATE2", workDate),
            new OracleParameter("WORK_DATE3", workDate),
            new OracleParameter("DEPT_ID",    (object?)dept_id ?? DBNull.Value),
            new OracleParameter("DEPT_ID2",   (object?)dept_id ?? DBNull.Value));

            return Ok(new { success = true, data = result });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    [HttpGet("hr/detail")]
    public async Task<IActionResult> GetOTHRDetail(
        string? work_date  = null,
        string? dept_id    = null,
        string? search     = null,
        string? status     = null,
        string? dept_name  = null,
        string? line_name  = null,
        string? line_id    = null,
        string? work_id    = null,
        int     page       = 1,
        int     page_size  = 100,
        int     admin      = 0,
        string? actor_empcd = null,
        string? from_date  = null,
        string? to_date    = null)
    {
        try
        {
            // Chặn 2 lớp giống admin bulk — dữ liệu OT toàn nhà máy, không cho gọi tự do.
            if (!await IsAdminOrHRAsync(actor_empcd))
                return Ok(new { success = false, message = "Bạn không có quyền xem dữ liệu này" });

            DateTime workDate;
            if (!DateTime.TryParseExact(work_date, "yyyy-MM-dd", null,
                System.Globalization.DateTimeStyles.None, out workDate))
                workDate = DateTime.Today;

            // HR xem NHIỀU NGÀY (10/12/2026): from_date..to_date; không truyền thì = work_date (trang Admin OT vẫn gọi
            // 1 ngày như cũ). Tối đa 31 ngày / lần — EBM300 lớn, khoảng dài làm chậm cả máy chủ.
            var fmt = System.Globalization.CultureInfo.InvariantCulture;
            DateTime fromDate = DateTime.TryParseExact(from_date, "yyyy-MM-dd", fmt, System.Globalization.DateTimeStyles.None, out var fd) ? fd : workDate;
            DateTime toDate   = DateTime.TryParseExact(to_date,   "yyyy-MM-dd", fmt, System.Globalization.DateTimeStyles.None, out var td) ? td : fromDate;
            if (toDate < fromDate) (fromDate, toDate) = (toDate, fromDate);
            if ((toDate - fromDate).TotalDays > 30)
                return Ok(new { success = false, message = "Chỉ xem tối đa 31 ngày mỗi lần — thu hẹp khoảng ngày." });

            int offset = (page - 1) * page_size;
            int maxRn  = offset + page_size;
            string searchPattern = string.IsNullOrEmpty(search) ? "%" : "%" + search.ToUpper() + "%";

            // Optimized WITH clause with MATERIALIZE hint for Oracle 10
            // SIGNED_STATUS: cờ "đã ký" thuộc ERP (EBM300/EBM300_WAIT) — dùng làm tín hiệu
            // dự phòng khi HR_OT_REQUEST (bảng riêng của app) chưa có bản ghi, vì việc ký có
            // thể được ghi nhận ở ERP qua đường khác ngoài app này (xem statusExpr bên dưới).
            string withSql = @"
                WITH OT_BASE AS (
                    SELECT /*+ MATERIALIZE */ EMPCD, DAT, SHIFTCD,
                           MAX(OVER_TIME)      OT_HOURS,
                           -- ERP đôi khi chỉ set OT_xxx_TIME mà quên bật cờ OT_xxx='Y' — suy ra
                           -- cờ hiệu quả từ số giờ để không mất buổi trước/sau tăng ca (xem GetOTToday).
                           CASE WHEN MAX(OT_BEFORE)='Y' OR NVL(MAX(OT_BEFORE_TIME),0)>0 THEN 'Y' ELSE 'N' END OT_BEFORE,
                           MAX(OT_BEFORE_TIME) OT_BEFORE_TIME,
                           CASE WHEN MAX(OT_AFTER)='Y'  OR NVL(MAX(OT_AFTER_TIME),0)>0  THEN 'Y' ELSE 'N' END OT_AFTER,
                           MAX(OT_AFTER_TIME)  OT_AFTER_TIME,
                           MAX(SIGNED_STATUS)  SIGNED_STATUS
                    FROM (
                        SELECT EMPCD, DAT, SHIFTCD, OVER_TIME, OT_BEFORE, OT_BEFORE_TIME, OT_AFTER, OT_AFTER_TIME, SIGNED_STATUS
                        FROM HRMS.EBM300      WHERE DAT BETWEEN :W_FROM1 AND :W_TO1
                        UNION ALL
                        SELECT EMPCD, DAT, SHIFTCD, OVER_TIME, OT_BEFORE, OT_BEFORE_TIME, OT_AFTER, OT_AFTER_TIME, SIGNED_STATUS
                        FROM HRMS.EBM300_WAIT WHERE DAT BETWEEN :W_FROM2 AND :W_TO2
                    )
                    GROUP BY EMPCD, DAT, SHIFTCD
                )";

            // Trạng thái thực tế: ưu tiên quyết định của app (CONFIRMED/REJECTED) nếu đã có;
            // nếu app chưa có gì thì fallback qua cờ SIGNED_STATUS bên ERP (chỉ ĐỌC, không ghi).
            const string statusExpr = "CASE WHEN R.CONFIRM_STATUS IN ('CONFIRMED','REJECTED') THEN R.CONFIRM_STATUS " +
                                       "WHEN OT.SIGNED_STATUS = 'Y' THEN 'CONFIRMED' ELSE 'PENDING' END";

            // Admin mode: bỏ match OT_HOURS trong JOIN → luôn hiện trạng thái thực tế của HR_OT_REQUEST.
            // Dùng derived table đã DEDUP (xem DedupOtRequest) để dòng trùng legacy không nở COUNT/list.
            // Khớp theo NGÀY nữa (R.WORK_DATE = OT.DAT) vì có thể xem nhiều ngày một lúc.
            string joinHRRequest = admin == 1
                ? "LEFT JOIN " + DedupOtRequestRange(":W_FROM3", ":W_TO3", "EMPCD") + " R ON R.EMPCD = OT.EMPCD AND R.WORK_DATE = OT.DAT"
                : "LEFT JOIN " + DedupOtRequestRange(":W_FROM3", ":W_TO3", "EMPCD, NVL(OT_HOURS,0)") + " R ON R.EMPCD = OT.EMPCD AND R.WORK_DATE = OT.DAT AND NVL(R.OT_HOURS,0) = NVL(OT.OT_HOURS,0)";

            string fromSql = @"
                FROM OT_BASE OT
                JOIN      HRMS.ECM100        EC ON EC.EMPCD  = OT.EMPCD
                JOIN      HRMS.EBM100         S ON S.SHIFTCD = OT.SHIFTCD
                LEFT JOIN HRMS.EAM410         B ON B.DEPTCD  = EC.DEPTCD AND B.LINECD = EC.LINECD AND B.WORKCD = EC.WORKCD
                " + joinHRRequest + @"
                LEFT JOIN HRMS.HR_USERS       UR ON UR.EMPCD  = OT.EMPCD
                LEFT JOIN HRMS.HR_ROLES       RR ON RR.ID     = UR.ROLE_ID
                LEFT JOIN (
                    SELECT EMPCD, WORK_DATE, COUNT(*) CHANGE_COUNT
                    FROM HRMS.HR_OT_LOG
                    WHERE WORK_DATE BETWEEN :W_FROM4 AND :W_TO4 AND ACTION IN ('UPD','PLAN_CHG')
                    GROUP BY EMPCD, WORK_DATE
                ) LG ON LG.EMPCD = OT.EMPCD AND LG.WORK_DATE = OT.DAT";

            string whereSql = @"
                WHERE (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                  AND NVL(OT.OT_HOURS, 0) > 0
                  AND (:S_FLAG  IS NULL OR UPPER(OT.EMPCD) LIKE :S_VAL1)
                  AND (:ST_FLAG IS NULL OR (" + statusExpr + @") = :ST_VAL)
                  AND (:DF_FLAG IS NULL OR UPPER(B.DEPTNM) LIKE '%' || UPPER(:DF_VAL) || '%')
                  AND (:LF_FLAG IS NULL OR UPPER(B.TEAMNM) LIKE '%' || UPPER(:LF_VAL) || '%')
                  AND (:DID_FLAG IS NULL OR EC.DEPTCD = :DID_VAL)
                  AND (:LID_FLAG IS NULL OR EC.LINECD = :LID_VAL)
                  AND (:WID_FLAG IS NULL OR EC.WORKCD = :WID_VAL)";

            var baseParams = new List<OracleParameter>
            {
                new OracleParameter("W_FROM1",  OracleDbType.Date) { Value = fromDate },
                new OracleParameter("W_TO1",    OracleDbType.Date) { Value = toDate },
                new OracleParameter("W_FROM2",  OracleDbType.Date) { Value = fromDate },
                new OracleParameter("W_TO2",    OracleDbType.Date) { Value = toDate },
                new OracleParameter("W_FROM3",  OracleDbType.Date) { Value = fromDate },
                new OracleParameter("W_TO3",    OracleDbType.Date) { Value = toDate },
                new OracleParameter("W_FROM4",  OracleDbType.Date) { Value = fromDate },
                new OracleParameter("W_TO4",    OracleDbType.Date) { Value = toDate },
                new OracleParameter("S_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(search) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("S_VAL1",   OracleDbType.Varchar2) { Value = searchPattern },
                new OracleParameter("ST_FLAG",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(status) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("ST_VAL",   OracleDbType.Varchar2) { Value = (object?)status ?? DBNull.Value },
                new OracleParameter("DF_FLAG",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(dept_name) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("DF_VAL",   OracleDbType.Varchar2) { Value = (object?)dept_name ?? DBNull.Value },
                new OracleParameter("LF_FLAG",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(line_name) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("LF_VAL",   OracleDbType.Varchar2) { Value = (object?)line_name ?? DBNull.Value },
                new OracleParameter("DID_FLAG", OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(dept_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("DID_VAL",  OracleDbType.Varchar2) { Value = (object?)dept_id ?? DBNull.Value },
                new OracleParameter("LID_FLAG", OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(line_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("LID_VAL",  OracleDbType.Varchar2) { Value = (object?)line_id ?? DBNull.Value },
                new OracleParameter("WID_FLAG", OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(work_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("WID_VAL",  OracleDbType.Varchar2) { Value = (object?)work_id ?? DBNull.Value }
            };

            // 1. GET GLOBAL SUMMARY (Counts by Status)
            // Note: We use simpler joins for the summary if possible, but here we keep it consistent.
            string sqlSummary = withSql + @"
                SELECT
                    COUNT(*) TOTAL,
                    SUM(CASE WHEN (" + statusExpr + @") = 'PENDING' THEN 1 ELSE 0 END) PENDING,
                    SUM(CASE WHEN (" + statusExpr + @") = 'CONFIRMED' THEN 1 ELSE 0 END) CONFIRMED,
                    SUM(CASE WHEN (" + statusExpr + @") = 'REJECTED' THEN 1 ELSE 0 END) REJECTED
                " + fromSql + whereSql;

            // (10/12/2026) Câu đếm này chỉ còn chạy DỰ PHÒNG khi trang được hỏi không có dòng nào — bình thường số liệu
            // 4 thẻ lấy luôn trong câu lấy trang (COUNT/SUM ... OVER ()) bên dưới: trước đây mỗi lần tải chạy 2 câu trên
            // toàn khoảng ngày (31 ngày ~100k dòng: 19 giây), giờ 1 câu.
            int sTotal = 0, sPending = 0, sConfirmed = 0, sRejected = 0;

            // 2. GET PAGED DATA (+ số liệu thẻ qua hàm cửa sổ)
            string sqlData = withSql + @"
                SELECT /*+ FIRST_ROWS(" + page_size + @") */ * FROM (
                    SELECT T.*, ROW_NUMBER() OVER (ORDER BY DAT DESC, CONFIRM_STATUS,
                                                             CASE WHEN REQUESTER_ROLE = 'Expat' THEN 1 WHEN REQUESTER_ROLE = 'Manager' THEN 2 WHEN REQUESTER_ROLE = 'DeputyManager' THEN 3 WHEN REQUESTER_ROLE = 'Supervisor' THEN 4 WHEN REQUESTER_ROLE = 'HR' THEN 5 WHEN REQUESTER_ROLE = 'Clerk' THEN 6 WHEN REQUESTER_ROLE = 'Employee' THEN 7 ELSE 8 END,
                                                             DEPT_ID, LINE_ID, EMPCD) RN,
                           COUNT(*) OVER () S_TOTAL,
                           SUM(CASE WHEN CONFIRM_STATUS = 'PENDING'   THEN 1 ELSE 0 END) OVER () S_PENDING,
                           SUM(CASE WHEN CONFIRM_STATUS = 'CONFIRMED' THEN 1 ELSE 0 END) OVER () S_CONFIRMED,
                           SUM(CASE WHEN CONFIRM_STATUS = 'REJECTED'  THEN 1 ELSE 0 END) OVER () S_REJECTED
                    FROM (
                        SELECT
                            OT.EMPCD, OT.DAT, OT.SHIFTCD, OT.OT_HOURS, OT.OT_BEFORE, OT.OT_BEFORE_TIME, OT.OT_AFTER, OT.OT_AFTER_TIME,
                            EC.CNAME EMP_NAME, EC.DEPTCD DEPT_ID, EC.LINECD LINE_ID, EC.WORKCD WORK_ID,
                            B.DEPTNM DEPT_NAME, B.TEAMNM LINE_NAME, B.WORKNM WORK_NAME,
                            S.STIME, S.ETIME,
                            (" + statusExpr + @") CONFIRM_STATUS, R.CONFIRM_DATE, R.COMP_TIME_REQUIRED,
                            R.CONFIRM_STATUS RAW_CONFIRM_STATUS, R.SUPP_REQUESTED_DATE,
                            R.OT_HOURS CONFIRMED_OT_HOURS, R.REQUEST_ID,
                            RR.ROLE_NAME REQUESTER_ROLE, NVL(LG.CHANGE_COUNT,0) CHANGE_COUNT
                        " + fromSql + whereSql + @"
                    ) T
                ) WHERE RN > :R_MIN AND RN <= :R_MAX";

            var dataParams = baseParams.Select(p => (OracleParameter)p.Clone()).ToList();
            dataParams.Add(new OracleParameter("R_MIN", offset));
            dataParams.Add(new OracleParameter("R_MAX", maxRn));

            var rows = await _oracleService.ExecuteQueryAsync(sqlData, r =>
            {
                if (sTotal == 0)
                {
                    sTotal     = Convert.ToInt32(r["S_TOTAL"]);
                    sPending   = Convert.ToInt32(r["S_PENDING"]);
                    sConfirmed = Convert.ToInt32(r["S_CONFIRMED"]);
                    sRejected  = Convert.ToInt32(r["S_REJECTED"]);
                }
                var model = new OTHRDetailModel
                {
                    CHANGE_COUNT   = r["CHANGE_COUNT"] == DBNull.Value ? 0 : Convert.ToInt32(r["CHANGE_COUNT"]),
                    WORK_DATE      = r["DAT"] == DBNull.Value ? null : Convert.ToDateTime(r["DAT"]),
                    EMPCD          = r["EMPCD"]?.ToString() ?? string.Empty,
                    EMP_NAME       = r["EMP_NAME"]?.ToString(),
                    DEPT_ID        = r["DEPT_ID"]?.ToString(),
                    DEPT_NAME      = r["DEPT_NAME"]?.ToString(),
                    LINE_ID        = r["LINE_ID"]?.ToString(),
                    LINE_NAME      = r["LINE_NAME"]?.ToString(),
                    WORK_ID        = r["WORK_ID"]?.ToString(),
                    WORK_NAME      = r["WORK_NAME"]?.ToString(),
                    OT_HOURS       = r["OT_HOURS"] == DBNull.Value ? null : Convert.ToDecimal(r["OT_HOURS"]),
                    OT_BEFORE      = r["OT_BEFORE"]?.ToString(),
                    OT_BEFORE_TIME = r["OT_BEFORE_TIME"]?.ToString(),
                    OT_AFTER       = r["OT_AFTER"]?.ToString(),
                    OT_AFTER_TIME  = r["OT_AFTER_TIME"]?.ToString(),
                    CONFIRM_STATUS = r["CONFIRM_STATUS"]?.ToString(),
                    CONFIRM_DATE   = r["CONFIRM_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["CONFIRM_DATE"]),
                    TOTAL_COUNT    = sTotal,
                    COMP_TIME_REQUIRED = r["COMP_TIME_REQUIRED"] != DBNull.Value && Convert.ToInt32(r["COMP_TIME_REQUIRED"]) == 1
                };

                // Xác nhận bổ sung — statusExpr đã gộp SUPP_PEND vào 'PENDING' ở CONFIRM_STATUS,
                // dùng RAW_CONFIRM_STATUS (chưa qua gộp) để nhận diện đúng case này (cùng logic GetOTToday).
                DateTime? suppRequestedDate = r["SUPP_REQUESTED_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["SUPP_REQUESTED_DATE"]);
                string? rawConfirmStatus = r["RAW_CONFIRM_STATUS"] == DBNull.Value ? null : r["RAW_CONFIRM_STATUS"]?.ToString();
                DateTime? suppDeadline = suppRequestedDate?.AddDays(3);
                model.SUPP_DEADLINE = suppDeadline;
                model.IS_SUPPLEMENT = rawConfirmStatus == "SUPP_PEND" && suppDeadline.HasValue && DateTime.Now <= suppDeadline.Value;

                // Ghi vào "Lịch sử đổi ý" ngay khi HR mở trang này mà phát hiện ERP đổi số giờ OT sau
                // khi NV đã ký (yêu cầu HR 2026-09-30) — chỉ có ý nghĩa khi đã CONFIRMED thật (không
                // tính REJECTED/SUPP_PEND); ở chế độ admin=0 JOIN đã tự loại case lệch giờ nên không
                // trùng lặp với GetOTToday khi cùng lúc cả HR và NV đều đang xem trang.
                var confirmedHoursForLog = r["CONFIRMED_OT_HOURS"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(r["CONFIRMED_OT_HOURS"]);
                if (rawConfirmStatus == "CONFIRMED" && confirmedHoursForLog.HasValue && model.OT_HOURS.HasValue
                    && confirmedHoursForLog.Value != model.OT_HOURS.Value)
                {
                    var reqIdForLog = r["REQUEST_ID"]?.ToString();
                    if (!string.IsNullOrEmpty(reqIdForLog))
                        _otLog.LogPlanChanged(reqIdForLog, model.EMPCD, model.WORK_DATE ?? workDate, confirmedHoursForLog, model.OT_HOURS);
                }

                try
                {
                    DateTime baseDate = Convert.ToDateTime(r["DAT"]);
                    string sTime = (r["STIME"]?.ToString() ?? "0000").PadLeft(4, '0');
                    string eTime = (r["ETIME"]?.ToString() ?? "0000").PadLeft(4, '0');
                    // Ca đêm (STIME > ETIME): tăng ca SAU giờ rơi vào ngày hôm sau baseDate.
                    bool isNightShift = int.Parse(sTime) > int.Parse(eTime);

                    if (model.OT_AFTER == "Y")
                    {
                        var otAfterDate = isNightShift ? baseDate.AddDays(1) : baseDate;
                        model.START_OT = DateTime.ParseExact(otAfterDate.ToString("yyyyMMdd") + eTime, "yyyyMMddHHmm", null);
                        model.END_OT   = model.START_OT.Value.AddHours((double)(model.OT_HOURS ?? 0));
                    }
                    else if (model.OT_BEFORE == "Y")
                    {
                        model.END_OT   = DateTime.ParseExact(baseDate.ToString("yyyyMMdd") + sTime, "yyyyMMddHHmm", null);
                        model.START_OT = model.END_OT.Value.AddHours(-(double)(model.OT_HOURS ?? 0));
                    }
                }
                catch { }

                return model;
            }, dataParams.ToArray());

            // Trang được hỏi không có dòng (VD đang ở trang 5 mà lọc lại còn ít dòng, hoặc không có dữ liệu) -> chạy câu đếm cũ
            if (rows.Count == 0)
            {
                var summaryRows = (await _oracleService.ExecuteQueryAsync(sqlSummary, r => new
                {
                    TOTAL     = r["TOTAL"]     == DBNull.Value ? 0 : Convert.ToInt32(r["TOTAL"]),
                    PENDING   = r["PENDING"]   == DBNull.Value ? 0 : Convert.ToInt32(r["PENDING"]),
                    CONFIRMED = r["CONFIRMED"] == DBNull.Value ? 0 : Convert.ToInt32(r["CONFIRMED"]),
                    REJECTED  = r["REJECTED"]  == DBNull.Value ? 0 : Convert.ToInt32(r["REJECTED"])
                }, baseParams.Select(p => (OracleParameter)p.Clone()).ToArray())).FirstOrDefault();
                if (summaryRows != null)
                    (sTotal, sPending, sConfirmed, sRejected) = (summaryRows.TOTAL, summaryRows.PENDING, summaryRows.CONFIRMED, summaryRows.REJECTED);
            }
            var summary = new { TOTAL = sTotal, PENDING = sPending, CONFIRMED = sConfirmed, REJECTED = sRejected };

            return Ok(new
            {
                success     = true,
                summary,
                total       = summary.TOTAL,
                page,
                page_size,
                total_pages = page_size > 0 ? (int)Math.Ceiling((double)summary.TOTAL / page_size) : 0,
                data        = rows
            });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = "API Error: " + ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // GET /apiHR/OT/supervisor?emp_cd=&work_date=&status=&page=&page_size=
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("supervisor")]
    public async Task<IActionResult> GetOTSupervisor(
        string  supervisor_empcd,
        string  filter_type,
        string? work_date = null,
        string? status    = null,
        string? search    = null,
        string? dept_id   = null,
        string? line_id   = null,
        string? work_id   = null,
        int     page      = 1,
        int     page_size = 100)
    {
        try
        {
            if (!Helpers.OTScopeFilterHelper.IsAuthorized(supervisor_empcd))
                return Ok(Helpers.OTScopeFilterHelper.NotAuthorizedResponse(page, page_size));

            DateTime workDate;
            if (!DateTime.TryParseExact(work_date, "yyyy-MM-dd", null,
                System.Globalization.DateTimeStyles.None, out workDate))
                workDate = DateTime.Today;

            var hasSvScope = await _oracleService.ExecuteQueryAsync(
                "SELECT COUNT(*) CNT FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :SE AND ROWNUM = 1",
                r => Convert.ToInt32(r["CNT"]),
                new OracleParameter("SE", supervisor_empcd));

            if (hasSvScope.FirstOrDefault() == 0)
                return Ok(Helpers.OTScopeFilterHelper.NotAuthorizedResponse(page, page_size));

            // Filter exact (DEPTCD, LINECD, WORKCD) tuple — tránh false-positive khi code bị reuse
            var scopeFilter = Helpers.OTScopeFilterHelper.ForScopeByTuple(supervisor_empcd, prefix: "SV");

            int offset = (page - 1) * page_size;
            int maxRn  = offset + page_size;
            string searchPattern = string.IsNullOrEmpty(search) ? "%" : "%" + search.ToUpper() + "%";

            string withSql = @"
                WITH OT_BASE AS (
                    SELECT /*+ MATERIALIZE */ EMPCD, DAT, SHIFTCD,
                           MAX(OVER_TIME)      OT_HOURS,
                           -- ERP đôi khi chỉ set OT_xxx_TIME mà quên bật cờ OT_xxx='Y' — suy ra
                           -- cờ hiệu quả từ số giờ để không mất buổi trước/sau tăng ca (xem GetOTToday).
                           CASE WHEN MAX(OT_BEFORE)='Y' OR NVL(MAX(OT_BEFORE_TIME),0)>0 THEN 'Y' ELSE 'N' END OT_BEFORE,
                           MAX(OT_BEFORE_TIME) OT_BEFORE_TIME,
                           CASE WHEN MAX(OT_AFTER)='Y'  OR NVL(MAX(OT_AFTER_TIME),0)>0  THEN 'Y' ELSE 'N' END OT_AFTER,
                           MAX(OT_AFTER_TIME)  OT_AFTER_TIME,
                           MAX(SIGNED_STATUS)  SIGNED_STATUS
                    FROM (
                        SELECT EMPCD, DAT, SHIFTCD, OVER_TIME, OT_BEFORE, OT_BEFORE_TIME, OT_AFTER, OT_AFTER_TIME, SIGNED_STATUS
                        FROM HRMS.EBM300      WHERE DAT = :W_DATE1
                        UNION ALL
                        SELECT EMPCD, DAT, SHIFTCD, OVER_TIME, OT_BEFORE, OT_BEFORE_TIME, OT_AFTER, OT_AFTER_TIME, SIGNED_STATUS
                        FROM HRMS.EBM300_WAIT WHERE DAT = :W_DATE2
                    )
                    GROUP BY EMPCD, DAT, SHIFTCD
                )";

            // statusExpr: xem giải thích ở GetOTHRDetail — CONFIRMED/REJECTED của app ưu tiên,
            // fallback qua EBM300.SIGNED_STATUS (ERP) khi app chưa có bản ghi (chỉ đọc, không ghi).
            const string statusExpr = "CASE WHEN R.CONFIRM_STATUS IN ('CONFIRMED','REJECTED') THEN R.CONFIRM_STATUS " +
                                       "WHEN OT.SIGNED_STATUS = 'Y' THEN 'CONFIRMED' ELSE 'PENDING' END";

            string fromSql = @"
                FROM OT_BASE OT
                JOIN      HRMS.ECM100       EC ON EC.EMPCD  = OT.EMPCD
                JOIN      HRMS.EBM100        S ON S.SHIFTCD = OT.SHIFTCD
                LEFT JOIN HRMS.EAM410        B ON B.DEPTCD  = EC.DEPTCD AND B.LINECD = EC.LINECD AND B.WORKCD = EC.WORKCD
                LEFT JOIN " + DedupOtRequest(":W_DATE3", "EMPCD, NVL(OT_HOURS,0)") + @" R
                       ON R.EMPCD = OT.EMPCD AND NVL(R.OT_HOURS,0) = NVL(OT.OT_HOURS,0)
                LEFT JOIN HRMS.HR_USERS      UR ON UR.EMPCD  = OT.EMPCD
                LEFT JOIN HRMS.HR_ROLES      RR ON RR.ID     = UR.ROLE_ID
                LEFT JOIN (
                    SELECT EMPCD, COUNT(*) CHANGE_COUNT
                    FROM HRMS.HR_OT_LOG
                    WHERE WORK_DATE = :W_DATE4 AND ACTION IN ('UPD','PLAN_CHG')
                    GROUP BY EMPCD
                ) LG ON LG.EMPCD = OT.EMPCD";

            string whereSql = @"
                WHERE (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                  AND NVL(OT.OT_HOURS, 0) > 0
                  AND (:S_FLAG   IS NULL OR UPPER(OT.EMPCD) LIKE :S_VAL1)
                  AND (:ST_FLAG  IS NULL OR (" + statusExpr + @") = :ST_VAL)
                  AND (:DID_FLAG IS NULL OR EC.DEPTCD = :DID_VAL)
                  AND (:LID_FLAG IS NULL OR EC.LINECD = :LID_VAL)
                  AND (:WID_FLAG IS NULL OR EC.WORKCD = :WID_VAL)
                  " + scopeFilter.SqlClause;

            var baseParams = new List<OracleParameter>
            {
                new OracleParameter("W_DATE1",      OracleDbType.Date)     { Value = workDate },
                new OracleParameter("W_DATE2",      OracleDbType.Date)     { Value = workDate },
                new OracleParameter("W_DATE3",      OracleDbType.Date)     { Value = workDate },
                new OracleParameter("W_DATE4",      OracleDbType.Date)     { Value = workDate },
                new OracleParameter("S_FLAG",       OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(search)  ? null : "Y") ?? DBNull.Value },
                new OracleParameter("S_VAL1",       OracleDbType.Varchar2) { Value = searchPattern },
                new OracleParameter("ST_FLAG",      OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(status)  ? null : "Y") ?? DBNull.Value },
                new OracleParameter("ST_VAL",       OracleDbType.Varchar2) { Value = (object?)status  ?? DBNull.Value },
                new OracleParameter("DID_FLAG",     OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(dept_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("DID_VAL",      OracleDbType.Varchar2) { Value = (object?)dept_id ?? DBNull.Value },
                new OracleParameter("LID_FLAG",     OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(line_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("LID_VAL",      OracleDbType.Varchar2) { Value = (object?)line_id ?? DBNull.Value },
                new OracleParameter("WID_FLAG",     OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(work_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("WID_VAL",      OracleDbType.Varchar2) { Value = (object?)work_id ?? DBNull.Value },
            };
            baseParams.AddRange(scopeFilter.Params);

            // 4. Summary
            string sqlSummary = withSql + @"
                SELECT COUNT(*) TOTAL,
                       SUM(CASE WHEN (" + statusExpr + @") = 'PENDING'  THEN 1 ELSE 0 END) PENDING,
                       SUM(CASE WHEN (" + statusExpr + @") = 'CONFIRMED' THEN 1 ELSE 0 END) CONFIRMED,
                       SUM(CASE WHEN (" + statusExpr + @") = 'REJECTED'  THEN 1 ELSE 0 END) REJECTED
                " + fromSql + whereSql;

            var summaryRows = await _oracleService.ExecuteQueryAsync(sqlSummary, r => new
            {
                TOTAL     = r["TOTAL"]     == DBNull.Value ? 0 : Convert.ToInt32(r["TOTAL"]),
                PENDING   = r["PENDING"]   == DBNull.Value ? 0 : Convert.ToInt32(r["PENDING"]),
                CONFIRMED = r["CONFIRMED"] == DBNull.Value ? 0 : Convert.ToInt32(r["CONFIRMED"]),
                REJECTED  = r["REJECTED"]  == DBNull.Value ? 0 : Convert.ToInt32(r["REJECTED"])
            }, baseParams.Select(p => (OracleParameter)p.Clone()).ToArray());

            var summary = summaryRows.FirstOrDefault() ?? new { TOTAL=0, PENDING=0, CONFIRMED=0, REJECTED=0 };

            if (summary.TOTAL == 0)
                return Ok(new { success = true, summary, total = 0, page, page_size, total_pages = 0, data = new List<OTHRDetailModel>() });

            // 5. Paged data
            string sqlData = withSql + @"
                SELECT /*+ FIRST_ROWS(" + page_size + @") */ * FROM (
                    SELECT T.*, ROW_NUMBER() OVER (ORDER BY CONFIRM_STATUS,
                                                             CASE WHEN REQUESTER_ROLE = 'Expat' THEN 1 WHEN REQUESTER_ROLE = 'Manager' THEN 2 WHEN REQUESTER_ROLE = 'DeputyManager' THEN 3 WHEN REQUESTER_ROLE = 'Supervisor' THEN 4 WHEN REQUESTER_ROLE = 'HR' THEN 5 WHEN REQUESTER_ROLE = 'Clerk' THEN 6 WHEN REQUESTER_ROLE = 'Employee' THEN 7 ELSE 8 END,
                                                             DEPT_ID, LINE_ID, EMPCD) RN
                    FROM (
                        SELECT OT.EMPCD, OT.DAT, OT.SHIFTCD, OT.OT_HOURS, OT.OT_BEFORE, OT.OT_BEFORE_TIME, OT.OT_AFTER, OT.OT_AFTER_TIME,
                               EC.CNAME EMP_NAME, EC.DEPTCD DEPT_ID, EC.LINECD LINE_ID, EC.WORKCD WORK_ID,
                               B.DEPTNM DEPT_NAME, B.TEAMNM LINE_NAME, B.WORKNM WORK_NAME,
                               S.STIME, S.ETIME,
                               (" + statusExpr + @") CONFIRM_STATUS, R.CONFIRM_DATE,
                               RR.ROLE_NAME REQUESTER_ROLE, NVL(LG.CHANGE_COUNT,0) CHANGE_COUNT
                        " + fromSql + whereSql + @"
                    ) T
                ) WHERE RN > :R_MIN AND RN <= :R_MAX";

            var dataParams = baseParams.Select(p => (OracleParameter)p.Clone()).ToList();
            dataParams.Add(new OracleParameter("R_MIN", offset));
            dataParams.Add(new OracleParameter("R_MAX", maxRn));

            var rows = await _oracleService.ExecuteQueryAsync(sqlData, r =>
            {
                var model = new OTHRDetailModel
                {
                    EMPCD          = r["EMPCD"]?.ToString() ?? "",
                    EMP_NAME       = r["EMP_NAME"]?.ToString(),
                    DEPT_ID        = r["DEPT_ID"]?.ToString(),
                    DEPT_NAME      = r["DEPT_NAME"]?.ToString(),
                    LINE_ID        = r["LINE_ID"]?.ToString(),
                    LINE_NAME      = r["LINE_NAME"]?.ToString(),
                    WORK_ID        = r["WORK_ID"]?.ToString(),
                    WORK_NAME      = r["WORK_NAME"]?.ToString(),
                    OT_HOURS       = r["OT_HOURS"] == DBNull.Value ? null : Convert.ToDecimal(r["OT_HOURS"]),
                    OT_BEFORE      = r["OT_BEFORE"]?.ToString(),
                    OT_BEFORE_TIME = r["OT_BEFORE_TIME"]?.ToString(),
                    OT_AFTER       = r["OT_AFTER"]?.ToString(),
                    OT_AFTER_TIME  = r["OT_AFTER_TIME"]?.ToString(),
                    CONFIRM_STATUS = r["CONFIRM_STATUS"]?.ToString(),
                    CONFIRM_DATE   = r["CONFIRM_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["CONFIRM_DATE"]),
                    CHANGE_COUNT   = r["CHANGE_COUNT"] == DBNull.Value ? 0 : Convert.ToInt32(r["CHANGE_COUNT"]),
                    TOTAL_COUNT    = summary.TOTAL
                };
                try
                {
                    DateTime baseDate = Convert.ToDateTime(r["DAT"]);
                    string sTime = (r["STIME"]?.ToString() ?? "0000").PadLeft(4, '0');
                    string eTime = (r["ETIME"]?.ToString() ?? "0000").PadLeft(4, '0');
                    // Ca đêm (STIME > ETIME): tăng ca SAU giờ rơi vào ngày hôm sau baseDate.
                    bool isNightShift = int.Parse(sTime) > int.Parse(eTime);
                    if (model.OT_AFTER == "Y")
                    {
                        var otAfterDate = isNightShift ? baseDate.AddDays(1) : baseDate;
                        model.START_OT = DateTime.ParseExact(otAfterDate.ToString("yyyyMMdd") + eTime, "yyyyMMddHHmm", null);
                        model.END_OT   = model.START_OT.Value.AddHours((double)(model.OT_HOURS ?? 0));
                    }
                    else if (model.OT_BEFORE == "Y")
                    {
                        model.END_OT   = DateTime.ParseExact(baseDate.ToString("yyyyMMdd") + sTime, "yyyyMMddHHmm", null);
                        model.START_OT = model.END_OT.Value.AddHours(-(double)(model.OT_HOURS ?? 0));
                    }
                }
                catch { }
                return model;
            }, dataParams.ToArray());

            return Ok(new
            {
                success     = true,
                summary,
                total       = summary.TOTAL,
                page,
                page_size,
                total_pages = page_size > 0 ? (int)Math.Ceiling((double)summary.TOTAL / page_size) : 0,
                data        = rows
            });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = "API Error: " + ex.Message });
        }
    }

    // POST /apiHR/OT/clerk/remind-pending — Thư ký nhắc nhở nhân viên chưa ký OT
    [HttpPost("clerk/remind-pending")]
    public async Task<IActionResult> RemindPendingOTSign([FromBody] dynamic model)
    {
        try
        {
            string clerkEmpCd = (string)model.clerk_empcd;
            string workDateStr = (string)model.work_date;
            string? deptId  = (string?)model.dept_id;
            string? lineId  = (string?)model.line_id;
            string? workId  = (string?)model.work_id;

            if (string.IsNullOrWhiteSpace(clerkEmpCd))
                return Ok(new { success = false, message = "Thiếu mã thư ký" });
            if (string.IsNullOrWhiteSpace(workDateStr) || !DateTime.TryParse(workDateStr, out var workDate))
                return Ok(new { success = false, message = "Ngày không hợp lệ" });

            // "Nhắc NV tự ký" chỉ dành cho OT còn trong hạn xác nhận (chưa tới/qua giờ tăng ca) — nếu
            // cho chọn ngày quá khứ, NV nhận thông báo xong bấm vào ConfirmOT sẽ LUÔN bị chặn bởi mốc
            // khoá giờ (lockAt đã qua từ lâu) vì request này KHÔNG tạo bản ghi SUPP_PEND để bỏ qua mốc
            // khoá đó — tạo ra thông báo "mời xác nhận" nhưng không bao giờ xác nhận được (bug thật
            // 2026-10-06, NV 08012400 nhận nhắc ngày 7/9 lúc đã sang tháng 10, bấm xác nhận bị từ chối
            // mãi). Ngày quá khứ phải dùng đúng tính năng "Yêu cầu xác nhận bổ sung" (tạo SUPP_PEND).
            if (workDate.Date < DateTime.Today)
                return Ok(new { success = false, message = "Ngày đã qua — vui lòng dùng tính năng \"Yêu cầu xác nhận bổ sung\" cho ngày quá khứ thay vì Nhắc ký (nhắc ký thường chỉ dành cho OT còn trong hạn xác nhận)." });

            var clerkFilter = Helpers.OTScopeFilterHelper.ForScopeByTuple(clerkEmpCd, prefix: "CK");

            string withSql = @"
                WITH OT_BASE AS (
                    SELECT EMPCD, DAT, SHIFTCD,
                           MAX(OVER_TIME) OT_HOURS, MAX(OT_BEFORE) OT_BEFORE, MAX(OT_AFTER) OT_AFTER
                    FROM (
                        SELECT EMPCD, DAT, SHIFTCD, OVER_TIME, OT_BEFORE, OT_AFTER FROM HRMS.EBM300      WHERE DAT = :WORK_DATE
                        UNION ALL
                        SELECT EMPCD, DAT, SHIFTCD, OVER_TIME, OT_BEFORE, OT_AFTER FROM HRMS.EBM300_WAIT WHERE DAT = :WORK_DATE2
                    ) GROUP BY EMPCD, DAT, SHIFTCD
                )";

            string sqlPending = withSql + $@"
                SELECT DISTINCT EC.EMPCD
                FROM OT_BASE OT
                JOIN HRMS.ECM100 EC ON EC.EMPCD = OT.EMPCD
                LEFT JOIN {DedupOtRequest(":WORK_DATE3", "EMPCD, NVL(OT_HOURS,0)")} R
                       ON R.EMPCD = OT.EMPCD AND NVL(R.OT_HOURS,0) = NVL(OT.OT_HOURS,0)
                WHERE (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                  AND NVL(OT.OT_HOURS,0) > 0
                  AND NVL(R.CONFIRM_STATUS,'PENDING') = 'PENDING'
                  {clerkFilter.SqlClause}
                  AND (:DPT_FLAG IS NULL OR EC.DEPTCD = :DPT_VAL)
                  AND (:LN_FLAG  IS NULL OR EC.LINECD  = :LN_VAL)
                  AND (:WK_FLAG  IS NULL OR EC.WORKCD  = :WK_VAL)";

            var queryParams = new List<OracleParameter>
            {
                new OracleParameter("WORK_DATE",  OracleDbType.Date) { Value = workDate },
                new OracleParameter("WORK_DATE2", OracleDbType.Date) { Value = workDate },
                new OracleParameter("WORK_DATE3", OracleDbType.Date) { Value = workDate },
                new OracleParameter("DPT_FLAG", OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(deptId) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("DPT_VAL",  OracleDbType.Varchar2) { Value = (object?)deptId ?? DBNull.Value },
                new OracleParameter("LN_FLAG",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(lineId) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("LN_VAL",   OracleDbType.Varchar2) { Value = (object?)lineId ?? DBNull.Value },
                new OracleParameter("WK_FLAG",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(workId) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("WK_VAL",   OracleDbType.Varchar2) { Value = (object?)workId ?? DBNull.Value }
            };
            queryParams.AddRange(clerkFilter.Params);

            var pendingEmpCds = await _oracleService.ExecuteQueryAsync(
                sqlPending, r => r["EMPCD"]?.ToString() ?? "", queryParams.ToArray());

            if (pendingEmpCds.Count == 0)
                return Ok(new { success = true, message = "Không có nhân viên nào đang chờ ký", sent = 0 });

            var skipped = await OtAlreadyRemindedAsync(workDate);
            var toSend  = pendingEmpCds.Where(x => !skipped.Contains(x)).ToList();
            int skipCnt = pendingEmpCds.Count - toSend.Count;

            if (toSend.Count == 0)
                return Ok(new { success = true, sent = 0, skipped = skipCnt,
                    message = $"Tất cả {skipCnt} nhân viên đã được nhắc đủ {OtRemindMaxPerDay} lần cho ngày này" });

            _notiSvc.OTSignReminderToEmployees(toSend, clerkEmpCd, workDate.ToString("dd/MM/yyyy"));

            return Ok(new { success = true, sent = toSend.Count, skipped = skipCnt,
                message = $"Đã gửi nhắc nhở cho {toSend.Count} nhân viên"
                        + (skipCnt > 0 ? $" (bỏ qua {skipCnt} người đã nhắc đủ {OtRemindMaxPerDay} lần)" : "") });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    [HttpPost("hr/notify-pending")]
    public async Task<IActionResult> NotifyPendingOT([FromBody] dynamic model)
    {
        try
        {
            string workDateStr = (string)model.work_date;
            string? deptId    = (string?)model.dept_id;
            string createdBy  = (string)model.created_by;

            // Broadcast toàn nhà máy — chỉ Admin/HR thật (check DB) mới được bấm.
            if (!await IsAdminOrHRAsync(createdBy))
                return Ok(new { success = false, message = "Bạn không có quyền thực hiện thao tác này" });

            if (string.IsNullOrWhiteSpace(workDateStr) || !DateTime.TryParse(workDateStr, out var workDate))
                return Ok(new { success = false, message = "Ngày không hợp lệ" });

            // Cùng lý do với RemindPendingOTSign ở trên — ngày quá khứ phải dùng "Yêu cầu xác nhận
            // bổ sung", không dùng nhắc ký thường (sẽ tạo thông báo không bao giờ xác nhận được).
            if (workDate.Date < DateTime.Today)
                return Ok(new { success = false, message = "Ngày đã qua — vui lòng dùng tính năng \"Yêu cầu xác nhận bổ sung\" cho ngày quá khứ thay vì Nhắc ký (nhắc ký thường chỉ dành cho OT còn trong hạn xác nhận)." });

            string sqlPending = @"
                WITH OT_BASE AS (
                    SELECT EMPCD, DAT, SHIFTCD,
                           MAX(OVER_TIME) OT_HOURS, MAX(OT_BEFORE) OT_BEFORE, MAX(OT_AFTER) OT_AFTER
                    FROM (
                        SELECT EMPCD, DAT, SHIFTCD, OVER_TIME, OT_BEFORE, OT_AFTER FROM HRMS.EBM300      WHERE DAT = :WORK_DATE
                        UNION ALL
                        SELECT EMPCD, DAT, SHIFTCD, OVER_TIME, OT_BEFORE, OT_AFTER FROM HRMS.EBM300_WAIT WHERE DAT = :WORK_DATE2
                    ) GROUP BY EMPCD, DAT, SHIFTCD
                )
                SELECT DISTINCT EC.EMPCD
                FROM OT_BASE OT
                JOIN HRMS.ECM100 EC ON EC.EMPCD = OT.EMPCD
                LEFT JOIN " + DedupOtRequest(":WORK_DATE3", "EMPCD, NVL(OT_HOURS,0)") + @" R
                       ON R.EMPCD = OT.EMPCD AND NVL(R.OT_HOURS,0) = NVL(OT.OT_HOURS,0)
                WHERE (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                  AND NVL(OT.OT_HOURS,0) > 0
                  AND NVL(R.CONFIRM_STATUS,'PENDING') = 'PENDING'
                  AND (:DPT_FLAG IS NULL OR EC.DEPTCD = :DPT_VAL)";

            var pendingEmpCds = await _oracleService.ExecuteQueryAsync(
                sqlPending, r => r["EMPCD"]?.ToString() ?? "",
                new OracleParameter("WORK_DATE",  OracleDbType.Date) { Value = workDate },
                new OracleParameter("WORK_DATE2", OracleDbType.Date) { Value = workDate },
                new OracleParameter("WORK_DATE3", OracleDbType.Date) { Value = workDate },
                new OracleParameter("DPT_FLAG", OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(deptId) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("DPT_VAL",  OracleDbType.Varchar2) { Value = (object?)deptId ?? DBNull.Value });

            if (pendingEmpCds.Count == 0)
                return Ok(new { success = true, message = "Không có nhân viên nào đang chờ ký", sent = 0 });

            var skipped2 = await OtAlreadyRemindedAsync(workDate);
            var toSend2  = pendingEmpCds.Where(x => !skipped2.Contains(x)).ToList();
            int skipCnt2 = pendingEmpCds.Count - toSend2.Count;

            if (toSend2.Count == 0)
                return Ok(new { success = true, sent = 0, skipped = skipCnt2,
                    message = $"Tất cả {skipCnt2} nhân viên đã được nhắc đủ {OtRemindMaxPerDay} lần cho ngày này" });

            _notiSvc.OTSignReminderToEmployees(toSend2, createdBy, workDate.ToString("dd/MM/yyyy"));

            return Ok(new { success = true, sent = toSend2.Count, skipped = skipCnt2,
                message = $"Đã gửi nhắc nhở cho {toSend2.Count} nhân viên"
                        + (skipCnt2 > 0 ? $" (bỏ qua {skipCnt2} người đã nhắc đủ {OtRemindMaxPerDay} lần)" : "") });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ═════════════════════════════════════════════════════════════════════════
    // ADMIN — Bulk OT Management (Sign-For / Update / Delete)
    // ═════════════════════════════════════════════════════════════════════════

    // POST /apiHR/OT/admin/bulk-signfor
    // Ký giùm bulk: dùng CÙNG LOGIC với ConfirmOT (SP_OT_CONFIRM_INSERT), chỉ khác là loop cho nhiều NV.
    // KHÔNG update ERP (nguyên tắc admin: chỉ đọc ERP, không write).
    [HttpPost("admin/bulk-signfor")]
    public async Task<IActionResult> AdminBulkSignFor([FromBody] OTAdminBulkSignForRequest body)
    {
        try
        {
            if (body == null || body.ITEMS == null || body.ITEMS.Count == 0)
                return Ok(new OTAdminBulkResponse { success = false, message = "Danh sách rỗng" });
            if (!await IsAdminOrHRAsync(body.ACTOR_EMPCD))
                return Ok(new OTAdminBulkResponse { success = false, message = "Bạn không có quyền thực hiện thao tác này" });
            if (!DateTime.TryParseExact(body.WORK_DATE, "yyyy-MM-dd", null,
                System.Globalization.DateTimeStyles.None, out var workDate))
                return Ok(new OTAdminBulkResponse { success = false, message = "Ngày làm việc không hợp lệ" });

            var res = new OTAdminBulkResponse { success = true };
            foreach (var it in body.ITEMS)
            {
                if (string.IsNullOrEmpty(it.EMPCD)) continue;
                await SignForOneAsync(it.EMPCD.Trim(), workDate, it.OT_HOURS, body.ACTOR_EMPCD, res);
            }

            res.message = $"Ký giùm: OK {res.processed}, Bỏ qua {res.skipped}, Lỗi {res.failed}";
            return Ok(res);
        }
        catch (Exception ex)
        {
            return Ok(new OTAdminBulkResponse { success = false, message = ex.Message });
        }
    }

    // POST /apiHR/OT/admin/bulk-signfor-multi
    // Ký giùm NHIỀU NV × NHIỀU NGÀY khác nhau (import Excel). Mỗi item có ngày riêng.
    [HttpPost("admin/bulk-signfor-multi")]
    public async Task<IActionResult> AdminBulkSignForMulti([FromBody] OTAdminBulkSignForMultiRequest body)
    {
        try
        {
            if (body?.ITEMS == null || body.ITEMS.Count == 0)
                return Ok(new OTAdminBulkResponse { success = false, message = "Danh sách rỗng" });
            if (!await IsAdminOrHRAsync(body.ACTOR_EMPCD))
                return Ok(new OTAdminBulkResponse { success = false, message = "Bạn không có quyền thực hiện thao tác này" });

            var res = new OTAdminBulkResponse { success = true };
            foreach (var it in body.ITEMS)
            {
                var empcd = it.EMPCD?.Trim() ?? "";
                if (string.IsNullOrEmpty(empcd))
                {
                    res.failed++;
                    res.results.Add(new OTAdminBulkResult { EMPCD = "", WORK_DATE = it.WORK_DATE, OK = false, MESSAGE = "Thiếu mã nhân viên" });
                    continue;
                }
                if (!DateTime.TryParseExact(it.WORK_DATE, "yyyy-MM-dd", null,
                    System.Globalization.DateTimeStyles.None, out var wd))
                {
                    res.failed++;
                    res.results.Add(new OTAdminBulkResult { EMPCD = empcd, WORK_DATE = it.WORK_DATE, OK = false, MESSAGE = "Ngày không hợp lệ" });
                    continue;
                }
                await SignForOneAsync(empcd, wd, it.OT_HOURS, body.ACTOR_EMPCD, res, it.WORK_DATE);
            }

            res.message = $"Ký giùm: OK {res.processed}, Bỏ qua {res.skipped}, Lỗi {res.failed}";
            return Ok(res);
        }
        catch (Exception ex)
        {
            return Ok(new OTAdminBulkResponse { success = false, message = ex.Message });
        }
    }

    // Ký giùm 1 NV cho 1 ngày — dùng chung cho bulk-signfor (1 ngày) và bulk-signfor-multi (nhiều ngày).
    // Quy tắc:
    //  - Ngày đó KHÔNG có OT trong ERP (OVER_TIME <= 0)       → FAILED  "không có kế hoạch tăng ca"
    //  - Đã ký rồi (HR_OT_REQUEST có dòng, HOẶC EBM300*.SIGNED_STATUS='Y') → SKIPPED "đã ký rồi"
    //  - Còn lại → INSERT CONFIRMED qua SP_OT_CONFIRM_INSERT + enrich + log. KHÔNG ghi ERP.
    private async Task SignForOneAsync(string empcd, DateTime workDate, decimal? itemHours,
        string? actorEmpCd, OTAdminBulkResponse res, string? workDateLabel = null)
    {
        try
        {
            // 1. ERP có OT ngày này không?
            var erpHours = (await _oracleService.ExecuteQueryAsync(
                @"SELECT MAX(OVER_TIME) OT_HOURS FROM (
                    SELECT OVER_TIME FROM HRMS.EBM300      WHERE DAT = :WD  AND EMPCD = :E  AND OVER_TIME IS NOT NULL AND OVER_TIME > 0
                    UNION ALL
                    SELECT OVER_TIME FROM HRMS.EBM300_WAIT WHERE DAT = :WD2 AND EMPCD = :E1 AND OVER_TIME IS NOT NULL AND OVER_TIME > 0)",
                r => r["OT_HOURS"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(r["OT_HOURS"]),
                new OracleParameter("WD", workDate),  new OracleParameter("E", empcd),
                new OracleParameter("WD2", workDate), new OracleParameter("E1", empcd))).FirstOrDefault();

            if (!erpHours.HasValue || erpHours.Value <= 0)
            {
                res.failed++;
                res.results.Add(new OTAdminBulkResult { EMPCD = empcd, WORK_DATE = workDateLabel, OK = false, MESSAGE = "Ngày này không có kế hoạch tăng ca" });
                return;
            }

            var finalHours = itemHours ?? erpHours.Value;

            // 2. Đã ký chưa? — bản ghi app HOẶC cờ SIGNED_STATUS bên ERP
            bool already = (await _oracleService.ExecuteQueryAsync(
                @"SELECT 1 X FROM DUAL WHERE
                        EXISTS (SELECT 1 FROM HRMS.HR_OT_REQUEST WHERE EMPCD = :E  AND WORK_DATE = :WD)
                     OR EXISTS (SELECT 1 FROM HRMS.EBM300        WHERE EMPCD = :E1 AND DAT = :WD2 AND SIGNED_STATUS = 'Y')
                     OR EXISTS (SELECT 1 FROM HRMS.EBM300_WAIT   WHERE EMPCD = :E2 AND DAT = :WD3 AND SIGNED_STATUS = 'Y')",
                r => 1,
                new OracleParameter("E", empcd),  new OracleParameter("WD", workDate),
                new OracleParameter("E1", empcd), new OracleParameter("WD2", workDate),
                new OracleParameter("E2", empcd), new OracleParameter("WD3", workDate))).Any();

            if (already)
            {
                res.skipped++;
                res.results.Add(new OTAdminBulkResult { EMPCD = empcd, WORK_DATE = workDateLabel, OK = false, SKIPPED = true, MESSAGE = "Đã ký rồi — bỏ qua" });
                return;
            }

            // 3. INSERT CONFIRMED qua SP (fff để 2 item cùng NV khác ngày không đụng REQUEST_ID)
            string requestId = DateTime.Now.ToString("yyyyMMddHHmmssfff") + empcd;
            var pResult  = new OracleParameter("P_RESULT",  OracleDbType.Int32)         { Direction = System.Data.ParameterDirection.Output };
            var pMessage = new OracleParameter("P_MESSAGE", OracleDbType.Varchar2, 500) { Direction = System.Data.ParameterDirection.Output };

            try
            {
                await _oracleService.ExecuteProcedureAsync("HRMS.SP_OT_CONFIRM_INSERT",
                    new OracleParameter("P_REQUEST_ID",     requestId),
                    new OracleParameter("P_EMPCD",          empcd),
                    new OracleParameter("P_WORK_DATE",      workDate),
                    new OracleParameter("P_OT_HOURS",       finalHours),
                    new OracleParameter("P_CONFIRM_STATUS", "CONFIRMED"),
                    pResult, pMessage);
            }
            catch (OracleException ex) when (ex.Number == 1)
            {
                res.skipped++;
                res.results.Add(new OTAdminBulkResult { EMPCD = empcd, WORK_DATE = workDateLabel, OK = false, SKIPPED = true, MESSAGE = "Đã ký rồi — bỏ qua" });
                return;
            }

            if (int.Parse(pResult.Value?.ToString() ?? "0") != 0)
            {
                if ((pMessage.Value?.ToString() ?? "").Contains("ORA-00001", StringComparison.OrdinalIgnoreCase))
                {
                    res.skipped++;
                    res.results.Add(new OTAdminBulkResult { EMPCD = empcd, WORK_DATE = workDateLabel, OK = false, SKIPPED = true, MESSAGE = "Đã ký rồi — bỏ qua" });
                    return;
                }
                res.failed++;
                res.results.Add(new OTAdminBulkResult { EMPCD = empcd, WORK_DATE = workDateLabel, OK = false, MESSAGE = pMessage.Value?.ToString() ?? "SP báo lỗi" });
                return;
            }

            // KHÔNG đụng ERP. Enrich OT_TYPE/OT_START/OT_END như ConfirmOT.
            await EnrichOtRequestAsync(requestId, await GetOtWindowAsync(empcd, workDate));

            _otLog.Log(OtLogHelper.LogAction.INS, requestId, empcd, workDate,
                null, "CONFIRMED", null, finalHours, actorEmpCd);

            res.processed++;
            res.results.Add(new OTAdminBulkResult { EMPCD = empcd, WORK_DATE = workDateLabel, OK = true, MESSAGE = "Ký thành công" });
        }
        catch (Exception ex)
        {
            res.failed++;
            res.results.Add(new OTAdminBulkResult { EMPCD = empcd, WORK_DATE = workDateLabel, OK = false, MESSAGE = ex.Message });
        }
    }

    // ═════════════════════════════════════════════════════════════════════════
    // ADMIN — Xác nhận bổ sung (HR yêu cầu 2026-09-12)
    // NV có OT ngày quá khứ chưa kịp tự ký (đã hết hạn "chờ ký") → Admin gửi yêu cầu cho chính NV
    // tự xác nhận bổ sung trong hạn 3 ngày, thay vì Admin ký giùm luôn. CONFIRM_STATUS='SUPP_PEND'
    // là trạng thái trung gian; NV bấm "Đồng ý" ở OtConfirmForm sẽ gọi lại đúng ConfirmOT thường.
    // ═════════════════════════════════════════════════════════════════════════

    // POST /apiHR/OT/admin/request-supplement — 1 ngày, nhiều NV (từ Danh sách chờ ký, checkbox)
    [HttpPost("admin/request-supplement")]
    public async Task<IActionResult> AdminRequestSupplement([FromBody] OTAdminBulkSignForRequest body)
    {
        try
        {
            if (body == null || body.ITEMS == null || body.ITEMS.Count == 0)
                return Ok(new OTAdminBulkResponse { success = false, message = "Danh sách rỗng" });
            if (!await IsAdminOrHRAsync(body.ACTOR_EMPCD))
                return Ok(new OTAdminBulkResponse { success = false, message = "Bạn không có quyền thực hiện thao tác này" });
            if (!DateTime.TryParseExact(body.WORK_DATE, "yyyy-MM-dd", null,
                System.Globalization.DateTimeStyles.None, out var workDate))
                return Ok(new OTAdminBulkResponse { success = false, message = "Ngày làm việc không hợp lệ" });

            var res = new OTAdminBulkResponse { success = true };
            foreach (var it in body.ITEMS)
            {
                if (string.IsNullOrEmpty(it.EMPCD)) continue;
                await RequestSuppOneAsync(it.EMPCD.Trim(), workDate, body.ACTOR_EMPCD, res);
            }

            res.message = $"Gửi xác nhận bổ sung: OK {res.processed}, Bỏ qua {res.skipped}, Lỗi {res.failed}";
            return Ok(res);
        }
        catch (Exception ex)
        {
            return Ok(new OTAdminBulkResponse { success = false, message = ex.Message });
        }
    }

    // POST /apiHR/OT/admin/request-supplement-multi — nhiều NV × nhiều ngày (import Excel)
    [HttpPost("admin/request-supplement-multi")]
    public async Task<IActionResult> AdminRequestSupplementMulti([FromBody] OTAdminBulkSignForMultiRequest body)
    {
        try
        {
            if (body?.ITEMS == null || body.ITEMS.Count == 0)
                return Ok(new OTAdminBulkResponse { success = false, message = "Danh sách rỗng" });
            if (!await IsAdminOrHRAsync(body.ACTOR_EMPCD))
                return Ok(new OTAdminBulkResponse { success = false, message = "Bạn không có quyền thực hiện thao tác này" });

            var res = new OTAdminBulkResponse { success = true };
            foreach (var it in body.ITEMS)
            {
                var empcd = it.EMPCD?.Trim() ?? "";
                if (string.IsNullOrEmpty(empcd))
                {
                    res.failed++;
                    res.results.Add(new OTAdminBulkResult { EMPCD = "", WORK_DATE = it.WORK_DATE, OK = false, MESSAGE = "Thiếu mã nhân viên" });
                    continue;
                }
                if (!DateTime.TryParseExact(it.WORK_DATE, "yyyy-MM-dd", null,
                    System.Globalization.DateTimeStyles.None, out var wd))
                {
                    res.failed++;
                    res.results.Add(new OTAdminBulkResult { EMPCD = empcd, WORK_DATE = it.WORK_DATE, OK = false, MESSAGE = "Ngày không hợp lệ" });
                    continue;
                }
                await RequestSuppOneAsync(empcd, wd, body.ACTOR_EMPCD, res, it.WORK_DATE);
            }

            res.message = $"Gửi xác nhận bổ sung: OK {res.processed}, Bỏ qua {res.skipped}, Lỗi {res.failed}";
            return Ok(res);
        }
        catch (Exception ex)
        {
            return Ok(new OTAdminBulkResponse { success = false, message = ex.Message });
        }
    }

    // Gửi yêu cầu xác nhận bổ sung cho 1 NV/1 ngày — mirror SignForOneAsync nhưng KHÔNG set CONFIRMED
    // ngay; chỉ đánh dấu SUPP_PEND + SUPP_REQUESTED_DATE để chính NV tự xác nhận trong hạn 3 ngày.
    // KHÔNG đụng ERP (giữ nguyên tắc admin chỉ đọc ERP, không write).
    private async Task RequestSuppOneAsync(string empcd, DateTime workDate, string? actorEmpCd,
        OTAdminBulkResponse res, string? workDateLabel = null)
    {
        try
        {
            // 1. ERP có OT ngày này không?
            var erpHours = (await _oracleService.ExecuteQueryAsync(
                @"SELECT MAX(OVER_TIME) OT_HOURS FROM (
                    SELECT OVER_TIME FROM HRMS.EBM300      WHERE DAT = :WD  AND EMPCD = :E  AND OVER_TIME IS NOT NULL AND OVER_TIME > 0
                    UNION ALL
                    SELECT OVER_TIME FROM HRMS.EBM300_WAIT WHERE DAT = :WD2 AND EMPCD = :E1 AND OVER_TIME IS NOT NULL AND OVER_TIME > 0)",
                r => r["OT_HOURS"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(r["OT_HOURS"]),
                new OracleParameter("WD", workDate),  new OracleParameter("E", empcd),
                new OracleParameter("WD2", workDate), new OracleParameter("E1", empcd))).FirstOrDefault();

            if (!erpHours.HasValue || erpHours.Value <= 0)
            {
                res.failed++;
                res.results.Add(new OTAdminBulkResult { EMPCD = empcd, WORK_DATE = workDateLabel, OK = false, MESSAGE = "Ngày này không có kế hoạch tăng ca" });
                return;
            }

            // 2. Đã có row app chưa (nếu có, lấy luôn CONFIRM_STATUS + SUPP_REQUESTED_DATE để xét)
            var existing = (await _oracleService.ExecuteQueryAsync(
                @"SELECT REQUEST_ID, CONFIRM_STATUS, SUPP_REQUESTED_DATE FROM HRMS.HR_OT_REQUEST WHERE EMPCD = :E AND WORK_DATE = :WD AND ROWNUM = 1",
                r => new {
                    REQUEST_ID          = r["REQUEST_ID"]?.ToString(),
                    CONFIRM_STATUS      = r["CONFIRM_STATUS"]?.ToString(),
                    SUPP_REQUESTED_DATE = r["SUPP_REQUESTED_DATE"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["SUPP_REQUESTED_DATE"])
                },
                new OracleParameter("E", empcd), new OracleParameter("WD", workDate))).FirstOrDefault();

            // 3. Đã ký thật rồi (CONFIRMED/REJECTED hoặc ERP SIGNED_STATUS='Y')? → khỏi cần bổ sung
            bool erpSigned = (await _oracleService.ExecuteQueryAsync(
                @"SELECT 1 X FROM DUAL WHERE
                        EXISTS (SELECT 1 FROM HRMS.EBM300      WHERE EMPCD = :E1 AND DAT = :WD1 AND SIGNED_STATUS = 'Y')
                     OR EXISTS (SELECT 1 FROM HRMS.EBM300_WAIT WHERE EMPCD = :E2 AND DAT = :WD2 AND SIGNED_STATUS = 'Y')",
                r => 1,
                new OracleParameter("E1", empcd), new OracleParameter("WD1", workDate),
                new OracleParameter("E2", empcd), new OracleParameter("WD2", workDate))).Any();

            if (erpSigned || existing?.CONFIRM_STATUS == "CONFIRMED" || existing?.CONFIRM_STATUS == "REJECTED")
            {
                res.skipped++;
                res.results.Add(new OTAdminBulkResult { EMPCD = empcd, WORK_DATE = workDateLabel, OK = false, SKIPPED = true, MESSAGE = "Đã ký rồi — không cần xác nhận bổ sung" });
                return;
            }

            // 4. Đã gửi yêu cầu bổ sung rồi và còn hạn 3 ngày? → khỏi gửi lại
            bool suppStillOpen = existing?.CONFIRM_STATUS == "SUPP_PEND"
                && existing.SUPP_REQUESTED_DATE.HasValue
                && DateTime.Now <= existing.SUPP_REQUESTED_DATE.Value.AddDays(3);
            if (suppStillOpen)
            {
                res.skipped++;
                res.results.Add(new OTAdminBulkResult { EMPCD = empcd, WORK_DATE = workDateLabel, OK = false, SKIPPED = true, MESSAGE = "Đã gửi yêu cầu bổ sung rồi — còn hạn" });
                return;
            }

            string requestId;
            if (existing == null)
            {
                // Chưa có row nào — INSERT mới qua SP với CONFIRM_STATUS='SUPP_PEND'
                requestId = DateTime.Now.ToString("yyyyMMddHHmmssfff") + empcd;
                var pResult  = new OracleParameter("P_RESULT",  OracleDbType.Int32)         { Direction = System.Data.ParameterDirection.Output };
                var pMessage = new OracleParameter("P_MESSAGE", OracleDbType.Varchar2, 500) { Direction = System.Data.ParameterDirection.Output };
                try
                {
                    await _oracleService.ExecuteProcedureAsync("HRMS.SP_OT_CONFIRM_INSERT",
                        new OracleParameter("P_REQUEST_ID",     requestId),
                        new OracleParameter("P_EMPCD",          empcd),
                        new OracleParameter("P_WORK_DATE",      workDate),
                        new OracleParameter("P_OT_HOURS",       erpHours.Value),
                        new OracleParameter("P_CONFIRM_STATUS", "SUPP_PEND"),
                        pResult, pMessage);
                }
                catch (OracleException ex) when (ex.Number == 1)
                {
                    res.skipped++;
                    res.results.Add(new OTAdminBulkResult { EMPCD = empcd, WORK_DATE = workDateLabel, OK = false, SKIPPED = true, MESSAGE = "Vừa có người xử lý — bỏ qua" });
                    return;
                }
                if (int.Parse(pResult.Value?.ToString() ?? "0") != 0)
                {
                    res.failed++;
                    res.results.Add(new OTAdminBulkResult { EMPCD = empcd, WORK_DATE = workDateLabel, OK = false, MESSAGE = pMessage.Value?.ToString() ?? "SP báo lỗi" });
                    return;
                }
            }
            else
            {
                // Có row cũ (SUPP_PEND đã hết hạn trước đó) — UPDATE lại thay vì insert trùng REQUEST_ID
                requestId = existing.REQUEST_ID ?? "";
                await _oracleService.ExecuteNonQueryAsync(
                    "UPDATE HRMS.HR_OT_REQUEST SET CONFIRM_STATUS = 'SUPP_PEND', OT_HOURS = :H WHERE EMPCD = :E AND WORK_DATE = :WD",
                    new OracleParameter("H", erpHours.Value), new OracleParameter("E", empcd), new OracleParameter("WD", workDate));
            }

            // Set SUPP_REQUESTED_DATE/BY (mốc 3 ngày tính từ đây) + enrich khung giờ như ConfirmOT.
            // Lưu ý: tên bind ":BY" gây ORA-01745 (trùng từ khoá reserved GROUP BY/ORDER BY của
            // Oracle) — phải đặt tên khác (":REQBY").
            await _oracleService.ExecuteNonQueryAsync(
                "UPDATE HRMS.HR_OT_REQUEST SET SUPP_REQUESTED_DATE = SYSDATE, SUPP_REQUESTED_BY = :REQBY WHERE EMPCD = :E AND WORK_DATE = :WD",
                new OracleParameter("REQBY", (object?)actorEmpCd ?? DBNull.Value),
                new OracleParameter("E", empcd), new OracleParameter("WD", workDate));
            await EnrichOtRequestAsync(requestId, await GetOtWindowAsync(empcd, workDate));

            _otLog.Log(OtLogHelper.LogAction.SUPP_REQ, requestId, empcd, workDate,
                existing?.CONFIRM_STATUS, "SUPP_PEND", null, erpHours, actorEmpCd);

            _notiSvc.OTSupplementRequested(empcd, actorEmpCd ?? "ADMIN", workDate);

            res.processed++;
            res.results.Add(new OTAdminBulkResult { EMPCD = empcd, WORK_DATE = workDateLabel, OK = true, MESSAGE = "Đã gửi yêu cầu xác nhận bổ sung" });
        }
        catch (Exception ex)
        {
            res.failed++;
            res.results.Add(new OTAdminBulkResult { EMPCD = empcd, WORK_DATE = workDateLabel, OK = false, MESSAGE = ex.Message });
        }
    }

    // POST /apiHR/OT/admin/bulk-update
    // Cập nhật OT_HOURS + CONFIRM_STATUS (option) cho danh sách EMPCD đã có bản ghi.
    [HttpPost("admin/bulk-update")]
    public async Task<IActionResult> AdminBulkUpdate([FromBody] OTAdminBulkUpdateRequest body)
    {
        try
        {
            if (body == null || body.ITEMS == null || body.ITEMS.Count == 0)
                return Ok(new OTAdminBulkResponse { success = false, message = "Danh sách rỗng" });
            if (!await IsAdminOrHRAsync(body.ACTOR_EMPCD))
                return Ok(new OTAdminBulkResponse { success = false, message = "Bạn không có quyền thực hiện thao tác này" });
            if (!DateTime.TryParseExact(body.WORK_DATE, "yyyy-MM-dd", null,
                System.Globalization.DateTimeStyles.None, out var workDate))
                return Ok(new OTAdminBulkResponse { success = false, message = "Ngày làm việc không hợp lệ" });

            var res = new OTAdminBulkResponse { success = true };
            var actor = string.IsNullOrEmpty(body.ACTOR_EMPCD) ? "ADMIN" : body.ACTOR_EMPCD;

            foreach (var it in body.ITEMS)
            {
                if (string.IsNullOrEmpty(it.EMPCD) || !it.OT_HOURS.HasValue || it.OT_HOURS.Value <= 0)
                {
                    res.failed++;
                    res.results.Add(new OTAdminBulkResult { EMPCD = it.EMPCD, OK = false, MESSAGE = "Dữ liệu không hợp lệ" });
                    continue;
                }

                try
                {
                    // Lookup existing
                    var rows = await _oracleService.ExecuteQueryAsync(
                        @"SELECT REQUEST_ID, OT_START, OT_END, OT_TYPE, CONFIRM_STATUS, OT_HOURS
                          FROM HRMS.HR_OT_REQUEST
                          WHERE EMPCD = :E AND WORK_DATE = :D AND ROWNUM = 1",
                        r => new
                        {
                            REQUEST_ID     = r["REQUEST_ID"]?.ToString(),
                            OT_START       = r["OT_START"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["OT_START"]),
                            OT_END         = r["OT_END"]   == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["OT_END"]),
                            OT_TYPE        = r["OT_TYPE"]?.ToString(),
                            CONFIRM_STATUS = r["CONFIRM_STATUS"]?.ToString(),
                            OT_HOURS       = r["OT_HOURS"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(r["OT_HOURS"])
                        },
                        new OracleParameter("E", it.EMPCD),
                        new OracleParameter("D", workDate));

                    if (rows.Count == 0)
                    {
                        res.skipped++;
                        res.results.Add(new OTAdminBulkResult { EMPCD = it.EMPCD, OK = false, MESSAGE = "Chưa có bản ghi để update" });
                        continue;
                    }

                    var row = rows[0];
                    var reqId = row.REQUEST_ID;
                    var newHours = it.OT_HOURS.Value;
                    var confirmStatus = string.IsNullOrEmpty(it.CONFIRM_STATUS) ? "CONFIRMED" : it.CONFIRM_STATUS;

                    // Tính lại mốc giờ theo loại OT khi đổi số giờ:
                    //  - AFTER (sau ca): OT_START cố định (giờ tan ca) → dời OT_END = OT_START + newHours.
                    //  - BEFORE (trước ca): OT_END cố định (giờ vào ca) → dời OT_START = OT_END - newHours,
                    //    KHÔNG đẩy OT_END muộn hơn (sẽ lấn vào ca chính).
                    //  - Không xác định OT_TYPE: giữ như cũ (mốc còn thiếu → NVL bên dưới bỏ qua).
                    DateTime? newStart = null;
                    DateTime? newEnd   = null;
                    bool isBefore = string.Equals(row.OT_TYPE, "BEFORE", StringComparison.OrdinalIgnoreCase);
                    if (isBefore)
                    {
                        if (row.OT_END.HasValue)
                            newStart = row.OT_END.Value.AddHours(-(double)newHours);
                    }
                    else
                    {
                        if (row.OT_START.HasValue)
                            newEnd = row.OT_START.Value.AddHours((double)newHours);
                    }

                    // COMP_TIME_REQUIRED: null = HR không đổi cờ này, giữ nguyên giá trị đang có
                    // (NVL(:Ct, COMP_TIME_REQUIRED)) — chỉ ghi đè khi HR chủ động tick/bỏ tick.
                    await _oracleService.ExecuteNonQueryAsync(
                        @"UPDATE HRMS.HR_OT_REQUEST
                          SET OT_HOURS = :H, OT_START = NVL(:Sd, OT_START), OT_END = NVL(:Ed, OT_END),
                              CONFIRM_STATUS = :C, CONFIRM_DATE = SYSDATE,
                              COMP_TIME_REQUIRED = NVL(:Ct, COMP_TIME_REQUIRED)
                          WHERE REQUEST_ID = :R",
                        new OracleParameter("H",  newHours),
                        new OracleParameter("Sd", (object?)newStart ?? DBNull.Value),
                        new OracleParameter("Ed", (object?)newEnd ?? DBNull.Value),
                        new OracleParameter("C",  confirmStatus),
                        new OracleParameter("Ct", it.COMP_TIME_REQUIRED.HasValue ? (it.COMP_TIME_REQUIRED.Value ? 1 : 0) : (object)DBNull.Value),
                        new OracleParameter("R",  reqId));

                    await _oracleService.ExecuteNonQueryAsync(
                        @"UPDATE HRMS.HR_REQUEST
                          SET STATUS = :S, UPDATED_BY = :A, UPDATED_DATE = SYSDATE
                          WHERE REQUEST_ID = :R",
                        new OracleParameter("S", confirmStatus),
                        new OracleParameter("A", actor),
                        new OracleParameter("R", reqId));

                    // KHÔNG đụng ERP — nguyên tắc: OT admin chỉ đọc ERP, không write

                    _otLog.Log(OtLogHelper.LogAction.UPD, reqId, it.EMPCD, workDate,
                        row.CONFIRM_STATUS, confirmStatus, row.OT_HOURS, newHours, actor);

                    res.processed++;
                    res.results.Add(new OTAdminBulkResult { EMPCD = it.EMPCD, OK = true, MESSAGE = reqId });
                }
                catch (Exception exi)
                {
                    res.failed++;
                    res.results.Add(new OTAdminBulkResult { EMPCD = it.EMPCD, OK = false, MESSAGE = exi.Message });
                }
            }

            res.message = $"Cập nhật: OK {res.processed}, Skip {res.skipped}, Lỗi {res.failed}";
            return Ok(res);
        }
        catch (Exception ex)
        {
            return Ok(new OTAdminBulkResponse { success = false, message = ex.Message });
        }
    }

    // POST /apiHR/OT/admin/comp-time — HR bật/tắt "yêu cầu xác nhận tăng ca BÙ" cho 1 NV/ngày,
    // hiện nhắc nhở ở OtConfirmForm.cshtml. Tách riêng khỏi AdminBulkUpdate (bắt buộc kèm OT_HOURS
    // hợp lệ) vì đây chỉ là 1 checkbox, không nên bắt HR nhập lại giờ mỗi lần toggle.
    [HttpPost("admin/comp-time")]
    public async Task<IActionResult> AdminSetCompTime([FromBody] OTAdminSetCompTimeRequest body)
    {
        try
        {
            if (body == null || string.IsNullOrEmpty(body.EMPCD))
                return Ok(new { success = false, message = "Thiếu mã nhân viên" });
            if (!await IsAdminOrHRAsync(body.ACTOR_EMPCD))
                return Ok(new { success = false, message = "Bạn không có quyền thực hiện thao tác này" });
            if (!DateTime.TryParseExact(body.WORK_DATE, "yyyy-MM-dd", null,
                System.Globalization.DateTimeStyles.None, out var workDate))
                return Ok(new { success = false, message = "Ngày làm việc không hợp lệ" });

            int rows = await _oracleService.ExecuteNonQueryAsync(
                @"UPDATE HRMS.HR_OT_REQUEST SET COMP_TIME_REQUIRED = :V
                  WHERE EMPCD = :E AND WORK_DATE = :D",
                new OracleParameter("V", body.REQUIRED ? 1 : 0),
                new OracleParameter("E", body.EMPCD),
                new OracleParameter("D", workDate));

            if (rows > 0)
                return Ok(new { success = true });

            // Chưa có bản ghi HR_OT_REQUEST cho NV/ngày này — ngày mới có kế hoạch tăng ca ở ERP,
            // NV chưa tự ký và HR chưa ký giùm. Nếu HR muốn TẮT cờ thì khỏi làm gì (mặc định vốn
            // đã là 0). Nếu HR muốn BẬT thì phải tạo trước 1 dòng PENDING (mirror RequestSuppOneAsync)
            // để có chỗ lưu cờ — không tự ý CONFIRMED/ký giùm thay NV.
            if (!body.REQUIRED)
                return Ok(new { success = true });

            var erpHours = (await _oracleService.ExecuteQueryAsync(
                @"SELECT MAX(OVER_TIME) OT_HOURS FROM (
                    SELECT OVER_TIME FROM HRMS.EBM300      WHERE DAT = :WD  AND EMPCD = :E  AND OVER_TIME IS NOT NULL AND OVER_TIME > 0
                    UNION ALL
                    SELECT OVER_TIME FROM HRMS.EBM300_WAIT WHERE DAT = :WD2 AND EMPCD = :E1 AND OVER_TIME IS NOT NULL AND OVER_TIME > 0)",
                r => r["OT_HOURS"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(r["OT_HOURS"]),
                new OracleParameter("WD", workDate),  new OracleParameter("E", body.EMPCD),
                new OracleParameter("WD2", workDate), new OracleParameter("E1", body.EMPCD))).FirstOrDefault();

            if (!erpHours.HasValue || erpHours.Value <= 0)
                return Ok(new { success = false, message = "Ngày này không có kế hoạch tăng ca ở ERP." });

            string requestId = DateTime.Now.ToString("yyyyMMddHHmmssfff") + body.EMPCD;
            var pResult  = new OracleParameter("P_RESULT",  OracleDbType.Int32)         { Direction = System.Data.ParameterDirection.Output };
            var pMessage = new OracleParameter("P_MESSAGE", OracleDbType.Varchar2, 500) { Direction = System.Data.ParameterDirection.Output };
            try
            {
                await _oracleService.ExecuteProcedureAsync("HRMS.SP_OT_CONFIRM_INSERT",
                    new OracleParameter("P_REQUEST_ID",     requestId),
                    new OracleParameter("P_EMPCD",          body.EMPCD),
                    new OracleParameter("P_WORK_DATE",      workDate),
                    new OracleParameter("P_OT_HOURS",       erpHours.Value),
                    new OracleParameter("P_CONFIRM_STATUS", "PENDING"),
                    pResult, pMessage);
            }
            catch (OracleException ex) when (ex.Number == 1)
            {
                // Vừa có người khác (NV tự ký, HR ký giùm...) tạo row cùng lúc — thử UPDATE lại 1 lần.
                int retryRows = await _oracleService.ExecuteNonQueryAsync(
                    @"UPDATE HRMS.HR_OT_REQUEST SET COMP_TIME_REQUIRED = 1 WHERE EMPCD = :E AND WORK_DATE = :D",
                    new OracleParameter("E", body.EMPCD), new OracleParameter("D", workDate));
                return Ok(retryRows > 0
                    ? new { success = true }
                    : new { success = false, message = "Vừa có người xử lý — vui lòng thử lại." });
            }

            if (int.Parse(pResult.Value?.ToString() ?? "0") != 0)
                return Ok(new { success = false, message = pMessage.Value?.ToString() ?? "SP báo lỗi" });

            await _oracleService.ExecuteNonQueryAsync(
                "UPDATE HRMS.HR_OT_REQUEST SET COMP_TIME_REQUIRED = 1 WHERE REQUEST_ID = :R",
                new OracleParameter("R", requestId));

            return Ok(new { success = true });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // POST /apiHR/OT/admin/bulk-delete
    // Hard delete HR_OT_REQUEST + HR_REQUEST, đồng thời reset EBM300/EBM300_WAIT.SIGNED_STATUS='N'
    // để tránh ERP báo "đã ký" trong khi app không còn bản ghi (mất đồng bộ).
    [HttpPost("admin/bulk-delete")]
    public async Task<IActionResult> AdminBulkDelete([FromBody] OTAdminBulkDeleteRequest body)
    {
        try
        {
            if (body == null || body.EMPCDS == null || body.EMPCDS.Count == 0)
                return Ok(new OTAdminBulkResponse { success = false, message = "Danh sách rỗng" });
            if (!await IsAdminOrHRAsync(body.ACTOR_EMPCD))
                return Ok(new OTAdminBulkResponse { success = false, message = "Bạn không có quyền thực hiện thao tác này" });
            if (!DateTime.TryParseExact(body.WORK_DATE, "yyyy-MM-dd", null,
                System.Globalization.DateTimeStyles.None, out var workDate))
                return Ok(new OTAdminBulkResponse { success = false, message = "Ngày làm việc không hợp lệ" });

            var res = new OTAdminBulkResponse { success = true };

            foreach (var empcd in body.EMPCDS)
            {
                if (string.IsNullOrEmpty(empcd)) continue;

                try
                {
                    var reqIds = await _oracleService.ExecuteQueryAsync(
                        "SELECT REQUEST_ID, CONFIRM_STATUS, OT_HOURS FROM HRMS.HR_OT_REQUEST WHERE EMPCD = :E AND WORK_DATE = :D",
                        r => new {
                            REQUEST_ID     = r["REQUEST_ID"]?.ToString(),
                            CONFIRM_STATUS = r["CONFIRM_STATUS"]?.ToString(),
                            OT_HOURS       = r["OT_HOURS"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(r["OT_HOURS"])
                        },
                        new OracleParameter("E", empcd),
                        new OracleParameter("D", workDate));

                    if (reqIds.Count == 0)
                    {
                        res.skipped++;
                        res.results.Add(new OTAdminBulkResult { EMPCD = empcd, OK = false, MESSAGE = "Không có bản ghi" });
                        continue;
                    }

                    // Xoá + ghi log chung 1 transaction THẬT (không fire-and-forget như OtLogHelper.Log
                    // nữa) — trước đây log chạy nền tách rời, nếu ghi log lỗi (silent, chỉ Console.
                    // WriteLine) thì bản ghi vẫn bị xoá xong mà KHÔNG có dấu vết "ai xoá, lúc nào" trong
                    // HR_OT_LOG (phát hiện thực tế 2026-09-30: NV 16080101 bị mất bản ghi đã ký ngày
                    // 28/9, log hoàn toàn không có entry DEL). Giờ: 1 trong các lệnh lỗi → rollback hết,
                    // không xoá gì cả — đảm bảo KHÔNG BAO GIỜ xoá thành công mà thiếu log nữa.
                    foreach (var row in reqIds)
                    {
                        var rid = row.REQUEST_ID;
                        if (string.IsNullOrEmpty(rid)) continue;

                        await using var tx = await _oracleService.BeginTransactionAsync();
                        try
                        {
                            await _oracleService.ExecuteNonQueryAsync(tx,
                                "DELETE FROM HRMS.HR_ROUTE_APPROVE WHERE REQUEST_ID = :R",
                                new OracleParameter("R", rid));
                            await _oracleService.ExecuteNonQueryAsync(tx,
                                "DELETE FROM HRMS.HR_OT_REQUEST WHERE REQUEST_ID = :R",
                                new OracleParameter("R", rid));
                            await _oracleService.ExecuteNonQueryAsync(tx,
                                "DELETE FROM HRMS.HR_REQUEST WHERE REQUEST_ID = :R",
                                new OracleParameter("R", rid));
                            await _oracleService.ExecuteNonQueryAsync(tx, @"
                                INSERT INTO HRMS.HR_OT_LOG
                                    (REQUEST_ID, EMPCD, WORK_DATE, ACTION,
                                     OLD_STATUS, NEW_STATUS, OLD_HOURS, NEW_HOURS,
                                     ACTOR_EMPCD, INST_DT)
                                VALUES
                                    (:REQUEST_ID, :EMPCD, :WORK_DATE, :ACTION,
                                     :OLD_STATUS, :NEW_STATUS, :OLD_HOURS, :NEW_HOURS,
                                     :ACTOR_EMPCD, SYSDATE)",
                                new OracleParameter("REQUEST_ID", rid),
                                new OracleParameter("EMPCD", empcd),
                                new OracleParameter("WORK_DATE", workDate),
                                new OracleParameter("ACTION", OtLogHelper.LogAction.DEL.ToString()),
                                new OracleParameter("OLD_STATUS", (object?)row.CONFIRM_STATUS ?? DBNull.Value),
                                new OracleParameter("NEW_STATUS", DBNull.Value),
                                new OracleParameter("OLD_HOURS", (object?)row.OT_HOURS ?? DBNull.Value),
                                new OracleParameter("NEW_HOURS", DBNull.Value),
                                new OracleParameter("ACTOR_EMPCD", (object?)body.ACTOR_EMPCD ?? DBNull.Value));

                            await tx.CommitAsync();
                        }
                        catch
                        {
                            await tx.RollbackAsync();
                            throw;
                        }
                    }

                    // Reset lại cờ ký bên ERP để khớp với việc xoá phía MySamho — tránh trường hợp
                    // ERP vẫn báo "đã ký" trong khi app không còn bản ghi (mất đồng bộ, nhân viên
                    // không thấy OT trên lịch dù ERP báo đã ký).
                    await UpdateErpSignedAsync(empcd, workDate, "REJECTED");

                    res.processed++;
                    res.results.Add(new OTAdminBulkResult { EMPCD = empcd, OK = true, MESSAGE = $"Deleted {reqIds.Count}" });
                }
                catch (Exception exi)
                {
                    res.failed++;
                    res.results.Add(new OTAdminBulkResult { EMPCD = empcd, OK = false, MESSAGE = exi.Message });
                }
            }

            res.message = $"Xoá: OK {res.processed}, Skip {res.skipped}, Lỗi {res.failed}";
            return Ok(res);
        }
        catch (Exception ex)
        {
            return Ok(new OTAdminBulkResponse { success = false, message = ex.Message });
        }
    }

    // GET /apiHR/OT/log?empcd=&work_date=&actor_empcd= — lịch sử đổi ý (HR_OT_LOG) cho 1 NV/1 ngày.
    // Dùng cho popup "đổi ý N lần" ở OtListForAdmin/OtListForHR/OtListForClerk.
    [HttpGet("log")]
    public async Task<IActionResult> GetOtLog(string empcd, string work_date, string? actor_empcd = null)
    {
        try
        {
            if (string.IsNullOrEmpty(empcd) ||
                !DateTime.TryParseExact(work_date, "yyyy-MM-dd", null,
                    System.Globalization.DateTimeStyles.None, out var workDate))
                return Ok(new { success = false, message = "Thiếu empcd hoặc work_date không hợp lệ" });

            bool allowed = await IsAdminOrHRAsync(actor_empcd);
            if (!allowed && !string.IsNullOrEmpty(actor_empcd))
            {
                // Clerk chỉ được xem log của NV thuộc đúng scope (DEPTCD,LINECD,WORKCD) của mình —
                // không phải cứ là clerk (bất kỳ scope nào) là xem được log của mọi nhân viên.
                var scopeFilter = Helpers.OTScopeFilterHelper.ForScopeByTuple(actor_empcd, prefix: "LOGSC");
                var clerkRows = await _oracleService.ExecuteQueryAsync(
                    $@"SELECT COUNT(*) CNT FROM HRMS.ECM100 EC
                      WHERE EC.EMPCD = :TARGET
                        {scopeFilter.SqlClause}
                        AND ROWNUM = 1",
                    r => Convert.ToInt32(r["CNT"]),
                    new[] { new OracleParameter("TARGET", empcd) }.Concat(scopeFilter.Params).ToArray());
                allowed = clerkRows.FirstOrDefault() > 0;
            }
            if (!allowed)
                return Ok(new { success = false, message = "Bạn không có quyền xem lịch sử này" });

            var list = await _oracleService.ExecuteQueryAsync(
                @"SELECT L.ACTION, L.OLD_STATUS, L.NEW_STATUS, L.OLD_HOURS, L.NEW_HOURS, L.ACTOR_EMPCD, L.INST_DT,
                         EC.CNAME ACTOR_NAME
                  FROM HRMS.HR_OT_LOG L
                  LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = L.ACTOR_EMPCD
                  WHERE L.EMPCD = :EMPCD AND L.WORK_DATE = :WORK_DATE
                  ORDER BY L.INST_DT, L.ID",
                r => new OtLogEntry
                {
                    ACTION      = r["ACTION"]?.ToString() ?? "",
                    OLD_STATUS  = r["OLD_STATUS"]?.ToString(),
                    NEW_STATUS  = r["NEW_STATUS"]?.ToString(),
                    OLD_HOURS   = r["OLD_HOURS"] == DBNull.Value ? null : Convert.ToDecimal(r["OLD_HOURS"]),
                    NEW_HOURS   = r["NEW_HOURS"] == DBNull.Value ? null : Convert.ToDecimal(r["NEW_HOURS"]),
                    ACTOR_EMPCD = r["ACTOR_EMPCD"]?.ToString(),
                    ACTOR_NAME  = r["ACTOR_NAME"]?.ToString(),
                    INST_DT     = Convert.ToDateTime(r["INST_DT"])
                },
                new OracleParameter("EMPCD", empcd),
                new OracleParameter("WORK_DATE", workDate));

            return Ok(new { success = true, data = list });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // Xác thực ACTOR_EMPCD thực sự có role Admin/HR trong DB — tránh việc chỉ dựa vào
    // [Authorize(Roles=...)] phía HR_web (ai gọi thẳng apiHR/OT/admin/* sẽ bỏ qua được lớp đó).
    private async Task<bool> IsAdminOrHRAsync(string? empCd)
    {
        if (string.IsNullOrEmpty(empCd)) return false;

        var roleRows = await _oracleService.ExecuteQueryAsync(@"
            SELECT RR.ROLE_NAME FROM HRMS.HR_USERS U
            LEFT JOIN HRMS.HR_ROLES RR ON RR.ID = U.ROLE_ID
            WHERE U.EMPCD = :EMPCD AND ROWNUM = 1",
            r => r["ROLE_NAME"]?.ToString(),
            new OracleParameter("EMPCD", empCd));

        var role = roleRows.FirstOrDefault();
        if (await _approvalConfig.IsRequestTypeRoleAllowedAsync("OT", role)) return true;
        // Role dept (vd HR) cũng được tính vào whitelist OT — xem Helpers/DeptRoleHelper.cs.
        var deptRole = await DeptRoleHelper.GetDeptRoleNameAsync(_oracleService, empCd);
        return !string.IsNullOrEmpty(deptRole) && await _approvalConfig.IsRequestTypeRoleAllowedAsync("OT", deptRole);
    }

    // Giới hạn số lần nhắc ký OT cho CÙNG 1 nhân viên + CÙNG 1 ngày tăng ca (yêu cầu 2026-11-14).
    // Số liệu 30 ngày: 81.217 thông báo "Nhắc xác nhận tăng ca", trong đó 8.283 trường hợp bị nhắc
    // từ 2 lần trở lên cho đúng một ngày -> ~15.800 cái là nhắc lại. Nhắc 8 lần mà chưa ký thì lần
    // thứ 9 cũng không giúp gì, chỉ làm NV bỏ qua luôn mọi thông báo khác.
    // Vẫn giữ nút bấm tay của Clerk (HR muốn Clerk chủ động) — chỉ lọc bớt người đã nhắc đủ.
    private const int OtRemindMaxPerDay = 2;

    // Trả về danh sách EMPCD đã được nhắc đủ số lần cho ngày OT này.
    // Nhận diện bằng LINK_ACTION='OT_SIGN' + nội dung có chứa chuỗi ngày (template OT_SIGN_EMPLOYEE
    // ghi "... tăng ca ngày {workDate}"). Không thêm cột mới nên không phải đụng DDL.
    private async Task<HashSet<string>> OtAlreadyRemindedAsync(DateTime workDate)
    {
        var wd = workDate.ToString("dd/MM/yyyy");
        // Chỉ đếm ĐÚNG thông báo của nút nhắc (template OT_SIGN_EMPLOYEE). Nếu đếm theo
        // LINK_ACTION='OT_SIGN' chung thì "Yêu cầu xác nhận bổ sung" (OT_SUPP_REQUEST) của Admin —
        // nội dung cũng có "ngày {workDate}" — sẽ ăn vào hạn mức, Admin gửi 2 lần là Clerk hết lượt nhắc.
        var rows = await _oracleService.ExecuteQueryAsync(@"
            SELECT TARGET_VAL FROM HRMS.HR_NOTIFICATIONS
             WHERE NOTI_TYPE = 'EMPCD' AND LINK_ACTION = 'OT_SIGN'
               AND BODY LIKE '%ngày ' || :WD || '%'
               AND TITLE = (SELECT TITLE_VI FROM HRMS.HR_NOTI_TEMPLATES
                             WHERE TEMPLATE_KEY = 'OT_SIGN_EMPLOYEE' AND ROWNUM = 1)
             GROUP BY TARGET_VAL
            HAVING COUNT(*) >= :MAXN",
            r => r["TARGET_VAL"]?.ToString() ?? "",
            new OracleParameter("WD", wd),
            new OracleParameter("MAXN", OtRemindMaxPerDay));
        return new HashSet<string>(rows, StringComparer.OrdinalIgnoreCase);
    }

}
