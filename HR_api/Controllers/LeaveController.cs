using System.Text;
using Microsoft.AspNetCore.Mvc;
using Oracle.ManagedDataAccess.Client;
using HR_api.Data;
using HR_api.Helpers;
using HR_api.Models.Leave;
using HR_api.Services;

namespace HR_api.Controllers;

[ApiController]
[Route("apiHR/[controller]")]
public class LeaveController : ControllerBase
{
    private readonly OracleService _oracleService;
    private readonly NotificationService _notiSvc;
    private readonly HomeSummaryService _homeSummarySvc;
    private readonly ShiftLookupService _shiftLookup;
    private readonly ApprovalConfigService _approvalConfig;
    private readonly LeaveTimeRuleService _timeRules;

    public LeaveController(OracleService oracleService, NotificationService notiSvc, HomeSummaryService homeSummarySvc, ShiftLookupService shiftLookup, ApprovalConfigService approvalConfig,
                           LeaveTimeRuleService timeRules)
    {
        _timeRules      = timeRules;
        _oracleService  = oracleService;
        _notiSvc        = notiSvc;
        _homeSummarySvc = homeSummarySvc;
        _shiftLookup    = shiftLookup;
        _approvalConfig = approvalConfig;
    }


    // DT/VS/KT (đám tang/vợ sanh/khám thai): thường phát sinh đột xuất nên vẫn cho đăng ký ngay
    // trong ngày, NHƯNG không cho đăng ký sau khi ca làm việc hôm nay đã kết thúc (tránh xin nghỉ
    // "hồi tố" cho 1 ngày đã qua). Không áp dụng cho ngày tương lai — chỉ chặn khi FROM_DATE = hôm nay.
    private static readonly HashSet<string> SameDaySuddenLeaveTypes = new() { "DT", "VS", "KT" };

    private async Task<string?> CheckSameDayShiftEndAsync(string empcd, DateTime fromDate, string leaveTypeName)
    {
        if (fromDate.Date != DateTime.Today) return null;

        var shift = await _shiftLookup.GetShiftForDateAsync(empcd, fromDate);
        if (shift?.STIME?.Length != 4 || shift.ETIME?.Length != 4) return null; // không có lịch ca -> không chặn

        if (!int.TryParse(shift.STIME.Substring(0, 2), out var sh) || !int.TryParse(shift.STIME.Substring(2, 2), out var sm) ||
            !int.TryParse(shift.ETIME.Substring(0, 2), out var eh) || !int.TryParse(shift.ETIME.Substring(2, 2), out var em))
            return null;

        var shiftStart = fromDate.Date.AddHours(sh).AddMinutes(sm);
        var shiftEnd   = fromDate.Date.AddHours(eh).AddMinutes(em);
        if (shiftEnd <= shiftStart) shiftEnd = shiftEnd.AddDays(1); // ca đêm qua nửa đêm

        if (DateTime.Now > shiftEnd)
            return $"Đã qua giờ làm việc hôm nay (ca {shift.SHIFTCD} kết thúc {eh:D2}:{em:D2}), " +
                   $"không thể đăng ký {leaveTypeName} cho hôm nay. Vui lòng chọn ngày khác.";

        return null;
    }

    // NL/SI (Không lương / Bệnh có giấy): khác DT/VS/KT (việc đột xuất thật sự, cho phép xin ngay
    // cả khi đang trong ca) — NL/SI là nghỉ phải BÁO TRƯỚC khi ca hôm nay bắt đầu. Ca đã bắt đầu
    // thì không cho đăng ký NL/SI cho hôm nay nữa (tránh vừa đi làm vừa xin nghỉ ngay trong ca —
    // bug thật đã tái hiện: NV 14040127 xin SI lúc 11h06 dù ca N6 đã vào lúc 07h10, báo 2026-09-10).
    private static readonly HashSet<string> SameDayShiftStartTypes = new() { "NL", "SI" };

    // afterHours: HR cho thêm N giờ sau giờ vào ca (05/12/2026: "ca 7h + 1h => 8h"); 0 = đúng giờ vào ca như cũ
    private async Task<string?> CheckSameDayShiftStartAsync(string empcd, DateTime fromDate, string leaveTypeName, double afterHours = 0)
    {
        if (fromDate.Date != DateTime.Today) return null;

        var shift = await _shiftLookup.GetShiftForDateAsync(empcd, fromDate);
        if (shift?.STIME?.Length != 4) return null; // không có lịch ca -> không chặn

        if (!int.TryParse(shift.STIME.Substring(0, 2), out var sh) || !int.TryParse(shift.STIME.Substring(2, 2), out var sm))
            return null;

        var shiftStart = fromDate.Date.AddHours(sh).AddMinutes(sm);
        var deadline   = shiftStart.AddHours(afterHours);

        if (DateTime.Now > deadline)
            return afterHours > 0
                ? $"Ca {shift.SHIFTCD} hôm nay vào lúc {sh:D2}:{sm:D2}, chỉ được đăng ký {leaveTypeName} cho hôm nay trước {deadline:HH:mm}. Vui lòng chọn ngày khác."
                : $"Ca {shift.SHIFTCD} hôm nay đã bắt đầu lúc {sh:D2}:{sm:D2}, không thể đăng ký {leaveTypeName} cho hôm nay. Vui lòng chọn ngày khác.";

        return null;
    }

    // Gom lại đúng 1 chỗ luật "báo trước theo loại" (AL/DC/DS/NL/DT/VS/KT/SI/CT) — dùng CHUNG cho
    // cả Submit() (tạo mới) LẪN Update() (sửa đơn đang PENDING). Trước đây Update() không gọi lại
    // luật này, nên NV có thể lách: xin phép AL/NL cho ngày hợp lệ rồi SỬA lại FROM_DATE về hôm
    // nay/ngày đã qua giờ chặn — bug thật đã tái hiện trên data thật (xem debug-samedaycheck).
    // Luật thời hạn đăng ký theo loại nghỉ — HR tự cài ở trang "Thời hạn đăng ký nghỉ" (2026-12-01, LeaveTimeRuleService;
    // mặc định = luật cũ: AL trước giờ vào ca 6h, DC/DS trước 3 ngày, DT/VS/KT tới hết ca, NL/SI tới giờ vào ca, CT trong ngày).
    // Ngày đã qua: chỉ cho khi HR bật "khai lùi" cho loại đó (BACK_DAYS).
    private async Task<string?> ValidateSelfLeaveDateRulesAsync(string empcd, string leaveType, DateTime fromDate)
    {
        var rule = await _timeRules.GetAsync(leaveType);
        string name = NewLeaveTypeNames.GetValueOrDefault(leaveType, leaveType);
        if (fromDate.Date < DateTime.Today)
        {
            int back = (DateTime.Today - fromDate.Date).Days;
            if (back <= rule.BackDays) return null;
            return rule.BackDays > 0 ? $"{name} chỉ được khai lùi tối đa {rule.BackDays} ngày" : "Không được chọn ngày trong quá khứ";
        }
        switch (rule.Mode)
        {
            case LeaveTimeRuleService.HoursBeforeShift:
                var chk = await CheckAlDeadlineAsync(empcd, fromDate, (double)rule.Value, name);
                return chk.Allowed ? null : chk.Message;
            case LeaveTimeRuleService.UntilShiftEnd:
                return await CheckSameDayShiftEndAsync(empcd, fromDate, name);
            case LeaveTimeRuleService.UntilShiftStart:
                return await CheckSameDayShiftStartAsync(empcd, fromDate, name, (double)rule.Value);
            default:   // DAYS_BEFORE
                int n = (int)rule.Value;
                return fromDate.Date < DateTime.Today.AddDays(n) ? $"{name} phải đăng ký trước ít nhất {n} ngày" : null;
        }
    }

    // Ngày nhỏ nhất NV được chọn cho loại nghỉ (để giao diện khoá lịch) — tính bằng CHÍNH luật trên nên luôn khớp server.
    private async Task<DateTime> MinSelectableDateAsync(string empcd, string leaveType)
    {
        var rule = await _timeRules.GetAsync(leaveType);
        if (rule.BackDays > 0) return DateTime.Today.AddDays(-rule.BackDays);
        for (int i = 0; i <= 400; i++)
        {
            var d = DateTime.Today.AddDays(i);
            if (await ValidateSelfLeaveDateRulesAsync(empcd, leaveType, d) == null) return d;
        }
        return DateTime.Today.AddDays(1);
    }

    // Trước đây CHỈ có FE tự check trùng ngày (gọi my-requests rồi so sánh ở JS) trước khi Submit/
    // Update — dễ bị lách (gọi API thẳng, hoặc 2 tab bấm gần như cùng lúc). Giờ chặn LẠI ở server,
    // đúng luật "trùng" y hệt FE: đơn PENDING/APPROVED (không phải ASSIGNED) HOẶC đơn ASSIGNED đã
    // CONFIRMED coi là trùng nếu khoảng ngày giao nhau. excludeRequestId dùng khi Update() (không
    // tự đụng chính đơn đang sửa).
    // Parse "HH:mm" (từ ô <input type="time">) thành DateTime cùng ngày FROM_DATE — dùng cho CT 1
    // ngày. Trả null nếu rỗng/không hợp lệ (coi như không khai giờ = "cả ngày").
    private static DateTime? ParseCtTime(DateTime date, string? hhmm)
    {
        if (string.IsNullOrWhiteSpace(hhmm)) return null;
        return TimeSpan.TryParse(hhmm, out var ts) ? date.Date.Add(ts) : null;
    }

    // newLeaveType/newCtOut/newCtIn: cho phép loại trừ 1 ca đặc biệt — 2 đơn CT 1 ngày, cả hai đều
    // có khai giờ cụ thể và không giao nhau (VD sáng công tác 1 tiếng, chiều công tác tiếp 40 phút)
    // thì KHÔNG coi là trùng (yêu cầu HR thật, 2026-10-10: "1 người 1 ngày công tác 2 lần"). Mọi
    // trường hợp khác (thiếu giờ ở 1 trong 2 bên = "cả ngày", khác loại nghỉ, hoặc nhiều ngày) vẫn
    // chặn trùng theo NGÀY như cũ.
    private async Task<string?> CheckSelfLeaveOverlapAsync(
        string empcd, DateTime fromDate, DateTime toDate, string? excludeRequestId,
        string? newLeaveType = null, DateTime? newCtOut = null, DateTime? newCtIn = null)
    {
        string excludeClause = string.IsNullOrEmpty(excludeRequestId) ? "" : "AND L.REQUEST_ID != :EXCLUDE_ID";
        string sql = $@"
            SELECT R.STATUS, L.SOURCE, L.CONFIRM_STATUS, L.FROM_DATE, L.TO_DATE,
                   L.LEAVE_TYPE, L.CT_OUT_TIME, L.CT_IN_TIME
            FROM HRMS.HR_LEAVE_REQUEST L
            JOIN HRMS.HR_REQUEST R ON R.REQUEST_ID = L.REQUEST_ID
            WHERE L.EMPCD = :EMPCD
              AND R.REQUEST_TYPE = 'LEAVE'
              AND L.FROM_DATE <= :TO_DATE AND L.TO_DATE >= :FROM_DATE
              AND ((L.SOURCE != 'ASSIGNED' AND R.STATUS IN ('PENDING','APPROVED'))
                   OR (L.SOURCE = 'ASSIGNED' AND L.CONFIRM_STATUS = 'CONFIRMED'))
              {excludeClause}";

        var pars = new List<OracleParameter>
        {
            new("EMPCD", empcd),
            new OracleParameter { ParameterName = "FROM_DATE", OracleDbType = OracleDbType.Date, Value = fromDate.Date },
            new OracleParameter { ParameterName = "TO_DATE",   OracleDbType = OracleDbType.Date, Value = toDate.Date },
        };
        if (!string.IsNullOrEmpty(excludeRequestId)) pars.Add(new OracleParameter("EXCLUDE_ID", excludeRequestId));

        var rows = await _oracleService.ExecuteQueryAsync(sql, r => new
        {
            Status    = r["STATUS"]?.ToString(),
            FromDate  = Convert.ToDateTime(r["FROM_DATE"]),
            ToDate    = Convert.ToDateTime(r["TO_DATE"]),
            LeaveType = r["LEAVE_TYPE"]?.ToString(),
            CtOut     = r["CT_OUT_TIME"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["CT_OUT_TIME"]),
            CtIn      = r["CT_IN_TIME"]  == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["CT_IN_TIME"]),
        }, pars.ToArray());

        bool newIsSingleDayCt = newLeaveType == "CT" && fromDate.Date == toDate.Date && newCtOut.HasValue && newCtIn.HasValue;

        foreach (var hit in rows)
        {
            if (newIsSingleDayCt && hit.LeaveType == "CT" && hit.FromDate.Date == hit.ToDate.Date
                && hit.CtOut.HasValue && hit.CtIn.HasValue)
            {
                bool timeOverlap = newCtOut!.Value.TimeOfDay < hit.CtIn.Value.TimeOfDay
                                 && hit.CtOut.Value.TimeOfDay < newCtIn!.Value.TimeOfDay;
                if (!timeOverlap) continue; // không giao giờ — bỏ qua, xét tiếp dòng khác
            }

            string statusText = hit.Status == "APPROVED" ? "đã được duyệt" : hit.Status == "PENDING" ? "đang chờ duyệt" : "đã xác nhận";
            return $"Bạn đã có đơn nghỉ {statusText} trùng khoảng ngày này ({hit.FromDate:dd/MM/yyyy} – {hit.ToDate:dd/MM/yyyy}). Chỉ có thể tạo lại nếu đơn cũ bị từ chối.";
        }

        return null;
    }

    // Trước đây KHÔNG có chỗ nào (Submit/Update/Approve) check số ngày phép năm còn lại — chỉ FE tự
    // so myBalance.LEFT_NUM trước khi gửi (bấm F12 sửa payload hoặc gọi thẳng API là bỏ qua được).
    // Ảnh hưởng lương thật (duyệt AL vượt số ngày được cấp) nên chặn lại ở server. Lưu ý: LEFT_NUM
    // chỉ trừ những ngày ĐÃ ĐƯỢC DUYỆT và đồng bộ ERP (EFM410), CHƯA trừ các đơn AL khác đang
    // PENDING cùng lúc — nếu NV có nhiều đơn AL PENDING song song, tổng có thể vượt LEFT_NUM cho
    // tới khi có đơn được duyệt (do ERP mới là nơi trừ thật). Đây là giới hạn đã biết, không phải
    // lỗi thiếu sót của riêng chỗ này.
    // Phép năm tính THEO NĂM CỦA NGÀY NGHỈ, không theo năm hiện tại (sửa 2026-11-21: NV xin AL tháng 2/2027
    // bị báo "chỉ còn 3 ngày" — số còn lại của 2026 — dù 2027 chưa dùng ngày nào). Không cứng năm nào,
    // chạy đúng cho mọi lần qua năm:
    // - Đã dùng: đếm EFM410 theo năm của FR_DAT (trigger EFM410_TR01 của ERP cũng trừ vào năm đó).
    // - Được cấp (EFM100, job ERP tạo dòng năm mới lúc ~0h ngày 01/01; hiện chỉ giữ năm hiện tại):
    //     có dòng của đúng năm đó        → RECEIVE_NUM
    //     năm ngay sau năm mới nhất      → YEAR_TOTAL (12 + thâm niên) của năm mới nhất, "dự kiến"
    //                                      (có thể thiếu 1 ngày với NV vừa đủ mốc thâm niên)
    //     xa hơn nữa                     → chưa mở đăng ký
    //     năm cũ, ERP đã xoá số liệu     → không còn gì để so, KHÔNG chặn (vd đầu tháng 1 duyệt
    //                                      đơn tháng 12 còn treo)
    internal enum AlYearKind { Actual, Estimated, NotOpen, Closed }
    private sealed record AlYearBalance(int Year, AlYearKind Kind, int Receive, int Used, int Left)
    {
        public bool Estimated => Kind == AlYearKind.Estimated;
    }

    // Phần quyết định thuần (không đụng DB) — tách riêng để thử được mọi kịch bản qua năm.
    // efm = các dòng EFM100 của NV (năm, RECEIVE_NUM, YEAR_TOTAL).
    internal static (AlYearKind Kind, int Receive) ResolveAlAllocation(
        IReadOnlyList<(int Y, int R, int YT)> efm, int year, int todayYear)
    {
        // NV chưa có dòng nào (mới vào, ERP chưa cấp): năm nay được cấp 0 — giữ hành vi cũ
        if (efm.Count == 0)
            return year == todayYear     ? (AlYearKind.Actual, 0)
                 : year == todayYear + 1 ? (AlYearKind.Estimated, 0)
                 : year > todayYear      ? (AlYearKind.NotOpen, 0)
                 :                         (AlYearKind.Closed, 0);

        int latest = efm.Max(x => x.Y);
        foreach (var x in efm) if (x.Y == year) return (AlYearKind.Actual, x.R);
        if (year == latest + 1) return (AlYearKind.Estimated, efm.First(x => x.Y == latest).YT);
        if (year > latest + 1)  return (AlYearKind.NotOpen, 0);
        return (AlYearKind.Closed, 0);
    }

    private async Task<AlYearBalance> GetAlYearBalanceAsync(string empcd, int year)
    {
        var efm = await _oracleService.ExecuteQueryAsync(@"
            SELECT SUBSTR(CAL_MONTH,1,4) Y, MAX(NVL(RECEIVE_NUM,0)) R, MAX(NVL(YEAR_TOTAL,0)) YT
            FROM HRMS.EFM100 WHERE EMPCD = :EMPCD GROUP BY SUBSTR(CAL_MONTH,1,4)",
            r => (Y: int.TryParse(r["Y"]?.ToString(), out var y) ? y : 0, R: Convert.ToInt32(r["R"]), YT: Convert.ToInt32(r["YT"])),
            new OracleParameter("EMPCD", empcd));

        var (kind, receive) = ResolveAlAllocation(efm, year, DateTime.Today.Year);
        if (kind is AlYearKind.NotOpen or AlYearKind.Closed)
            return new AlYearBalance(year, kind, 0, 0, 0);

        var used = (await _oracleService.ExecuteQueryAsync(@"
            SELECT COUNT(CASE WHEN LEAVECD IN ('PN','LP') AND REMAR IN ('VR','ASSIGNED') THEN 1 END) U
            FROM HRMS.EFM410
            WHERE EMPCD = :EMPCD AND FR_DAT >= :D1 AND FR_DAT < :D2",
            r => Convert.ToInt32(r["U"]),
            new OracleParameter("EMPCD", empcd),
            new OracleParameter { ParameterName = "D1", OracleDbType = OracleDbType.Date, Value = new DateTime(year, 1, 1) },
            new OracleParameter { ParameterName = "D2", OracleDbType = OracleDbType.Date, Value = new DateTime(year + 1, 1, 1) }
        )).FirstOrDefault();

        return new AlYearBalance(year, kind, receive, used, receive - used);
    }

    private async Task<string?> CheckAlBalanceAsync(string empcd, decimal totalDays, DateTime fromDate, DateTime toDate)
    {
        // Mỗi đơn chỉ trừ vào 1 năm — đơn vắt qua năm phải tách để trừ đúng năm
        if (fromDate.Year != toDate.Year)
            return $"Phép năm {fromDate.Year} và {toDate.Year} tính riêng. Vui lòng tách thành 2 đơn: đến 31/12/{fromDate.Year} và từ 01/01/{toDate.Year}.";

        var bal = await GetAlYearBalanceAsync(empcd, fromDate.Year);
        if (bal.Kind == AlYearKind.NotOpen)
            return $"Chưa mở đăng ký phép năm {fromDate.Year}.";
        if (bal.Kind == AlYearKind.Closed)
            return null;
        if (totalDays > bal.Left)
            return $"Bạn chỉ còn {bal.Left} ngày phép năm {bal.Year}{(bal.Estimated ? " (dự kiến)" : "")}, không đủ để nghỉ {totalDays} ngày.";
        return null;
    }

    // SP_015_NEW (ERP), mỗi NGÀY phép năm (PN) gọi 1 lần: đọc EFM100.LEFT_NUM của dòng năm theo SYSDATE
    // (CAL_MONTH = năm hiện tại || '01'); <= 0 thì thoát êm, KHÔNG báo lỗi, không ghi ngày đó. Thiếu dòng
    // đó (job đầu năm chưa chạy) thì SP lỗi NO_DATA_FOUND. Trigger chỉ trừ LEFT_NUM của dòng cùng năm
    // với ngày nghỉ. Nên:
    //   ngày nghỉ cùng năm hiện tại → LEFT_NUM phải đủ cho CẢ đơn (mỗi ngày trừ 1, hụt thì mất các ngày sau)
    //   ngày nghỉ năm khác          → LEFT_NUM chỉ cần > 0 (không bị trừ)
    // Không đủ mà vẫn duyệt thì app báo đã duyệt nhưng ERP thiếu ngày → chặn trước khi gọi SP.
    // Ngoại lệ (user chốt 19/12/2026): phép năm của NĂM SAU mà NV đã hết phép năm nay → vẫn cho duyệt / sắp lịch
    // nhưng CHƯA gọi SP (Defer = true). Sang năm mới ERP có số phép năm đó, HR vào Leave/ErpAbsentManage bấm
    // khôi phục (erp-missing-insert gọi lại đúng SP_015_NEW) — trigger trừ đúng vào phép năm mới.
    private async Task<(string? Error, bool Defer)> CheckErpAcceptsAlAsync(string empcd, DateTime fromDate, decimal totalDays)
    {
        var rows = await _oracleService.ExecuteQueryAsync(@"
            SELECT TO_NUMBER(TO_CHAR(SYSDATE,'YYYY')) NOW_Y,
                   (SELECT MAX(NVL(LEFT_NUM,0)) FROM HRMS.EFM100
                     WHERE EMPCD = :EMPCD AND CAL_MONTH = TO_CHAR(SYSDATE,'YYYY')||'01') L
            FROM DUAL",
            r => (NowY: Convert.ToInt32(r["NOW_Y"]), Left: r["L"] == DBNull.Value ? (int?)null : Convert.ToInt32(r["L"])),
            new OracleParameter("EMPCD", empcd));
        var (nowY, left) = rows.FirstOrDefault();

        if (left == null)
            return ($"ERP chưa có số phép năm {nowY} của NV này nên chưa ghi được phép năm. Vui lòng báo HR kiểm tra rồi duyệt lại.", false);
        int need = fromDate.Year == nowY ? (int)Math.Ceiling(totalDays) : 1;
        if (left < need)
            return fromDate.Year > nowY
                ? (null, true)
                : ($"ERP chỉ còn {left} ngày phép năm {nowY} cho NV này, không đủ ghi {totalDays} ngày. Vui lòng báo HR kiểm tra.", false);
        return (null, false);
    }

    private static string DeferredAlNote(DateTime fromDate) =>
        $"Phép năm {fromDate.Year} sẽ ghi vào ERP từ ngày 01/01/{fromDate.Year} (NV đã hết phép năm nay)";

    // ─────────────────────────────────────────────────────────────────────────
    // 6 loại nghỉ (thay thế hoàn toàn AL/CL/SL/NPL/OTH) dùng cho SẮP LỊCH (Assign/AdminAssign) —
    // theo yêu cầu "quản lý sắp lịch như cũ", KHÔNG mở rộng thêm 3 loại mới ở đây.
    // Dữ liệu CL/SL/NPL/OTH cũ vẫn đọc/hiển thị bình thường, chỉ không cho chọn khi tạo đơn mới.
    // ─────────────────────────────────────────────────────────────────────────
    private static readonly HashSet<string> NewLeaveTypeCodes = new() { "AL", "DT", "DC", "CT", "VS", "KT" };
    // Nhân viên TỰ TẠO ĐƠN (Submit) — bảng quy ước HR cập nhật thêm NL (Không lương)/SI (Bệnh có giấy)/
    // DS (Dưỡng sức), CHỈ áp dụng cho luồng tự nộp, không áp dụng cho Assign/AdminAssign.
    private static readonly HashSet<string> SelfSubmitLeaveTypeCodes = new() { "AL", "NL", "SI", "DT", "DC", "CT", "VS", "DS", "KT" };
    // Supervisor/Manager (Assign, sắp lịch cho team) HIỆN TẠI chỉ được sắp Phép năm — 5 loại còn lại
    // (DT/DC/CT/VS/KT) chỉ Admin (AdminAssign) mới được sắp toàn công ty. Nếu sau này HR yêu cầu
    // cho phép supervisor/manager sắp thêm các loại khác, chỉ cần thêm mã vào set này.
    private static readonly HashSet<string> SupervisorAssignTypes = new() { "AL" };
    // remark ERP kiểu mới "<prefix> <lý do>" — mọi loại trừ AL (AL dùng "VR"/"ASSIGNED" cố định,
    // không kèm lý do). NL (Không lương) dùng prefix "VR" + lý do NV gõ (yêu cầu HR 2026-08-25,
    // xác nhận lại — trước đó có lúc để NL = "VR" trần không kèm lý do, ĐÃ SỬA LẠI theo yêu cầu này).
    private static readonly HashSet<string> NewRemarkTypes = new() { "NL", "SI", "DT", "DC", "CT", "VS", "DS", "KT" };
    // Phần lớn prefix remark = chính LEAVE_TYPE (ASCII sẵn). Chỉ NL dùng chữ "VR" thay vì mã loại.
    // ĐC (Đám cưới) trước đây từng cố tình ghi có dấu "ĐC" theo yêu cầu HR 2026-08-25, nhưng ERP đọc
    // REMAR theo font VNI-Windows không xử lý ký tự có dấu này đúng — ĐÃ SỬA LẠI về ASCII "DC" cho
    // nhất quán với Đám tang (DT) vốn đã dùng ASCII "DT" thẳng từ đầu (xác nhận lại 2026-08-27).
    private static readonly Dictionary<string, string> RemarkPrefix = new()
    {
        ["NL"] = "VR"
    };
    // Loại nghỉ bắt buộc nộp giấy tờ chứng minh (nhắc theo mốc: thứ Ba hàng tuần cho SI/VS/KT, ngày 3 hàng tháng cho DT/DC — xem LeaveDocReminderService) — CT và DS (Dưỡng sức) theo
    // yêu cầu (2026-09-15) đều KHÔNG cần nộp giấy tờ.
    private static readonly HashSet<string> DocRequiredTypes = new() { "SI", "DT", "DC", "VS", "KT" };
    // Trạng thái được coi là "đã chốt" để cho phép cập nhật giấy tờ — quản lý/Admin SẮP LỊCH
    // (SOURCE=ASSIGNED) không bao giờ có STATUS='APPROVED' (mãi mãi là 'ASSIGNED', không qua bước
    // duyệt riêng), nhưng bản chất đã chốt lịch nghỉ y như đã duyệt nên vẫn tính là được cập nhật
    // (yêu cầu 2026-09-10: "quản lý, admin sắp lịch tính là đã duyệt nha").
    private static readonly HashSet<string> DocEditableStatuses = new() { "APPROVED", "ASSIGNED" };
    internal static readonly Dictionary<string, string> NewLeaveTypeNames = new()
    {
        ["AL"] = "Phép năm", ["NL"] = "Không lương", ["SI"] = "Bệnh có giấy",
        ["DT"] = "Đám tang", ["DC"] = "Đám cưới", ["CT"] = "Công tác",
        ["VS"] = "Vợ sanh",  ["DS"] = "Dưỡng sức", ["KT"] = "Khám thai"
    };


    // Remark ghi vào ERP. HRMS.EFM410.REMAR giới hạn 50 byte, NHƯNG SP_015_NEW insert qua bảng trung gian
    // HRMS.EFM410_WAIT trước — cột REMAR của bảng NÀY chỉ 30 byte (đã verify thật: ORA-12899 actual=33 max=30
    // khi thử remark 33 byte cho CT dù dưới 50). Lấy 30 byte làm giới hạn chung cho an toàn (áp dụng luôn
    // cho AS_REMAR gửi vào SP, không riêng insert thẳng EFM410 trong nhánh AdminAssign hết phép năm).
    // Lý do tiếng Việt có dấu tốn 2-3 byte/ký tự nên PHẢI cắt theo byte (không phải theo ký tự) — tránh
    // ORA-12899 khi Approve/Assign. 5 loại mới: "<CODE> <lý do NV gõ>" (mã 2 ký tự ASCII, không dấu —
    // xem note trong alter_leave_doctrack.sql). AL/CL/SL/NPL/OTH (loại cũ): giữ nguyên "VR"/"ASSIGNED".
    private const int ErpRemarkMaxBytes = 30;

    // Lý do NV gõ có dấu Unicode thường (VD "Đám tang bà nội") — ERP cũ đọc REMAR theo font
    // VNI-Windows (giống CNAME/họ tên), KHÔNG hiểu Unicode thường nên chèn thẳng sẽ hiển thị lỗi/
    // ký tự rác bên ERP. Bỏ dấu tiếng Việt trước khi ghi remark cho AN TOÀN (dùng lại đúng function
    // HRMS.FN_CONVERT_TO_VN đã có sẵn trong DB — theo yêu cầu HR 2026-08-25).
    private async Task<string?> StripDiacriticsForErpAsync(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var rows = await _oracleService.ExecuteQueryAsync(
            "SELECT HRMS.FN_CONVERT_TO_VN(:TXT) AS RESULT FROM DUAL",
            // reader["X"]?.ToString() KHÔNG bắt được DBNull (ToString() trên DBNull.Value trả về "",
            // không phải null) — phải so sánh tường minh, nếu không "?? text" fallback bên dưới sẽ
            // không bao giờ kích hoạt và có thể âm thầm trả về chuỗi rỗng thay vì text gốc.
            r => r["RESULT"] == DBNull.Value ? null : r["RESULT"].ToString(),
            new OracleParameter("TXT", text));
        return rows.FirstOrDefault() ?? text;
    }

    // Gộp bỏ-dấu + build remark làm 1 bước — CHỈ gọi FN_CONVERT_TO_VN (round-trip DB) khi
    // BuildErpRemark thực sự nhúng lý do vào remark (NewRemarkTypes); AL/NL/legacy bỏ qua lý do
    // nên tránh round-trip thừa.
    private async Task<string> BuildErpRemarkAsync(string leaveType, string? reason, bool isAssignFlow)
    {
        string? cleanReason = NewRemarkTypes.Contains(leaveType) ? await StripDiacriticsForErpAsync(reason) : reason;
        return BuildErpRemark(leaveType, cleanReason, isAssignFlow);
    }

    private static string BuildErpRemark(string leaveType, string? reason, bool isAssignFlow)
    {
        if (NewRemarkTypes.Contains(leaveType))
        {
            string prefix = RemarkPrefix.GetValueOrDefault(leaveType, leaveType) + " ";
            int maxReasonBytes = ErpRemarkMaxBytes - Encoding.UTF8.GetByteCount(prefix);
            string r = TruncateUtf8Bytes((reason ?? "").Trim(), maxReasonBytes);
            return prefix + r;
        }
        string erpCdLocal = leaveType switch { "AL" => "PN", "CL" => "BH", "CT" => "CT", _ => "CP" };
        if (erpCdLocal != "CP") return isAssignFlow ? "ASSIGNED" : "VR";
        string legacyName = leaveType switch { "SL" => "Nghỉ bệnh", "NPL" => "Không lương", "OTH" => "Khác", _ => leaveType };
        return (isAssignFlow ? "ASSIGNED " : "VR ") + legacyName;
    }

    // Cắt chuỗi về tối đa maxBytes khi encode UTF-8, không cắt giữa 1 ký tự multi-byte (tránh chuỗi hỏng).
    private static string TruncateUtf8Bytes(string input, int maxBytes)
    {
        if (maxBytes <= 0) return "";
        var bytes = Encoding.UTF8.GetBytes(input);
        if (bytes.Length <= maxBytes) return input;

        int len = maxBytes;
        while (len > 0 && (bytes[len] & 0xC0) == 0x80) len--; // lùi về đầu ký tự nếu đang đứng giữa byte tiếp diễn
        return Encoding.UTF8.GetString(bytes, 0, len);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Gate Pass cho CT (công tác) — dùng chung cho Submit() và AdminAssign().
    // Công tác 1 ngày (FROM=TO): 1 Gate Pass GP_TYPE='MID' (ra 07:30 + vào 16:30 cùng ngày, y hệt
    // hành vi cũ). Công tác NHIỀU ngày: tách 2 Gate Pass — "OUT" ngày đi (chỉ giờ ra 07:30) + "IN"
    // ngày về (chỉ giờ vào 16:30) — KHÔNG tạo gì cho các ngày ở giữa vì NV không có mặt ở công ty
    // những ngày đó, không phát sinh sự kiện ra/vào cổng thật (yêu cầu 2026-09-17, trước đó có bù
    // tạm 1 GP MID/ngày cho 18060602 — đã sửa lại cho đúng model này). REASON nêu rõ "Công tác –
    // ngày đi/về" để người duyệt Gate Pass nhìn vào biết ngay lý do, không tưởng nhầm là Gate Pass
    // thường.
    // status: "PENDING" (Submit, chờ duyệt cùng đơn CT) hoặc "APPROVED" (AdminAssign, hiệu lực ngay
    // — không qua bước duyệt riêng). Trả về (idNgayDi, idNgayVe) — idNgayVe null nếu CT 1 ngày (chỉ
    // 1 GP MID, lưu ở idNgayDi).
    private async Task<(string? outId, string? returnId)> CreateCtGatePassAsync(
        string empcd, string empName, DateTime fromDate, DateTime toDate,
        string createdBy, string status, string? approver,
        DateTime? customOutTime = null, DateTime? customInTime = null)
    {
        async Task<string?> InsertOneAsync(string gpType, DateTime? outTime, DateTime? inTime, string reason)
        {
            using var gpIdCmd = new OracleParameter("OUT_REQUEST_ID", OracleDbType.Varchar2, 40)
                { Direction = System.Data.ParameterDirection.Output };

            string sql = status == "APPROVED"
                ? @"INSERT INTO HRMS.HR_REQUEST
                        (REQUEST_ID, REQUEST_TYPE, EMPCD, EMP_NAME, REQUEST_DATE, STATUS,
                         FINAL_APPROVER, FINAL_DATE, REMARK, CREATED_BY, CREATED_DATE, UPDATED_BY, UPDATED_DATE)
                    VALUES (TO_CHAR(SYSDATE,'YYYYMMDDHH24MISS') || :EMPCD || 'G' || :SUF, 'GATEPASS', :EMPCD1, :EMP_NAME,
                            SYSDATE, 'APPROVED', :APPROVER, SYSDATE, :REMARK, :CREATEDBY, SYSDATE, :APPROVER, SYSDATE)
                    RETURNING REQUEST_ID INTO :OUT_REQUEST_ID"
                : @"INSERT INTO HRMS.HR_REQUEST (REQUEST_ID, REQUEST_TYPE, EMPCD, EMP_NAME, REQUEST_DATE, STATUS, REMARK, CREATED_BY, CREATED_DATE)
                    VALUES (TO_CHAR(SYSDATE,'YYYYMMDDHH24MISS') || :EMPCD || 'G' || :SUF, 'GATEPASS', :EMPCD1, :EMP_NAME,
                            SYSDATE, 'PENDING', :REMARK, :CREATEDBY, SYSDATE)
                    RETURNING REQUEST_ID INTO :OUT_REQUEST_ID";

            var pars = new List<OracleParameter>
            {
                new("EMPCD",     empcd),
                new("EMPCD1",    empcd),
                new("EMP_NAME",  empName),
                new("REMARK",    reason),
                new("CREATEDBY", createdBy),
                new("SUF",       gpType),
            };
            if (status == "APPROVED") pars.Add(new OracleParameter("APPROVER", approver ?? createdBy));
            pars.Add(gpIdCmd);

            await _oracleService.ExecuteNonQueryAsync(sql, pars.ToArray());

            string? gpRequestId = gpIdCmd.Value is Oracle.ManagedDataAccess.Types.OracleString os && !os.IsNull ? os.Value : null;
            if (string.IsNullOrEmpty(gpRequestId)) return null;

            await _oracleService.ExecuteNonQueryAsync(@"
                INSERT INTO HRMS.HR_GATEPASS_REQUEST (REQUEST_ID, EMPCD, GP_TYPE, OUT_TIME, IN_TIME, REASON, CREATED_DATE)
                VALUES (:REQUEST_ID, :EMPCD, :GP_TYPE, :OUT_TIME, :IN_TIME, :REASON, SYSDATE)",
                new OracleParameter("REQUEST_ID", gpRequestId),
                new OracleParameter("EMPCD",      empcd),
                new OracleParameter("GP_TYPE",    gpType),
                new OracleParameter("OUT_TIME",   (object?)outTime ?? DBNull.Value),
                new OracleParameter("IN_TIME",    (object?)inTime  ?? DBNull.Value),
                new OracleParameter("REASON",     reason));

            if (status == "APPROVED")
            {
                try { await SyncGatePassErpAsync(gpRequestId, approver ?? createdBy); }
                catch { /* Gate Pass phụ trợ — lỗi ERP ở đây không rollback đơn CT */ }
            }

            return gpRequestId;
        }

        // Ghi rõ "Tự động từ MySamho" trong REASON — NV/HR nhìn vào danh sách Gate Pass biết ngay
        // đây là phiếu hệ thống tự tạo theo đơn Công tác, không phải tự xin, tránh xóa nhầm (bug
        // thật 2026-09-21, xem thêm chặn xóa ở GatePassController.Delete/AdminDeleteGp).
        if (fromDate.Date == toDate.Date)
        {
            // customOutTime/customInTime: giờ thật NV khai (cho phép nhiều CT/ngày, không giao giờ —
            // yêu cầu HR 2026-10-10). Thiếu 1 trong 2 → giữ hành vi cũ "cả ngày" 07:30-16:30.
            bool hasCustom = customOutTime.HasValue && customInTime.HasValue;
            var outTime = hasCustom ? fromDate.Date.Add(customOutTime!.Value.TimeOfDay) : fromDate.Date.AddHours(7).AddMinutes(30);
            var inTime  = hasCustom ? fromDate.Date.Add(customInTime!.Value.TimeOfDay)  : fromDate.Date.AddHours(16).AddMinutes(30);
            string reason = hasCustom
                ? $"Tự động từ MySamho - Công tác ({outTime:HH:mm}–{inTime:HH:mm})"
                : "Tự động từ MySamho - Công tác";
            var id = await InsertOneAsync("MID", outTime, inTime, reason);
            return (id, null);
        }

        var outId    = await InsertOneAsync("OUT", fromDate.Date.AddHours(7).AddMinutes(30), null, "Tự động từ MySamho - Công tác (ngày đi)");
        var returnId = await InsertOneAsync("IN",  null, toDate.Date.AddHours(16).AddMinutes(30),  "Tự động từ MySamho - Công tác (ngày về)");
        return (outId, returnId);
    }

    // Đồng bộ 1 Gate Pass ĐÃ ở trạng thái APPROVED sang ERP (SP_INSERT_GATE_PASS) — dùng sau khi
    // caller đã tự đảm bảo GP đúng là APPROVED (Approve() tự UPDATE riêng rồi mới gọi hàm này;
    // CreateCtGatePassAsync khi status=APPROVED thì GP đã APPROVED ngay lúc insert). KHÔNG tự
    // UPDATE STATUS ở đây — trước đây AdminAssign tái dùng nguyên PL/SQL có UPDATE ...WHERE
    // STATUS='PENDING' dù GP vừa insert đã APPROVED sẵn, khiến điều kiện đó không khớp, im lặng
    // BỎ QUA luôn bước gọi SP_INSERT_GATE_PASS — bug thật, tách riêng ra để tránh lặp lại.
    private async Task SyncGatePassErpAsync(string gpRequestId, string approver)
    {
        string gpPlsql = @"
DECLARE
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

    SELECT R.EMPCD, G.GP_TYPE, G.OUT_TIME, G.IN_TIME
    INTO v_empcd, v_gp_type, v_out_dt, v_in_dt
    FROM HRMS.HR_REQUEST R
    JOIN HRMS.HR_GATEPASS_REQUEST G ON G.REQUEST_ID = R.REQUEST_ID
    WHERE R.REQUEST_ID = :GP_REQUEST_ID;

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

    EXECUTE IMMEDIATE 'ALTER SESSION SET NLS_DATE_FORMAT = ''' || v_nls_fmt || '''';
EXCEPTION WHEN OTHERS THEN
    EXECUTE IMMEDIATE 'ALTER SESSION SET NLS_DATE_FORMAT = ''' || v_nls_fmt || '''';
    RAISE;
END;";
        await _oracleService.ExecuteNonQueryAsync(gpPlsql,
            new OracleParameter("GP_REQUEST_ID", gpRequestId),
            new OracleParameter("APPROVER",      approver));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // POST /apiHR/Leave/submit  — worker submits SELF leave
    // ─────────────────────────────────────────────────────────────────────────
    [HttpPost("submit")]
    public async Task<IActionResult> Submit([FromBody] LeaveSubmitRequest model)
    {
        try
        {
            if (model == null || string.IsNullOrEmpty(model.EMPCD))
                return Ok(new { success = false, message = "Thiếu mã nhân viên" });

            if (string.IsNullOrEmpty(model.LEAVE_TYPE))
                return Ok(new { success = false, message = "Thiếu loại nghỉ phép" });

            if (!SelfSubmitLeaveTypeCodes.Contains(model.LEAVE_TYPE))
                return Ok(new { success = false, message = "Loại nghỉ phép không hợp lệ" });

            if (model.LEAVE_TYPE != "AL" && string.IsNullOrWhiteSpace(model.REASON))
                return Ok(new { success = false, message = "Vui lòng nhập lý do nghỉ" });

            if (!DateTime.TryParse(model.FROM_DATE, out DateTime fromDate))
                return Ok(new { success = false, message = "Ngày bắt đầu không hợp lệ" });

            if (!DateTime.TryParse(model.TO_DATE, out DateTime toDate))
                return Ok(new { success = false, message = "Ngày kết thúc không hợp lệ" });

            if (fromDate > toDate)
                return Ok(new { success = false, message = "Ngày kết thúc phải sau ngày bắt đầu" });

            if (model.TOTAL_DAYS <= 0)
                return Ok(new { success = false, message = "Số ngày nghỉ không hợp lệ" });

            // Giờ công tác tùy chọn (chỉ có ý nghĩa với CT 1 ngày) — cho phép khai nhiều CT/ngày
            // không trùng giờ (yêu cầu HR 2026-10-10). Thiếu/rỗng = "cả ngày" như hành vi cũ.
            DateTime? ctOutTime = null, ctInTime = null;
            if (model.LEAVE_TYPE == "CT" && fromDate.Date == toDate.Date)
            {
                ctOutTime = ParseCtTime(fromDate, model.CT_OUT_TIME);
                ctInTime  = ParseCtTime(fromDate, model.CT_IN_TIME);
                if ((ctOutTime.HasValue) != (ctInTime.HasValue))
                    return Ok(new { success = false, message = "Vui lòng nhập đủ cả giờ đi và giờ về (hoặc để trống cả 2 nếu công tác cả ngày)" });
                if (ctOutTime.HasValue && ctOutTime >= ctInTime)
                    return Ok(new { success = false, message = "Giờ đi phải trước giờ về" });
            }

            // Báo trước theo loại: AL = theo giờ ca làm (-6h), DC/DS = trước 3 ngày lịch,
            // DT/VS/KT = trong ngày được nhưng phải trước khi hết ca hôm nay (việc đột xuất),
            // NL/SI = trong ngày được nhưng phải trước khi ca hôm nay BẮT ĐẦU (báo trước 2026-09-10:
            // SI "bệnh có giấy" không cho khai retroactive giữa ca đang làm việc, giống NL),
            // CT = trong ngày cũng được, không giới hạn giờ
            string? dateRuleError = await ValidateSelfLeaveDateRulesAsync(model.EMPCD, model.LEAVE_TYPE, fromDate);
            if (dateRuleError != null)
                return Ok(new { success = false, message = dateRuleError });

            // Chặn trùng ngày với đơn khác đang PENDING/APPROVED (hoặc ASSIGNED đã CONFIRMED) —
            // trước đây chỉ FE tự check trước khi gửi, gọi thẳng API là bỏ qua được.
            string? overlapError = await CheckSelfLeaveOverlapAsync(
                model.EMPCD, fromDate, toDate, excludeRequestId: null,
                newLeaveType: model.LEAVE_TYPE, newCtOut: ctOutTime, newCtIn: ctInTime);
            if (overlapError != null)
                return Ok(new { success = false, message = overlapError });

            // Chặn vượt số ngày phép năm còn lại — trước đây chỉ FE tự so myBalance.LEFT_NUM,
            // gọi thẳng API là bỏ qua được (ảnh hưởng lương thật nếu duyệt vượt số ngày được cấp).
            if (model.LEAVE_TYPE == "AL")
            {
                string? balanceError = await CheckAlBalanceAsync(model.EMPCD, model.TOTAL_DAYS, fromDate, toDate);
                if (balanceError != null)
                    return Ok(new { success = false, message = balanceError });
            }

            var empRows = await _oracleService.ExecuteQueryAsync(
                "SELECT CNAME FROM HRMS.ECM100 WHERE EMPCD = :EMPCD AND ROWNUM = 1",
                r => r["CNAME"]?.ToString(),
                new OracleParameter("EMPCD", model.EMPCD));

            string empName = empRows.FirstOrDefault() ?? "";

            await _oracleService.ExecuteNonQueryAsync(@"
                INSERT INTO HRMS.HR_REQUEST (REQUEST_TYPE, EMPCD, EMP_NAME, REQUEST_DATE, STATUS, CREATED_BY, CREATED_DATE)
                VALUES ('LEAVE', :EMPCD, :EMP_NAME, SYSDATE, 'PENDING', :EMPCD1, SYSDATE)",
                new OracleParameter("EMPCD",    model.EMPCD),
                new OracleParameter("EMP_NAME", empName),
                new OracleParameter("EMPCD1",   model.EMPCD));

            var reqIds = await _oracleService.ExecuteQueryAsync(@"
                SELECT REQUEST_ID FROM (
                    SELECT REQUEST_ID FROM HRMS.HR_REQUEST
                    WHERE EMPCD = :EMPCD AND REQUEST_TYPE = 'LEAVE' AND STATUS = 'PENDING'
                      AND TRUNC(CREATED_DATE) = TRUNC(SYSDATE)
                    ORDER BY CREATED_DATE DESC
                ) WHERE ROWNUM = 1",
                r => r["REQUEST_ID"]?.ToString(),
                new OracleParameter("EMPCD", model.EMPCD));

            if (reqIds.Count == 0 || string.IsNullOrEmpty(reqIds[0]))
                return Ok(new { success = false, message = "Lỗi tạo REQUEST_ID" });

            string requestId = reqIds[0]!;

            await _oracleService.ExecuteNonQueryAsync(@"
                INSERT INTO HRMS.HR_LEAVE_REQUEST
                    (REQUEST_ID, EMPCD, LEAVE_TYPE, FROM_DATE, TO_DATE, TOTAL_DAYS, REASON, CREATED_DATE, SOURCE, CT_OUT_TIME, CT_IN_TIME)
                VALUES (:REQUEST_ID, :EMPCD, :LEAVE_TYPE, :FROM_DATE, :TO_DATE, :TOTAL_DAYS, :REASON, SYSDATE, 'SELF', :CT_OUT, :CT_IN)",
                new OracleParameter("REQUEST_ID", requestId),
                new OracleParameter("EMPCD",      model.EMPCD),
                new OracleParameter("LEAVE_TYPE", model.LEAVE_TYPE),
                new OracleParameter("FROM_DATE",  fromDate),
                new OracleParameter("TO_DATE",    toDate),
                new OracleParameter("TOTAL_DAYS", model.TOTAL_DAYS),
                new OracleParameter("REASON",     (object?)model.REASON ?? DBNull.Value),
                new OracleParameter("CT_OUT",     (object?)ctOutTime ?? DBNull.Value),
                new OracleParameter("CT_IN",      (object?)ctInTime  ?? DBNull.Value));

            // CT (công tác): tự động tạo kèm Gate Pass PENDING (1 ngày = 1 GP MID; nhiều ngày = 2 GP
            // OUT ngày đi + IN ngày về — xem CreateCtGatePassAsync). GP chỉ thật sự APPROVED + đồng
            // bộ ERP khi đơn CT được Manager/Expat/Admin duyệt (xem Approve()), KHÔNG tự approve
            // ngay lúc Submit (tránh cấp quyền ra cổng trước khi đơn được duyệt).
            if (model.LEAVE_TYPE == "CT")
            {
                var (gpOutId, gpReturnId) = await CreateCtGatePassAsync(
                    model.EMPCD, empName, fromDate, toDate, model.EMPCD, "PENDING", null,
                    ctOutTime, ctInTime);

                // Liên kết ngược lại đơn CT để Approve/Reject/Update/Delete xử lý cascade
                await _oracleService.ExecuteNonQueryAsync(@"
                    UPDATE HRMS.HR_LEAVE_REQUEST SET GP_REQUEST_ID = :GP_ID, GP_REQUEST_ID_RETURN = :GP_ID_RETURN
                    WHERE REQUEST_ID = :REQUEST_ID",
                    new OracleParameter("GP_ID",        (object?)gpOutId ?? DBNull.Value),
                    new OracleParameter("GP_ID_RETURN", (object?)gpReturnId ?? DBNull.Value),
                    new OracleParameter("REQUEST_ID",   requestId));
            }

            string leaveTypeName = NewLeaveTypeNames.GetValueOrDefault(model.LEAVE_TYPE) ?? model.LEAVE_TYPE switch
            {
                "CL"  => "BHXH",
                "SL"  => "Nghỉ bệnh",
                "NPL" => "Không lương",
                _     => "Khác"
            };
            _notiSvc.LeaveSubmitted(model.EMPCD, empName, leaveTypeName);

            return Ok(new { success = true, message = "Đăng ký nghỉ phép thành công", request_id = requestId });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // GET /apiHR/Leave/my-requests?empcd=&source=SELF|ASSIGNED&page=&date_from=&date_to=
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("my-requests")]
    public async Task<IActionResult> GetMyRequests(
        string  empcd,
        string? source    = null,
        int     page      = 1,
        int     page_size = 20,
        string? date_from = null,
        string? date_to   = null)
    {
        try
        {
            if (string.IsNullOrEmpty(empcd))
                return Ok(new { success = false, message = "Thiếu mã nhân viên" });

            int offset = (page - 1) * page_size;
            int maxRn  = offset + page_size;

            DateTime dfrom = (!string.IsNullOrEmpty(date_from) && DateTime.TryParse(date_from, out var _df)) ? _df : DateTime.Today.AddMonths(-3);
            DateTime dto   = (!string.IsNullOrEmpty(date_to)   && DateTime.TryParse(date_to,   out var _dt)) ? _dt : DateTime.Today.AddMonths(3);

            var srcFlagVal = string.IsNullOrEmpty(source) ? (object)DBNull.Value : "Y";
            var srcVal     = string.IsNullOrEmpty(source) ? (object)DBNull.Value : source;

            string countSql = @"
                SELECT COUNT(*) CNT
                FROM HRMS.HR_LEAVE_REQUEST L
                JOIN HRMS.HR_REQUEST R ON R.REQUEST_ID = L.REQUEST_ID
                WHERE L.EMPCD = :EMPCD
                  AND R.REQUEST_TYPE = 'LEAVE'
                  AND L.FROM_DATE >= :D_FROM AND L.FROM_DATE <= :D_TO
                  AND (:SRC_FLAG IS NULL OR L.SOURCE = :SRC_VAL)";

            var totalRows = await _oracleService.ExecuteQueryAsync(countSql,
                r => Convert.ToInt32(r["CNT"]),
                new OracleParameter("EMPCD",    empcd),
                new OracleParameter("D_FROM",   dfrom.Date),
                new OracleParameter("D_TO",     dto.Date),
                new OracleParameter("SRC_FLAG", OracleDbType.Varchar2) { Value = srcFlagVal },
                new OracleParameter("SRC_VAL",  OracleDbType.Varchar2) { Value = srcVal });

            int total = totalRows.FirstOrDefault();

            string dataSql = @"
                SELECT * FROM (
                    SELECT T.*, ROW_NUMBER() OVER (
                        ORDER BY
                            CASE WHEN T.FROM_DATE >= TRUNC(SYSDATE) THEN 0 ELSE 1 END ASC,
                            CASE WHEN T.FROM_DATE >= TRUNC(SYSDATE) THEN T.FROM_DATE END ASC,
                            T.FROM_DATE DESC
                    ) RN
                    FROM (
                        SELECT L.REQUEST_ID, L.LEAVE_TYPE, L.FROM_DATE, L.TO_DATE, L.TOTAL_DAYS,
                               L.REASON, L.SOURCE, L.CONFIRM_STATUS, L.CONFIRM_DATE,
                               R.STATUS, R.REMARK, L.CREATED_DATE,
                               R.FINAL_APPROVER, AP.CNAME APPROVER_NAME, R.FINAL_DATE,
                               R.CREATED_BY ASSIGNED_BY, ASN.CNAME ASSIGNER_NAME, L.DOC_STATUS,
                               L.CT_OUT_TIME, L.CT_IN_TIME
                        FROM HRMS.HR_LEAVE_REQUEST L
                        JOIN HRMS.HR_REQUEST R    ON R.REQUEST_ID = L.REQUEST_ID
                        LEFT JOIN HRMS.ECM100 AP  ON AP.EMPCD     = R.FINAL_APPROVER
                        LEFT JOIN HRMS.ECM100 ASN ON ASN.EMPCD    = R.CREATED_BY
                        WHERE L.EMPCD = :EMPCD1
                          AND R.REQUEST_TYPE = 'LEAVE'
                          AND L.FROM_DATE >= :D_FROM1 AND L.FROM_DATE <= :D_TO1
                          AND (:SRC_FLAG1 IS NULL OR L.SOURCE = :SRC_VAL1)
                    ) T
                ) WHERE RN > :R_MIN AND RN <= :R_MAX";

            var list = await _oracleService.ExecuteQueryAsync(dataSql, r => new LeaveMyRequestModel
            {
                REQUEST_ID     = r["REQUEST_ID"]?.ToString()    ?? "",
                LEAVE_TYPE     = r["LEAVE_TYPE"]?.ToString(),
                FROM_DATE      = r["FROM_DATE"]      == DBNull.Value ? null : Convert.ToDateTime(r["FROM_DATE"]),
                TO_DATE        = r["TO_DATE"]        == DBNull.Value ? null : Convert.ToDateTime(r["TO_DATE"]),
                TOTAL_DAYS     = r["TOTAL_DAYS"]     == DBNull.Value ? null : Convert.ToDecimal(r["TOTAL_DAYS"]),
                REASON         = r["REASON"]?.ToString(),
                SOURCE         = r["SOURCE"]?.ToString(),
                CONFIRM_STATUS = r["CONFIRM_STATUS"]?.ToString(),
                CONFIRM_DATE   = r["CONFIRM_DATE"]   == DBNull.Value ? null : Convert.ToDateTime(r["CONFIRM_DATE"]),
                STATUS         = r["STATUS"]?.ToString(),
                REMARK         = r["REMARK"]?.ToString(),
                CREATED_DATE   = r["CREATED_DATE"]   == DBNull.Value ? null : Convert.ToDateTime(r["CREATED_DATE"]),
                IS_EDITABLE    = r["STATUS"]?.ToString() == "PENDING" && r["SOURCE"]?.ToString() == "SELF",
                FINAL_APPROVER = r["FINAL_APPROVER"]?.ToString(),
                APPROVER_NAME  = r["APPROVER_NAME"]?.ToString(),
                FINAL_DATE     = r["FINAL_DATE"]     == DBNull.Value ? null : Convert.ToDateTime(r["FINAL_DATE"]),
                ASSIGNED_BY    = r["ASSIGNED_BY"]?.ToString(),
                ASSIGNER_NAME  = r["ASSIGNER_NAME"]?.ToString(),
                DOC_STATUS     = r["DOC_STATUS"]?.ToString(),
                CT_OUT_TIME    = r["CT_OUT_TIME"] == DBNull.Value ? null : Convert.ToDateTime(r["CT_OUT_TIME"]),
                CT_IN_TIME     = r["CT_IN_TIME"]  == DBNull.Value ? null : Convert.ToDateTime(r["CT_IN_TIME"])
            },
            new OracleParameter("EMPCD1",    empcd),
            new OracleParameter("D_FROM1",   dfrom.Date),
            new OracleParameter("D_TO1",     dto.Date),
            new OracleParameter("SRC_FLAG1", OracleDbType.Varchar2) { Value = srcFlagVal },
            new OracleParameter("SRC_VAL1",  OracleDbType.Varchar2) { Value = srcVal },
            new OracleParameter("R_MIN", offset),
            new OracleParameter("R_MAX", maxRn));

            // Hạn duyệt = ngày nghỉ + số ngày khai lùi (cùng luật approval-list) — trang NV dùng để biết đơn chờ duyệt đã quá hạn chưa
            var myRules = await _timeRules.GetAllAsync();
            var myReopen = await ActiveReapproveAsync();   // HR mở ký lại -> hạn duyệt kéo dài
            foreach (var it in list.Where(x => x.FROM_DATE != null))
                it.APPROVE_UNTIL = ApproveUntil(it.FROM_DATE!.Value, myRules.TryGetValue(it.LEAVE_TYPE ?? "", out var mr) ? mr.BackDays : 0, it.REQUEST_ID ?? "", myReopen);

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
    // PUT /apiHR/Leave/update
    // ─────────────────────────────────────────────────────────────────────────
    [HttpPut("update")]
    public async Task<IActionResult> Update([FromBody] LeaveUpdateRequest model)
    {
        try
        {
            if (model == null || string.IsNullOrEmpty(model.REQUEST_ID) || string.IsNullOrEmpty(model.EMPCD))
                return Ok(new { success = false, message = "Thiếu thông tin cập nhật" });

            if (!DateTime.TryParse(model.FROM_DATE, out DateTime fromDate) ||
                !DateTime.TryParse(model.TO_DATE,   out DateTime toDate))
                return Ok(new { success = false, message = "Ngày không hợp lệ" });

            if (fromDate > toDate)
                return Ok(new { success = false, message = "Ngày kết thúc phải sau ngày bắt đầu" });

            var statusRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT R.STATUS, L.LEAVE_TYPE, L.GP_REQUEST_ID, L.GP_REQUEST_ID_RETURN, EC.CNAME
                FROM HRMS.HR_REQUEST R
                JOIN HRMS.HR_LEAVE_REQUEST L ON L.REQUEST_ID = R.REQUEST_ID
                LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = L.EMPCD
                WHERE R.REQUEST_ID = :REQUEST_ID AND L.EMPCD = :EMPCD AND L.SOURCE = 'SELF' AND ROWNUM = 1",
                r => new {
                    Status      = r["STATUS"]?.ToString(),
                    LeaveType   = r["LEAVE_TYPE"]?.ToString(),
                    GpRequestId = r["GP_REQUEST_ID"]?.ToString(),
                    GpRequestIdReturn = r["GP_REQUEST_ID_RETURN"]?.ToString(),
                    EmpName     = r["CNAME"]?.ToString() ?? ""
                },
                new OracleParameter("REQUEST_ID", model.REQUEST_ID),
                new OracleParameter("EMPCD",      model.EMPCD));

            if (statusRows.Count == 0)
                return Ok(new { success = false, message = "Không tìm thấy yêu cầu" });

            var current = statusRows[0];
            if (current.Status != "PENDING")
                return Ok(new { success = false, message = "Chỉ có thể sửa yêu cầu đang chờ duyệt" });

            string effectiveType = model.LEAVE_TYPE ?? current.LeaveType ?? "";
            // Trước đây Sửa đơn KHÔNG hề check LEAVE_TYPE hợp lệ (Submit() có check qua
            // SelfSubmitLeaveTypeCodes, Update() thì không) — gọi thẳng API có thể đổi thành mã bất
            // kỳ, kể cả mã không tồn tại/không dành cho tự nộp.
            if (!SelfSubmitLeaveTypeCodes.Contains(effectiveType))
                return Ok(new { success = false, message = "Loại nghỉ phép không hợp lệ" });

            // Re-check ĐÚNG luật báo trước như lúc Submit() — trước đây Sửa đơn không check lại,
            // NV có thể lách deadline bằng cách tạo đơn hợp lệ rồi sửa FROM_DATE về ngày đã quá hạn
            // (bug thật đã tái hiện trên data thật).
            string? dateRuleError = await ValidateSelfLeaveDateRulesAsync(model.EMPCD, effectiveType, fromDate);
            if (dateRuleError != null)
                return Ok(new { success = false, message = dateRuleError });

            // Giờ công tác tùy chọn — xem chú thích tương ứng ở Submit().
            DateTime? ctOutTime = null, ctInTime = null;
            if (effectiveType == "CT" && fromDate.Date == toDate.Date)
            {
                ctOutTime = ParseCtTime(fromDate, model.CT_OUT_TIME);
                ctInTime  = ParseCtTime(fromDate, model.CT_IN_TIME);
                if ((ctOutTime.HasValue) != (ctInTime.HasValue))
                    return Ok(new { success = false, message = "Vui lòng nhập đủ cả giờ đi và giờ về (hoặc để trống cả 2 nếu công tác cả ngày)" });
                if (ctOutTime.HasValue && ctOutTime >= ctInTime)
                    return Ok(new { success = false, message = "Giờ đi phải trước giờ về" });
            }

            // Chặn trùng ngày với đơn khác (loại trừ chính đơn đang sửa) + chặn vượt số ngày phép
            // năm còn lại — cùng lý do với Submit(): trước đây chỉ FE tự check, gọi thẳng API bỏ qua được.
            string? overlapError = await CheckSelfLeaveOverlapAsync(
                model.EMPCD, fromDate, toDate, excludeRequestId: model.REQUEST_ID,
                newLeaveType: effectiveType, newCtOut: ctOutTime, newCtIn: ctInTime);
            if (overlapError != null)
                return Ok(new { success = false, message = overlapError });

            if (effectiveType == "AL")
            {
                string? balanceError = await CheckAlBalanceAsync(model.EMPCD, model.TOTAL_DAYS, fromDate, toDate);
                if (balanceError != null)
                    return Ok(new { success = false, message = balanceError });
            }

            await _oracleService.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_LEAVE_REQUEST
                SET LEAVE_TYPE = :LEAVE_TYPE, FROM_DATE = :FROM_DATE, TO_DATE = :TO_DATE,
                    TOTAL_DAYS = :TOTAL_DAYS, REASON = :REASON,
                    CT_OUT_TIME = :CT_OUT, CT_IN_TIME = :CT_IN,
                    UPDATED_BY = :UPDATED_BY, UPDATED_DATE = SYSDATE
                WHERE REQUEST_ID = :REQUEST_ID AND EMPCD = :EMPCD",
                new OracleParameter("LEAVE_TYPE",  effectiveType),
                new OracleParameter("FROM_DATE",   fromDate),
                new OracleParameter("TO_DATE",     toDate),
                new OracleParameter("TOTAL_DAYS",  model.TOTAL_DAYS),
                new OracleParameter("REASON",      (object?)model.REASON ?? DBNull.Value),
                new OracleParameter("CT_OUT",      (object?)ctOutTime ?? DBNull.Value),
                new OracleParameter("CT_IN",       (object?)ctInTime  ?? DBNull.Value),
                new OracleParameter("UPDATED_BY",  model.EMPCD),
                new OracleParameter("REQUEST_ID",  model.REQUEST_ID),
                new OracleParameter("EMPCD",       model.EMPCD));

            await _oracleService.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_REQUEST SET UPDATED_BY = :EMPCD, UPDATED_DATE = SYSDATE
                WHERE REQUEST_ID = :REQUEST_ID",
                new OracleParameter("EMPCD",      model.EMPCD),
                new OracleParameter("REQUEST_ID", model.REQUEST_ID));

            // CT: đổi ngày (hoặc đổi loại nghỉ ra/vào CT) thì Gate Pass liên kết phải theo — số ngày
            // công tác có thể đổi giữa 1-ngày (1 GP MID) và nhiều-ngày (2 GP OUT ngày đi + IN ngày
            // về), nên xoá hẳn (các) GP cũ (chắc chắn còn PENDING, vì đơn CT còn PENDING mới sửa
            // được — GP tạo cùng lúc lúc Submit và chỉ đổi trạng thái khi đơn CT được duyệt/từ chối,
            // lúc đó Update() không chạy được nữa) rồi tạo lại mới nếu loại hiện tại vẫn là CT — đơn
            // giản hơn dò từng trường hợp chuyển đổi.
            if (current.LeaveType == "CT")
            {
                foreach (var gpId in new[] { current.GpRequestId, current.GpRequestIdReturn })
                {
                    if (string.IsNullOrEmpty(gpId)) continue;
                    await _oracleService.ExecuteNonQueryAsync(
                        "DELETE FROM HRMS.HR_GATEPASS_REQUEST WHERE REQUEST_ID = :ID",
                        new OracleParameter("ID", gpId));
                    await _oracleService.ExecuteNonQueryAsync(
                        "DELETE FROM HRMS.HR_REQUEST WHERE REQUEST_ID = :ID",
                        new OracleParameter("ID", gpId));
                }
            }

            if (effectiveType == "CT")
            {
                var (newOutId, newReturnId) = await CreateCtGatePassAsync(
                    model.EMPCD, current.EmpName, fromDate, toDate, model.EMPCD, "PENDING", null,
                    ctOutTime, ctInTime);

                await _oracleService.ExecuteNonQueryAsync(@"
                    UPDATE HRMS.HR_LEAVE_REQUEST SET GP_REQUEST_ID = :GP_ID, GP_REQUEST_ID_RETURN = :GP_ID_RETURN
                    WHERE REQUEST_ID = :REQUEST_ID",
                    new OracleParameter("GP_ID",        (object?)newOutId ?? DBNull.Value),
                    new OracleParameter("GP_ID_RETURN", (object?)newReturnId ?? DBNull.Value),
                    new OracleParameter("REQUEST_ID",   model.REQUEST_ID));
            }
            else if (current.LeaveType == "CT")
            {
                // Đổi từ CT sang loại khác — GP cũ đã xoá ở trên, dọn luôn GP_REQUEST_ID cũ trên đơn.
                await _oracleService.ExecuteNonQueryAsync(
                    "UPDATE HRMS.HR_LEAVE_REQUEST SET GP_REQUEST_ID = NULL, GP_REQUEST_ID_RETURN = NULL WHERE REQUEST_ID = :REQUEST_ID",
                    new OracleParameter("REQUEST_ID", model.REQUEST_ID));
            }

            return Ok(new { success = true, message = "Cập nhật đơn nghỉ phép thành công" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // DELETE /apiHR/Leave/delete?request_id=&empcd=
    // ─────────────────────────────────────────────────────────────────────────
    [HttpDelete("delete")]
    public async Task<IActionResult> Delete(string request_id, string empcd)
    {
        try
        {
            if (string.IsNullOrEmpty(request_id) || string.IsNullOrEmpty(empcd))
                return Ok(new { success = false, message = "Thiếu thông tin xoá" });

            var statusRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT R.STATUS, L.GP_REQUEST_ID, L.GP_REQUEST_ID_RETURN FROM HRMS.HR_REQUEST R
                JOIN HRMS.HR_LEAVE_REQUEST L ON L.REQUEST_ID = R.REQUEST_ID
                WHERE R.REQUEST_ID = :REQUEST_ID AND L.EMPCD = :EMPCD AND L.SOURCE = 'SELF' AND ROWNUM = 1",
                r => new {
                    Status      = r["STATUS"]?.ToString(),
                    GpRequestId = r["GP_REQUEST_ID"]?.ToString(),
                    GpRequestIdReturn = r["GP_REQUEST_ID_RETURN"]?.ToString()
                },
                new OracleParameter("REQUEST_ID", request_id),
                new OracleParameter("EMPCD",      empcd));

            if (statusRows.Count == 0)
                return Ok(new { success = false, message = "Không tìm thấy yêu cầu" });

            var current = statusRows[0];
            if (current.Status != "PENDING")
                return Ok(new { success = false, message = "Chỉ có thể xoá yêu cầu đang chờ duyệt" });

            await _oracleService.ExecuteNonQueryAsync(@"
                DELETE FROM HRMS.HR_LEAVE_REQUEST WHERE REQUEST_ID = :REQUEST_ID AND EMPCD = :EMPCD",
                new OracleParameter("REQUEST_ID", request_id),
                new OracleParameter("EMPCD",      empcd));

            await _oracleService.ExecuteNonQueryAsync(@"
                DELETE FROM HRMS.HR_REQUEST WHERE REQUEST_ID = :REQUEST_ID AND EMPCD = :EMPCD",
                new OracleParameter("REQUEST_ID", request_id),
                new OracleParameter("EMPCD",      empcd));

            // CT: xoá đơn thì (các) Gate Pass liên kết (còn PENDING, chưa từng đồng bộ ERP) cũng
            // phải xoá theo — tránh để lại rác không ai duyệt/từ chối được nữa. Công tác nhiều ngày
            // có 2 Gate Pass (GP_REQUEST_ID = ngày đi, GP_REQUEST_ID_RETURN = ngày về).
            foreach (var gpId in new[] { current.GpRequestId, current.GpRequestIdReturn })
            {
                if (string.IsNullOrEmpty(gpId)) continue;
                await _oracleService.ExecuteNonQueryAsync(
                    "DELETE FROM HRMS.HR_GATEPASS_REQUEST WHERE REQUEST_ID = :REQUEST_ID",
                    new OracleParameter("REQUEST_ID", gpId));
                await _oracleService.ExecuteNonQueryAsync(
                    "DELETE FROM HRMS.HR_REQUEST WHERE REQUEST_ID = :REQUEST_ID",
                    new OracleParameter("REQUEST_ID", gpId));
            }

            return Ok(new { success = true, message = "Đã xoá đơn nghỉ phép" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // POST /apiHR/Leave/confirm — worker acknowledges ASSIGNED leave notification
    // ─────────────────────────────────────────────────────────────────────────
    [HttpPost("confirm")]
    public async Task<IActionResult> Confirm([FromBody] LeaveConfirmRequest model)
    {
        try
        {
            if (model == null || string.IsNullOrEmpty(model.REQUEST_ID) || string.IsNullOrEmpty(model.EMPCD))
                return Ok(new { success = false, message = "Thiếu thông tin xác nhận" });

            var infoRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT L.CONFIRM_STATUS, R.CREATED_BY FROM HRMS.HR_REQUEST R
                JOIN HRMS.HR_LEAVE_REQUEST L ON L.REQUEST_ID = R.REQUEST_ID
                WHERE R.REQUEST_ID = :REQUEST_ID AND L.EMPCD = :EMPCD AND L.SOURCE = 'ASSIGNED' AND ROWNUM = 1",
                r => new {
                    ConfirmStatus = r["CONFIRM_STATUS"]?.ToString(),
                    Assigner      = r["CREATED_BY"]?.ToString()
                },
                new OracleParameter("REQUEST_ID", model.REQUEST_ID),
                new OracleParameter("EMPCD",      model.EMPCD));

            var info = infoRows.FirstOrDefault();
            if (info == null)
                return Ok(new { success = false, message = "Không tìm thấy lịch nghỉ được sắp" });

            if (info.ConfirmStatus == "CONFIRMED")
                return Ok(new { success = false, message = "Đã nhận thông báo rồi" });

            await _oracleService.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_LEAVE_REQUEST
                SET CONFIRM_STATUS = 'CONFIRMED', CONFIRM_DATE = SYSDATE,
                    UPDATED_BY = :UPDATED_BY, UPDATED_DATE = SYSDATE
                WHERE REQUEST_ID = :REQUEST_ID AND EMPCD = :EMPCD",
                new OracleParameter("UPDATED_BY",  model.EMPCD),
                new OracleParameter("REQUEST_ID",  model.REQUEST_ID),
                new OracleParameter("EMPCD",       model.EMPCD));

            if (!string.IsNullOrEmpty(info.Assigner))
            {
                _notiSvc.LeaveAcknowledged(info.Assigner, model.EMPCD);
            }

            return Ok(new { success = true, message = "Đã nhận thông báo lịch nghỉ phép" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // GET /apiHR/Leave/approval-list — Supervisor/Manager/Deputy/Expat duyệt SELF leave
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("approval-list")]
    public async Task<IActionResult> GetApprovalList(
        string  approver_empcd,
        string? status     = null,
        string? leave_type = null,
        string? search     = null,
        string? dept_id    = null,
        string? line_id    = null,
        string? work_id    = null,
        string? date_from  = null,
        string? date_to    = null,
        int     page       = 1,
        int     page_size  = 50)
    {
        try
        {
            if (!Helpers.OTScopeFilterHelper.IsAuthorized(approver_empcd))
                return Ok(new { success = false, message = "Chưa đăng nhập" });

            var hasSvScope = await _oracleService.ExecuteQueryAsync(
                "SELECT COUNT(*) CNT FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :SE AND ROWNUM = 1",
                r => Convert.ToInt32(r["CNT"]),
                new OracleParameter("SE", approver_empcd));

            if (hasSvScope.FirstOrDefault() == 0)
                return Ok(new { success = false, message = "Bạn chưa được phân quyền bộ phận, vui lòng liên hệ phòng Nhân sự" });

            // Công tác (CT) chỉ Manager/Expat/Admin được duyệt — lấy role của approver để filter.
            // Luôn tính ctAllowed (không chỉ khi filter leave_type=CT tường minh) — bind vào WHERE để
            // loại đơn CT khỏi list ngay cả khi approver load trang mặc định không chọn loại nghỉ
            // (bug cũ: trước đây chỉ chặn được ở nút Approve/Reject, list vẫn hiện đơn CT gây hiểu lầm).
            var approverRoles = await _oracleService.ExecuteQueryAsync(
                "SELECT NVL(RR.ROLE_NAME, '') ROLE_NAME FROM HRMS.HR_USERS UR LEFT JOIN HRMS.HR_ROLES RR ON RR.ID = UR.ROLE_ID WHERE UR.EMPCD = :EMPCD AND ROWNUM = 1",
                r => r["ROLE_NAME"]?.ToString() ?? "",
                new OracleParameter("EMPCD", approver_empcd));
            string approverRole = approverRoles.FirstOrDefault() ?? "";
            bool ctAllowed = await _approvalConfig.IsRequestTypeRoleAllowedAsync("LEAVE_CT", approverRole);
            if (leave_type == "CT" && !ctAllowed)
                return Ok(new { success = false, message = "Chỉ Manager, Expat hoặc Admin mới được duyệt công tác" });

            var scopeFilter = Helpers.OTScopeFilterHelper.ForScopeByTuple(approver_empcd, empAlias: "EC", prefix: "SV");

            int offset = (page - 1) * page_size;
            int maxRn  = offset + page_size;

            DateTime dfrom = (!string.IsNullOrEmpty(date_from) && DateTime.TryParse(date_from, out var _df)) ? _df : DateTime.Today.AddMonths(-1);
            DateTime dto   = (!string.IsNullOrEmpty(date_to)   && DateTime.TryParse(date_to,   out var _dt)) ? _dt : DateTime.Today.AddMonths(2);

            string fromSql = @"
                FROM HRMS.HR_LEAVE_REQUEST L
                JOIN HRMS.HR_REQUEST  R  ON R.REQUEST_ID = L.REQUEST_ID
                JOIN HRMS.ECM100      EC ON EC.EMPCD     = L.EMPCD
                LEFT JOIN HRMS.EAM410    B  ON B.DEPTCD = EC.DEPTCD AND B.LINECD = EC.LINECD AND B.WORKCD = EC.WORKCD
                LEFT JOIN HRMS.HR_USERS  UR ON UR.EMPCD = L.EMPCD
                LEFT JOIN HRMS.HR_ROLES  RR ON RR.ID    = UR.ROLE_ID
                LEFT JOIN HRMS.ECM100    AP ON AP.EMPCD  = R.FINAL_APPROVER";

            // Filter logic:
            //  - Non-PENDING (APPROVED/REJECTED): filter theo CREATED_DATE trong khoảng tháng
            //  - PENDING: LUÔN hiện bất kể FROM_DATE/TO_DATE đã qua hay chưa — đơn chưa được
            //    duyệt/từ chối vẫn cần ai đó xử lý, không được tự ẩn khỏi list (bug thật 2026-11-06:
            //    đơn CT đã qua ngày đi công tác nhưng chưa ai duyệt bị biến mất vĩnh viễn khỏi list
            //    vì điều kiện cũ "L.TO_DATE >= TRUNC(SYSDATE)" loại nó ra ngay khi quá hạn; ORDER BY
            //    bên dưới vốn đã có sẵn nhóm "PENDING quá hạn" (FROM_DATE < SYSDATE THEN 2) nhưng
            //    chưa bao giờ có dữ liệu tới được vì bị WHERE này chặn trước)
            string whereSql = @"
                WHERE R.REQUEST_TYPE = 'LEAVE'
                  AND L.SOURCE = 'SELF'
                  AND L.EMPCD <> :SELF_EMP
                  AND (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                  AND (
                        (R.STATUS <> 'PENDING' AND R.CREATED_DATE >= :D_FROM AND R.CREATED_DATE < :D_TO + 1)
                     OR (R.STATUS  = 'PENDING')
                  )
                  " + scopeFilter.SqlClause + @"
                  AND (L.LEAVE_TYPE != 'CT' OR :CT_ALLOWED = 1)
                  AND (:ST_FLAG   IS NULL OR R.STATUS       = :ST_VAL)
                  AND (:LT_FLAG   IS NULL OR L.LEAVE_TYPE    = :LT_VAL)
                  AND (:SRCH_FLAG IS NULL OR UPPER(L.EMPCD) LIKE :SRCH_VAL)
                  AND (:DPT_FLAG  IS NULL OR EC.DEPTCD      = :DPT_VAL)
                  AND (:LN_FLAG   IS NULL OR EC.LINECD       = :LN_VAL)
                  AND (:WK_FLAG   IS NULL OR EC.WORKCD       = :WK_VAL)";

            // Summary (4 thẻ tổng hợp) phải luôn tính trên toàn bộ status, không bị bó hẹp theo status đang filter
            string whereSqlNoStatus = @"
                WHERE R.REQUEST_TYPE = 'LEAVE'
                  AND L.SOURCE = 'SELF'
                  AND L.EMPCD <> :SELF_EMP
                  AND (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                  AND (
                        (R.STATUS <> 'PENDING' AND R.CREATED_DATE >= :D_FROM AND R.CREATED_DATE < :D_TO + 1)
                     OR (R.STATUS  = 'PENDING')
                  )
                  " + scopeFilter.SqlClause + @"
                  AND (L.LEAVE_TYPE != 'CT' OR :CT_ALLOWED = 1)
                  AND (:LT_FLAG   IS NULL OR L.LEAVE_TYPE    = :LT_VAL)
                  AND (:SRCH_FLAG IS NULL OR UPPER(L.EMPCD) LIKE :SRCH_VAL)
                  AND (:DPT_FLAG  IS NULL OR EC.DEPTCD      = :DPT_VAL)
                  AND (:LN_FLAG   IS NULL OR EC.LINECD       = :LN_VAL)
                  AND (:WK_FLAG   IS NULL OR EC.WORKCD       = :WK_VAL)";

            var baseParams = new List<OracleParameter>
            {
                // Đơn của chính mình không nằm trong trang duyệt (không tự duyệt được, cấp trên duyệt) — 26/12/2026
                new OracleParameter("SELF_EMP",  OracleDbType.Varchar2) { Value = approver_empcd },
                new OracleParameter("CT_ALLOWED", OracleDbType.Int32)   { Value = ctAllowed ? 1 : 0 },
                new OracleParameter("D_FROM",    OracleDbType.Date)     { Value = dfrom },
                new OracleParameter("D_TO",      OracleDbType.Date)     { Value = dto },
                new OracleParameter("ST_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(status)  ? null : "Y") ?? DBNull.Value },
                new OracleParameter("ST_VAL",    OracleDbType.Varchar2) { Value = (object?)status  ?? DBNull.Value },
                new OracleParameter("LT_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(leave_type) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("LT_VAL",    OracleDbType.Varchar2) { Value = (object?)leave_type ?? DBNull.Value },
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

            string sqlSummary = $@"
                SELECT COUNT(*) TOTAL,
                       SUM(CASE WHEN R.STATUS = 'PENDING'  THEN 1 ELSE 0 END) PENDING,
                       SUM(CASE WHEN R.STATUS = 'APPROVED' THEN 1 ELSE 0 END) APPROVED,
                       SUM(CASE WHEN R.STATUS = 'REJECTED' THEN 1 ELSE 0 END) REJECTED
                {fromSql}{whereSqlNoStatus}";

            var summaryParams = baseParams
                .Where(p => p.ParameterName != "ST_FLAG" && p.ParameterName != "ST_VAL")
                .Select(p => (OracleParameter)p.Clone()).ToArray();

            var summaryRows = await _oracleService.ExecuteQueryAsync(sqlSummary, r => new LeaveSummary
            {
                TOTAL    = r["TOTAL"]    == DBNull.Value ? 0 : Convert.ToInt32(r["TOTAL"]),
                PENDING  = r["PENDING"]  == DBNull.Value ? 0 : Convert.ToInt32(r["PENDING"]),
                APPROVED = r["APPROVED"] == DBNull.Value ? 0 : Convert.ToInt32(r["APPROVED"]),
                REJECTED = r["REJECTED"] == DBNull.Value ? 0 : Convert.ToInt32(r["REJECTED"])
            }, summaryParams);

            var summary = summaryRows.FirstOrDefault() ?? new LeaveSummary();

            if (summary.TOTAL == 0)
                return Ok(new { success = true, summary, total = 0, page, page_size, total_pages = 0, data = new List<LeaveListModel>() });

            string sqlData = $@"
                SELECT /*+ FIRST_ROWS({page_size}) */ * FROM (
                    SELECT T.*, ROW_NUMBER() OVER (ORDER BY CASE WHEN T.STATUS = 'PENDING' AND T.REAPPROVE_UNTIL >= TRUNC(SYSDATE) THEN -1 WHEN T.STATUS = 'PENDING' AND T.FROM_DATE >= TRUNC(SYSDATE) THEN 0 WHEN T.STATUS = 'PENDING' AND T.FROM_DATE < TRUNC(SYSDATE) THEN 2 ELSE 1 END,
                                                             CASE WHEN T.REQUESTER_ROLE = 'Expat' THEN 1 WHEN T.REQUESTER_ROLE = 'Manager' THEN 2 WHEN T.REQUESTER_ROLE = 'DeputyManager' THEN 3 WHEN T.REQUESTER_ROLE = 'Supervisor' THEN 4 WHEN T.REQUESTER_ROLE = 'HR' THEN 5 WHEN T.REQUESTER_ROLE = 'Clerk' THEN 6 WHEN T.REQUESTER_ROLE = 'Employee' THEN 7 ELSE 8 END,
                                                             T.FROM_DATE DESC) RN
                    FROM (
                        SELECT L.REQUEST_ID, L.EMPCD, EC.CNAME EMP_NAME,
                               EC.DEPTCD DEPT_ID, B.DEPTNM DEPT_NAME,
                               EC.LINECD LINE_ID, B.TEAMNM LINE_NAME,
                               EC.WORKCD WORK_ID, B.WORKNM WORK_NAME,
                               L.LEAVE_TYPE, L.SOURCE, L.FROM_DATE, L.TO_DATE, L.TOTAL_DAYS, L.REASON,
                               R.STATUS, L.CONFIRM_STATUS, L.CREATED_DATE,
                               R.FINAL_APPROVER, AP.CNAME APPROVER_NAME, R.FINAL_DATE, R.REMARK, RR.ROLE_NAME REQUESTER_ROLE,
                               L.CT_OUT_TIME, L.CT_IN_TIME, L.REAPPROVE_UNTIL
                        {fromSql}{whereSql}
                    ) T
                ) WHERE RN > :R_MIN AND RN <= :R_MAX";

            var dataParams = baseParams.Select(p => (OracleParameter)p.Clone()).ToList();
            dataParams.Add(new OracleParameter("R_MIN", offset));
            dataParams.Add(new OracleParameter("R_MAX", maxRn));

            var list = await _oracleService.ExecuteQueryAsync(sqlData, r => new LeaveListModel
            {
                REQUEST_ID     = r["REQUEST_ID"]?.ToString()   ?? "",
                EMPCD          = r["EMPCD"]?.ToString()         ?? "",
                EMP_NAME       = r["EMP_NAME"]?.ToString(),
                DEPT_ID        = r["DEPT_ID"]?.ToString(),
                DEPT_NAME      = r["DEPT_NAME"]?.ToString(),
                LINE_ID        = r["LINE_ID"]?.ToString(),
                LINE_NAME      = r["LINE_NAME"]?.ToString(),
                WORK_ID        = r["WORK_ID"]?.ToString(),
                WORK_NAME      = r["WORK_NAME"]?.ToString(),
                LEAVE_TYPE     = r["LEAVE_TYPE"]?.ToString(),
                SOURCE         = r["SOURCE"]?.ToString(),
                FROM_DATE      = r["FROM_DATE"]    == DBNull.Value ? null : Convert.ToDateTime(r["FROM_DATE"]),
                TO_DATE        = r["TO_DATE"]      == DBNull.Value ? null : Convert.ToDateTime(r["TO_DATE"]),
                TOTAL_DAYS     = r["TOTAL_DAYS"]   == DBNull.Value ? null : Convert.ToDecimal(r["TOTAL_DAYS"]),
                REASON         = r["REASON"]?.ToString(),
                STATUS         = r["STATUS"]?.ToString(),
                CONFIRM_STATUS = r["CONFIRM_STATUS"]?.ToString(),
                CREATED_DATE   = r["CREATED_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["CREATED_DATE"]),
                FINAL_APPROVER = r["FINAL_APPROVER"]?.ToString(),
                APPROVER_NAME  = r["APPROVER_NAME"]?.ToString(),
                FINAL_DATE     = r["FINAL_DATE"]   == DBNull.Value ? null : Convert.ToDateTime(r["FINAL_DATE"]),
                REMARK         = r["REMARK"]?.ToString(),
                REQUESTER_ROLE = r["REQUESTER_ROLE"]?.ToString(),
                CT_OUT_TIME    = r["CT_OUT_TIME"] == DBNull.Value ? null : Convert.ToDateTime(r["CT_OUT_TIME"]),
                CT_IN_TIME     = r["CT_IN_TIME"]  == DBNull.Value ? null : Convert.ToDateTime(r["CT_IN_TIME"])
            }, dataParams.ToArray());

            // Hạn duyệt từng đơn = ngày nghỉ + số ngày khai lùi của loại (cùng luật với Approve bên dưới)
            var approveRules = await _timeRules.GetAllAsync();
            var reopen = await ActiveReapproveAsync();   // HR mở ký lại -> quản lý duyệt được tới hạn mới
            foreach (var it in list.Where(x => x.FROM_DATE != null))
                it.APPROVE_UNTIL = ApproveUntil(it.FROM_DATE!.Value, approveRules.TryGetValue(it.LEAVE_TYPE ?? "", out var ar) ? ar.BackDays : 0, it.REQUEST_ID ?? "", reopen);
            foreach (var it in list.Where(x => x.STATUS == "PENDING"))
                if (reopen.TryGetValue(it.REQUEST_ID, out var ru)) it.REAPPROVE_UNTIL = ru.ToString("yyyy-MM-dd");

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
    // POST /apiHR/Leave/approve
    // ─────────────────────────────────────────────────────────────────────────
    [HttpPost("approve")]
    public async Task<IActionResult> Approve([FromBody] LeaveApproveRequest model)
    {
        try
        {
            if (model == null || string.IsNullOrEmpty(model.REQUEST_ID) || string.IsNullOrEmpty(model.APPROVER_EMPCD))
                return Ok(new { success = false, message = "Thiếu thông tin duyệt" });

            var approverRoleRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT RR.ROLE_NAME FROM HRMS.HR_USERS U
                LEFT JOIN HRMS.HR_ROLES RR ON RR.ID = U.ROLE_ID
                WHERE U.EMPCD = :EMPCD AND ROWNUM = 1",
                r => r["ROLE_NAME"]?.ToString(),
                new OracleParameter("EMPCD", model.APPROVER_EMPCD));

            string? approverRole = approverRoleRows.FirstOrDefault();

            if (!await _approvalConfig.HasApprovalPermissionAsync(approverRole))
                return Ok(new { success = false, message = "Bạn không có quyền phê duyệt nghỉ phép" });

            var requestInfoRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT L.EMPCD, RR.ROLE_NAME REQ_ROLE, L.LEAVE_TYPE, L.TOTAL_DAYS, L.FROM_DATE, L.TO_DATE, L.REAPPROVE_UNTIL
                FROM HRMS.HR_LEAVE_REQUEST L
                LEFT JOIN HRMS.HR_USERS UR ON UR.EMPCD = L.EMPCD
                LEFT JOIN HRMS.HR_ROLES RR ON RR.ID    = UR.ROLE_ID
                WHERE L.REQUEST_ID = :REQUEST_ID AND ROWNUM = 1",
                r => new {
                    Empcd = r["EMPCD"]?.ToString(), Role = r["REQ_ROLE"]?.ToString(), LeaveType = r["LEAVE_TYPE"]?.ToString(),
                    TotalDays = r["TOTAL_DAYS"] == DBNull.Value ? 0m : Convert.ToDecimal(r["TOTAL_DAYS"]),
                    FromDate  = Convert.ToDateTime(r["FROM_DATE"]),
                    ToDate    = Convert.ToDateTime(r["TO_DATE"]),
                    Reapprove = r["REAPPROVE_UNTIL"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["REAPPROVE_UNTIL"])
                },
                new OracleParameter("REQUEST_ID", model.REQUEST_ID));

            var requestInfo = requestInfoRows.FirstOrDefault();
            if (requestInfo == null)
                return Ok(new { success = false, message = "Không tìm thấy yêu cầu" });

            if (requestInfo.Empcd == model.APPROVER_EMPCD)
                return Ok(new { success = false, message = "Không thể tự duyệt đơn của mình" });

            if (!await _approvalConfig.CanApproveAsync(approverRole, requestInfo.Role))
                return Ok(new { success = false, message = $"Phiếu này cần {await _approvalConfig.RequiredApproverNameAsync(requestInfo.Role)} phê duyệt." });

            // Đã qua ngày nghỉ thì không cho duyệt nữa, chỉ được từ chối (yêu cầu 2026-11-23: đơn nghỉ
            // 18/7 để tới 17/11 mới duyệt, đẩy ngày nghỉ cũ vào ERP). Cùng mốc với lúc tạo đơn: ngày
            // bắt đầu trước hôm nay = quá hạn.
            // 2026-12-01 (cách 2): loại nghỉ HR cho KHAI LÙI N ngày thì vẫn được duyệt khi ngày nghỉ trễ chưa quá N ngày
            // (N = 0 như mặc định -> y luật 23/11). Áp cho mọi đơn loại đó, tính theo hôm nay.
            if (requestInfo.FromDate.Date < DateTime.Today)
            {
                int backDays = (await _timeRules.GetAsync(requestInfo.LeaveType ?? "")).BackDays;
                // HR "Yêu cầu ký lại" còn hạn -> cho duyệt dù đã quá hạn khai lùi
                if ((DateTime.Today - requestInfo.FromDate.Date).Days > backDays && !(requestInfo.Reapprove?.Date >= DateTime.Today))
                    return Ok(new { success = false, message = backDays > 0
                        ? $"Đơn nghỉ từ ngày {requestInfo.FromDate:dd/MM/yyyy} đã quá {backDays} ngày cho phép khai lùi, không thể duyệt. Nhờ HR \"Yêu cầu ký lại\" hoặc từ chối đơn này."
                        : $"Đơn nghỉ từ ngày {requestInfo.FromDate:dd/MM/yyyy} đã qua, không thể duyệt. Nhờ HR \"Yêu cầu ký lại\" hoặc từ chối đơn này." });
            }

            // Công tác (CT) chỉ Manager/Expat/Admin được duyệt — chặn hành động thật, không chỉ ẩn ở UI/list.
            if (requestInfo.LeaveType == "CT" && !await _approvalConfig.IsRequestTypeRoleAllowedAsync("LEAVE_CT", approverRole))
                return Ok(new { success = false, message = "Đơn Công tác chỉ Manager, Expat hoặc Admin mới được duyệt" });

            // Chặn duyệt vượt số ngày phép năm còn lại — re-check ngay tại thời điểm DUYỆT (không chỉ
            // lúc Submit/Update), vì NV có thể có NHIỀU đơn AL PENDING song song, mỗi đơn riêng lẻ đều
            // hợp lệ lúc nộp (LEFT_NUM chỉ trừ đơn ĐÃ duyệt/đồng bộ ERP), nhưng duyệt hết cả 2 thì
            // tổng vượt số ngày được cấp — ảnh hưởng lương thật nếu lọt qua ERP.
            bool erpDeferred = false;   // phép năm sau, NV hết phép năm nay -> duyệt trên app, ghi ERP sau 01/01
            if (requestInfo.LeaveType == "AL" && !string.IsNullOrEmpty(requestInfo.Empcd))
            {
                string? balanceError = await CheckAlBalanceAsync(requestInfo.Empcd, requestInfo.TotalDays, requestInfo.FromDate, requestInfo.ToDate);
                if (balanceError != null)
                    return Ok(new { success = false, message = balanceError + " (đơn khác của NV có thể đã được duyệt trước, làm giảm số ngày còn lại)" });

                var (erpAlError, defer) = await CheckErpAcceptsAlAsync(requestInfo.Empcd, requestInfo.FromDate, requestInfo.TotalDays);
                if (erpAlError != null)
                    return Ok(new { success = false, message = erpAlError });
                erpDeferred = defer;
            }

            int rows = await _oracleService.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_REQUEST
                SET STATUS = 'APPROVED', FINAL_APPROVER = :APPROVER, FINAL_DATE = SYSDATE,
                    REMARK = :REMARK_VAL, UPDATED_BY = :APPROVER1, UPDATED_DATE = SYSDATE
                WHERE REQUEST_ID = :REQUEST_ID AND STATUS = 'PENDING'",
                new OracleParameter("APPROVER",   model.APPROVER_EMPCD),
                new OracleParameter("REMARK_VAL", (object?)model.COMMENT ?? DBNull.Value),
                new OracleParameter("APPROVER1",  model.APPROVER_EMPCD),
                new OracleParameter("REQUEST_ID", model.REQUEST_ID));

            if (rows == 0)
                return Ok(new { success = false, message = "Không tìm thấy hoặc đã được xử lý rồi" });

            // Khai báo ở scope ngoài (method-level) để dùng được ở return cuối cùng — khối
            // if (ld != null ...) bên dưới đóng trước dòng return đó (yêu cầu 2026-09-22: FE cần
            // biết CT vừa duyệt có Gate Pass PENDING/lỗi hay không để nhắc quản lý duyệt tay).
            bool isCtApproval = false;
            bool ctGatePassOk = true;
            // Đơn CT cũ (tạo trước khi có auto-link Gate Pass) có thể không có GP_REQUEST_ID nào cả —
            // trước đây ctGatePassOk mặc định true khiến FE hiện nhầm popup xanh "đã duyệt Gate Pass"
            // dù thực ra chẳng có Gate Pass nào (review 2026-09-22). Chỉ coi is_ct đáng báo khi có ít
            // nhất 1 Gate Pass thật sự liên kết.
            bool anyGpLinked = false;

            // ERP: call SP_015_NEW after approval
            var ldRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT FROM_DATE, TO_DATE, LEAVE_TYPE, REASON, GP_REQUEST_ID, GP_REQUEST_ID_RETURN FROM HRMS.HR_LEAVE_REQUEST
                WHERE REQUEST_ID = :REQUEST_ID AND ROWNUM = 1",
                r => new {
                    FromDate    = Convert.ToDateTime(r["FROM_DATE"]),
                    ToDate      = Convert.ToDateTime(r["TO_DATE"]),
                    LeaveType   = r["LEAVE_TYPE"]?.ToString(),
                    Reason      = r["REASON"]?.ToString(),
                    GpRequestId = r["GP_REQUEST_ID"]?.ToString(),
                    GpRequestIdReturn = r["GP_REQUEST_ID_RETURN"]?.ToString()
                },
                new OracleParameter("REQUEST_ID", model.REQUEST_ID));

            var ld = ldRows.FirstOrDefault();
            if (ld != null && !string.IsNullOrEmpty(requestInfo.Empcd) && !erpDeferred)
            {
                string erpCd = ld.LeaveType switch { "AL" => "PN", "CL" => "BH", "CT" => "CT", _ => "CP" };

                var erpHolidays = (await _oracleService.ExecuteQueryAsync(
                    @"SELECT TRUNC(HUILDAY) AS HUILDAY FROM HRMS.EAM800
                      WHERE TRUNC(HUILDAY) BETWEEN TRUNC(:FROM_DATE) AND TRUNC(:TO_DATE)",
                    r => Convert.ToDateTime(r["HUILDAY"]).Date,
                    new OracleParameter { ParameterName = "FROM_DATE", OracleDbType = OracleDbType.Date, Value = ld.FromDate },
                    new OracleParameter { ParameterName = "TO_DATE",   OracleDbType = OracleDbType.Date, Value = ld.ToDate }
                )).ToHashSet();

                // NV được phép nghỉ Chủ Nhật → không skip Sunday dù nằm trong holiday. Dưỡng sức (DS)
                // tính theo ngày lịch kể cả Chủ Nhật/ngày lễ theo quy định — luôn coi như "được phép"
                // với loại này, không phụ thuộc whitelist HR_SUNDAY_LEAVE_ALLOWED (dành cho NV làm
                // ca Chủ Nhật thật, khác khái niệm với DS).
                bool isSundayAllowed = ld.LeaveType == "DS" || (await _oracleService.ExecuteQueryAsync(
                    "SELECT 1 AS X FROM HRMS.HR_SUNDAY_LEAVE_ALLOWED WHERE EMPCD = :EMPCD AND IS_ACTIVE = 1",
                    r => 1,
                    new OracleParameter("EMPCD", requestInfo.Empcd)
                )).Any();

                string? erpError = null;
                try
                {
                    // Tính remark BÊN TRONG try — nếu bước bỏ dấu (round-trip DB) lỗi, phải rơi vào
                    // đúng nhánh erpError rollback STATUS về PENDING bên dưới, không để đơn kẹt ở
                    // APPROVED mà chưa ghi ERP (STATUS đã UPDATE ở trên trước khi tới đây).
                    string erpRemark = await BuildErpRemarkAsync(ld.LeaveType ?? "", ld.Reason, isAssignFlow: false);

                    for (var day = ld.FromDate.Date; day <= ld.ToDate.Date; day = day.AddDays(1))
                    {
                        if (erpHolidays.Contains(day)
                            && !(day.DayOfWeek == DayOfWeek.Sunday && isSundayAllowed))
                            continue;

                        // SP_015_NEW hardcode bỏ Chủ Nhật. Với NV trong whitelist (HR_SUNDAY_LEAVE_ALLOWED),
                        // dùng SP_015_FORHRAPP riêng cho ngày Chủ Nhật (do sếp viết).
                        string spName = (day.DayOfWeek == DayOfWeek.Sunday && isSundayAllowed)
                            ? "HRMS.SP_015_FORHRAPP"
                            : "HRMS.SP_015_NEW";

                        await _oracleService.ExecuteProcedureAsync(spName,
                            new OracleParameter("AS_EMPCD",   requestInfo.Empcd),
                            new OracleParameter("AS_LEAVECD", erpCd),
                            new OracleParameter { ParameterName = "AD_ST_DAT", OracleDbType = OracleDbType.Date, Value = day },
                            new OracleParameter { ParameterName = "AD_ED_DAT", OracleDbType = OracleDbType.Date, Value = day },
                            new OracleParameter("AS_IN_ID",   model.APPROVER_EMPCD),
                            new OracleParameter("AS_REMAR",   erpRemark));
                    }

                    await _oracleService.ExecuteNonQueryAsync(
                        "UPDATE HRMS.EFM410 SET APPROVED_BY = :APPROVED_BY WHERE EMPCD = :EMPCD AND FR_DAT BETWEEN :FR_DAT AND :TO_DAT",
                        new OracleParameter("APPROVED_BY", model.APPROVER_EMPCD),
                        new OracleParameter("EMPCD",       requestInfo.Empcd),
                        new OracleParameter { ParameterName = "FR_DAT", OracleDbType = OracleDbType.Date, Value = ld.FromDate },
                        new OracleParameter { ParameterName = "TO_DAT", OracleDbType = OracleDbType.Date, Value = ld.ToDate });
                }
                catch (Exception ex) { erpError = ex.Message; }

                if (erpError != null)
                {
                    // ERP fail → rollback HR_REQUEST về PENDING để HR thấy đỏ và retry
                    await _oracleService.ExecuteNonQueryAsync(@"
                        UPDATE HRMS.HR_REQUEST
                        SET STATUS = 'PENDING', FINAL_APPROVER = NULL, FINAL_DATE = NULL,
                            REMARK = NULL, UPDATED_BY = NULL, UPDATED_DATE = NULL
                        WHERE REQUEST_ID = :REQUEST_ID",
                        new OracleParameter("REQUEST_ID", model.REQUEST_ID));
                    return Ok(new { success = false, message = "Insert ERP thất bại, phiếu đã trả về PENDING. Chi tiết: " + erpError });
                }

                // CT: duyệt luôn Gate Pass liên kết (được tạo PENDING lúc Submit) + đồng bộ ERP —
                // công tác nhiều ngày có 2 Gate Pass (GP_REQUEST_ID = ngày đi, GP_REQUEST_ID_RETURN
                // = ngày về), công tác 1 ngày chỉ có GP_REQUEST_ID (GP_REQUEST_ID_RETURN null) —
                // lặp qua từng ID không rỗng, dùng đúng 1 PL/SQL block UPDATE + SP_INSERT_GATE_PASS
                // như GatePassController.Approve() (KHÔNG gọi SP rời qua ExecuteProcedureAsync như
                // bản đầu — đã verify thật: SP tự TO_DATE(P_DAT,'YYYYMMDD') rồi ghi ngược vào cột DAT
                // (VARCHAR2) theo NLS_DATE_FORMAT hiện tại của session; thiếu ALTER SESSION ép
                // 'YYYYMMDD' → DAT bị lưu sai định dạng kiểu '27-AUG-26' thay vì '20260827', phá
                // hỏng mọi query/báo cáo dựa vào DAT).
                // Không rollback đơn CT nếu bước này lỗi — đơn nghỉ đã ghi ERP thành công ở trên,
                // Gate Pass chỉ là phụ trợ; lỗi sẽ được báo qua message để HR retry duyệt GP riêng.
                if (ld.LeaveType == "CT")
                {
                    isCtApproval = true;
                    foreach (var gpId in new[] { ld.GpRequestId, ld.GpRequestIdReturn })
                    {
                        if (string.IsNullOrEmpty(gpId)) continue;
                    try
                    {
                        string gpPlsql = @"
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
        UPDATED_BY = :APPROVER, UPDATED_DATE = SYSDATE
    WHERE REQUEST_ID = :GP_REQUEST_ID AND STATUS = 'PENDING';

    v_rows := SQL%ROWCOUNT;
    :ROW_COUNT := v_rows;

    IF v_rows > 0 THEN
        SELECT R.EMPCD, G.GP_TYPE, G.OUT_TIME, G.IN_TIME
        INTO v_empcd, v_gp_type, v_out_dt, v_in_dt
        FROM HRMS.HR_REQUEST R
        JOIN HRMS.HR_GATEPASS_REQUEST G ON G.REQUEST_ID = R.REQUEST_ID
        WHERE R.REQUEST_ID = :GP_REQUEST_ID;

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
    END IF;

    EXECUTE IMMEDIATE 'ALTER SESSION SET NLS_DATE_FORMAT = ''' || v_nls_fmt || '''';
EXCEPTION WHEN OTHERS THEN
    EXECUTE IMMEDIATE 'ALTER SESSION SET NLS_DATE_FORMAT = ''' || v_nls_fmt || '''';
    RAISE;
END;";

                        var gpApprover  = new OracleParameter("APPROVER",      model.APPROVER_EMPCD);
                        var gpReqId     = new OracleParameter("GP_REQUEST_ID", gpId);
                        var gpRowCount  = new OracleParameter("ROW_COUNT", OracleDbType.Int32) { Direction = System.Data.ParameterDirection.Output };

                        await _oracleService.ExecuteNonQueryAsync(gpPlsql, gpApprover, gpReqId, gpRowCount);
                    }
                    catch { /* Gate Pass phụ trợ — lỗi ở đây không rollback đơn CT đã duyệt thành công */ }
                    }

                    // Đọc lại trạng thái thật sau khi thử duyệt — catch{} phía trên nuốt lỗi nên
                    // không thể tin ROW_COUNT/không có exception là đã chắc chắn thành công (yêu cầu
                    // 2026-09-22: FE cần biết chính xác để nhắc HR/quản lý duyệt tay lại nếu còn PENDING).
                    foreach (var gpId in new[] { ld.GpRequestId, ld.GpRequestIdReturn })
                    {
                        if (string.IsNullOrEmpty(gpId)) continue;
                        anyGpLinked = true;
                        var gpStatusRows = await _oracleService.ExecuteQueryAsync(
                            "SELECT STATUS FROM HRMS.HR_REQUEST WHERE REQUEST_ID = :ID",
                            r => r["STATUS"]?.ToString(),
                            new OracleParameter("ID", gpId));
                        if (gpStatusRows.FirstOrDefault() != "APPROVED") ctGatePassOk = false;
                    }
                }
            }

            if (!string.IsNullOrEmpty(requestInfo.Empcd))
            {
                _notiSvc.LeaveApproved(requestInfo.Empcd, model.APPROVER_EMPCD);
            }

            // Invalidate Home summary cache của approver — số pending vừa giảm 1
            _homeSummarySvc.InvalidateFor(model.APPROVER_EMPCD);

            return Ok(new { success = true,
                            message = erpDeferred ? "Đã duyệt đơn nghỉ phép. " + DeferredAlNote(requestInfo.FromDate) : "Đã duyệt đơn nghỉ phép",
                            is_ct = isCtApproval && anyGpLinked, ct_gate_pass_ok = ctGatePassOk });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // POST /apiHR/Leave/reject
    // ─────────────────────────────────────────────────────────────────────────
    [HttpPost("reject")]
    public async Task<IActionResult> Reject([FromBody] LeaveApproveRequest model)
    {
        try
        {
            if (model == null || string.IsNullOrEmpty(model.REQUEST_ID) || string.IsNullOrEmpty(model.APPROVER_EMPCD))
                return Ok(new { success = false, message = "Thiếu thông tin từ chối" });

            var rejectRoleRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT RR.ROLE_NAME FROM HRMS.HR_USERS U
                LEFT JOIN HRMS.HR_ROLES RR ON RR.ID = U.ROLE_ID
                WHERE U.EMPCD = :EMPCD AND ROWNUM = 1",
                r => r["ROLE_NAME"]?.ToString(),
                new OracleParameter("EMPCD", model.APPROVER_EMPCD));

            string? rejectRole = rejectRoleRows.FirstOrDefault();

            if (!await _approvalConfig.HasApprovalPermissionAsync(rejectRole))
                return Ok(new { success = false, message = "Bạn không có quyền từ chối nghỉ phép" });

            var rejectInfoRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT L.EMPCD, RR.ROLE_NAME REQ_ROLE, L.LEAVE_TYPE, L.GP_REQUEST_ID, L.GP_REQUEST_ID_RETURN
                FROM HRMS.HR_LEAVE_REQUEST L
                LEFT JOIN HRMS.HR_USERS UR ON UR.EMPCD = L.EMPCD
                LEFT JOIN HRMS.HR_ROLES RR ON RR.ID    = UR.ROLE_ID
                WHERE L.REQUEST_ID = :REQUEST_ID AND ROWNUM = 1",
                r => new {
                    Empcd       = r["EMPCD"]?.ToString(),
                    Role        = r["REQ_ROLE"]?.ToString(),
                    LeaveType   = r["LEAVE_TYPE"]?.ToString(),
                    GpRequestId = r["GP_REQUEST_ID"]?.ToString(),
                    GpRequestIdReturn = r["GP_REQUEST_ID_RETURN"]?.ToString()
                },
                new OracleParameter("REQUEST_ID", model.REQUEST_ID));

            var rejectInfo = rejectInfoRows.FirstOrDefault();
            if (rejectInfo == null)
                return Ok(new { success = false, message = "Không tìm thấy yêu cầu" });

            if (rejectInfo.Empcd == model.APPROVER_EMPCD)
                return Ok(new { success = false, message = "Không thể tự từ chối đơn của mình" });

            if (!await _approvalConfig.CanApproveAsync(rejectRole, rejectInfo.Role))
                return Ok(new { success = false, message = $"Phiếu này cần {await _approvalConfig.RequiredApproverNameAsync(rejectInfo.Role)} xử lý." });

            // Công tác (CT) chỉ Manager/Expat/Admin được từ chối — chặn hành động thật.
            if (rejectInfo.LeaveType == "CT" && !await _approvalConfig.IsRequestTypeRoleAllowedAsync("LEAVE_CT", rejectRole))
                return Ok(new { success = false, message = "Đơn Công tác chỉ Manager, Expat hoặc Admin mới được xử lý" });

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

            // CT: từ chối luôn (các) Gate Pass liên kết (đang PENDING) — NV không còn được cấp
            // quyền ra cổng cho chuyến công tác đã bị từ chối. Công tác nhiều ngày có 2 Gate Pass
            // (GP_REQUEST_ID = ngày đi, GP_REQUEST_ID_RETURN = ngày về).
            if (rejectInfo.LeaveType == "CT")
            {
                foreach (var gpId in new[] { rejectInfo.GpRequestId, rejectInfo.GpRequestIdReturn })
                {
                    if (string.IsNullOrEmpty(gpId)) continue;
                    try
                    {
                        await _oracleService.ExecuteNonQueryAsync(@"
                            UPDATE HRMS.HR_REQUEST
                            SET STATUS = 'REJECTED', FINAL_APPROVER = :APPROVER, FINAL_DATE = SYSDATE,
                                UPDATED_BY = :APPROVER1, UPDATED_DATE = SYSDATE
                            WHERE REQUEST_ID = :REQUEST_ID AND STATUS = 'PENDING'",
                            new OracleParameter("APPROVER",   model.APPROVER_EMPCD),
                            new OracleParameter("APPROVER1",  model.APPROVER_EMPCD),
                            new OracleParameter("REQUEST_ID", gpId));
                    }
                    catch { /* best-effort — đơn CT đã từ chối thành công dù bước này lỗi */ }
                }
            }

            if (!string.IsNullOrEmpty(rejectInfo.Empcd))
            {
                _notiSvc.LeaveRejected(rejectInfo.Empcd, model.APPROVER_EMPCD);
            }

            // Invalidate Home summary cache của approver
            _homeSummarySvc.InvalidateFor(model.APPROVER_EMPCD);

            return Ok(new { success = true, message = "Đã từ chối đơn nghỉ phép" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // POST /apiHR/Leave/assign — Supervisor/Deputy/Manager sắp lịch AL cho worker(s)
    // ─────────────────────────────────────────────────────────────────────────
    [HttpPost("assign")]
    public async Task<IActionResult> Assign([FromBody] LeaveAssignRequest model)
    {
        try
        {
            if (model == null || string.IsNullOrEmpty(model.ASSIGNER_EMPCD))
                return Ok(new { success = false, message = "Thiếu thông tin người sắp lịch" });

            if (model.TARGET_EMPCDS == null || model.TARGET_EMPCDS.Count == 0)
                return Ok(new { success = false, message = "Chưa chọn nhân viên" });

            if (!DateTime.TryParse(model.FROM_DATE, out DateTime fromDate) ||
                !DateTime.TryParse(model.TO_DATE,   out DateTime toDate))
                return Ok(new { success = false, message = "Ngày không hợp lệ" });

            if (fromDate > toDate)
                return Ok(new { success = false, message = "Ngày kết thúc phải sau ngày bắt đầu" });

            if (fromDate.Date <= DateTime.Today)
                return Ok(new { success = false, message = "Chỉ được sắp lịch từ ngày mai trở đi" });

            if (model.TOTAL_DAYS <= 0)
                return Ok(new { success = false, message = "Số ngày nghỉ không hợp lệ" });

            if (string.IsNullOrEmpty(model.LEAVE_TYPE) || !SupervisorAssignTypes.Contains(model.LEAVE_TYPE))
                model.LEAVE_TYPE = "AL";

            if (model.LEAVE_TYPE != "AL" && string.IsNullOrWhiteSpace(model.REASON))
                return Ok(new { success = false, message = "Vui lòng nhập lý do nghỉ" });

            var assignerRoleRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT RR.ROLE_NAME FROM HRMS.HR_USERS U
                LEFT JOIN HRMS.HR_ROLES RR ON RR.ID = U.ROLE_ID
                WHERE U.EMPCD = :EMPCD AND ROWNUM = 1",
                r => r["ROLE_NAME"]?.ToString(),
                new OracleParameter("EMPCD", model.ASSIGNER_EMPCD));

            string? assignerRole = assignerRoleRows.FirstOrDefault();

            if (!await _approvalConfig.HasApprovalPermissionAsync(assignerRole) ||
                string.Equals(assignerRole, "Expat", StringComparison.OrdinalIgnoreCase))
                return Ok(new { success = false, message = "Bạn không có quyền sắp lịch nghỉ" });

            var results   = new List<object>();
            int successCt = 0;

            foreach (var targetEmpcd in model.TARGET_EMPCDS)
            {
                try
                {
                    // Không cho Quản lý/Supervisor tự sắp lịch nghỉ cho chính mình — phải tự nộp đơn
                    // (Submit) như nhân viên thường, tránh tự cấp phép nghỉ không qua ai kiểm soát.
                    if (string.Equals(targetEmpcd, model.ASSIGNER_EMPCD, StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add(new { empcd = targetEmpcd, success = false, message = "Không thể tự sắp lịch nghỉ cho chính mình" });
                        continue;
                    }

                    // Phép năm của năm sau: ERP bỏ qua êm nếu NV đã hết phép năm nay (xem CheckErpAcceptsAlAsync)
                    bool erpDeferred = false;   // phép năm sau, NV hết phép năm nay -> sắp lịch trên app, ghi ERP sau 01/01
                    if (model.LEAVE_TYPE == "AL")
                    {
                        var (erpAlError, defer) = await CheckErpAcceptsAlAsync(targetEmpcd, fromDate, model.TOTAL_DAYS);
                        if (erpAlError != null)
                        {
                            results.Add(new { empcd = targetEmpcd, success = false, message = erpAlError });
                            continue;
                        }
                        erpDeferred = defer;
                    }

                    // Chặn sắp lịch trùng (bug thật 2026-11-11: bấm Sắp lịch nhiều lần cho cùng NV/
                    // cùng ngày tạo ra nhiều đơn ASSIGNED chồng nhau — ERP chỉ nhận được lần đầu, các
                    // lần sau bị SP_015_NEW từ chối âm thầm vì trùng ngày, MySamho/ERP lệch dữ liệu).
                    // Port y hệt logic đã có sẵn ở AdminAssign (dòng ~3695) để 2 endpoint nhất quán.
                    var dupRows = await _oracleService.ExecuteQueryAsync(@"
                        SELECT R.STATUS, L.LEAVE_TYPE, L.FROM_DATE, L.TO_DATE
                        FROM HRMS.HR_REQUEST R
                        JOIN HRMS.HR_LEAVE_REQUEST L ON L.REQUEST_ID = R.REQUEST_ID
                        WHERE L.EMPCD = :EMPCD AND R.REQUEST_TYPE = 'LEAVE' AND R.STATUS != 'REJECTED'
                          AND L.FROM_DATE <= :TO_DATE AND L.TO_DATE >= :FROM_DATE",
                        r => new { Status = r["STATUS"]?.ToString(),
                                   FromDate = Convert.ToDateTime(r["FROM_DATE"]), ToDate = Convert.ToDateTime(r["TO_DATE"]) },
                        new OracleParameter("EMPCD", targetEmpcd),
                        new OracleParameter("FROM_DATE", OracleDbType.Date) { Value = fromDate },
                        new OracleParameter("TO_DATE",   OracleDbType.Date) { Value = toDate });

                    var dup = dupRows.FirstOrDefault();
                    if (dup != null)
                    {
                        results.Add(new { empcd = targetEmpcd, success = false,
                            message = $"NV đã có đơn nghỉ trùng khoảng ngày này (trạng thái: {dup.Status}) — bỏ qua, không tạo thêm" });
                        continue;
                    }

                    var empRows = await _oracleService.ExecuteQueryAsync(
                        "SELECT CNAME FROM HRMS.ECM100 WHERE EMPCD = :EMPCD AND ROWNUM = 1",
                        r => r["CNAME"]?.ToString(),
                        new OracleParameter("EMPCD", targetEmpcd));

                    string empName = empRows.FirstOrDefault() ?? "";

                    await _oracleService.ExecuteNonQueryAsync(@"
                        INSERT INTO HRMS.HR_REQUEST
                            (REQUEST_TYPE, EMPCD, EMP_NAME, REQUEST_DATE, STATUS, CREATED_BY, CREATED_DATE)
                        VALUES ('LEAVE', :EMPCD, :EMP_NAME, SYSDATE, 'ASSIGNED', :CREATED_BY, SYSDATE)",
                        new OracleParameter("EMPCD",      targetEmpcd),
                        new OracleParameter("EMP_NAME",   empName),
                        new OracleParameter("CREATED_BY", model.ASSIGNER_EMPCD));

                    var reqIds = await _oracleService.ExecuteQueryAsync(@"
                        SELECT REQUEST_ID FROM (
                            SELECT REQUEST_ID FROM HRMS.HR_REQUEST
                            WHERE EMPCD = :EMPCD AND REQUEST_TYPE = 'LEAVE' AND STATUS = 'ASSIGNED'
                              AND TRUNC(CREATED_DATE) = TRUNC(SYSDATE)
                            ORDER BY CREATED_DATE DESC
                        ) WHERE ROWNUM = 1",
                        r => r["REQUEST_ID"]?.ToString(),
                        new OracleParameter("EMPCD", targetEmpcd));

                    if (reqIds.Count == 0 || string.IsNullOrEmpty(reqIds[0]))
                    {
                        results.Add(new { empcd = targetEmpcd, success = false, message = "Lỗi tạo REQUEST_ID" });
                        continue;
                    }

                    string requestId = reqIds[0]!;

                    await _oracleService.ExecuteNonQueryAsync(@"
                        INSERT INTO HRMS.HR_LEAVE_REQUEST
                            (REQUEST_ID, EMPCD, LEAVE_TYPE, FROM_DATE, TO_DATE, TOTAL_DAYS, REASON, CREATED_DATE, SOURCE)
                        VALUES (:REQUEST_ID, :EMPCD, :LEAVE_TYPE, :FROM_DATE, :TO_DATE, :TOTAL_DAYS, :REASON, SYSDATE, 'ASSIGNED')",
                        new OracleParameter("REQUEST_ID", requestId),
                        new OracleParameter("EMPCD",      targetEmpcd),
                        new OracleParameter("LEAVE_TYPE", model.LEAVE_TYPE),
                        new OracleParameter("FROM_DATE",  fromDate),
                        new OracleParameter("TO_DATE",    toDate),
                        new OracleParameter("TOTAL_DAYS", model.TOTAL_DAYS),
                        new OracleParameter("REASON",     (object?)model.REASON ?? DBNull.Value));

                    // ERP: call SP_015_NEW immediately after assign (no worker confirm needed)
                    string erpCd     = model.LEAVE_TYPE switch { "AL" => "PN", "CL" => "BH", "CT" => "CT", _ => "CP" };
                    string erpRemark = await BuildErpRemarkAsync(model.LEAVE_TYPE, model.REASON, isAssignFlow: true);
                    var erpHolidays = (await _oracleService.ExecuteQueryAsync(
                        @"SELECT TRUNC(HUILDAY) AS HUILDAY FROM HRMS.EAM800
                          WHERE TRUNC(HUILDAY) BETWEEN TRUNC(:FROM_DATE) AND TRUNC(:TO_DATE)",
                        r => Convert.ToDateTime(r["HUILDAY"]).Date,
                        new OracleParameter { ParameterName = "FROM_DATE", OracleDbType = OracleDbType.Date, Value = fromDate },
                        new OracleParameter { ParameterName = "TO_DATE",   OracleDbType = OracleDbType.Date, Value = toDate }
                    )).ToHashSet();

                    // Dưỡng sức (DS) tính theo ngày lịch kể cả Chủ Nhật/ngày lễ — luôn coi như "được phép".
                    bool isSundayAllowed = model.LEAVE_TYPE == "DS" || (await _oracleService.ExecuteQueryAsync(
                        "SELECT 1 AS X FROM HRMS.HR_SUNDAY_LEAVE_ALLOWED WHERE EMPCD = :EMPCD AND IS_ACTIVE = 1",
                        r => 1,
                        new OracleParameter("EMPCD", targetEmpcd)
                    )).Any();
                    string? erpSyncError = null;
                    // Phép năm sau chờ 01/01 (erpDeferred): chưa gọi SP, HR khôi phục ở Leave/ErpAbsentManage sau
                    if (!erpDeferred) try
                    {
                        for (var day = fromDate.Date; day <= toDate.Date; day = day.AddDays(1))
                        {
                            if (erpHolidays.Contains(day)
                                && !(day.DayOfWeek == DayOfWeek.Sunday && isSundayAllowed))
                                continue;

                            // SP_015_NEW skip Chủ Nhật → dùng SP_015_FORHRAPP cho NV whitelist
                            string spName = (day.DayOfWeek == DayOfWeek.Sunday && isSundayAllowed)
                                ? "HRMS.SP_015_FORHRAPP"
                                : "HRMS.SP_015_NEW";

                            await _oracleService.ExecuteProcedureAsync(spName,
                                new OracleParameter("AS_EMPCD",   targetEmpcd),
                                new OracleParameter("AS_LEAVECD", erpCd),
                                new OracleParameter { ParameterName = "AD_ST_DAT", OracleDbType = OracleDbType.Date, Value = day },
                                new OracleParameter { ParameterName = "AD_ED_DAT", OracleDbType = OracleDbType.Date, Value = day },
                                new OracleParameter("AS_IN_ID",   model.ASSIGNER_EMPCD),
                                new OracleParameter("AS_REMAR",   erpRemark));
                        }

                        await _oracleService.ExecuteNonQueryAsync(
                            "UPDATE HRMS.EFM410 SET APPROVED_BY = :APPROVED_BY WHERE EMPCD = :EMPCD AND FR_DAT BETWEEN :FR_DAT AND :TO_DAT",
                            new OracleParameter("APPROVED_BY", model.ASSIGNER_EMPCD),
                            new OracleParameter("EMPCD",       targetEmpcd),
                            new OracleParameter { ParameterName = "FR_DAT", OracleDbType = OracleDbType.Date, Value = fromDate },
                            new OracleParameter { ParameterName = "TO_DAT", OracleDbType = OracleDbType.Date, Value = toDate });
                        erpSyncError = null;
                    }
                    catch (Exception erpEx)
                    {
                        // TRƯỚC ĐÂY nuốt lỗi hoàn toàn (catch rỗng) — đơn vẫn tạo "thành công" trong app
                        // nhưng ERP âm thầm không có, không ai biết cho tới khi NV/HR phát hiện lệch dữ
                        // liệu (bug thật 2026-11-11). Giờ vẫn KHÔNG rollback đơn app (đồng bộ ERP chỉ là
                        // phụ trợ, đơn vẫn có giá trị để quản lý theo dõi/sắp lịch), nhưng phải báo rõ
                        // cho người sắp lịch biết để tự xử lý tay bên ERP nếu cần.
                        erpSyncError = erpEx.Message;
                    }

                    string leaveTypeName = NewLeaveTypeNames.GetValueOrDefault(model.LEAVE_TYPE, model.LEAVE_TYPE);
                    _notiSvc.LeaveAssigned(targetEmpcd, model.ASSIGNER_EMPCD, leaveTypeName, fromDate, toDate);

                    results.Add(erpSyncError == null
                        ? new { empcd = targetEmpcd, success = true, request_id = requestId, message = erpDeferred ? DeferredAlNote(fromDate) : (string?)null }
                        : new { empcd = targetEmpcd, success = true, request_id = requestId, message = (string?)$"Đã sắp lịch nhưng đồng bộ ERP thất bại: {erpSyncError} — cần tự cập nhật ERP tay." });
                    successCt++;
                }
                catch (Exception ex)
                {
                    results.Add(new { empcd = targetEmpcd, success = false, message = ex.Message });
                }
            }

            return Ok(new
            {
                success = successCt > 0,
                message = $"Đã sắp lịch cho {successCt}/{model.TARGET_EMPCDS.Count} nhân viên",
                results
            });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // GET /apiHR/Leave/team-schedule?approver_empcd=&month=&year=
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("team-schedule")]
    public async Task<IActionResult> GetTeamSchedule(
        string  approver_empcd,
        int?    month = null,
        int?    year  = null)
    {
        try
        {
            if (!Helpers.OTScopeFilterHelper.IsAuthorized(approver_empcd))
                return Ok(new { success = false, message = "Chưa đăng nhập" });

            var hasSvScope = await _oracleService.ExecuteQueryAsync(
                "SELECT COUNT(*) CNT FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :SE AND ROWNUM = 1",
                r => Convert.ToInt32(r["CNT"]),
                new OracleParameter("SE", approver_empcd));

            if (hasSvScope.FirstOrDefault() == 0)
                return Ok(new { success = false, message = "Bạn chưa được phân quyền bộ phận, vui lòng liên hệ phòng Nhân sự" });

            int m = month ?? DateTime.Today.Month;
            int y = year  ?? DateTime.Today.Year;
            DateTime dfrom = new DateTime(y, m, 1);
            DateTime dto   = dfrom.AddMonths(1).AddDays(-1);

            var scopeFilter = Helpers.OTScopeFilterHelper.ForScopeByTuple(approver_empcd, empAlias: "EC", prefix: "TS");

            string sql = $@"
                SELECT L.REQUEST_ID, L.EMPCD, EC.CNAME EMP_NAME,
                       L.LEAVE_TYPE, L.SOURCE, L.FROM_DATE, L.TO_DATE, L.TOTAL_DAYS,
                       R.STATUS, L.CONFIRM_STATUS,
                       B.DEPTNM DEPT_NAME, B.TEAMNM LINE_NAME, B.WORKNM WORK_NAME,
                       CASE WHEN L.SOURCE = 'ASSIGNED' THEN CB.FULL_NAME ELSE AP.FULL_NAME END APPROVED_BY,
                       CASE WHEN L.SOURCE = 'ASSIGNED' THEN R.CREATED_DATE ELSE R.FINAL_DATE END APPROVED_DATE
                FROM HRMS.HR_LEAVE_REQUEST L
                JOIN HRMS.HR_REQUEST  R  ON R.REQUEST_ID = L.REQUEST_ID
                JOIN HRMS.ECM100      EC ON EC.EMPCD     = L.EMPCD
                LEFT JOIN HRMS.EAM410   B  ON B.DEPTCD = EC.DEPTCD AND B.LINECD = EC.LINECD AND B.WORKCD = EC.WORKCD
                LEFT JOIN HRMS.HR_USERS AP ON AP.EMPCD = R.FINAL_APPROVER
                LEFT JOIN HRMS.HR_USERS CB ON CB.EMPCD = R.CREATED_BY
                WHERE R.REQUEST_TYPE = 'LEAVE'
                  AND (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                  AND L.FROM_DATE <= :D_TO AND L.TO_DATE >= :D_FROM
                  AND (
                      (L.SOURCE = 'SELF'     AND R.STATUS = 'APPROVED') OR
                      (L.SOURCE = 'ASSIGNED')
                  )
                  {scopeFilter.SqlClause}
                ORDER BY L.FROM_DATE, L.EMPCD";

            var p = new List<OracleParameter>
            {
                new OracleParameter("D_FROM", OracleDbType.Date) { Value = dfrom },
                new OracleParameter("D_TO",   OracleDbType.Date) { Value = dto }
            };
            p.AddRange(scopeFilter.Params);

            var list = await _oracleService.ExecuteQueryAsync(sql, r => new LeaveScheduleModel
            {
                REQUEST_ID     = r["REQUEST_ID"]?.ToString()  ?? "",
                EMPCD          = r["EMPCD"]?.ToString()        ?? "",
                EMP_NAME       = r["EMP_NAME"]?.ToString(),
                LEAVE_TYPE     = r["LEAVE_TYPE"]?.ToString(),
                SOURCE         = r["SOURCE"]?.ToString(),
                FROM_DATE      = r["FROM_DATE"]    == DBNull.Value ? null : Convert.ToDateTime(r["FROM_DATE"]),
                TO_DATE        = r["TO_DATE"]      == DBNull.Value ? null : Convert.ToDateTime(r["TO_DATE"]),
                TOTAL_DAYS     = r["TOTAL_DAYS"]   == DBNull.Value ? null : Convert.ToDecimal(r["TOTAL_DAYS"]),
                STATUS         = r["STATUS"]?.ToString(),
                CONFIRM_STATUS = r["CONFIRM_STATUS"]?.ToString(),
                DEPT_NAME      = r["DEPT_NAME"]?.ToString(),
                LINE_NAME      = r["LINE_NAME"]?.ToString(),
                WORK_NAME      = r["WORK_NAME"]?.ToString(),
                APPROVED_BY    = r["APPROVED_BY"]?.ToString(),
                APPROVED_DATE  = r["APPROVED_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["APPROVED_DATE"])
            }, p.ToArray());

            return Ok(new { success = true, month = m, year = y, total = list.Count, data = list });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // GET /apiHR/Leave/my-assignments — Supervisor xem lịch mình đã sắp
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("my-assignments")]
    public async Task<IActionResult> GetMyAssignments(
        string  assigner_empcd,
        string? status    = null,
        string? search    = null,
        string? date_from = null,
        string? date_to   = null,
        int     page      = 1,
        int     page_size = 20)
    {
        try
        {
            if (string.IsNullOrEmpty(assigner_empcd))
                return Ok(new { success = false, message = "Thiếu mã người sắp lịch" });

            int offset = (page - 1) * page_size;
            int maxRn  = offset + page_size;

            DateTime dfrom = (!string.IsNullOrEmpty(date_from) && DateTime.TryParse(date_from, out var _df)) ? _df : DateTime.Today.AddMonths(-3);
            DateTime dto   = (!string.IsNullOrEmpty(date_to)   && DateTime.TryParse(date_to,   out var _dt)) ? _dt : DateTime.Today.AddMonths(3);

            string fromSql = @"
                FROM HRMS.HR_LEAVE_REQUEST L
                JOIN HRMS.HR_REQUEST  R  ON R.REQUEST_ID = L.REQUEST_ID
                JOIN HRMS.ECM100      EC ON EC.EMPCD     = L.EMPCD
                LEFT JOIN HRMS.EAM410 B  ON B.DEPTCD = EC.DEPTCD AND B.LINECD = EC.LINECD AND B.WORKCD = EC.WORKCD";

            string whereSql = @"
                WHERE R.REQUEST_TYPE = 'LEAVE'
                  AND L.SOURCE       = 'ASSIGNED'
                  AND R.CREATED_BY   = :ASSIGNER
                  AND L.FROM_DATE BETWEEN :D_FROM AND :D_TO
                  AND (:ST_FLAG   IS NULL OR R.STATUS       = :ST_VAL)
                  AND (:SRCH_FLAG IS NULL OR UPPER(L.EMPCD) LIKE :SRCH_VAL)";

            // Summary (3 thẻ tổng hợp) phải luôn tính trên toàn bộ status, không bị bó hẹp theo status đang filter
            string whereSqlNoStatus = @"
                WHERE R.REQUEST_TYPE = 'LEAVE'
                  AND L.SOURCE       = 'ASSIGNED'
                  AND R.CREATED_BY   = :ASSIGNER
                  AND L.FROM_DATE BETWEEN :D_FROM AND :D_TO
                  AND (:SRCH_FLAG IS NULL OR UPPER(L.EMPCD) LIKE :SRCH_VAL)";

            var baseParams = new List<OracleParameter>
            {
                new OracleParameter("ASSIGNER",  OracleDbType.Varchar2) { Value = assigner_empcd },
                new OracleParameter("D_FROM",    OracleDbType.Date)     { Value = dfrom },
                new OracleParameter("D_TO",      OracleDbType.Date)     { Value = dto },
                new OracleParameter("ST_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(status) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("ST_VAL",    OracleDbType.Varchar2) { Value = (object?)status ?? DBNull.Value },
                new OracleParameter("SRCH_FLAG", OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(search) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("SRCH_VAL",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(search) ? null : "%" + search.ToUpper() + "%") ?? DBNull.Value },
            };

            string sqlSummary = $@"
                SELECT COUNT(*) TOTAL,
                       SUM(CASE WHEN L.CONFIRM_STATUS IS NULL       THEN 1 ELSE 0 END) PENDING_CONFIRM,
                       SUM(CASE WHEN L.CONFIRM_STATUS = 'CONFIRMED' THEN 1 ELSE 0 END) CONFIRMED
                {fromSql}{whereSqlNoStatus}";

            var summaryParams = baseParams
                .Where(p => p.ParameterName != "ST_FLAG" && p.ParameterName != "ST_VAL")
                .Select(p => (OracleParameter)p.Clone()).ToArray();

            var summaryRows = await _oracleService.ExecuteQueryAsync(sqlSummary, r => new LeaveAssignSummary
            {
                TOTAL           = r["TOTAL"]           == DBNull.Value ? 0 : Convert.ToInt32(r["TOTAL"]),
                PENDING_CONFIRM = r["PENDING_CONFIRM"] == DBNull.Value ? 0 : Convert.ToInt32(r["PENDING_CONFIRM"]),
                CONFIRMED       = r["CONFIRMED"]       == DBNull.Value ? 0 : Convert.ToInt32(r["CONFIRMED"])
            }, summaryParams);

            var summary = summaryRows.FirstOrDefault() ?? new LeaveAssignSummary();

            if (summary.TOTAL == 0)
                return Ok(new { success = true, summary, total = 0, page, page_size, total_pages = 0, data = new List<object>() });

            string sqlData = $@"
                SELECT /*+ FIRST_ROWS({page_size}) */ * FROM (
                    SELECT T.*, ROW_NUMBER() OVER (ORDER BY T.FROM_DATE DESC) RN
                    FROM (
                        SELECT L.REQUEST_ID, L.EMPCD, EC.CNAME EMP_NAME,
                               B.DEPTNM DEPT_NAME, B.TEAMNM LINE_NAME, B.WORKNM WORK_NAME,
                               L.LEAVE_TYPE, L.FROM_DATE, L.TO_DATE, L.TOTAL_DAYS, L.REASON,
                               R.STATUS, L.CONFIRM_STATUS, L.CONFIRM_DATE, R.CREATED_DATE ASSIGN_DATE
                        {fromSql}{whereSql}
                    ) T
                ) WHERE RN > :R_MIN AND RN <= :R_MAX";

            var dataParams = baseParams.Select(p => (OracleParameter)p.Clone()).ToList();
            dataParams.Add(new OracleParameter("R_MIN", offset));
            dataParams.Add(new OracleParameter("R_MAX", maxRn));

            var list = await _oracleService.ExecuteQueryAsync(sqlData, r => new LeaveAssignmentModel
            {
                REQUEST_ID     = r["REQUEST_ID"]?.ToString()    ?? "",
                EMPCD          = r["EMPCD"]?.ToString()          ?? "",
                EMP_NAME       = r["EMP_NAME"]?.ToString(),
                DEPT_NAME      = r["DEPT_NAME"]?.ToString(),
                LINE_NAME      = r["LINE_NAME"]?.ToString(),
                WORK_NAME      = r["WORK_NAME"]?.ToString(),
                LEAVE_TYPE     = r["LEAVE_TYPE"]?.ToString(),
                FROM_DATE      = r["FROM_DATE"]     == DBNull.Value ? null : Convert.ToDateTime(r["FROM_DATE"]),
                TO_DATE        = r["TO_DATE"]       == DBNull.Value ? null : Convert.ToDateTime(r["TO_DATE"]),
                TOTAL_DAYS     = r["TOTAL_DAYS"]    == DBNull.Value ? null : Convert.ToDecimal(r["TOTAL_DAYS"]),
                REASON         = r["REASON"]?.ToString(),
                STATUS         = r["STATUS"]?.ToString(),
                CONFIRM_STATUS = r["CONFIRM_STATUS"]?.ToString(),
                CONFIRM_DATE   = r["CONFIRM_DATE"]  == DBNull.Value ? null : Convert.ToDateTime(r["CONFIRM_DATE"]),
                ASSIGN_DATE    = r["ASSIGN_DATE"]   == DBNull.Value ? null : Convert.ToDateTime(r["ASSIGN_DATE"]),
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
    // GET /apiHR/Leave/assignment-log — HR xem log toàn bộ việc sắp lịch
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("assignment-log")]
    public async Task<IActionResult> GetAssignmentLog(
        string? assigner_cd = null,
        string? search      = null,
        string? dept_id     = null,
        string? line_id     = null,
        string? work_id     = null,
        string? status      = null,
        string? date_from   = null,
        string? date_to     = null,
        int     page        = 1,
        int     page_size   = 50)
    {
        try
        {
            int offset = (page - 1) * page_size;
            int maxRn  = offset + page_size;

            DateTime dfrom = (!string.IsNullOrEmpty(date_from) && DateTime.TryParse(date_from, out var _df)) ? _df : DateTime.Today.AddMonths(-3);
            DateTime dto   = (!string.IsNullOrEmpty(date_to)   && DateTime.TryParse(date_to,   out var _dt)) ? _dt : DateTime.Today.AddMonths(3);

            string fromSql = @"
                FROM HRMS.HR_LEAVE_REQUEST L
                JOIN HRMS.HR_REQUEST  R   ON R.REQUEST_ID = L.REQUEST_ID
                JOIN HRMS.ECM100      EC  ON EC.EMPCD     = L.EMPCD
                LEFT JOIN HRMS.EAM410 B   ON B.DEPTCD = EC.DEPTCD AND B.LINECD = EC.LINECD AND B.WORKCD = EC.WORKCD
                LEFT JOIN HRMS.ECM100 ASN ON ASN.EMPCD   = R.CREATED_BY";

            string whereSql = @"
                WHERE R.REQUEST_TYPE = 'LEAVE'
                  AND L.SOURCE       = 'ASSIGNED'
                  AND (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                  AND L.FROM_DATE BETWEEN :D_FROM AND :D_TO
                  AND (:ST_FLAG   IS NULL OR NVL(L.CONFIRM_STATUS,'ASSIGNED') = :ST_VAL)
                  AND (:SRCH_FLAG IS NULL OR UPPER(L.EMPCD) LIKE :SRCH_VAL)
                  AND (:DPT_FLAG  IS NULL OR EC.DEPTCD      = :DPT_VAL)
                  AND (:LN_FLAG   IS NULL OR EC.LINECD       = :LN_VAL)
                  AND (:WK_FLAG   IS NULL OR EC.WORKCD       = :WK_VAL)
                  AND (:ASN_FLAG  IS NULL OR R.CREATED_BY    = :ASN_VAL)";

            var baseParams = new List<OracleParameter>
            {
                new OracleParameter("D_FROM",    OracleDbType.Date)     { Value = dfrom },
                new OracleParameter("D_TO",      OracleDbType.Date)     { Value = dto },
                new OracleParameter("ST_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(status)      ? null : "Y") ?? DBNull.Value },
                new OracleParameter("ST_VAL",    OracleDbType.Varchar2) { Value = (object?)status      ?? DBNull.Value },
                new OracleParameter("SRCH_FLAG", OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(search)      ? null : "Y") ?? DBNull.Value },
                new OracleParameter("SRCH_VAL",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(search)      ? null : "%" + search.ToUpper() + "%") ?? DBNull.Value },
                new OracleParameter("DPT_FLAG",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(dept_id)     ? null : "Y") ?? DBNull.Value },
                new OracleParameter("DPT_VAL",   OracleDbType.Varchar2) { Value = (object?)dept_id     ?? DBNull.Value },
                new OracleParameter("LN_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(line_id)     ? null : "Y") ?? DBNull.Value },
                new OracleParameter("LN_VAL",    OracleDbType.Varchar2) { Value = (object?)line_id     ?? DBNull.Value },
                new OracleParameter("WK_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(work_id)     ? null : "Y") ?? DBNull.Value },
                new OracleParameter("WK_VAL",    OracleDbType.Varchar2) { Value = (object?)work_id     ?? DBNull.Value },
                new OracleParameter("ASN_FLAG",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(assigner_cd) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("ASN_VAL",   OracleDbType.Varchar2) { Value = (object?)assigner_cd ?? DBNull.Value },
            };

            string sqlCount = $"SELECT COUNT(*) CNT {fromSql}{whereSql}";
            var totalRows = await _oracleService.ExecuteQueryAsync(sqlCount,
                r => Convert.ToInt32(r["CNT"]),
                baseParams.Select(p => (OracleParameter)p.Clone()).ToArray());

            int total = totalRows.FirstOrDefault();

            if (total == 0)
                return Ok(new { success = true, total = 0, page, page_size, total_pages = 0, data = new List<object>() });

            string sqlData = $@"
                SELECT /*+ FIRST_ROWS({page_size}) */ * FROM (
                    SELECT T.*, ROW_NUMBER() OVER (ORDER BY T.ASSIGN_DATE DESC) RN
                    FROM (
                        SELECT L.REQUEST_ID, L.EMPCD, EC.CNAME EMP_NAME,
                               EC.DEPTCD DEPT_ID, B.DEPTNM DEPT_NAME,
                               EC.LINECD LINE_ID, B.TEAMNM LINE_NAME,
                               EC.WORKCD WORK_ID, B.WORKNM WORK_NAME,
                               L.LEAVE_TYPE, L.FROM_DATE, L.TO_DATE, L.TOTAL_DAYS, L.REASON,
                               R.STATUS, L.CONFIRM_STATUS, L.CONFIRM_DATE,
                               R.CREATED_BY ASSIGNED_BY, ASN.CNAME ASSIGNER_NAME,
                               R.CREATED_DATE ASSIGN_DATE, R.REMARK ASSIGN_NOTE
                        {fromSql}{whereSql}
                    ) T
                ) WHERE RN > :R_MIN AND RN <= :R_MAX";

            var dataParams = baseParams.Select(p => (OracleParameter)p.Clone()).ToList();
            dataParams.Add(new OracleParameter("R_MIN", offset));
            dataParams.Add(new OracleParameter("R_MAX", maxRn));

            var list = await _oracleService.ExecuteQueryAsync(sqlData, r => new LeaveAssignmentLogModel
            {
                REQUEST_ID    = r["REQUEST_ID"]?.ToString()    ?? "",
                EMPCD         = r["EMPCD"]?.ToString()          ?? "",
                EMP_NAME      = r["EMP_NAME"]?.ToString(),
                DEPT_ID       = r["DEPT_ID"]?.ToString(),
                DEPT_NAME     = r["DEPT_NAME"]?.ToString(),
                LINE_ID       = r["LINE_ID"]?.ToString(),
                LINE_NAME     = r["LINE_NAME"]?.ToString(),
                WORK_ID       = r["WORK_ID"]?.ToString(),
                WORK_NAME     = r["WORK_NAME"]?.ToString(),
                LEAVE_TYPE    = r["LEAVE_TYPE"]?.ToString(),
                FROM_DATE     = r["FROM_DATE"]    == DBNull.Value ? null : Convert.ToDateTime(r["FROM_DATE"]),
                TO_DATE       = r["TO_DATE"]      == DBNull.Value ? null : Convert.ToDateTime(r["TO_DATE"]),
                TOTAL_DAYS    = r["TOTAL_DAYS"]   == DBNull.Value ? null : Convert.ToDecimal(r["TOTAL_DAYS"]),
                REASON        = r["REASON"]?.ToString(),
                STATUS         = r["STATUS"]?.ToString(),
                CONFIRM_STATUS = r["CONFIRM_STATUS"]?.ToString(),
                CONFIRM_DATE   = r["CONFIRM_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["CONFIRM_DATE"]).ToString("yyyy-MM-ddTHH:mm:ss"),
                ASSIGNED_BY    = r["ASSIGNED_BY"]?.ToString(),
                ASSIGNER_NAME = r["ASSIGNER_NAME"]?.ToString(),
                ASSIGN_DATE   = r["ASSIGN_DATE"]  == DBNull.Value ? null : Convert.ToDateTime(r["ASSIGN_DATE"]),
                ASSIGN_NOTE   = r["ASSIGN_NOTE"]  == DBNull.Value ? null : r["ASSIGN_NOTE"]?.ToString(),
            }, dataParams.ToArray());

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
    // GET /apiHR/Leave/annual-balance?approver_empcd=
    // Trả về phép năm (RECEIVE/USED/LEFT) cho toàn bộ nhân viên trong phạm vi
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("annual-balance")]
    public async Task<IActionResult> GetAnnualBalance(string approver_empcd)
    {
        try
        {
            if (!Helpers.OTScopeFilterHelper.IsAuthorized(approver_empcd))
                return Ok(new { success = false, message = "Chưa đăng nhập" });

            var hasSvScope = await _oracleService.ExecuteQueryAsync(
                "SELECT COUNT(*) CNT FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :SE AND ROWNUM = 1",
                r => Convert.ToInt32(r["CNT"]),
                new OracleParameter("SE", approver_empcd));

            if (hasSvScope.FirstOrDefault() == 0)
                return Ok(new { success = false, message = "Bạn chưa được phân quyền bộ phận, vui lòng liên hệ phòng Nhân sự" });

            const string sql = @"
                WITH SCOPE_EMP AS (
                    SELECT DISTINCT EC.EMPCD
                    FROM HRMS.HR_USERS_DEPT UD
                    JOIN HRMS.ECM100 EC
                        ON EC.DEPTCD = UD.DEPTCD
                       AND EC.LINECD = UD.LINECD
                       AND EC.WORKCD = UD.WORKCD
                    WHERE UD.EMPCD = :APPROVER
                      AND EC.JEAJIKGB = 'Y'
                      AND (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                ),
                USED AS (
                    SELECT EMPCD,
                           COUNT(CASE WHEN LEAVECD IN ('PN','LP') AND REMAR IN ('VR','ASSIGNED') THEN 1 END) AS USED_NUM
                    FROM HRMS.EFM410
                    WHERE TO_CHAR(FR_DAT,'YYYY') = TO_CHAR(SYSDATE,'YYYY')
                      AND EMPCD IN (SELECT EMPCD FROM SCOPE_EMP)
                    GROUP BY EMPCD
                ),
                ALLOC AS (
                    SELECT EMPCD, MAX(RECEIVE_NUM) AS RECEIVE_NUM
                    FROM HRMS.EFM100
                    WHERE SUBSTR(CAL_MONTH,1,4) = TO_CHAR(SYSDATE,'YYYY')
                      AND EMPCD IN (SELECT EMPCD FROM SCOPE_EMP)
                    GROUP BY EMPCD
                )
                SELECT EC.EMPCD, EC.CNAME EMP_NAME,
                       B.DEPTNM DEPT_NAME, B.TEAMNM LINE_NAME,
                       NVL(AL.RECEIVE_NUM, 0)                       AS RECEIVE_NUM,
                       NVL(U.USED_NUM, 0)                           AS USED_NUM,
                       NVL(AL.RECEIVE_NUM, 0) - NVL(U.USED_NUM, 0) AS LEFT_NUM
                FROM SCOPE_EMP SE
                JOIN HRMS.ECM100 EC  ON EC.EMPCD = SE.EMPCD
                LEFT JOIN HRMS.EAM410 B
                    ON B.DEPTCD = EC.DEPTCD AND B.LINECD = EC.LINECD AND B.WORKCD = EC.WORKCD
                LEFT JOIN ALLOC AL ON AL.EMPCD = EC.EMPCD
                LEFT JOIN USED  U  ON U.EMPCD  = EC.EMPCD
                ORDER BY EC.CNAME";

            var list = await _oracleService.ExecuteQueryAsync(sql, r => new
            {
                EMPCD       = r["EMPCD"]?.ToString()     ?? "",
                EMP_NAME    = r["EMP_NAME"]?.ToString()  ?? "",
                DEPT_NAME   = r["DEPT_NAME"]?.ToString(),
                LINE_NAME   = r["LINE_NAME"]?.ToString(),
                RECEIVE_NUM = r["RECEIVE_NUM"] == DBNull.Value ? 0 : Convert.ToInt32(r["RECEIVE_NUM"]),
                USED_NUM    = r["USED_NUM"]    == DBNull.Value ? 0 : Convert.ToInt32(r["USED_NUM"]),
                LEFT_NUM    = r["LEFT_NUM"]    == DBNull.Value ? 0 : Convert.ToInt32(r["LEFT_NUM"])
            }, new OracleParameter("APPROVER", approver_empcd));

            return Ok(new { success = true, total = list.Count, data = list });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // SẮP LỊCH NGHỈ — danh sách NV trong phạm vi, PHÂN TRANG BẰNG SQL (2026-11-21)
    // Trước đây trang Leave/TeamSchedule tải 1 lần TOÀN BỘ NV trong phạm vi (dropdown/emp-by-scope) + phép năm
    // của TẤT CẢ (annual-balance) rồi lọc/phân trang ở trình duyệt → phạm vi vài trăm NV là chậm.
    //
    // GET /apiHR/Leave/assign-emps?approver_empcd=&search=&dept=&line=&work=&page=&page_size=
    //     → 1 trang NV (+ phép năm còn lại CHỈ của NV trong trang), total để phân trang.
    // GET ... &all=1 → MỌI NV khớp bộ lọc (mã, tên, phép còn lại) — cho nút "Chọn tất cả".
    // GET /apiHR/Leave/assign-emp-filters?approver_empcd= → bộ phận / line / nhóm trong phạm vi (cho 3 ô lọc).
    // Phạm vi + điều kiện "đang làm" giữ y hệt emp-by-scope / annual-balance; bỏ chính người sắp lịch
    // (quản lý không tự sắp lịch cho mình — LeaveController.Assign cũng chặn).
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("assign-emps")]
    public async Task<IActionResult> GetAssignEmps(string approver_empcd, string? search = null,
        string? dept = null, string? line = null, string? work = null, int page = 1, int page_size = 30, int all = 0)
    {
        try
        {
            if (!Helpers.OTScopeFilterHelper.IsAuthorized(approver_empcd))
                return Ok(new { success = false, message = "Chưa đăng nhập" });
            page      = Math.Max(1, page);
            page_size = Math.Clamp(page_size, 10, 100);

            var ps = new List<OracleParameter> { new("APPROVER", approver_empcd), new("APPROVER2", approver_empcd) };
            var sb = new StringBuilder(@"
                FROM HRMS.ECM100 EC
                LEFT JOIN HRMS.EAM410 EA ON EA.DEPTCD = EC.DEPTCD AND EA.LINECD = EC.LINECD AND EA.WORKCD = EC.WORKCD
                WHERE EC.JEAJIKGB = 'Y'
                  AND (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                  AND (EC.DEPTCD, EC.LINECD, EC.WORKCD) IN (
                      SELECT DEPTCD, LINECD, WORKCD FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :APPROVER)
                  AND EC.EMPCD <> :APPROVER2");
            if (!string.IsNullOrWhiteSpace(dept)) { sb.Append(" AND EC.DEPTCD = :F_DEPT"); ps.Add(new("F_DEPT", dept.Trim())); }
            if (!string.IsNullOrWhiteSpace(line)) { sb.Append(" AND EC.LINECD = :F_LINE"); ps.Add(new("F_LINE", line.Trim())); }
            if (!string.IsNullOrWhiteSpace(work)) { sb.Append(" AND EC.WORKCD = :F_WORK"); ps.Add(new("F_WORK", work.Trim())); }
            if (!string.IsNullOrWhiteSpace(search))
            {
                sb.Append(" AND (UPPER(EC.EMPCD) LIKE :F_Q1 OR UPPER(EC.CNAME) LIKE :F_Q2)");
                var q = "%" + search.Trim().ToUpperInvariant() + "%";
                ps.Add(new("F_Q1", q)); ps.Add(new("F_Q2", q));
            }
            string fromWhere = sb.ToString();
            const string orderBy = " ORDER BY EA.DEPTNM, EA.TEAMNM, EA.WORKNM, EC.CNAME, EC.EMPCD";

            OracleParameter[] Clone() => ps.Select(p => new OracleParameter(p.ParameterName, p.Value)).ToArray();

            // "Chọn tất cả": chỉ mã + tên + phép còn lại của mọi NV khớp lọc
            if (all == 1)
            {
                var rowsAll = await _oracleService.ExecuteQueryAsync(
                    "SELECT EC.EMPCD, EC.CNAME" + fromWhere + orderBy,
                    r => new { empcd = r["EMPCD"]?.ToString() ?? "", name = r["CNAME"]?.ToString() ?? "" }, Clone());
                var balAll = await LoadAnnualLeftAsync(rowsAll.Select(x => x.empcd).ToList());
                return Ok(new
                {
                    success = true, total = rowsAll.Count,
                    data = rowsAll.Select(x => new { x.empcd, x.name, LEFT_NUM = balAll.TryGetValue(x.empcd, out var l) ? l : (int?)null })
                });
            }

            var total = (await _oracleService.ExecuteQueryAsync(
                "SELECT COUNT(*) CNT" + fromWhere, r => Convert.ToInt32(r["CNT"]), Clone())).FirstOrDefault();

            // Oracle 10g: phân trang bằng ROWNUM (không có OFFSET/FETCH)
            var pagePs = Clone().ToList();
            pagePs.Add(new OracleParameter("HI", page * page_size));
            pagePs.Add(new OracleParameter("LO", (page - 1) * page_size));
            var rows = await _oracleService.ExecuteQueryAsync($@"
                SELECT * FROM (
                    SELECT P.*, ROWNUM RN FROM (
                        SELECT EC.EMPCD, EC.CNAME, EA.DEPTNM, EA.TEAMNM, EA.WORKNM{fromWhere}{orderBy}
                    ) P WHERE ROWNUM <= :HI
                ) WHERE RN > :LO",
                r => new
                {
                    empcd     = r["EMPCD"]?.ToString() ?? "",
                    name      = r["CNAME"]?.ToString() ?? "",
                    dept_name = r["DEPTNM"]?.ToString(),
                    line_name = r["TEAMNM"]?.ToString(),
                    work_name = r["WORKNM"]?.ToString()
                }, pagePs.ToArray());

            var bal = await LoadAnnualLeftAsync(rows.Select(x => x.empcd).ToList());
            return Ok(new
            {
                success = true, total, page, page_size,
                total_pages = (int)Math.Ceiling(total / (double)page_size),
                data = rows.Select(x => new { x.empcd, x.name, x.dept_name, x.line_name, x.work_name,
                                              LEFT_NUM = bal.TryGetValue(x.empcd, out var l) ? l : (int?)null })
            });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    [HttpGet("assign-emp-filters")]
    public async Task<IActionResult> GetAssignEmpFilters(string approver_empcd)
    {
        try
        {
            if (!Helpers.OTScopeFilterHelper.IsAuthorized(approver_empcd))
                return Ok(new { success = false, message = "Chưa đăng nhập" });
            var rows = await _oracleService.ExecuteQueryAsync(@"
                SELECT DISTINCT UD.DEPTCD, EA.DEPTNM, UD.LINECD, EA.TEAMNM, UD.WORKCD, EA.WORKNM
                FROM HRMS.HR_USERS_DEPT UD
                LEFT JOIN HRMS.EAM410 EA ON EA.DEPTCD = UD.DEPTCD AND EA.LINECD = UD.LINECD AND EA.WORKCD = UD.WORKCD
                WHERE UD.EMPCD = :APPROVER
                ORDER BY EA.DEPTNM, EA.TEAMNM, EA.WORKNM",
                r => new
                {
                    dept = r["DEPTCD"]?.ToString(), dept_name = r["DEPTNM"]?.ToString(),
                    line = r["LINECD"]?.ToString(), line_name = r["TEAMNM"]?.ToString(),
                    work = r["WORKCD"]?.ToString(), work_name = r["WORKNM"]?.ToString()
                }, new OracleParameter("APPROVER", approver_empcd));
            return Ok(new { success = true, data = rows });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    /// <summary>Phép năm còn lại (năm nay) của danh sách NV — cùng công thức annual-balance. Chia lô 900 (giới hạn IN của Oracle).</summary>
    private async Task<Dictionary<string, int>> LoadAnnualLeftAsync(List<string> empcds)
    {
        var recv = new Dictionary<string, int>();
        var used = new Dictionary<string, int>();
        foreach (var chunk in empcds.Where(x => !string.IsNullOrEmpty(x)).Distinct().Chunk(900))
        {
            var inList = string.Join(",", chunk.Select((_, i) => ":E" + i));
            OracleParameter[] Ps() => chunk.Select((e, i) => new OracleParameter("E" + i, e)).ToArray();
            foreach (var (k, v) in await _oracleService.ExecuteQueryAsync($@"
                SELECT EMPCD, MAX(RECEIVE_NUM) R FROM HRMS.EFM100
                WHERE SUBSTR(CAL_MONTH,1,4) = TO_CHAR(SYSDATE,'YYYY') AND EMPCD IN ({inList})
                GROUP BY EMPCD",
                r => (r["EMPCD"]?.ToString() ?? "", r["R"] == DBNull.Value ? 0 : Convert.ToInt32(r["R"])), Ps()))
                recv[k] = v;
            foreach (var (k, v) in await _oracleService.ExecuteQueryAsync($@"
                SELECT EMPCD, COUNT(CASE WHEN LEAVECD IN ('PN','LP') AND REMAR IN ('VR','ASSIGNED') THEN 1 END) U
                FROM HRMS.EFM410
                WHERE TO_CHAR(FR_DAT,'YYYY') = TO_CHAR(SYSDATE,'YYYY') AND EMPCD IN ({inList})
                GROUP BY EMPCD",
                r => (r["EMPCD"]?.ToString() ?? "", Convert.ToInt32(r["U"])), Ps()))
                used[k] = v;
        }
        // Giống annual-balance: NV trong phạm vi luôn có số (chưa cấp phép năm = 0 - đã dùng)
        return empcds.Where(x => !string.IsNullOrEmpty(x)).Distinct()
                     .ToDictionary(e => e, e => (recv.TryGetValue(e, out var r) ? r : 0) - (used.TryGetValue(e, out var u) ? u : 0));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // GET /apiHR/Leave/my-balance?empcd= — Số ngày phép năm của 1 nhân viên
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("my-balance")]
    public async Task<IActionResult> GetMyBalance(string empcd)
    {
        try
        {
            if (string.IsNullOrEmpty(empcd))
                return Ok(new { success = false, message = "Thiếu mã nhân viên" });

            // Năm hiện tại (giữ 3 field cũ cho chỗ đang dùng) + YEARS: từng năm, kể cả năm sau (dự kiến),
            // để màn hình hiện riêng và kiểm tra theo năm của ngày nghỉ.
            // Năm hiện tại + năm sau (nếu đã mở). Đầu tháng 1 mà job ERP chưa tạo dòng năm mới thì năm hiện
            // tại chính là "năm sau (dự kiến)" của năm cũ — vẫn hiện được.
            int nowYear = DateTime.Today.Year;
            var years = new List<object>();
            AlYearBalance? cur = null;
            foreach (var y in new[] { nowYear, nowYear + 1 })
            {
                var b = await GetAlYearBalanceAsync(empcd, y);
                if (b.Kind is AlYearKind.NotOpen or AlYearKind.Closed) continue;
                if (y == nowYear) cur = b;
                years.Add(new { YEAR = b.Year, RECEIVE_NUM = b.Receive, USED_NUM = b.Used, LEFT_NUM = b.Left, ESTIMATED = b.Estimated });
            }
            return Ok(new { success = true, data = new {
                RECEIVE_NUM = cur?.Receive ?? 0, USED_NUM = cur?.Used ?? 0, LEFT_NUM = cur?.Left ?? 0, YEARS = years } });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // GET /apiHR/Leave/hr-list — HR xem toàn công ty
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("hr-list")]
    public async Task<IActionResult> GetHRList(
        string? status     = null,
        string? source     = null,
        string? leave_type = null,
        string? search     = null,
        string? dept_id    = null,
        string? line_id    = null,
        string? work_id    = null,
        string? date_from  = null,
        string? date_to    = null,
        bool    nl_streak_only = false,
        int     page       = 1,
        int     page_size  = 50)
    {
        try
        {
            int offset = (page - 1) * page_size;
            int maxRn  = offset + page_size;

            DateTime dfrom = (!string.IsNullOrEmpty(date_from) && DateTime.TryParse(date_from, out var _df)) ? _df : DateTime.Today.AddMonths(-1);
            DateTime dto   = (!string.IsNullOrEmpty(date_to)   && DateTime.TryParse(date_to,   out var _dt)) ? _dt : DateTime.Today.AddMonths(2);

            // NV có chuỗi nghỉ Không lương (NL) tổng >= 5 ngày, cho phép ngắt quãng tối đa 1 ngày đi làm
            // giữa 2 đợt nghỉ NL (gap = số ngày trống giữa TO_DATE đợt trước và FROM_DATE đợt sau).
            // Gộp nhóm theo kiểu "gaps and islands": mỗi khi gap > 1 thì bắt đầu nhóm (GRP_ID) mới.
            string nlStreakSql = @"
                AND (:NLQ_FLAG IS NULL OR L.LEAVE_TYPE = 'NL')
                AND (:NLQ_FLAG IS NULL OR L.EMPCD IN (
                    SELECT EMPCD FROM (
                        SELECT EMPCD, GRP_ID, SUM(TOTAL_DAYS) AS STREAK_DAYS
                        FROM (
                            SELECT N.EMPCD, N.TOTAL_DAYS, N.FROM_DATE,
                                   SUM(CASE WHEN N.GAP_DAYS IS NULL OR N.GAP_DAYS > 1 THEN 1 ELSE 0 END)
                                       OVER (PARTITION BY N.EMPCD ORDER BY N.FROM_DATE) AS GRP_ID
                            FROM (
                                SELECT L2.EMPCD, L2.TOTAL_DAYS, L2.FROM_DATE,
                                       L2.FROM_DATE - LAG(L2.TO_DATE) OVER (PARTITION BY L2.EMPCD ORDER BY L2.FROM_DATE) - 1 AS GAP_DAYS
                                FROM HRMS.HR_LEAVE_REQUEST L2
                                JOIN HRMS.HR_REQUEST R2 ON R2.REQUEST_ID = L2.REQUEST_ID
                                WHERE L2.LEAVE_TYPE = 'NL' AND R2.STATUS != 'REJECTED'
                                  AND L2.TO_DATE >= :D_FROM AND L2.FROM_DATE <= :D_TO
                            ) N
                        ) X
                        GROUP BY EMPCD, GRP_ID
                        HAVING SUM(TOTAL_DAYS) >= 5
                    )
                ))";

            string fromSql = @"
                FROM HRMS.HR_LEAVE_REQUEST L
                JOIN HRMS.HR_REQUEST  R  ON R.REQUEST_ID = L.REQUEST_ID
                JOIN HRMS.ECM100      EC ON EC.EMPCD     = L.EMPCD
                LEFT JOIN HRMS.EAM410    B  ON B.DEPTCD = EC.DEPTCD AND B.LINECD = EC.LINECD AND B.WORKCD = EC.WORKCD
                LEFT JOIN HRMS.ECM100    AP ON AP.EMPCD  = R.FINAL_APPROVER
                LEFT JOIN HRMS.ECM100    ASN ON ASN.EMPCD = R.CREATED_BY
                LEFT JOIN HRMS.HR_USERS  UR ON UR.EMPCD  = L.EMPCD
                LEFT JOIN HRMS.HR_ROLES  RR ON RR.ID     = UR.ROLE_ID";

            string whereSql = @"
                WHERE R.REQUEST_TYPE = 'LEAVE'
                  AND (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                  AND L.TO_DATE >= :D_FROM AND L.FROM_DATE <= :D_TO
                  AND (:ST_FLAG   IS NULL OR R.STATUS       = :ST_VAL)
                  AND (:SRC_FLAG  IS NULL OR L.SOURCE       = :SRC_VAL)
                  AND (:LT_FLAG   IS NULL OR L.LEAVE_TYPE    = :LT_VAL)
                  AND (:SRCH_FLAG IS NULL OR UPPER(L.EMPCD) LIKE :SRCH_VAL)
                  AND (:DPT_FLAG  IS NULL OR EC.DEPTCD      = :DPT_VAL)
                  AND (:LN_FLAG   IS NULL OR EC.LINECD       = :LN_VAL)
                  AND (:WK_FLAG   IS NULL OR EC.WORKCD       = :WK_VAL)" + nlStreakSql;

            // Summary (4 thẻ tổng hợp) phải luôn tính trên toàn bộ status, không bị bó hẹp theo status đang filter
            string whereSqlNoStatus = @"
                WHERE R.REQUEST_TYPE = 'LEAVE'
                  AND (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                  AND L.TO_DATE >= :D_FROM AND L.FROM_DATE <= :D_TO
                  AND (:SRC_FLAG  IS NULL OR L.SOURCE       = :SRC_VAL)
                  AND (:LT_FLAG   IS NULL OR L.LEAVE_TYPE    = :LT_VAL)
                  AND (:SRCH_FLAG IS NULL OR UPPER(L.EMPCD) LIKE :SRCH_VAL)
                  AND (:DPT_FLAG  IS NULL OR EC.DEPTCD      = :DPT_VAL)
                  AND (:LN_FLAG   IS NULL OR EC.LINECD       = :LN_VAL)
                  AND (:WK_FLAG   IS NULL OR EC.WORKCD       = :WK_VAL)" + nlStreakSql;

            var baseParams = new List<OracleParameter>
            {
                new OracleParameter("D_FROM",    OracleDbType.Date)     { Value = dfrom },
                new OracleParameter("D_TO",      OracleDbType.Date)     { Value = dto },
                new OracleParameter("ST_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(status)  ? null : "Y") ?? DBNull.Value },
                new OracleParameter("ST_VAL",    OracleDbType.Varchar2) { Value = (object?)status  ?? DBNull.Value },
                new OracleParameter("SRC_FLAG",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(source)  ? null : "Y") ?? DBNull.Value },
                new OracleParameter("SRC_VAL",   OracleDbType.Varchar2) { Value = (object?)source  ?? DBNull.Value },
                new OracleParameter("LT_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(leave_type) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("LT_VAL",    OracleDbType.Varchar2) { Value = (object?)leave_type ?? DBNull.Value },
                new OracleParameter("SRCH_FLAG", OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(search)  ? null : "Y") ?? DBNull.Value },
                new OracleParameter("SRCH_VAL",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(search)  ? null : "%" + search.ToUpper() + "%") ?? DBNull.Value },
                new OracleParameter("DPT_FLAG",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(dept_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("DPT_VAL",   OracleDbType.Varchar2) { Value = (object?)dept_id ?? DBNull.Value },
                new OracleParameter("LN_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(line_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("LN_VAL",    OracleDbType.Varchar2) { Value = (object?)line_id ?? DBNull.Value },
                new OracleParameter("WK_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(work_id) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("WK_VAL",    OracleDbType.Varchar2) { Value = (object?)work_id ?? DBNull.Value },
                new OracleParameter("NLQ_FLAG",  OracleDbType.Varchar2) { Value = (object?)(nl_streak_only ? "Y" : null) ?? DBNull.Value },
            };

            string sqlSummary = $@"
                SELECT COUNT(*) TOTAL,
                       SUM(CASE WHEN R.STATUS = 'PENDING'  THEN 1 ELSE 0 END) PENDING,
                       SUM(CASE WHEN R.STATUS = 'APPROVED' THEN 1 ELSE 0 END) APPROVED,
                       SUM(CASE WHEN R.STATUS = 'REJECTED' THEN 1 ELSE 0 END) REJECTED,
                       SUM(CASE WHEN R.STATUS = 'ASSIGNED' AND NVL(L.CONFIRM_STATUS,'ASSIGNED') NOT IN ('CONFIRMED','WORKER_REJECTED') THEN 1 ELSE 0 END) ASSIGNED_PENDING,
                       SUM(CASE WHEN L.CONFIRM_STATUS = 'CONFIRMED' THEN 1 ELSE 0 END) ASSIGNED_CONFIRMED
                {fromSql}{whereSqlNoStatus}";

            var summaryParams = baseParams
                .Where(p => p.ParameterName != "ST_FLAG" && p.ParameterName != "ST_VAL")
                .Select(p => (OracleParameter)p.Clone()).ToArray();

            var summaryRows = await _oracleService.ExecuteQueryAsync(sqlSummary, r => new LeaveSummary
            {
                TOTAL              = r["TOTAL"]              == DBNull.Value ? 0 : Convert.ToInt32(r["TOTAL"]),
                PENDING            = r["PENDING"]            == DBNull.Value ? 0 : Convert.ToInt32(r["PENDING"]),
                APPROVED           = r["APPROVED"]           == DBNull.Value ? 0 : Convert.ToInt32(r["APPROVED"]),
                REJECTED           = r["REJECTED"]           == DBNull.Value ? 0 : Convert.ToInt32(r["REJECTED"]),
                ASSIGNED_PENDING   = r["ASSIGNED_PENDING"]   == DBNull.Value ? 0 : Convert.ToInt32(r["ASSIGNED_PENDING"]),
                ASSIGNED_CONFIRMED = r["ASSIGNED_CONFIRMED"] == DBNull.Value ? 0 : Convert.ToInt32(r["ASSIGNED_CONFIRMED"]),
            }, summaryParams);

            var summary = summaryRows.FirstOrDefault() ?? new LeaveSummary();

            if (summary.TOTAL == 0)
                return Ok(new { success = true, summary, total = 0, page, page_size, total_pages = 0, data = new List<LeaveListModel>() });

            string sqlData = $@"
                SELECT /*+ FIRST_ROWS({page_size}) */ * FROM (
                    SELECT T.*, ROW_NUMBER() OVER (ORDER BY T.STATUS,
                                                             CASE WHEN T.REQUESTER_ROLE = 'Expat' THEN 1 WHEN T.REQUESTER_ROLE = 'Manager' THEN 2 WHEN T.REQUESTER_ROLE = 'DeputyManager' THEN 3 WHEN T.REQUESTER_ROLE = 'Supervisor' THEN 4 WHEN T.REQUESTER_ROLE = 'HR' THEN 5 WHEN T.REQUESTER_ROLE = 'Clerk' THEN 6 WHEN T.REQUESTER_ROLE = 'Employee' THEN 7 ELSE 8 END,
                                                             T.FROM_DATE DESC) RN
                    FROM (
                        SELECT L.REQUEST_ID, L.EMPCD, EC.CNAME EMP_NAME,
                               EC.DEPTCD DEPT_ID, B.DEPTNM DEPT_NAME,
                               EC.LINECD LINE_ID, B.TEAMNM LINE_NAME,
                               EC.WORKCD WORK_ID, B.WORKNM WORK_NAME,
                               L.LEAVE_TYPE, L.SOURCE, L.FROM_DATE, L.TO_DATE, L.TOTAL_DAYS, L.REASON,
                               R.STATUS, L.CONFIRM_STATUS, L.CREATED_DATE,
                               R.FINAL_APPROVER, AP.CNAME APPROVER_NAME, R.FINAL_DATE, R.REMARK,
                               RR.ROLE_NAME REQUESTER_ROLE,
                               R.CREATED_BY ASSIGNED_BY, ASN.CNAME ASSIGNER_NAME,
                               L.DOC_STATUS, L.DOC_SUBMITTED_DATE, L.DOC_SUBMITTED_BY, L.DOC_REMARK,
                               L.CT_OUT_TIME, L.CT_IN_TIME
                        {fromSql}{whereSql}
                    ) T
                ) WHERE RN > :R_MIN AND RN <= :R_MAX";

            var dataParams = baseParams.Select(p => (OracleParameter)p.Clone()).ToList();
            dataParams.Add(new OracleParameter("R_MIN", offset));
            dataParams.Add(new OracleParameter("R_MAX", maxRn));

            var list = await _oracleService.ExecuteQueryAsync(sqlData, r => new LeaveListModel
            {
                REQUEST_ID     = r["REQUEST_ID"]?.ToString()   ?? "",
                EMPCD          = r["EMPCD"]?.ToString()         ?? "",
                EMP_NAME       = r["EMP_NAME"]?.ToString(),
                DEPT_ID        = r["DEPT_ID"]?.ToString(),
                DEPT_NAME      = r["DEPT_NAME"]?.ToString(),
                LINE_ID        = r["LINE_ID"]?.ToString(),
                LINE_NAME      = r["LINE_NAME"]?.ToString(),
                WORK_ID        = r["WORK_ID"]?.ToString(),
                WORK_NAME      = r["WORK_NAME"]?.ToString(),
                LEAVE_TYPE     = r["LEAVE_TYPE"]?.ToString(),
                SOURCE         = r["SOURCE"]?.ToString(),
                FROM_DATE      = r["FROM_DATE"]    == DBNull.Value ? null : Convert.ToDateTime(r["FROM_DATE"]),
                TO_DATE        = r["TO_DATE"]      == DBNull.Value ? null : Convert.ToDateTime(r["TO_DATE"]),
                TOTAL_DAYS     = r["TOTAL_DAYS"]   == DBNull.Value ? null : Convert.ToDecimal(r["TOTAL_DAYS"]),
                REASON         = r["REASON"]?.ToString(),
                STATUS         = r["STATUS"]?.ToString(),
                CONFIRM_STATUS = r["CONFIRM_STATUS"]?.ToString(),
                CREATED_DATE   = r["CREATED_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["CREATED_DATE"]),
                FINAL_APPROVER = r["FINAL_APPROVER"]?.ToString(),
                APPROVER_NAME  = r["APPROVER_NAME"]?.ToString(),
                FINAL_DATE     = r["FINAL_DATE"]   == DBNull.Value ? null : Convert.ToDateTime(r["FINAL_DATE"]),
                REMARK         = r["REMARK"]?.ToString(),
                REQUESTER_ROLE = r["REQUESTER_ROLE"]?.ToString(),
                ASSIGNED_BY    = r["ASSIGNED_BY"]?.ToString(),
                ASSIGNER_NAME  = r["ASSIGNER_NAME"]?.ToString(),
                DOC_STATUS         = r["DOC_STATUS"]?.ToString(),
                DOC_SUBMITTED_DATE = r["DOC_SUBMITTED_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["DOC_SUBMITTED_DATE"]),
                DOC_SUBMITTED_BY   = r["DOC_SUBMITTED_BY"]?.ToString(),
                DOC_REMARK         = r["DOC_REMARK"]?.ToString(),
                CT_OUT_TIME        = r["CT_OUT_TIME"] == DBNull.Value ? null : Convert.ToDateTime(r["CT_OUT_TIME"]),
                CT_IN_TIME         = r["CT_IN_TIME"]  == DBNull.Value ? null : Convert.ToDateTime(r["CT_IN_TIME"])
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
    // GET /apiHR/Leave/clerk — Thư ký xem nghỉ phép theo scope HR_USERS_DEPT
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("clerk")]
    public async Task<IActionResult> GetClerkList(
        string  clerk_empcd,
        string? status     = null,
        string? source     = null,
        string? leave_type = null,
        string? search     = null,
        string? dept_id    = null,
        string? line_id    = null,
        string? work_id    = null,
        string? date_from  = null,
        string? date_to    = null,
        int     page       = 1,
        int     page_size  = 50)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(clerk_empcd))
                return BadRequest(new { success = false, message = "Thiếu mã thư ký" });

            var hasScope = await _oracleService.ExecuteQueryAsync(
                "SELECT COUNT(*) CNT FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :CE AND ROWNUM = 1",
                r => Convert.ToInt32(r["CNT"]),
                new OracleParameter("CE", clerk_empcd));

            if (!hasScope.Any() || hasScope[0] == 0)
                return Ok(new { success = false, message = "Thư ký chưa được phân bộ phận" });

            var scopeFilter = OTScopeFilterHelper.ForScopeByTuple(clerk_empcd, empAlias: "EC", prefix: "CK");

            int offset = (page - 1) * page_size;
            int maxRn  = offset + page_size;

            DateTime dfrom = (!string.IsNullOrEmpty(date_from) && DateTime.TryParse(date_from, out var _df)) ? _df : DateTime.Today.AddMonths(-1);
            DateTime dto   = (!string.IsNullOrEmpty(date_to)   && DateTime.TryParse(date_to,   out var _dt)) ? _dt : DateTime.Today.AddMonths(2);

            string fromSql = @"
                FROM HRMS.HR_LEAVE_REQUEST L
                JOIN HRMS.HR_REQUEST  R  ON R.REQUEST_ID = L.REQUEST_ID
                JOIN HRMS.ECM100      EC ON EC.EMPCD     = L.EMPCD
                LEFT JOIN HRMS.EAM410    B  ON B.DEPTCD = EC.DEPTCD AND B.LINECD = EC.LINECD AND B.WORKCD = EC.WORKCD
                LEFT JOIN HRMS.ECM100    AP ON AP.EMPCD  = R.FINAL_APPROVER
                LEFT JOIN HRMS.HR_USERS  UR ON UR.EMPCD  = L.EMPCD
                LEFT JOIN HRMS.HR_ROLES  RR ON RR.ID     = UR.ROLE_ID";

            string whereSql = $@"
                WHERE R.REQUEST_TYPE = 'LEAVE'
                  AND (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                  AND L.FROM_DATE BETWEEN :D_FROM AND :D_TO
                  AND (:ST_FLAG   IS NULL OR R.STATUS       = :ST_VAL)
                  AND (:SRC_FLAG  IS NULL OR L.SOURCE       = :SRC_VAL)
                  AND (:LT_FLAG   IS NULL OR L.LEAVE_TYPE    = :LT_VAL)
                  AND (:SRCH_FLAG IS NULL OR UPPER(L.EMPCD) LIKE :SRCH_VAL)
                  AND (:DPT_FLAG  IS NULL OR EC.DEPTCD      = :DPT_VAL)
                  AND (:LN_FLAG   IS NULL OR EC.LINECD       = :LN_VAL)
                  AND (:WK_FLAG   IS NULL OR EC.WORKCD       = :WK_VAL)
                  {scopeFilter.SqlClause}";

            // Summary (4 thẻ tổng hợp) phải luôn tính trên toàn bộ status, không bị bó hẹp theo status đang filter
            string whereSqlNoStatus = $@"
                WHERE R.REQUEST_TYPE = 'LEAVE'
                  AND (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                  AND L.FROM_DATE BETWEEN :D_FROM AND :D_TO
                  AND (:SRC_FLAG  IS NULL OR L.SOURCE       = :SRC_VAL)
                  AND (:LT_FLAG   IS NULL OR L.LEAVE_TYPE    = :LT_VAL)
                  AND (:SRCH_FLAG IS NULL OR UPPER(L.EMPCD) LIKE :SRCH_VAL)
                  AND (:DPT_FLAG  IS NULL OR EC.DEPTCD      = :DPT_VAL)
                  AND (:LN_FLAG   IS NULL OR EC.LINECD       = :LN_VAL)
                  AND (:WK_FLAG   IS NULL OR EC.WORKCD       = :WK_VAL)
                  {scopeFilter.SqlClause}";

            var baseParams = new List<OracleParameter>
            {
                new OracleParameter("D_FROM",    OracleDbType.Date)     { Value = dfrom },
                new OracleParameter("D_TO",      OracleDbType.Date)     { Value = dto },
                new OracleParameter("ST_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(status)  ? null : "Y") ?? DBNull.Value },
                new OracleParameter("ST_VAL",    OracleDbType.Varchar2) { Value = (object?)status  ?? DBNull.Value },
                new OracleParameter("SRC_FLAG",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(source)  ? null : "Y") ?? DBNull.Value },
                new OracleParameter("SRC_VAL",   OracleDbType.Varchar2) { Value = (object?)source  ?? DBNull.Value },
                new OracleParameter("LT_FLAG",   OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(leave_type) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("LT_VAL",    OracleDbType.Varchar2) { Value = (object?)leave_type ?? DBNull.Value },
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

            string sqlSummary = $@"
                SELECT COUNT(*) TOTAL,
                       SUM(CASE WHEN R.STATUS = 'PENDING'  THEN 1 ELSE 0 END) PENDING,
                       SUM(CASE WHEN R.STATUS = 'APPROVED' THEN 1 ELSE 0 END) APPROVED,
                       SUM(CASE WHEN R.STATUS = 'REJECTED' THEN 1 ELSE 0 END) REJECTED,
                       SUM(CASE WHEN R.STATUS = 'ASSIGNED' AND NVL(L.CONFIRM_STATUS,'ASSIGNED') NOT IN ('CONFIRMED','WORKER_REJECTED') THEN 1 ELSE 0 END) ASSIGNED_PENDING,
                       SUM(CASE WHEN L.CONFIRM_STATUS = 'CONFIRMED' THEN 1 ELSE 0 END) ASSIGNED_CONFIRMED
                {fromSql}{whereSqlNoStatus}";

            var summaryParams = baseParams
                .Where(p => p.ParameterName != "ST_FLAG" && p.ParameterName != "ST_VAL")
                .Select(p => (OracleParameter)p.Clone()).ToArray();

            var summaryRows = await _oracleService.ExecuteQueryAsync(sqlSummary, r => new LeaveSummary
            {
                TOTAL              = r["TOTAL"]              == DBNull.Value ? 0 : Convert.ToInt32(r["TOTAL"]),
                PENDING            = r["PENDING"]            == DBNull.Value ? 0 : Convert.ToInt32(r["PENDING"]),
                APPROVED           = r["APPROVED"]           == DBNull.Value ? 0 : Convert.ToInt32(r["APPROVED"]),
                REJECTED           = r["REJECTED"]           == DBNull.Value ? 0 : Convert.ToInt32(r["REJECTED"]),
                ASSIGNED_PENDING   = r["ASSIGNED_PENDING"]   == DBNull.Value ? 0 : Convert.ToInt32(r["ASSIGNED_PENDING"]),
                ASSIGNED_CONFIRMED = r["ASSIGNED_CONFIRMED"] == DBNull.Value ? 0 : Convert.ToInt32(r["ASSIGNED_CONFIRMED"]),
            }, summaryParams);

            var summary = summaryRows.FirstOrDefault() ?? new LeaveSummary();

            if (summary.TOTAL == 0)
                return Ok(new { success = true, summary, total = 0, page, page_size, total_pages = 0, data = new List<LeaveListModel>() });

            string sqlData = $@"
                SELECT /*+ FIRST_ROWS({page_size}) */ * FROM (
                    SELECT T.*, ROW_NUMBER() OVER (ORDER BY T.STATUS,
                                                             CASE WHEN T.REQUESTER_ROLE = 'Expat' THEN 1 WHEN T.REQUESTER_ROLE = 'Manager' THEN 2 WHEN T.REQUESTER_ROLE = 'DeputyManager' THEN 3 WHEN T.REQUESTER_ROLE = 'Supervisor' THEN 4 WHEN T.REQUESTER_ROLE = 'HR' THEN 5 WHEN T.REQUESTER_ROLE = 'Clerk' THEN 6 WHEN T.REQUESTER_ROLE = 'Employee' THEN 7 ELSE 8 END,
                                                             T.FROM_DATE DESC) RN
                    FROM (
                        SELECT L.REQUEST_ID, L.EMPCD, EC.CNAME EMP_NAME,
                               EC.DEPTCD DEPT_ID, B.DEPTNM DEPT_NAME,
                               EC.LINECD LINE_ID, B.TEAMNM LINE_NAME,
                               EC.WORKCD WORK_ID, B.WORKNM WORK_NAME,
                               L.LEAVE_TYPE, L.SOURCE, L.FROM_DATE, L.TO_DATE, L.TOTAL_DAYS, L.REASON,
                               R.STATUS, L.CONFIRM_STATUS, L.CREATED_DATE,
                               R.FINAL_APPROVER, AP.CNAME APPROVER_NAME, R.FINAL_DATE, R.REMARK,
                               RR.ROLE_NAME REQUESTER_ROLE,
                               L.DOC_STATUS, L.DOC_SUBMITTED_DATE, L.DOC_SUBMITTED_BY, L.DOC_REMARK
                        {fromSql}{whereSql}
                    ) T
                ) WHERE RN > :R_MIN AND RN <= :R_MAX";

            var dataParams = baseParams.Select(p => (OracleParameter)p.Clone()).ToList();
            dataParams.Add(new OracleParameter("R_MIN", offset));
            dataParams.Add(new OracleParameter("R_MAX", maxRn));

            var list = await _oracleService.ExecuteQueryAsync(sqlData, r => new LeaveListModel
            {
                REQUEST_ID     = r["REQUEST_ID"]?.ToString()   ?? "",
                EMPCD          = r["EMPCD"]?.ToString()         ?? "",
                EMP_NAME       = r["EMP_NAME"]?.ToString(),
                DEPT_ID        = r["DEPT_ID"]?.ToString(),
                DEPT_NAME      = r["DEPT_NAME"]?.ToString(),
                LINE_ID        = r["LINE_ID"]?.ToString(),
                LINE_NAME      = r["LINE_NAME"]?.ToString(),
                WORK_ID        = r["WORK_ID"]?.ToString(),
                WORK_NAME      = r["WORK_NAME"]?.ToString(),
                LEAVE_TYPE     = r["LEAVE_TYPE"]?.ToString(),
                SOURCE         = r["SOURCE"]?.ToString(),
                FROM_DATE      = r["FROM_DATE"]    == DBNull.Value ? null : Convert.ToDateTime(r["FROM_DATE"]),
                TO_DATE        = r["TO_DATE"]      == DBNull.Value ? null : Convert.ToDateTime(r["TO_DATE"]),
                TOTAL_DAYS     = r["TOTAL_DAYS"]   == DBNull.Value ? null : Convert.ToDecimal(r["TOTAL_DAYS"]),
                REASON         = r["REASON"]?.ToString(),
                STATUS         = r["STATUS"]?.ToString(),
                CONFIRM_STATUS = r["CONFIRM_STATUS"]?.ToString(),
                CREATED_DATE   = r["CREATED_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["CREATED_DATE"]),
                FINAL_APPROVER = r["FINAL_APPROVER"]?.ToString(),
                APPROVER_NAME  = r["APPROVER_NAME"]?.ToString(),
                FINAL_DATE     = r["FINAL_DATE"]   == DBNull.Value ? null : Convert.ToDateTime(r["FINAL_DATE"]),
                REMARK         = r["REMARK"]?.ToString(),
                REQUESTER_ROLE = r["REQUESTER_ROLE"]?.ToString(),
                DOC_STATUS         = r["DOC_STATUS"]?.ToString(),
                DOC_SUBMITTED_DATE = r["DOC_SUBMITTED_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["DOC_SUBMITTED_DATE"]),
                DOC_SUBMITTED_BY   = r["DOC_SUBMITTED_BY"]?.ToString(),
                DOC_REMARK         = r["DOC_REMARK"]?.ToString()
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
    // POST /apiHR/Leave/doc-submitted — HR/Clerk/Admin đánh dấu đã nhận giấy tờ
    // ─────────────────────────────────────────────────────────────────────────
    [HttpPost("doc-submitted")]
    public async Task<IActionResult> DocSubmitted([FromBody] LeaveDocStatusRequest model)
    {
        try
        {
            if (model == null || string.IsNullOrEmpty(model.REQUEST_ID) || string.IsNullOrEmpty(model.ACTOR_EMPCD))
                return Ok(new { success = false, message = "Thiếu thông tin" });

            var roleRows = await _oracleService.ExecuteQueryAsync(
                "SELECT RR.ROLE_NAME FROM HRMS.HR_USERS U LEFT JOIN HRMS.HR_ROLES RR ON RR.ID = U.ROLE_ID WHERE U.EMPCD = :EMPCD AND ROWNUM = 1",
                r => r["ROLE_NAME"]?.ToString(),
                new OracleParameter("EMPCD", model.ACTOR_EMPCD));
            string? role = roleRows.FirstOrDefault();
            if (role != "HR" && role != "Clerk" && role != "Admin" && !await DeptRoleHelper.HasAnyRoleAsync(_oracleService, model.ACTOR_EMPCD, "HR"))
                return Ok(new { success = false, message = "Bạn không có quyền cập nhật giấy tờ" });

            var statusRows = await _oracleService.ExecuteQueryAsync(
                "SELECT R.STATUS FROM HRMS.HR_REQUEST R WHERE R.REQUEST_ID = :ID AND ROWNUM = 1",
                r => r["STATUS"]?.ToString() ?? "",
                new OracleParameter("ID", model.REQUEST_ID));
            string? curStatus = statusRows.FirstOrDefault();
            if (curStatus == null) return Ok(new { success = false, message = "Không tìm thấy đơn nghỉ phép" });
            // Chỉ được cập nhật giấy tờ khi đơn đã ở trạng thái "Đã duyệt".
            if (!DocEditableStatuses.Contains(curStatus))
                return Ok(new { success = false, message = "Chỉ được cập nhật giấy tờ khi đơn đã Đã duyệt hoặc đã Sắp lịch nghỉ" });

            int rows = await _oracleService.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_LEAVE_REQUEST
                SET DOC_STATUS = 'SUBMITTED', DOC_SUBMITTED_DATE = SYSDATE, DOC_SUBMITTED_BY = :ACTOR,
                    UPDATED_BY = :ACTOR1, UPDATED_DATE = SYSDATE
                WHERE REQUEST_ID = :REQUEST_ID",
                new OracleParameter("ACTOR",      model.ACTOR_EMPCD),
                new OracleParameter("ACTOR1",     model.ACTOR_EMPCD),
                new OracleParameter("REQUEST_ID", model.REQUEST_ID));

            if (rows == 0)
                return Ok(new { success = false, message = "Không tìm thấy đơn nghỉ phép" });

            return Ok(new { success = true, message = "Đã cập nhật: đã nộp giấy tờ" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // POST /apiHR/Leave/doc-resubmit-request — HR/Clerk/Admin yêu cầu NV nộp lại giấy tờ
    // ─────────────────────────────────────────────────────────────────────────
    [HttpPost("doc-resubmit-request")]
    public async Task<IActionResult> DocResubmitRequest([FromBody] LeaveDocStatusRequest model)
    {
        try
        {
            if (model == null || string.IsNullOrEmpty(model.REQUEST_ID) || string.IsNullOrEmpty(model.ACTOR_EMPCD))
                return Ok(new { success = false, message = "Thiếu thông tin" });

            var roleRows = await _oracleService.ExecuteQueryAsync(
                "SELECT RR.ROLE_NAME FROM HRMS.HR_USERS U LEFT JOIN HRMS.HR_ROLES RR ON RR.ID = U.ROLE_ID WHERE U.EMPCD = :EMPCD AND ROWNUM = 1",
                r => r["ROLE_NAME"]?.ToString(),
                new OracleParameter("EMPCD", model.ACTOR_EMPCD));
            string? role = roleRows.FirstOrDefault();
            if (role != "HR" && role != "Clerk" && role != "Admin" && !await DeptRoleHelper.HasAnyRoleAsync(_oracleService, model.ACTOR_EMPCD, "HR"))
                return Ok(new { success = false, message = "Bạn không có quyền yêu cầu nộp lại" });

            var infoRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT L.EMPCD, L.LEAVE_TYPE, L.FROM_DATE, L.TO_DATE, R.STATUS
                FROM HRMS.HR_LEAVE_REQUEST L JOIN HRMS.HR_REQUEST R ON R.REQUEST_ID = L.REQUEST_ID
                WHERE L.REQUEST_ID = :REQUEST_ID AND ROWNUM = 1",
                r => new {
                    Empcd     = r["EMPCD"]?.ToString(),
                    LeaveType = r["LEAVE_TYPE"]?.ToString(),
                    FromDate  = Convert.ToDateTime(r["FROM_DATE"]),
                    ToDate    = Convert.ToDateTime(r["TO_DATE"]),
                    Status    = r["STATUS"]?.ToString() ?? ""
                },
                new OracleParameter("REQUEST_ID", model.REQUEST_ID));

            var info = infoRows.FirstOrDefault();
            if (info == null)
                return Ok(new { success = false, message = "Không tìm thấy đơn nghỉ phép" });
            // Chỉ được cập nhật giấy tờ khi đơn đã Đã duyệt hoặc đã Sắp lịch nghỉ (quản lý/Admin
            // sắp lịch tính như đã chốt, dù STATUS mãi mãi là ASSIGNED chứ không qua APPROVED).
            if (!DocEditableStatuses.Contains(info.Status))
                return Ok(new { success = false, message = "Chỉ được cập nhật giấy tờ khi đơn đã Đã duyệt hoặc đã Sắp lịch nghỉ" });

            int rows = await _oracleService.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_LEAVE_REQUEST
                SET DOC_STATUS = 'RESUBMIT_REQUESTED', DOC_REMARK = :REMARK,
                    UPDATED_BY = :ACTOR, UPDATED_DATE = SYSDATE
                WHERE REQUEST_ID = :REQUEST_ID",
                new OracleParameter("REMARK",     (object?)model.REMARK ?? DBNull.Value),
                new OracleParameter("ACTOR",      model.ACTOR_EMPCD),
                new OracleParameter("REQUEST_ID", model.REQUEST_ID));

            if (rows == 0)
                return Ok(new { success = false, message = "Không tìm thấy đơn nghỉ phép" });

            if (!string.IsNullOrEmpty(info.Empcd))
                _notiSvc.LeaveDocResubmitRequested(info.Empcd, model.ACTOR_EMPCD, info.LeaveType ?? "", info.FromDate, info.ToDate, model.REMARK);

            return Ok(new { success = true, message = "Đã gửi yêu cầu nộp lại giấy tờ" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // GET /apiHR/Leave/doc-day-list?requestId= — Danh sách từng ngày trong đơn + trạng thái đã
    // xác nhận nộp giấy hay chưa (để HR tick chọn ngày nào có giấy khi xác nhận).
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("doc-day-list")]
    public async Task<IActionResult> GetDocDayList(string requestId)
    {
        try
        {
            var reqRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT L.EMPCD, L.FROM_DATE, L.TO_DATE FROM HRMS.HR_LEAVE_REQUEST L
                WHERE L.REQUEST_ID = :ID AND ROWNUM = 1",
                r => new {
                    Empcd    = r["EMPCD"]?.ToString() ?? "",
                    FromDate = Convert.ToDateTime(r["FROM_DATE"]),
                    ToDate   = Convert.ToDateTime(r["TO_DATE"])
                },
                new OracleParameter("ID", requestId));

            var info = reqRows.FirstOrDefault();
            if (info == null) return Ok(new { success = false, message = "Không tìm thấy đơn nghỉ phép" });

            var confirmedRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT TO_CHAR(LEAVE_DATE,'YYYY-MM-DD') D, LEAVECD, REMARK, CONFIRMED_BY, CONFIRMED_DATE
                FROM HRMS.HR_LEAVE_DOC_DAY WHERE REQUEST_ID = :ID",
                r => new {
                    Date          = r["D"]?.ToString() ?? "",
                    Leavecd       = r["LEAVECD"]?.ToString(),
                    Remark        = r["REMARK"]?.ToString(),
                    ConfirmedBy   = r["CONFIRMED_BY"]?.ToString(),
                    ConfirmedDate = r["CONFIRMED_DATE"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["CONFIRMED_DATE"])
                },
                new OracleParameter("ID", requestId));
            var byDate = confirmedRows.ToDictionary(x => x.Date);

            var days = new List<object>();
            for (var d = info.FromDate.Date; d <= info.ToDate.Date; d = d.AddDays(1))
            {
                var key = d.ToString("yyyy-MM-dd");
                if (byDate.TryGetValue(key, out var c))
                    days.Add(new { date = key, confirmed = true, leavecd = c.Leavecd, remark = c.Remark, confirmedBy = c.ConfirmedBy, confirmedDate = c.ConfirmedDate });
                else
                    days.Add(new { date = key, confirmed = false, leavecd = (string?)null, remark = (string?)null, confirmedBy = (string?)null, confirmedDate = (DateTime?)null });
            }

            return Ok(new { success = true, empcd = info.Empcd, days });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // POST /apiHR/Leave/doc-confirm-days — HR xác nhận nộp giấy theo từng ngày, tự gõ Absent
    // Code/remark (không đoán tự động) — app ghi thẳng sang ERP (EFM410) cho đúng những ngày đó,
    // đồng thời lưu lịch sử vào HR_LEAVE_DOC_DAY để tính đúng trạng thái nộp thiếu/đủ ngày.
    // ─────────────────────────────────────────────────────────────────────────
    [HttpPost("doc-confirm-days")]
    public async Task<IActionResult> DocConfirmDays([FromBody] LeaveDocConfirmDaysRequest model)
    {
        try
        {
            if (model == null || string.IsNullOrEmpty(model.REQUEST_ID) || string.IsNullOrEmpty(model.ACTOR_EMPCD))
                return Ok(new { success = false, message = "Thiếu thông tin" });
            if (model.DAYS == null || model.DAYS.Count == 0)
                return Ok(new { success = false, message = "Chưa chọn ngày nào" });

            var roleRows = await _oracleService.ExecuteQueryAsync(
                "SELECT RR.ROLE_NAME FROM HRMS.HR_USERS U LEFT JOIN HRMS.HR_ROLES RR ON RR.ID = U.ROLE_ID WHERE U.EMPCD = :EMPCD AND ROWNUM = 1",
                r => r["ROLE_NAME"]?.ToString(),
                new OracleParameter("EMPCD", model.ACTOR_EMPCD));
            string? role = roleRows.FirstOrDefault();
            if (role != "HR" && role != "Clerk" && role != "Admin" && !await DeptRoleHelper.HasAnyRoleAsync(_oracleService, model.ACTOR_EMPCD, "HR"))
                return Ok(new { success = false, message = "Bạn không có quyền cập nhật giấy tờ" });

            var reqRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT L.EMPCD, L.FROM_DATE, L.TO_DATE, R.STATUS
                FROM HRMS.HR_LEAVE_REQUEST L JOIN HRMS.HR_REQUEST R ON R.REQUEST_ID = L.REQUEST_ID
                WHERE L.REQUEST_ID = :ID AND ROWNUM = 1",
                r => new {
                    Empcd    = r["EMPCD"]?.ToString() ?? "",
                    FromDate = Convert.ToDateTime(r["FROM_DATE"]),
                    ToDate   = Convert.ToDateTime(r["TO_DATE"]),
                    Status   = r["STATUS"]?.ToString() ?? ""
                },
                new OracleParameter("ID", model.REQUEST_ID));

            var info = reqRows.FirstOrDefault();
            if (info == null) return Ok(new { success = false, message = "Không tìm thấy đơn nghỉ phép" });
            // Chỉ được cập nhật giấy tờ khi đơn đã Đã duyệt hoặc đã Sắp lịch nghỉ — các trạng thái
            // khác (chờ duyệt, từ chối...) chưa chốt nên chưa cho ghi ERP.
            if (!DocEditableStatuses.Contains(info.Status))
                return Ok(new { success = false, message = "Chỉ được cập nhật giấy tờ khi đơn đã Đã duyệt hoặc đã Sắp lịch nghỉ" });

            int totalDays = (info.ToDate.Date - info.FromDate.Date).Days + 1;

            foreach (var day in model.DAYS)
            {
                if (!DateTime.TryParse(day.DATE, out var d)) continue;
                if (d.Date < info.FromDate.Date || d.Date > info.ToDate.Date) continue; // chặn ghi ngày ngoài khoảng đơn

                // Mã là TÙY CHỌN — để trống nghĩa là giữ nguyên mã cũ trên ERP, chỉ đổi Remark (VD
                // case SI: mã vẫn "CP" như cũ, chỉ cần thêm "BHXH" vào remark, không cần gõ lại mã).
                var leavecdInput = string.IsNullOrWhiteSpace(day.LEAVECD) ? null : day.LEAVECD.Trim().ToUpperInvariant();
                var remark       = string.IsNullOrWhiteSpace(day.REMARK)  ? null : day.REMARK!.Trim();
                if (leavecdInput == null && remark == null) continue; // không nhập gì thì bỏ qua ngày này

                // Ghi thẳng sang ERP trước — UPDATE nếu ngày đó đã có dòng EFM410 (thường có sẵn, do
                // lúc duyệt/sắp lịch đã insert qua SP_015_NEW). NVL giữ nguyên cột nào HR để trống.
                int updated = await _oracleService.ExecuteNonQueryAsync(@"
                    UPDATE HRMS.EFM410
                    SET LEAVECD = NVL(:LEAVECD, LEAVECD), REMAR = NVL(:REMARK, REMAR), APPROVED_BY = :ACTOR
                    WHERE EMPCD = :EMPCD AND FR_DAT = :LEAVE_DATE",
                    new OracleParameter("LEAVECD",    (object?)leavecdInput ?? DBNull.Value),
                    new OracleParameter("REMARK",     (object?)remark ?? DBNull.Value),
                    new OracleParameter("ACTOR",      model.ACTOR_EMPCD),
                    new OracleParameter("EMPCD",      info.Empcd),
                    new OracleParameter("LEAVE_DATE", OracleDbType.Date) { Value = d.Date });

                if (updated == 0)
                {
                    // Chưa có dòng ERP cho ngày này — bắt buộc phải có Mã mới tạo được (cột NOT NULL),
                    // để trống thì không đủ thông tin để insert, đành bỏ qua ngày này.
                    if (leavecdInput == null) continue;
                    await _oracleService.ExecuteNonQueryAsync(@"
                        INSERT INTO HRMS.EFM410 (EMPCD, LEAVECD, FR_DAT, IN_ID, REMAR, APPROVED_BY)
                        VALUES (:EMPCD, :LEAVECD, :LEAVE_DATE, :ACTOR, :REMARK, :ACTOR)",
                        new OracleParameter("EMPCD",      info.Empcd),
                        new OracleParameter("LEAVECD",    leavecdInput),
                        new OracleParameter("LEAVE_DATE", OracleDbType.Date) { Value = d.Date },
                        new OracleParameter("ACTOR",      model.ACTOR_EMPCD),
                        new OracleParameter("REMARK",     (object?)remark ?? DBNull.Value));
                }

                // Đọc lại mã/remark THẬT SỰ đang có trên ERP sau khi ghi — để lưu đúng vào lịch sử
                // xác nhận, kể cả khi HR để trống Mã (giữ nguyên mã cũ).
                var efmNow = await _oracleService.ExecuteQueryAsync(
                    "SELECT LEAVECD, REMAR FROM HRMS.EFM410 WHERE EMPCD = :EMPCD AND FR_DAT = :LEAVE_DATE",
                    r => new { Leavecd = r["LEAVECD"]?.ToString() ?? "", Remark = r["REMAR"]?.ToString() },
                    new OracleParameter("EMPCD",      info.Empcd),
                    new OracleParameter("LEAVE_DATE", OracleDbType.Date) { Value = d.Date });
                var final = efmNow.FirstOrDefault();
                if (final == null) continue;

                // Lưu lịch sử xác nhận trên MySamho (ai xác nhận, ngày nào, ghi gì) — nguồn xác định
                // trạng thái "đã nộp", không dựa vào việc đoán nội dung EFM410 như job đối chiếu cũ.
                await _oracleService.ExecuteNonQueryAsync(@"
                    MERGE INTO HRMS.HR_LEAVE_DOC_DAY T
                    USING (SELECT :REQUEST_ID AS REQUEST_ID, :LEAVE_DATE AS LEAVE_DATE FROM DUAL) S
                    ON (T.REQUEST_ID = S.REQUEST_ID AND T.LEAVE_DATE = S.LEAVE_DATE)
                    WHEN MATCHED THEN UPDATE SET
                        T.LEAVECD = :LEAVECD, T.REMARK = :REMARK,
                        T.CONFIRMED_BY = :ACTOR, T.CONFIRMED_DATE = SYSDATE
                    WHEN NOT MATCHED THEN INSERT
                        (REQUEST_ID, LEAVE_DATE, EMPCD, LEAVECD, REMARK, CONFIRMED_BY, CONFIRMED_DATE)
                    VALUES
                        (:REQUEST_ID, :LEAVE_DATE, :EMPCD, :LEAVECD, :REMARK, :ACTOR, SYSDATE)",
                    new OracleParameter("REQUEST_ID", model.REQUEST_ID),
                    new OracleParameter("LEAVE_DATE", OracleDbType.Date) { Value = d.Date },
                    new OracleParameter("EMPCD",      info.Empcd),
                    new OracleParameter("LEAVECD",    final.Leavecd),
                    new OracleParameter("REMARK",     (object?)final.Remark ?? DBNull.Value),
                    new OracleParameter("ACTOR",      model.ACTOR_EMPCD));
            }

            // Đủ hết số ngày trong đơn -> SUBMITTED; còn thiếu vài ngày -> PARTIALLY_SUBMITTED.
            var confirmedCountRows = await _oracleService.ExecuteQueryAsync(
                "SELECT COUNT(*) CNT FROM HRMS.HR_LEAVE_DOC_DAY WHERE REQUEST_ID = :ID",
                r => Convert.ToInt32(r["CNT"]),
                new OracleParameter("ID", model.REQUEST_ID));
            int confirmedCount = confirmedCountRows.FirstOrDefault();
            string newStatus = confirmedCount >= totalDays ? "SUBMITTED" : "PARTIALLY_SUBMITTED";

            await _oracleService.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_LEAVE_REQUEST
                SET DOC_STATUS = :STATUS, DOC_SUBMITTED_DATE = SYSDATE, DOC_SUBMITTED_BY = :ACTOR,
                    UPDATED_BY = :ACTOR2, UPDATED_DATE = SYSDATE
                WHERE REQUEST_ID = :ID",
                new OracleParameter("STATUS", newStatus),
                new OracleParameter("ACTOR",  model.ACTOR_EMPCD),
                new OracleParameter("ACTOR2", model.ACTOR_EMPCD),
                new OracleParameter("ID",     model.REQUEST_ID));

            return Ok(new {
                success = true,
                message = $"Đã ghi nhận {model.DAYS.Count} ngày — tổng {confirmedCount}/{totalDays} ngày đã nộp giấy",
                docStatus = newStatus, confirmedCount, totalDays
            });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // HR đổi ý (2026-09-10): bỏ kiểu gõ tay trong đơn nghỉ MySamho, chuyển sang sửa trực tiếp trên
    // 1 trang riêng y chang màn ERP thật (theo đúng SQL HR đưa) — CHỈ sửa được Leavecd + Remark,
    // các cột còn lại (NV, ngày, phòng ban...) chỉ xem. Sửa xong tự map ngược lại đơn nghỉ MySamho
    // tương ứng (nếu ngày đó thuộc 1 đơn Đã duyệt cần giấy tờ) để cập nhật DOC_STATUS luôn — gộp
    // 2 bước (sửa ERP + đánh dấu đã nộp bên MySamho) thành 1 cho gọn.
    //
    // GET /apiHR/Leave/erp-absent-list — danh sách EFM410 trong khoảng ngày, y chang màn ERP.
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("erp-absent-list")]
    public async Task<IActionResult> GetErpAbsentList(
        string date_from, string date_to, string? empcd = null, string? deptcd = null,
        string? linecd = null, string? workcd = null, string? leavecd = null,
        string? ms_status = null, string? ms_leave_type = null,
        string? doc_status = null, string? remark = null, int page = 1, int page_size = 100)
    {
        try
        {
            if (string.IsNullOrEmpty(date_from) || string.IsNullOrEmpty(date_to))
                return Ok(new { success = false, message = "Thiếu khoảng ngày" });
            if (!DateTime.TryParse(date_from, out var frDate) || !DateTime.TryParse(date_to, out var toDate))
                return Ok(new { success = false, message = "Ngày không hợp lệ" });

            var empcdP  = string.IsNullOrWhiteSpace(empcd)  ? "%" : $"%{empcd.Trim()}%";
            var deptcdP = string.IsNullOrWhiteSpace(deptcd) ? "%" : deptcd.Trim();
            var linecdP = string.IsNullOrWhiteSpace(linecd) ? "%" : linecd.Trim();
            var workcdP = string.IsNullOrWhiteSpace(workcd) ? "%" : workcd.Trim();
            var leavecdP= string.IsNullOrWhiteSpace(leavecd)? "%" : leavecd.Trim();
            var msLeaveTypeP = string.IsNullOrWhiteSpace(ms_leave_type) ? null : ms_leave_type.Trim().ToUpperInvariant();

            // Lọc theo đơn MySamho tương ứng đã duyệt hay chưa — dùng EXISTS/NOT EXISTS riêng (không
            // parse lại MS_COMBINED) cho gọn. "Đã duyệt" tính luôn Sắp lịch nghỉ (ASSIGNED) — đồng
            // nhất với rule "quản lý/Admin sắp lịch tính như đã duyệt" áp dụng toàn hệ thống.
            string msStatusFilter = ms_status switch
            {
                "APPROVED" => @"
                  AND EXISTS (SELECT 1 FROM HRMS.HR_LEAVE_REQUEST ML JOIN HRMS.HR_REQUEST MR ON MR.REQUEST_ID = ML.REQUEST_ID
                              WHERE ML.EMPCD = A.EMPCD AND A.FR_DAT BETWEEN ML.FROM_DATE AND ML.TO_DATE
                                AND MR.STATUS IN ('APPROVED','ASSIGNED'))",
                // 1 nhân viên/ngày hiếm khi có > 1 đơn MySamho trùng nhau, nhưng nếu có (VD bị từ
                // chối rồi nộp lại) thì msSub bên dưới LUÔN ưu tiên hiện đơn Đã duyệt/Sắp lịch nếu
                // có — nên "chưa duyệt" phải là "có đơn NHƯNG không có đơn nào Đã duyệt/Sắp lịch cả",
                // chứ không phải chỉ "có 1 đơn chưa duyệt" (dễ sai khi có nhiều đơn trùng ngày).
                "NOT_APPROVED" => @"
                  AND EXISTS (SELECT 1 FROM HRMS.HR_LEAVE_REQUEST ML JOIN HRMS.HR_REQUEST MR ON MR.REQUEST_ID = ML.REQUEST_ID
                              WHERE ML.EMPCD = A.EMPCD AND A.FR_DAT BETWEEN ML.FROM_DATE AND ML.TO_DATE)
                  AND NOT EXISTS (SELECT 1 FROM HRMS.HR_LEAVE_REQUEST ML2 JOIN HRMS.HR_REQUEST MR2 ON MR2.REQUEST_ID = ML2.REQUEST_ID
                              WHERE ML2.EMPCD = A.EMPCD AND A.FR_DAT BETWEEN ML2.FROM_DATE AND ML2.TO_DATE
                                AND MR2.STATUS IN ('APPROVED','ASSIGNED'))",
                _ => ""
            };
            // Lọc theo loại nghỉ trên MySamho (AL/NL/SI/DT/DC/CT/VS/DS/KT) — khác với filter "Mã
            // nghỉ" (lọc theo Absent Code bên ERP), cái này lọc theo LEAVE_TYPE của đơn MySamho map
            // sang ngày đó (yêu cầu 2026-09-10).
            string msLeaveTypeFilter = msLeaveTypeP == null ? "" : @"
                  AND EXISTS (SELECT 1 FROM HRMS.HR_LEAVE_REQUEST ML4 JOIN HRMS.HR_REQUEST MR4 ON MR4.REQUEST_ID = ML4.REQUEST_ID
                              WHERE ML4.EMPCD = A.EMPCD AND A.FR_DAT BETWEEN ML4.FROM_DATE AND ML4.TO_DATE
                                AND ML4.LEAVE_TYPE = :MS_LEAVE_TYPE)";

            // Lọc theo trạng thái nộp giấy tờ (yêu cầu 2026-09-17) — "Chưa nộp" chỉ áp dụng cho các
            // loại BẮT BUỘC nộp giấy (SI/DT/DC/VS/KT, xem DocRequiredTypes) và DOC_STATUS còn NULL.
            string docStatusFilter = doc_status switch
            {
                "SUBMITTED" => @"
                  AND EXISTS (SELECT 1 FROM HRMS.HR_LEAVE_REQUEST ML5 JOIN HRMS.HR_REQUEST MR5 ON MR5.REQUEST_ID = ML5.REQUEST_ID
                              WHERE ML5.EMPCD = A.EMPCD AND A.FR_DAT BETWEEN ML5.FROM_DATE AND ML5.TO_DATE
                                AND ML5.DOC_STATUS = 'SUBMITTED')",
                "PARTIALLY_SUBMITTED" => @"
                  AND EXISTS (SELECT 1 FROM HRMS.HR_LEAVE_REQUEST ML5 JOIN HRMS.HR_REQUEST MR5 ON MR5.REQUEST_ID = ML5.REQUEST_ID
                              WHERE ML5.EMPCD = A.EMPCD AND A.FR_DAT BETWEEN ML5.FROM_DATE AND ML5.TO_DATE
                                AND ML5.DOC_STATUS = 'PARTIALLY_SUBMITTED')",
                "NOT_SUBMITTED" => @"
                  AND EXISTS (SELECT 1 FROM HRMS.HR_LEAVE_REQUEST ML5 JOIN HRMS.HR_REQUEST MR5 ON MR5.REQUEST_ID = ML5.REQUEST_ID
                              WHERE ML5.EMPCD = A.EMPCD AND A.FR_DAT BETWEEN ML5.FROM_DATE AND ML5.TO_DATE
                                AND ML5.LEAVE_TYPE IN ('SI','DT','DC','VS','KT') AND ML5.DOC_STATUS IS NULL)",
                _ => ""
            };

            // Lọc theo Remark (ERP EFM410.REMAR) — tìm gần đúng, không phân biệt hoa/thường.
            string remarkFilter = string.IsNullOrWhiteSpace(remark) ? "" : "AND UPPER(A.REMAR) LIKE UPPER(:REMARK_LIKE)";

            // Tái sử dụng đúng điều kiện WHERE/JOIN theo SQL HR đưa cho cả 2 câu (đếm tổng + lấy trang).
            string baseFrom = $@"
                FROM HRMS.EFM410 A
                INNER JOIN HRMS.ECM100 B ON A.EMPCD = B.EMPCD
                INNER JOIN HRMS.EAM410 C ON B.DEPTCD = C.DEPTCD AND B.LINECD = C.LINECD AND B.WORKCD = C.WORKCD
                INNER JOIN HRMS.EAM700 D ON A.LEAVECD = D.LEAVECD
                LEFT JOIN  HRMS.ECM100 APV ON APV.EMPCD = A.APPROVED_BY
                WHERE A.FR_DAT BETWEEN :FR_DATE AND :TO_DATE
                  AND A.EMPCD  LIKE :EMPCD
                  AND B.DEPTCD LIKE :DEPTCD
                  AND B.LINECD LIKE :LINECD
                  AND B.WORKCD LIKE :WORKCD
                  AND A.LEAVECD LIKE :LEAVECD
                  AND NOT EXISTS (SELECT 'X' FROM HRMS.EFM410_WAIT W
                                  WHERE W.EMPCD = A.EMPCD AND W.FR_DAT = A.FR_DAT AND W.FLAG_APPROVE = 'N')
                  {msStatusFilter}
                  {msLeaveTypeFilter}
                  {docStatusFilter}
                  {remarkFilter}";

            // Local function tạo OracleParameter MỚI mỗi lần gọi (không tái dùng lại instance cũ giữa
            // 2 lệnh COUNT/DATA) — thêm MS_LEAVE_TYPE/REMARK_LIKE vào cuối danh sách chỉ khi có lọc.
            OracleParameter[] MakeParams()
            {
                var list = new List<OracleParameter> {
                    new OracleParameter("FR_DATE", OracleDbType.Date) { Value = frDate.Date },
                    new OracleParameter("TO_DATE", OracleDbType.Date) { Value = toDate.Date },
                    new OracleParameter("EMPCD",   empcdP),
                    new OracleParameter("DEPTCD",  deptcdP),
                    new OracleParameter("LINECD",  linecdP),
                    new OracleParameter("WORKCD",  workcdP),
                    new OracleParameter("LEAVECD", leavecdP)
                };
                if (msLeaveTypeP != null) list.Add(new OracleParameter("MS_LEAVE_TYPE", msLeaveTypeP));
                if (!string.IsNullOrWhiteSpace(remark)) list.Add(new OracleParameter("REMARK_LIKE", $"%{remark.Trim()}%"));
                return list.ToArray();
            }

            var countRows = await _oracleService.ExecuteQueryAsync(
                "SELECT COUNT(*) CNT " + baseFrom,
                r => Convert.ToInt32(r["CNT"]),
                MakeParams());
            int total = countRows.FirstOrDefault();

            int safePage = Math.Max(1, page);
            int safeSize = Math.Max(1, Math.Min(page_size, 5000));
            int minRow = (safePage - 1) * safeSize;
            int maxRow = safePage * safeSize;

            // Gộp 5 giá trị MySamho vào 1 subquery correlated DUY NHẤT (nối chuỗi bằng CHR(1), tách
            // lại bên C#) thay vì chạy 5 subquery giống hệt nhau cho mỗi dòng — trước đây mỗi dòng
            // EFM410 phải quét HR_LEAVE_REQUEST tới 5 lần, giờ chỉ 1 lần (đỡ ~80% chi phí phần này).
            // Chỉ lấy 1 đơn đại diện (ROWNUM=1) đủ để hiện gợi ý cho HR, tránh nhân dòng nếu trùng ngày.
            // KHÔNG lọc theo LEAVE_TYPE ở đây (khác với ErpAbsentUpdate) — cột MySamho phải hiện MỌI
            // đơn có trên MySamho (kể cả Phép năm/AL...), không riêng 6 loại cần giấy tờ. Trước đây
            // lọc cứng IN ('SI','DT','DC','VS','DS','KT') khiến đơn AL/CT... bị báo nhầm "Chưa có
            // trên MySamho" dù NV đã nộp đơn thật (HR phát hiện 2026-09-10, VD NV 14123005).
            // Nếu 1 NV/ngày trùng > 1 đơn (VD bị từ chối rồi nộp lại) — ưu tiên hiện đơn Đã duyệt/Sắp
            // lịch trước (khớp với msStatusFilter phía trên: "chưa duyệt" nghĩa là hoàn toàn không có
            // đơn nào Đã duyệt/Sắp lịch, không phải chỉ tình cờ ROWNUM=1 vớ trúng đơn chưa duyệt).
            // MAX(...) KEEP (DENSE_RANK FIRST ORDER BY ...) = lấy đúng 1 giá trị từ dòng "hạng nhất"
            // theo thứ tự chỉ định, coi cả kết quả WHERE là 1 nhóm (không cần GROUP BY) — tránh phải
            // lồng thêm 1 lớp subquery/ROWNUM (Oracle 10g+, không phải LISTAGG nên vẫn hợp lệ).
            const string msSub = @"
                (SELECT MAX(ML.REQUEST_ID || CHR(1) || ML.LEAVE_TYPE || CHR(1) || MR.STATUS || CHR(1)
                             || NVL(ML.DOC_STATUS,'') || CHR(1) || NVL(ML.REASON,''))
                        KEEP (DENSE_RANK FIRST ORDER BY CASE WHEN MR.STATUS IN ('APPROVED','ASSIGNED') THEN 0 ELSE 1 END)
                 FROM HRMS.HR_LEAVE_REQUEST ML JOIN HRMS.HR_REQUEST MR ON MR.REQUEST_ID = ML.REQUEST_ID
                 WHERE ML.EMPCD = A.EMPCD AND A.FR_DAT BETWEEN ML.FROM_DATE AND ML.TO_DATE)";

            var dataSql = $@"
                SELECT * FROM (
                    SELECT ROWNUM RN, T.* FROM (
                        SELECT A.EMPCD, B.CNAME EMP_NAME, TO_CHAR(A.FR_DAT,'YYYY-MM-DD') FR_DATE,
                               A.LEAVECD, D.LEAVENM, A.REMAR, C.DEPTNM, C.TEAMNM, C.WORKNM,
                               B.DEPTCD, B.LINECD, B.WORKCD, A.APPROVED_BY, APV.CNAME APPROVED_BY_NAME,
                               {msSub} MS_COMBINED
                        {baseFrom}
                        ORDER BY A.FR_DAT, A.EMPCD
                    ) T WHERE ROWNUM <= :MAX_ROW
                ) WHERE RN > :MIN_ROW";

            var listParams = MakeParams().ToList();
            listParams.Add(new OracleParameter("MAX_ROW", maxRow));
            listParams.Add(new OracleParameter("MIN_ROW", minRow));

            var rawRows = await _oracleService.ExecuteQueryAsync(
                dataSql,
                r => new
                {
                    Empcd        = r["EMPCD"]?.ToString() ?? "",
                    EmpName      = r["EMP_NAME"]?.ToString(),
                    FrDate       = r["FR_DATE"]?.ToString(),
                    Leavecd      = r["LEAVECD"]?.ToString(),
                    Leavenm      = r["LEAVENM"]?.ToString(),
                    Remark       = r["REMAR"] == DBNull.Value ? null : r["REMAR"]?.ToString(),
                    DeptNm       = r["DEPTNM"]?.ToString(),
                    TeamNm       = r["TEAMNM"]?.ToString(),
                    WorkNm       = r["WORKNM"]?.ToString(),
                    Deptcd       = r["DEPTCD"]?.ToString(),
                    Linecd       = r["LINECD"]?.ToString(),
                    Workcd       = r["WORKCD"]?.ToString(),
                    ApprovedBy     = r["APPROVED_BY"] == DBNull.Value ? null : r["APPROVED_BY"]?.ToString(),
                    ApprovedByName = r["APPROVED_BY_NAME"] == DBNull.Value ? null : r["APPROVED_BY_NAME"]?.ToString(),
                    MsCombined   = r["MS_COMBINED"] == DBNull.Value ? null : r["MS_COMBINED"]?.ToString()
                },
                listParams.ToArray());

            // Tách MS_COMBINED (REQUEST_ID\x01LEAVE_TYPE\x01STATUS\x01DOC_STATUS\x01REASON) —
            // NVL() ở DOC_STATUS/REASON trong SQL trả '' cho null nên map lại thành null ở đây.
            var rows = rawRows.Select(x =>
            {
                var p = x.MsCombined?.Split('\u0001') ?? Array.Empty<string>();
                string? Part(int i) => i < p.Length && p[i].Length > 0 ? p[i] : null;
                return new
                {
                    x.Empcd, x.EmpName, x.FrDate, x.Leavecd, x.Leavenm, x.Remark,
                    x.DeptNm, x.TeamNm, x.WorkNm, x.Deptcd, x.Linecd, x.Workcd,
                    x.ApprovedBy, x.ApprovedByName,
                    MsRequestId = Part(0), MsLeaveType = Part(1), MsStatus = Part(2),
                    MsDocStatus = Part(3), MsReason = Part(4)
                };
            });

            return Ok(new {
                success = true, total, page = safePage, page_size = safeSize,
                total_pages = (int)Math.Ceiling(total / (double)safeSize),
                data = rows
            });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // GET /apiHR/Leave/absent-code-list — danh sách mã Absent Code gốc bên ERP (EAM700), cho combobox.
    [HttpGet("absent-code-list")]
    public async Task<IActionResult> GetAbsentCodeList()
    {
        try
        {
            var rows = await _oracleService.ExecuteQueryAsync(
                "SELECT LEAVECD, LEAVENM, SA_PAY FROM HRMS.EAM700 ORDER BY LEAVECD",
                r => new {
                    Code = r["LEAVECD"]?.ToString() ?? "",
                    Name = r["LEAVENM"]?.ToString() ?? "",
                    Pay  = r["SA_PAY"]?.ToString() == "Y"
                });
            return Ok(new { success = true, data = rows });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // POST /apiHR/Leave/erp-absent-update — sửa Leavecd/Remark 1 dòng EFM410 đã có sẵn (không tạo
    // mới), tự map ngược sang đơn nghỉ MySamho tương ứng (nếu có, đã Đã duyệt) để cập nhật DOC_STATUS.
    [HttpPost("erp-absent-update")]
    public async Task<IActionResult> ErpAbsentUpdate([FromBody] ErpAbsentUpdateRequest model)
    {
        try
        {
            if (model == null || string.IsNullOrEmpty(model.EMPCD) || string.IsNullOrEmpty(model.FR_DATE)
                || string.IsNullOrEmpty(model.LEAVECD) || string.IsNullOrEmpty(model.ACTOR_EMPCD))
                return Ok(new { success = false, message = "Thiếu thông tin" });
            if (!DateTime.TryParse(model.FR_DATE, out var frDate))
                return Ok(new { success = false, message = "Ngày không hợp lệ" });

            var roleRows = await _oracleService.ExecuteQueryAsync(
                "SELECT RR.ROLE_NAME FROM HRMS.HR_USERS U LEFT JOIN HRMS.HR_ROLES RR ON RR.ID = U.ROLE_ID WHERE U.EMPCD = :EMPCD AND ROWNUM = 1",
                r => r["ROLE_NAME"]?.ToString(),
                new OracleParameter("EMPCD", model.ACTOR_EMPCD));
            string? role = roleRows.FirstOrDefault();
            // Chỉ HR/Admin — Thư ký (Clerk) KHÔNG được sửa Absent Code ERP (yêu cầu 2026-09-10).
            if (role != "HR" && role != "Admin" && !await DeptRoleHelper.HasAnyRoleAsync(_oracleService, model.ACTOR_EMPCD, "HR"))
                return Ok(new { success = false, message = "Bạn không có quyền sửa" });

            var leavecd = model.LEAVECD.Trim().ToUpperInvariant();
            var remark  = string.IsNullOrWhiteSpace(model.REMARK) ? null : model.REMARK.Trim();

            // Trang gửi LEAVECD+REMARK cùng lúc mỗi lần Lưu (kể cả khi chỉ sửa mỗi Remark — ô Mã
            // nghỉ vẫn gửi lại nguyên giá trị cũ) — trước đây UPDATE luôn ghi đè APPROVED_BY = actor
            // dù Mã nghỉ không đổi, khiến "Người duyệt" bị đổi thành người chỉ sửa remark (bug thật,
            // báo 2026-09-17). Chỉ set lại APPROVED_BY khi LEAVECD THẬT SỰ đổi so với giá trị đang có.
            var oldCodeRows = await _oracleService.ExecuteQueryAsync(
                "SELECT LEAVECD FROM HRMS.EFM410 WHERE EMPCD = :EMPCD AND FR_DAT = :FR_DATE",
                r => r["LEAVECD"]?.ToString(),
                new OracleParameter("EMPCD",   model.EMPCD),
                new OracleParameter("FR_DATE", OracleDbType.Date) { Value = frDate.Date });

            if (oldCodeRows.Count == 0)
                return Ok(new { success = false, message = "Không tìm thấy dòng ERP cho nhân viên/ngày này" });

            bool codeChanged = !string.Equals(oldCodeRows[0], leavecd, StringComparison.OrdinalIgnoreCase);

            string updateSql = codeChanged
                ? "UPDATE HRMS.EFM410 SET LEAVECD = :LEAVECD, REMAR = :REMARK, APPROVED_BY = :ACTOR WHERE EMPCD = :EMPCD AND FR_DAT = :FR_DATE"
                : "UPDATE HRMS.EFM410 SET LEAVECD = :LEAVECD, REMAR = :REMARK WHERE EMPCD = :EMPCD AND FR_DAT = :FR_DATE";
            var updateParams = new List<OracleParameter>
            {
                new("LEAVECD", leavecd),
                new("REMARK",  (object?)remark ?? DBNull.Value),
            };
            if (codeChanged) updateParams.Add(new OracleParameter("ACTOR", model.ACTOR_EMPCD));
            updateParams.Add(new OracleParameter("EMPCD", model.EMPCD));
            updateParams.Add(new OracleParameter("FR_DATE", OracleDbType.Date) { Value = frDate.Date });

            int rows = await _oracleService.ExecuteNonQueryAsync(updateSql, updateParams.ToArray());

            if (rows == 0)
                return Ok(new { success = false, message = "Không tìm thấy dòng ERP cho nhân viên/ngày này" });

            // Map ngược sang MySamho — chỉ áp dụng khi ngày này thuộc 1 đơn nghỉ đã Đã duyệt HOẶC
            // đã Sắp lịch nghỉ (quản lý/Admin sắp lịch tính như đã chốt), loại cần giấy tờ.
            var msRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT L.REQUEST_ID, L.FROM_DATE, L.TO_DATE, L.TOTAL_DAYS FROM HRMS.HR_LEAVE_REQUEST L
                JOIN HRMS.HR_REQUEST R ON R.REQUEST_ID = L.REQUEST_ID
                WHERE L.EMPCD = :EMPCD AND :FR_DATE BETWEEN L.FROM_DATE AND L.TO_DATE
                  AND L.LEAVE_TYPE IN ('SI','DT','DC','VS','KT') AND R.STATUS IN ('APPROVED','ASSIGNED')
                  AND ROWNUM = 1",
                r => new {
                    RequestId = r["REQUEST_ID"]?.ToString() ?? "",
                    FromDate  = Convert.ToDateTime(r["FROM_DATE"]),
                    ToDate    = Convert.ToDateTime(r["TO_DATE"]),
                    TotalDays = r["TOTAL_DAYS"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(r["TOTAL_DAYS"])
                },
                new OracleParameter("EMPCD",   model.EMPCD),
                new OracleParameter("FR_DATE", OracleDbType.Date) { Value = frDate.Date });

            var ms = msRows.FirstOrDefault();
            bool mapped = false;
            string? newStatus = null;
            if (ms != null)
            {
                await _oracleService.ExecuteNonQueryAsync(@"
                    MERGE INTO HRMS.HR_LEAVE_DOC_DAY T
                    USING (SELECT :REQUEST_ID AS REQUEST_ID, :LEAVE_DATE AS LEAVE_DATE FROM DUAL) S
                    ON (T.REQUEST_ID = S.REQUEST_ID AND T.LEAVE_DATE = S.LEAVE_DATE)
                    WHEN MATCHED THEN UPDATE SET
                        T.LEAVECD = :LEAVECD, T.REMARK = :REMARK, T.CONFIRMED_BY = :ACTOR, T.CONFIRMED_DATE = SYSDATE
                    WHEN NOT MATCHED THEN INSERT
                        (REQUEST_ID, LEAVE_DATE, EMPCD, LEAVECD, REMARK, CONFIRMED_BY, CONFIRMED_DATE)
                    VALUES
                        (:REQUEST_ID, :LEAVE_DATE, :EMPCD, :LEAVECD, :REMARK, :ACTOR, SYSDATE)",
                    new OracleParameter("REQUEST_ID", ms.RequestId),
                    new OracleParameter("LEAVE_DATE", OracleDbType.Date) { Value = frDate.Date },
                    new OracleParameter("LEAVECD",    leavecd),
                    new OracleParameter("REMARK",     (object?)remark ?? DBNull.Value),
                    new OracleParameter("ACTOR",      model.ACTOR_EMPCD),
                    new OracleParameter("EMPCD",      model.EMPCD));

                // Dùng TOTAL_DAYS đã lưu sẵn trên đơn (tính đúng loại trừ Chủ Nhật lúc tạo đơn) —
                // KHÔNG tự tính lại (ToDate-FromDate+1) theo lịch thô, vì công ty không làm Chủ Nhật
                // nên ERP không bao giờ tạo dòng EFM410 cho ngày CN (trừ NV whitelist CN/loại DS) —
                // tính theo lịch thô sẽ khiến DOC_STATUS kẹt mãi ở PARTIALLY_SUBMITTED, không bao giờ
                // lên SUBMITTED được, dù HR đã xác nhận đủ hết các ngày EFM410 thực có (bug thật phát
                // hiện 2026-09-12, rõ nhất với đơn Vợ sanh 7-12 ngày luôn dính ít nhất 1 Chủ Nhật).
                decimal totalDays = ms.TotalDays ?? ((ms.ToDate.Date - ms.FromDate.Date).Days + 1);
                var cntRows = await _oracleService.ExecuteQueryAsync(
                    "SELECT COUNT(*) CNT FROM HRMS.HR_LEAVE_DOC_DAY WHERE REQUEST_ID = :ID",
                    r => Convert.ToInt32(r["CNT"]),
                    new OracleParameter("ID", ms.RequestId));
                int confirmedCount = cntRows.FirstOrDefault();
                newStatus = confirmedCount >= totalDays ? "SUBMITTED" : "PARTIALLY_SUBMITTED";

                await _oracleService.ExecuteNonQueryAsync(@"
                    UPDATE HRMS.HR_LEAVE_REQUEST
                    SET DOC_STATUS = :STATUS, DOC_SUBMITTED_DATE = SYSDATE, DOC_SUBMITTED_BY = :ACTOR,
                        UPDATED_BY = :ACTOR2, UPDATED_DATE = SYSDATE
                    WHERE REQUEST_ID = :ID",
                    new OracleParameter("STATUS", newStatus),
                    new OracleParameter("ACTOR",  model.ACTOR_EMPCD),
                    new OracleParameter("ACTOR2", model.ACTOR_EMPCD),
                    new OracleParameter("ID",     ms.RequestId));

                mapped = true;
            }

            return Ok(new {
                success = true,
                message = mapped ? $"Đã lưu ERP và cập nhật MySamho ({newStatus})" : "Đã lưu ERP (ngày này không thuộc đơn nghỉ MySamho nào cần giấy tờ)",
                mapped
            });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // GET /apiHR/Leave/erp-missing-list — đơn MySamho đã Đã duyệt/Sắp lịch NHƯNG chưa có dòng tương
    // ứng trong EFM410 (ERP) — phát hiện đúng bug "duyệt xong mà ERP không thấy" (xác nhận thật
    // 2026-11-02, case EMPCD 26073008 ngày 2/11/2026: STATUS=APPROVED nhưng EFM410 trống, nguyên
    // nhân chưa rõ 100% — nghi SP_015_NEW lỗi/timeout tạm thời lúc Approve chạy, chạy tay lại thì
    // thành công bình thường). erp-absent-list cũ chỉ đọc TỪ EFM410 làm gốc nên không bao giờ thấy
    // được case này (EFM410 trống thì không có gì để LEFT JOIN ra).
    // ─────────────────────────────────────────────────────────────────────────
    // Sinh từng ngày trong khoảng mỗi đơn bằng cross join với 1 bảng sinh số độc lập (SELECT LEVEL
    // FROM DUAL CONNECT BY...) — tương thích Oracle 10g+, không phải kỹ thuật bị cấm như FETCH
    // FIRST/LATERAL/JSON_TABLE. ĐÃ THỬ CONNECT BY trực tiếp trên HR_LEAVE_REQUEST trước (dùng mẹo
    // "PRIOR SYS_GUID() IS NOT NULL") nhưng dính ORA-01436 (CONNECT BY loop) ngay cả không có điều
    // kiện PRIOR cột nào — xác nhận thật qua test query 2026-11-02, đổi sang cross join cho chắc,
    // giới hạn tối đa 400 ngày/đơn (dư sức, đơn nghỉ thật không bao giờ dài vậy). Điều kiện "còn
    // thiếu ERP" mirror đúng logic skip trong Approve(): bỏ qua đúng ngày lễ (EAM800), trừ khi rơi
    // vào Chủ Nhật mà NV được phép nghỉ CN (loại DS hoặc trong whitelist HR_SUNDAY_LEAVE_ALLOWED).
    [HttpGet("erp-missing-list")]
    public async Task<IActionResult> GetErpMissingList(string date_from, string date_to, string? empcd = null)
    {
        try
        {
            if (string.IsNullOrEmpty(date_from) || string.IsNullOrEmpty(date_to))
                return Ok(new { success = false, message = "Thiếu khoảng ngày" });
            if (!DateTime.TryParse(date_from, out var frDate) || !DateTime.TryParse(date_to, out var toDate))
                return Ok(new { success = false, message = "Ngày không hợp lệ" });

            var rows = await LoadErpMissingAsync(frDate, toDate, empcd);
            var data = rows.Select(x => new {
                x.Empcd, x.EmpName, x.RequestId, Day = x.Day.ToString("yyyy-MM-dd"), x.LeaveType, x.Approver, x.ErpCd,
                x.HasPunch, x.TimeIn, x.TimeOut, x.WorkHours, x.CalcBy, x.SkipReason
            });
            return Ok(new { success = true, total = rows.Count, data });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // Dòng "đã duyệt trên MySamho mà ERP (EFM410) không có" — dùng CHUNG cho kiểm tra + khôi phục (03/12/2026).
    // Bám đúng cách SP_015_NEW xử lý để không báo nhầm / báo "đã bù" mà ERP không ghi:
    //   - Chủ Nhật: SP_015_NEW luôn bỏ (lịch nghỉ EAM800 KHÔNG chứa Chủ Nhật) -> chỉ giữ NV whitelist làm CN
    //     (HR_SUNDAY_LEAVE_ALLOWED, ghi qua SP_015_FORHRAPP) và Dưỡng sức (DS).
    //   - SkipReason: ERP sẽ im lặng không ghi (phép năm hết theo năm hiện tại / ngày trước ngày vào làm).
    //   - HasPunch: ngày đó NV có quẹt thẻ (EBM200) — ERP tính công lại thường XOÁ dòng nghỉ của ngày có
    //     giờ công (vụ đơn công tác QA 03/12) -> HR xem trước khi khôi phục, mặc định không chọn.
    private record ErpMissingRow(string Empcd, string? EmpName, string LeaveType, string RequestId, string? Approver, string? Reason,
                                 DateTime Day, string ErpCd, bool HasPunch, string? TimeIn, string? TimeOut, decimal? WorkHours,
                                 string? CalcBy, string? SkipReason);

    private async Task<List<ErpMissingRow>> LoadErpMissingAsync(DateTime frDate, DateTime toDate, string? empcd)
    {
        var empcdP = string.IsNullOrWhiteSpace(empcd) ? "%" : $"%{empcd.Trim()}%";
        return await _oracleService.ExecuteQueryAsync(@"
            SELECT D.EMPCD, D.LEAVE_TYPE, D.REQUEST_ID, D.APPROVER, D.REASON, D.DAY, EC.CNAME AS EMP_NAME,
                   (SELECT MAX(B.TIME_IN)  FROM HRMS.EBM200 B WHERE B.EMPCD = D.EMPCD AND TRUNC(B.DAT) = D.DAY) AS TIME_IN,
                   (SELECT MAX(B.TIME_OUT) FROM HRMS.EBM200 B WHERE B.EMPCD = D.EMPCD AND TRUNC(B.DAT) = D.DAY) AS TIME_OUT,
                   (SELECT MAX(B.T_FORMAL) FROM HRMS.EBM200 B WHERE B.EMPCD = D.EMPCD AND TRUNC(B.DAT) = D.DAY) AS T_FORMAL,
                   (SELECT MAX(B.IN_ID)    FROM HRMS.EBM200 B WHERE B.EMPCD = D.EMPCD AND TRUNC(B.DAT) = D.DAY) AS CALC_BY,
                   CASE WHEN D.LEAVE_TYPE = 'AL' AND NVL((SELECT MAX(F.LEFT_NUM) FROM HRMS.EFM100 F
                                                          WHERE F.EMPCD = D.EMPCD AND F.CAL_MONTH = TO_CHAR(SYSDATE,'YYYY') || '01'), 0) <= 0
                             THEN 'Hết phép năm trên ERP (năm ' || TO_CHAR(SYSDATE,'YYYY') || ')'
                        WHEN EC.IGENTDAT >= TO_CHAR(D.DAY,'YYYYMMDD') THEN 'Trước ngày vào làm'
                   END AS SKIP_REASON
            FROM (
                SELECT ML.EMPCD, ML.LEAVE_TYPE, ML.REQUEST_ID, ML.REASON, MR.FINAL_APPROVER AS APPROVER,
                       ML.FROM_DATE + N.LVL - 1 AS DAY
                FROM HRMS.HR_LEAVE_REQUEST ML
                JOIN HRMS.HR_REQUEST MR ON MR.REQUEST_ID = ML.REQUEST_ID
                JOIN (SELECT LEVEL AS LVL FROM DUAL CONNECT BY LEVEL <= 400) N
                  ON N.LVL <= (ML.TO_DATE - ML.FROM_DATE + 1)
                WHERE MR.STATUS IN ('APPROVED','ASSIGNED')
                  AND ML.EMPCD LIKE :EMPCD
                  AND ML.FROM_DATE <= :TO_DATE AND ML.TO_DATE >= :FR_DATE
            ) D
            LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = D.EMPCD
            WHERE D.DAY BETWEEN :FR_DATE AND :TO_DATE
              AND NOT EXISTS (SELECT 1 FROM HRMS.EFM410 E WHERE E.EMPCD = D.EMPCD AND E.FR_DAT = D.DAY)
              AND NOT EXISTS (SELECT 1 FROM HRMS.EFM410_WAIT W WHERE W.EMPCD = D.EMPCD AND W.FR_DAT = D.DAY AND W.FLAG_APPROVE = 'N')
              -- Chủ Nhật / ngày lễ: chỉ tính khi NV được phép (whitelist) hoặc Dưỡng sức — như lúc Approve()
              AND (
                    (TO_CHAR(D.DAY, 'DY', 'NLS_DATE_LANGUAGE=AMERICAN') <> 'SUN'
                     AND NOT EXISTS (SELECT 1 FROM HRMS.EAM800 H WHERE TRUNC(H.HUILDAY) = TRUNC(D.DAY)))
                    OR (
                          TO_CHAR(D.DAY, 'DY', 'NLS_DATE_LANGUAGE=AMERICAN') = 'SUN'
                          AND (D.LEAVE_TYPE = 'DS' OR EXISTS (
                                 SELECT 1 FROM HRMS.HR_SUNDAY_LEAVE_ALLOWED S
                                 WHERE S.EMPCD = D.EMPCD AND S.IS_ACTIVE = 1))
                       )
                  )
            ORDER BY D.DAY, D.EMPCD",
            r => {
                string lt = r["LEAVE_TYPE"]?.ToString() ?? "";
                bool punch = r["TIME_IN"] != DBNull.Value;
                return new ErpMissingRow(
                    r["EMPCD"]?.ToString() ?? "",
                    r["EMP_NAME"] == DBNull.Value ? null : r["EMP_NAME"].ToString(),
                    lt,
                    r["REQUEST_ID"]?.ToString() ?? "",
                    r["APPROVER"] == DBNull.Value ? null : r["APPROVER"].ToString(),
                    r["REASON"] == DBNull.Value ? null : r["REASON"].ToString(),
                    Convert.ToDateTime(r["DAY"]).Date,
                    lt switch { "AL" => "PN", "CL" => "BH", "CT" => "CT", _ => "CP" },
                    punch,
                    punch ? Convert.ToDateTime(r["TIME_IN"]).ToString("HH:mm") : null,
                    r["TIME_OUT"] == DBNull.Value ? null : Convert.ToDateTime(r["TIME_OUT"]).ToString("HH:mm"),
                    r["T_FORMAL"] == DBNull.Value ? null : Convert.ToDecimal(r["T_FORMAL"]),
                    r["CALC_BY"] == DBNull.Value ? null : r["CALC_BY"].ToString(),
                    r["SKIP_REASON"] == DBNull.Value ? null : r["SKIP_REASON"].ToString());
            },
            new OracleParameter("EMPCD", empcdP),
            new OracleParameter("FR_DATE", OracleDbType.Date) { Value = frDate.Date },
            new OracleParameter("TO_DATE", OracleDbType.Date) { Value = toDate.Date });
    }

    // ─────────────────────────────────────────────────────────────────────────
    // POST /apiHR/Leave/erp-missing-insert — tự bù các dòng phát hiện ở erp-missing-list, gọi LẠI
    // ĐÚNG stored procedure ERP vẫn dùng lúc Approve() (SP_015_NEW/SP_015_FORHRAPP) — không tạo cơ
    // chế ghi EFM410 riêng. ROWS rỗng/null = bù HẾT trong khoảng ngày; có ROWS = chỉ bù đúng dòng HR
    // tick chọn trên UI. Re-detect lại từ DB (không tin nguyên list client gửi lên) rồi mới lọc
    // theo ROWS, tránh bù nhầm dòng đã có ERP từ lúc list tới lúc bấm nút.
    // ─────────────────────────────────────────────────────────────────────────
    [HttpPost("erp-missing-insert")]
    public async Task<IActionResult> InsertErpMissing([FromBody] ErpMissingInsertRequest model)
    {
        try
        {
            if (model == null || string.IsNullOrEmpty(model.DATE_FROM) || string.IsNullOrEmpty(model.DATE_TO) || string.IsNullOrEmpty(model.ACTOR_EMPCD))
                return Ok(new { success = false, message = "Thiếu thông tin" });
            if (!DateTime.TryParse(model.DATE_FROM, out var frDate) || !DateTime.TryParse(model.DATE_TO, out var toDate))
                return Ok(new { success = false, message = "Ngày không hợp lệ" });

            var roleRows = await _oracleService.ExecuteQueryAsync(
                "SELECT RR.ROLE_NAME FROM HRMS.HR_USERS U LEFT JOIN HRMS.HR_ROLES RR ON RR.ID = U.ROLE_ID WHERE U.EMPCD = :EMPCD AND ROWNUM = 1",
                r => r["ROLE_NAME"]?.ToString(),
                new OracleParameter("EMPCD", model.ACTOR_EMPCD));
            string? role = roleRows.FirstOrDefault();
            if (role != "HR" && role != "Admin" && !await DeptRoleHelper.HasAnyRoleAsync(_oracleService, model.ACTOR_EMPCD, "HR"))
                return Ok(new { success = false, message = "Bạn không có quyền" });

            var missingRows = await LoadErpMissingAsync(frDate, toDate, null);

            // Có ROWS = đúng các dòng HR tick; ROWS rỗng = tất cả. Dòng có quẹt thẻ (NV đi làm) / ERP không nhận
            // luôn bị bỏ qua trong vòng lặp dưới.
            var targets = (model.ROWS != null && model.ROWS.Count > 0)
                ? missingRows.Where(m => model.ROWS.Any(x =>
                    x.EMPCD == m.Empcd && x.REQUEST_ID == m.RequestId && x.DAY == m.Day.ToString("yyyy-MM-dd"))).ToList()
                : missingRows.Where(m => !m.HasPunch && m.SkipReason == null).ToList();

            int okCount = 0;
            var errors = new List<string>();
            foreach (var m in targets)
            {
                try
                {
                    if (m.SkipReason != null) { errors.Add($"{m.Empcd} {m.Day:dd/MM/yyyy}: ERP không nhận — {m.SkipReason}"); continue; }
                    // Có quẹt thẻ = hôm đó NV đi làm -> ERP bỏ dòng nghỉ là ĐÚNG, không khôi phục (user chốt 03/12)
                    if (m.HasPunch) { errors.Add($"{m.Empcd} {m.Day:dd/MM/yyyy}: NV có quẹt thẻ đi làm — không khôi phục"); continue; }
                    string erpCd = m.ErpCd;
                    bool isSundayAllowed = m.LeaveType == "DS" || (await _oracleService.ExecuteQueryAsync(
                        "SELECT 1 AS X FROM HRMS.HR_SUNDAY_LEAVE_ALLOWED WHERE EMPCD = :EMPCD AND IS_ACTIVE = 1",
                        r => 1, new OracleParameter("EMPCD", m.Empcd))).Any();
                    bool isSunday = m.Day.DayOfWeek == DayOfWeek.Sunday;
                    string spName = (isSunday && isSundayAllowed) ? "HRMS.SP_015_FORHRAPP" : "HRMS.SP_015_NEW";
                    string approver = !string.IsNullOrEmpty(m.Approver) ? m.Approver! : model.ACTOR_EMPCD;
                    string erpRemark = await BuildErpRemarkAsync(m.LeaveType, m.Reason, isAssignFlow: false);

                    await _oracleService.ExecuteProcedureAsync(spName,
                        new OracleParameter("AS_EMPCD",   m.Empcd),
                        new OracleParameter("AS_LEAVECD", erpCd),
                        new OracleParameter { ParameterName = "AD_ST_DAT", OracleDbType = OracleDbType.Date, Value = m.Day },
                        new OracleParameter { ParameterName = "AD_ED_DAT", OracleDbType = OracleDbType.Date, Value = m.Day },
                        new OracleParameter("AS_IN_ID",   approver),
                        new OracleParameter("AS_REMAR",   erpRemark));

                    // SP_015_NEW bỏ qua êm nhiều trường hợp -> kiểm tra lại dòng đã thật sự vào ERP chưa (trước đây
                    // vẫn báo "Đã bù" dù ERP không ghi, dòng nằm mãi trong danh sách)
                    int upd = await _oracleService.ExecuteNonQueryAsync(
                        "UPDATE HRMS.EFM410 SET APPROVED_BY = :APPROVED_BY WHERE EMPCD = :EMPCD AND FR_DAT = :FR_DAT",
                        new OracleParameter("APPROVED_BY", approver),
                        new OracleParameter("EMPCD", m.Empcd),
                        new OracleParameter { ParameterName = "FR_DAT", OracleDbType = OracleDbType.Date, Value = m.Day });
                    if (upd == 0) { errors.Add($"{m.Empcd} {m.Day:dd/MM/yyyy}: ERP không ghi (thủ tục ERP bỏ qua ngày này)"); continue; }

                    okCount++;
                }
                catch (Exception exRow)
                {
                    errors.Add($"{m.Empcd} {m.Day:dd/MM/yyyy}: {exRow.Message}");
                }
            }

            return Ok(new {
                success = errors.Count == 0,
                message = targets.Count == 0
                    ? "Không có dòng nào cần khôi phục"
                    : errors.Count == 0
                        ? $"Đã khôi phục {okCount} dòng vào ERP"
                        : $"Khôi phục được {okCount}/{targets.Count} dòng, còn lỗi: " + string.Join("; ", errors),
                inserted = okCount, errors
            });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // GET /apiHR/Leave/admin-emp-list — Toàn bộ NV + phép năm còn lại (Admin)
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("admin-emp-list")]
    public async Task<IActionResult> GetAdminEmpList(
        string? search  = null,
        string? dept_id = null,
        string? line_id = null,
        string? work_id = null)
    {
        try
        {
            var whereParts = new List<string>
            {
                "EC.JEAJIKGB = 'Y'",
                "(EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))"
            };
            var parameters = new List<OracleParameter>();

            if (!string.IsNullOrEmpty(dept_id))
            {
                whereParts.Add("EC.DEPTCD = :DEPT_ID");
                parameters.Add(new OracleParameter("DEPT_ID", dept_id));
            }
            if (!string.IsNullOrEmpty(line_id))
            {
                whereParts.Add("EC.LINECD = :LINE_ID");
                parameters.Add(new OracleParameter("LINE_ID", line_id));
            }
            if (!string.IsNullOrEmpty(work_id))
            {
                whereParts.Add("EC.WORKCD = :WORK_ID");
                parameters.Add(new OracleParameter("WORK_ID", work_id));
            }
            if (!string.IsNullOrEmpty(search))
            {
                whereParts.Add("(UPPER(EC.CNAME) LIKE '%' || UPPER(:SEARCH) || '%' OR EC.EMPCD LIKE '%' || :SEARCH2 || '%')");
                parameters.Add(new OracleParameter("SEARCH",  search));
                parameters.Add(new OracleParameter("SEARCH2", search));
            }

            string whereClause = string.Join(" AND ", whereParts);

            string sql = $@"
                -- 25/12/2026: bỏ hàm bọc cột (SUBSTR/TO_CHAR) + lọc loại phép ngay trong WHERE → dùng được chỉ mục,
                -- EFM410 ~6,9 triệu dòng: ~9s → ~1s, kết quả giữ nguyên (NV không có dòng nào → NVL ra 0 như cũ).
                WITH ALLOC AS (
                    SELECT EMPCD, MAX(RECEIVE_NUM) AS RECEIVE_NUM
                    FROM HRMS.EFM100
                    WHERE CAL_MONTH LIKE TO_CHAR(SYSDATE,'YYYY') || '%'
                    GROUP BY EMPCD
                ),
                USED AS (
                    SELECT EMPCD, COUNT(*) AS USED_NUM
                    FROM HRMS.EFM410
                    WHERE LEAVECD IN ('PN','LP') AND REMAR IN ('VR','ASSIGNED')
                      AND FR_DAT >= TRUNC(SYSDATE,'YYYY') AND FR_DAT < ADD_MONTHS(TRUNC(SYSDATE,'YYYY'),12)
                    GROUP BY EMPCD
                )
                SELECT EC.EMPCD,
                       EC.CNAME  AS EMP_NAME,
                       EC.DEPTCD AS DEPT_ID,
                       EA.DEPTNM AS DEPT_NAME,
                       EC.LINECD AS LINE_ID,
                       EA.TEAMNM AS LINE_NAME,
                       EC.WORKCD AS WORK_ID,
                       EA.WORKNM AS WORK_NAME,
                       NVL(AL.RECEIVE_NUM, 0)                        AS RECEIVE_NUM,
                       NVL(U.USED_NUM, 0)                            AS USED_NUM,
                       NVL(AL.RECEIVE_NUM, 0) - NVL(U.USED_NUM, 0)  AS LEFT_NUM
                FROM HRMS.ECM100 EC
                LEFT JOIN HRMS.EAM410 EA
                    ON EA.DEPTCD = EC.DEPTCD AND EA.LINECD = EC.LINECD AND EA.WORKCD = EC.WORKCD
                LEFT JOIN ALLOC AL ON AL.EMPCD = EC.EMPCD
                LEFT JOIN USED  U  ON U.EMPCD  = EC.EMPCD
                WHERE {whereClause}
                ORDER BY EA.DEPTNM, EA.TEAMNM, EA.WORKNM, EC.CNAME";

            var list = await _oracleService.ExecuteQueryAsync(sql, r => new
            {
                EMPCD       = r["EMPCD"]?.ToString()    ?? "",
                EMP_NAME    = r["EMP_NAME"]?.ToString() ?? "",
                DEPT_ID     = r["DEPT_ID"]?.ToString(),
                DEPT_NAME   = r["DEPT_NAME"]?.ToString(),
                LINE_ID     = r["LINE_ID"]?.ToString(),
                LINE_NAME   = r["LINE_NAME"]?.ToString(),
                WORK_ID     = r["WORK_ID"]?.ToString(),
                WORK_NAME   = r["WORK_NAME"]?.ToString(),
                RECEIVE_NUM = r["RECEIVE_NUM"] == DBNull.Value ? 0 : Convert.ToInt32(r["RECEIVE_NUM"]),
                USED_NUM    = r["USED_NUM"]    == DBNull.Value ? 0 : Convert.ToInt32(r["USED_NUM"]),
                LEFT_NUM    = r["LEFT_NUM"]    == DBNull.Value ? 0 : Convert.ToInt32(r["LEFT_NUM"])
            }, parameters.ToArray());

            return Ok(new { success = true, total = list.Count, data = list });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // POST /apiHR/Leave/admin-assign — Admin sắp lịch nghỉ toàn công ty
    // ─────────────────────────────────────────────────────────────────────────
    [HttpPost("admin-assign")]
    public async Task<IActionResult> AdminAssign([FromBody] LeaveAssignRequest model)
    {
        try
        {
            if (model == null || string.IsNullOrEmpty(model.ASSIGNER_EMPCD))
                return Ok(new { success = false, message = "Thiếu thông tin người sắp lịch" });

            if (model.TARGET_EMPCDS == null || model.TARGET_EMPCDS.Count == 0)
                return Ok(new { success = false, message = "Chưa chọn nhân viên" });

            if (!DateTime.TryParse(model.FROM_DATE, out DateTime fromDate) ||
                !DateTime.TryParse(model.TO_DATE,   out DateTime toDate))
                return Ok(new { success = false, message = "Ngày không hợp lệ" });

            if (fromDate > toDate)
                return Ok(new { success = false, message = "Ngày kết thúc phải sau ngày bắt đầu" });

            // 2026-11-25: HR/Admin được SẮP LÙI (ngày nghỉ đã qua) — nhân sự có thể sắp thiếu nhân viên. Không chặn nữa nhưng GHI LOG: mỗi đơn
            // sắp lùi mang HR_REQUEST.REMARK "HR sắp lùi: ..." (hiện ở trang Log sắp lịch). Quyền Admin/HR kiểm ở dưới như cũ.
            bool backdated = fromDate.Date < DateTime.Today;

            if (model.TOTAL_DAYS <= 0)
                return Ok(new { success = false, message = "Số ngày nghỉ không hợp lệ" });

            if (string.IsNullOrEmpty(model.LEAVE_TYPE) || !NewLeaveTypeCodes.Contains(model.LEAVE_TYPE))
                model.LEAVE_TYPE = "AL";

            if (model.LEAVE_TYPE != "AL" && string.IsNullOrWhiteSpace(model.REASON))
                return Ok(new { success = false, message = "Vui lòng nhập lý do nghỉ" });

            // Giờ công tác tùy chọn — xem chú thích tương ứng ở Submit(). Áp dụng chung cho mọi NV
            // được chọn trong lượt sắp lịch này.
            DateTime? ctOutTime = null, ctInTime = null;
            if (model.LEAVE_TYPE == "CT" && fromDate.Date == toDate.Date)
            {
                ctOutTime = ParseCtTime(fromDate, model.CT_OUT_TIME);
                ctInTime  = ParseCtTime(fromDate, model.CT_IN_TIME);
                if ((ctOutTime.HasValue) != (ctInTime.HasValue))
                    return Ok(new { success = false, message = "Vui lòng nhập đủ cả giờ đi và giờ về (hoặc để trống cả 2 nếu công tác cả ngày)" });
                if (ctOutTime.HasValue && ctOutTime >= ctInTime)
                    return Ok(new { success = false, message = "Giờ đi phải trước giờ về" });
            }

            // 2026-11-16: mở cho HR, không chỉ Admin — HR mới là người thật sự sắp lịch nghỉ toàn
            // công ty, trước đây bị chặn ở đây (ảnh chụp từ HR). Đọc CẢ role chính lẫn role phòng ban
            // như chỗ xoá đơn nghỉ phép/ra cổng, vì người của HR có thể mang role phòng ban HR.
            var assignerRoleRows = await _oracleService.ExecuteQueryAsync(@"
                SELECT RR.ROLE_NAME AS R1, DR.ROLE_NAME AS R2
                  FROM HRMS.HR_USERS U
                  LEFT JOIN HRMS.HR_ROLES      RR ON RR.ID = U.ROLE_ID
                  LEFT JOIN HRMS.HR_DEPT_ROLES DR ON DR.ID = U.DEPT_ROLE_ID
                 WHERE U.EMPCD = :EMPCD AND ROWNUM = 1",
                r => (r["R1"]?.ToString() ?? "") + "|" + (r["R2"]?.ToString() ?? ""),
                new OracleParameter("EMPCD", model.ASSIGNER_EMPCD));

            var assignerRoles = (assignerRoleRows.FirstOrDefault() ?? "").Split('|');
            if (!assignerRoles.Any(x => string.Equals(x, "Admin", StringComparison.OrdinalIgnoreCase)
                                     || string.Equals(x, "HR",    StringComparison.OrdinalIgnoreCase)))
                return Ok(new { success = false, message = "Chỉ Admin hoặc HR mới có quyền sắp lịch toàn công ty" });

            string erpCd         = model.LEAVE_TYPE switch { "AL" => "PN", "CL" => "BH", "CT" => "CT", _ => "CP" };
            string erpRemark     = await BuildErpRemarkAsync(model.LEAVE_TYPE, model.REASON, isAssignFlow: true);
            string leaveTypeName = NewLeaveTypeNames.GetValueOrDefault(model.LEAVE_TYPE, model.LEAVE_TYPE);

            var results   = new List<object>();
            var warnings  = new List<object>();
            int successCt = 0;

            foreach (var targetEmpcd in model.TARGET_EMPCDS)
            {
                try
                {
                    // Không cho Admin tự sắp lịch nghỉ cho chính mình — cùng lý do với endpoint
                    // Assign của Supervisor/Manager (tránh tự cấp phép nghỉ không qua ai kiểm soát).
                    if (string.Equals(targetEmpcd, model.ASSIGNER_EMPCD, StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add(new { empcd = targetEmpcd, success = false, message = "Không thể tự sắp lịch nghỉ cho chính mình" });
                        continue;
                    }

                    var empRows = await _oracleService.ExecuteQueryAsync(
                        "SELECT CNAME FROM HRMS.ECM100 WHERE EMPCD = :EMPCD AND ROWNUM = 1",
                        r => r["CNAME"]?.ToString(),
                        new OracleParameter("EMPCD", targetEmpcd));
                    string empName = empRows.FirstOrDefault() ?? "";

                    // Chặn sắp lịch trùng: NV đã có đơn nghỉ (bất kỳ nguồn nào, chưa bị từ chối)
                    // đè lên khoảng ngày này rồi thì báo lỗi thay vì tạo thêm 1 đơn ASSIGNED nữa —
                    // tránh trường hợp double-click/chạy sắp lịch 2 lần ra 2 đơn y hệt cho cùng 1 ngày.
                    // Loại trừ: cả đơn đang sắp VÀ đơn cũ đều là CT 1 ngày có khai giờ cụ thể, không
                    // giao nhau — cho phép Admin sắp CT lần 2 trong ngày (cùng tinh thần
                    // CheckSelfLeaveOverlapAsync, nhưng query này tách riêng nên phải xử lý lại).
                    bool newIsSingleDayCt = model.LEAVE_TYPE == "CT" && fromDate.Date == toDate.Date && ctOutTime.HasValue && ctInTime.HasValue;
                    var dupRows = await _oracleService.ExecuteQueryAsync(@"
                        SELECT R.STATUS, L.LEAVE_TYPE, L.FROM_DATE, L.TO_DATE, L.CT_OUT_TIME, L.CT_IN_TIME
                        FROM HRMS.HR_REQUEST R
                        JOIN HRMS.HR_LEAVE_REQUEST L ON L.REQUEST_ID = R.REQUEST_ID
                        WHERE L.EMPCD = :EMPCD AND R.REQUEST_TYPE = 'LEAVE' AND R.STATUS != 'REJECTED'
                          AND L.FROM_DATE <= :TO_DATE AND L.TO_DATE >= :FROM_DATE",
                        r => new {
                            Status    = r["STATUS"]?.ToString(),
                            LeaveType = r["LEAVE_TYPE"]?.ToString(),
                            FromDate  = Convert.ToDateTime(r["FROM_DATE"]),
                            ToDate    = Convert.ToDateTime(r["TO_DATE"]),
                            CtOut     = r["CT_OUT_TIME"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["CT_OUT_TIME"]),
                            CtIn      = r["CT_IN_TIME"]  == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["CT_IN_TIME"]),
                        },
                        new OracleParameter("EMPCD", targetEmpcd),
                        new OracleParameter("FROM_DATE", OracleDbType.Date) { Value = fromDate },
                        new OracleParameter("TO_DATE",   OracleDbType.Date) { Value = toDate });

                    string? realDup = null;
                    foreach (var d in dupRows)
                    {
                        if (newIsSingleDayCt && d.LeaveType == "CT" && d.FromDate.Date == d.ToDate.Date
                            && d.CtOut.HasValue && d.CtIn.HasValue)
                        {
                            bool timeOverlap = ctOutTime!.Value.TimeOfDay < d.CtIn.Value.TimeOfDay
                                             && d.CtOut.Value.TimeOfDay < ctInTime!.Value.TimeOfDay;
                            if (!timeOverlap) continue;
                        }
                        realDup = d.Status;
                        break;
                    }

                    if (realDup != null)
                    {
                        results.Add(new { empcd = targetEmpcd, emp_name = empName, success = false,
                            message = $"NV đã có đơn nghỉ trùng khoảng ngày này (trạng thái: {realDup}) — bỏ qua, không tạo thêm" });
                        continue;
                    }

                    int leftNum = 999;
                    if (model.LEAVE_TYPE == "AL")
                    {
                        var balRows = await _oracleService.ExecuteQueryAsync(@"
                            WITH ALLOC AS (
                                SELECT MAX(RECEIVE_NUM) AS RECEIVE_NUM
                                FROM HRMS.EFM100
                                WHERE EMPCD = :EMPCD
                                  AND SUBSTR(CAL_MONTH,1,4) = TO_CHAR(SYSDATE,'YYYY')
                            ),
                            USED AS (
                                SELECT COUNT(CASE WHEN LEAVECD IN ('PN','LP') AND REMAR IN ('VR','ASSIGNED') THEN 1 END) AS USED_NUM
                                FROM HRMS.EFM410
                                WHERE EMPCD = :EMPCD2
                                  AND TO_CHAR(FR_DAT,'YYYY') = TO_CHAR(SYSDATE,'YYYY')
                            )
                            SELECT NVL(A.RECEIVE_NUM, 0) - NVL(U.USED_NUM, 0) AS LEFT_NUM
                            FROM ALLOC A, USED U",
                            r => r["LEFT_NUM"] == DBNull.Value ? 0 : Convert.ToInt32(r["LEFT_NUM"]),
                            new OracleParameter("EMPCD",  targetEmpcd),
                            new OracleParameter("EMPCD2", targetEmpcd));

                        leftNum = balRows.FirstOrDefault();
                        if (leftNum <= 0)
                            warnings.Add(new { empcd = targetEmpcd, emp_name = empName, left_num = leftNum });
                    }

                    await _oracleService.ExecuteNonQueryAsync(@"
                        INSERT INTO HRMS.HR_REQUEST
                            (REQUEST_TYPE, EMPCD, EMP_NAME, REQUEST_DATE, STATUS, CREATED_BY, CREATED_DATE, REMARK)
                        VALUES ('LEAVE', :EMPCD, :EMP_NAME, SYSDATE, 'ASSIGNED', :CREATED_BY, SYSDATE, :REMARK)",
                        new OracleParameter("EMPCD",      targetEmpcd),
                        new OracleParameter("EMP_NAME",   empName),
                        new OracleParameter("CREATED_BY", model.ASSIGNER_EMPCD),
                        new OracleParameter("REMARK",     (object?)(backdated
                            ? $"HR sắp lùi: nghỉ từ {fromDate:dd/MM/yyyy}, sắp lúc {DateTime.Now:dd/MM/yyyy HH:mm} bởi {model.ASSIGNER_EMPCD}"
                            : null) ?? DBNull.Value));

                    var reqIds = await _oracleService.ExecuteQueryAsync(@"
                        SELECT REQUEST_ID FROM (
                            SELECT REQUEST_ID FROM HRMS.HR_REQUEST
                            WHERE EMPCD = :EMPCD AND REQUEST_TYPE = 'LEAVE' AND STATUS = 'ASSIGNED'
                              AND TRUNC(CREATED_DATE) = TRUNC(SYSDATE)
                            ORDER BY CREATED_DATE DESC
                        ) WHERE ROWNUM = 1",
                        r => r["REQUEST_ID"]?.ToString(),
                        new OracleParameter("EMPCD", targetEmpcd));

                    if (reqIds.Count == 0 || string.IsNullOrEmpty(reqIds[0]))
                    {
                        results.Add(new { empcd = targetEmpcd, success = false, message = "Lỗi tạo REQUEST_ID" });
                        continue;
                    }

                    string requestId = reqIds[0]!;

                    await _oracleService.ExecuteNonQueryAsync(@"
                        INSERT INTO HRMS.HR_LEAVE_REQUEST
                            (REQUEST_ID, EMPCD, LEAVE_TYPE, FROM_DATE, TO_DATE, TOTAL_DAYS, REASON, CREATED_DATE, SOURCE, CT_OUT_TIME, CT_IN_TIME)
                        VALUES (:REQUEST_ID, :EMPCD, :LEAVE_TYPE, :FROM_DATE, :TO_DATE, :TOTAL_DAYS, :REASON, SYSDATE, 'ASSIGNED', :CT_OUT, :CT_IN)",
                        new OracleParameter("REQUEST_ID", requestId),
                        new OracleParameter("EMPCD",      targetEmpcd),
                        new OracleParameter("LEAVE_TYPE", model.LEAVE_TYPE),
                        new OracleParameter("FROM_DATE",  fromDate),
                        new OracleParameter("TO_DATE",    toDate),
                        new OracleParameter("TOTAL_DAYS", model.TOTAL_DAYS),
                        new OracleParameter("REASON",     (object?)model.REASON ?? DBNull.Value),
                        new OracleParameter("CT_OUT",     (object?)ctOutTime ?? DBNull.Value),
                        new OracleParameter("CT_IN",      (object?)ctInTime  ?? DBNull.Value));

                    // CT (công tác) qua Admin "Sắp lịch": SOURCE='ASSIGNED' không đi qua Approve()
                    // (mãi mãi là ASSIGNED, không có bước duyệt riêng) nên phải tạo Gate Pass NGAY ở
                    // đây, APPROVED thẳng (Assign vốn hiệu lực ngay lập tức) — dùng chung
                    // CreateCtGatePassAsync (1 ngày = 1 GP MID; nhiều ngày = 2 GP OUT ngày đi + IN
                    // ngày về). KHÔNG rollback đơn CT nếu bước Gate Pass lỗi (Gate Pass chỉ là phụ trợ).
                    if (model.LEAVE_TYPE == "CT")
                    {
                        try
                        {
                            var (gpOutId, gpReturnId) = await CreateCtGatePassAsync(
                                targetEmpcd, empName, fromDate, toDate, model.ASSIGNER_EMPCD, "APPROVED", model.ASSIGNER_EMPCD,
                                ctOutTime, ctInTime);

                            await _oracleService.ExecuteNonQueryAsync(@"
                                UPDATE HRMS.HR_LEAVE_REQUEST SET GP_REQUEST_ID = :GP_ID, GP_REQUEST_ID_RETURN = :GP_ID_RETURN
                                WHERE REQUEST_ID = :REQUEST_ID",
                                new OracleParameter("GP_ID",        (object?)gpOutId ?? DBNull.Value),
                                new OracleParameter("GP_ID_RETURN", (object?)gpReturnId ?? DBNull.Value),
                                new OracleParameter("REQUEST_ID",   requestId));
                        }
                        catch { /* Gate Pass phụ trợ — lỗi ở đây không rollback đơn CT đã tạo/ghi ERP thành công */ }
                    }

                    var erpHolidays = (await _oracleService.ExecuteQueryAsync(
                        @"SELECT TRUNC(HUILDAY) AS HUILDAY FROM HRMS.EAM800
                          WHERE TRUNC(HUILDAY) BETWEEN TRUNC(:FROM_DATE) AND TRUNC(:TO_DATE)",
                        r => Convert.ToDateTime(r["HUILDAY"]).Date,
                        new OracleParameter { ParameterName = "FROM_DATE", OracleDbType = OracleDbType.Date, Value = fromDate },
                        new OracleParameter { ParameterName = "TO_DATE",   OracleDbType = OracleDbType.Date, Value = toDate }
                    )).ToHashSet();

                    // Dưỡng sức (DS) tính theo ngày lịch kể cả Chủ Nhật/ngày lễ — luôn coi như "được phép"
                    // (dù AdminAssign hiện không cho chọn DS, giữ nhất quán với 2 chỗ Submit/Approve).
                    bool isSundayAllowed = model.LEAVE_TYPE == "DS" || (await _oracleService.ExecuteQueryAsync(
                        "SELECT 1 AS X FROM HRMS.HR_SUNDAY_LEAVE_ALLOWED WHERE EMPCD = :EMPCD AND IS_ACTIVE = 1",
                        r => 1,
                        new OracleParameter("EMPCD", targetEmpcd)
                    )).Any();
                    string? erpSyncError;
                    try
                    {
                        for (var day = fromDate.Date; day <= toDate.Date; day = day.AddDays(1))
                        {
                            if (erpHolidays.Contains(day)
                                && !(day.DayOfWeek == DayOfWeek.Sunday && isSundayAllowed))
                                continue;

                            if (model.LEAVE_TYPE == "AL" && leftNum <= 0)
                            {
                                // Hết phép năm nhưng Admin vẫn sắp -> Ghi trực tiếp vào EFM410 (bỏ qua checks/exit trong SP_015_NEW)
                                var cntRows = await _oracleService.ExecuteQueryAsync(
                                    "SELECT COUNT(*) AS CNT FROM HRMS.EFM410 WHERE EMPCD = :EMPCD AND FR_DAT = :FR_DAT",
                                    r => Convert.ToInt32(r["CNT"]),
                                    new OracleParameter("EMPCD", targetEmpcd),
                                    new OracleParameter { ParameterName = "FR_DAT", OracleDbType = OracleDbType.Date, Value = day });

                                if (cntRows.FirstOrDefault() == 0)
                                {
                                    await _oracleService.ExecuteNonQueryAsync(
                                        "INSERT INTO HRMS.EFM410 (EMPCD, LEAVECD, FR_DAT, IN_ID, REMAR) VALUES (:EMPCD, :LEAVECD, :FR_DAT, :IN_ID, :REMAR)",
                                        new OracleParameter("EMPCD", targetEmpcd),
                                        new OracleParameter("LEAVECD", erpCd),
                                        new OracleParameter { ParameterName = "FR_DAT", OracleDbType = OracleDbType.Date, Value = day },
                                        new OracleParameter("IN_ID", model.ASSIGNER_EMPCD),
                                        new OracleParameter("REMAR", erpRemark));
                                }
                                else
                                {
                                    await _oracleService.ExecuteNonQueryAsync(
                                        "UPDATE HRMS.EFM410 SET LEAVECD = :LEAVECD, REMAR = :REMAR WHERE EMPCD = :EMPCD AND FR_DAT = :FR_DAT",
                                        new OracleParameter("LEAVECD", erpCd),
                                        new OracleParameter("REMAR", erpRemark),
                                        new OracleParameter("EMPCD", targetEmpcd),
                                        new OracleParameter { ParameterName = "FR_DAT", OracleDbType = OracleDbType.Date, Value = day });
                                }
                            }
                            else
                            {
                                // SP_015_NEW skip Chủ Nhật → dùng SP_015_FORHRAPP cho NV whitelist
                                string spName = (day.DayOfWeek == DayOfWeek.Sunday && isSundayAllowed)
                                    ? "HRMS.SP_015_FORHRAPP"
                                    : "HRMS.SP_015_NEW";

                                await _oracleService.ExecuteProcedureAsync(spName,
                                    new OracleParameter("AS_EMPCD",   targetEmpcd),
                                    new OracleParameter("AS_LEAVECD", erpCd),
                                    new OracleParameter { ParameterName = "AD_ST_DAT", OracleDbType = OracleDbType.Date, Value = day },
                                    new OracleParameter { ParameterName = "AD_ED_DAT", OracleDbType = OracleDbType.Date, Value = day },
                                    new OracleParameter("AS_IN_ID",   model.ASSIGNER_EMPCD),
                                    new OracleParameter("AS_REMAR",   erpRemark));
                            }
                        }

                        await _oracleService.ExecuteNonQueryAsync(
                            "UPDATE HRMS.EFM410 SET APPROVED_BY = :APPROVED_BY WHERE EMPCD = :EMPCD AND FR_DAT BETWEEN :FR_DAT AND :TO_DAT",
                            new OracleParameter("APPROVED_BY", model.ASSIGNER_EMPCD),
                            new OracleParameter("EMPCD",       targetEmpcd),
                            new OracleParameter { ParameterName = "FR_DAT", OracleDbType = OracleDbType.Date, Value = fromDate },
                            new OracleParameter { ParameterName = "TO_DAT", OracleDbType = OracleDbType.Date, Value = toDate });
                        erpSyncError = null;
                    }
                    catch (Exception erpEx)
                    {
                        // Trước đây nuốt lỗi hoàn toàn — xem chú thích tương ứng ở Assign() (bug thật
                        // 2026-11-11). Không rollback đơn app, chỉ báo rõ cho Admin biết để tự xử lý ERP.
                        erpSyncError = erpEx.Message;
                    }

                    _notiSvc.LeaveAssigned(targetEmpcd, model.ASSIGNER_EMPCD, leaveTypeName, fromDate, toDate);

                    results.Add(erpSyncError == null
                        ? new { empcd = targetEmpcd, success = true, request_id = requestId, message = (string?)null }
                        : new { empcd = targetEmpcd, success = true, request_id = requestId, message = (string?)$"Đã sắp lịch nhưng đồng bộ ERP thất bại: {erpSyncError} — cần tự cập nhật ERP tay." });
                    successCt++;
                }
                catch (Exception ex)
                {
                    results.Add(new { empcd = targetEmpcd, success = false, message = ex.Message });
                }
            }

            return Ok(new
            {
                success        = successCt > 0,
                message        = $"Đã sắp lịch cho {successCt}/{model.TARGET_EMPCDS.Count} nhân viên" + (backdated && successCt > 0 ? " (sắp lùi — đã ghi log)" : ""),
                total_inserted = successCt,
                backdated,
                warnings,
                results
            });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ── HR "Yêu cầu ký lại" (07/12/2026) ─────────────────────────────────────
    // Đơn chờ duyệt đã quá hạn ký (ngày nghỉ + khai lùi) mà quản lý quên ký -> HR mở lại REAPPROVE_DAYS ngày,
    // trong hạn đó quản lý duyệt như thường (đẩy ERP như mọi đơn). Không gửi thông báo (HR tự nhắn quản lý).
    public const int ReapproveDays = 3;

    // Đơn đang được mở ký lại (hạn >= hôm nay) — ít dòng, đọc 1 lần cho cả danh sách
    private async Task<Dictionary<string, DateTime>> ActiveReapproveAsync()
    {
        var rows = await _oracleService.ExecuteQueryAsync(
            "SELECT REQUEST_ID, REAPPROVE_UNTIL FROM HRMS.HR_LEAVE_REQUEST WHERE REAPPROVE_UNTIL >= TRUNC(SYSDATE)",
            r => (Id: r["REQUEST_ID"].ToString()!, Until: Convert.ToDateTime(r["REAPPROVE_UNTIL"])));
        return rows.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.Max(x => x.Until));
    }

    // Hạn ký = max(ngày nghỉ + khai lùi, hạn HR mở ký lại)
    private static string ApproveUntil(DateTime from, int backDays, string requestId, Dictionary<string, DateTime> reopen)
    {
        var d = from.Date.AddDays(backDays);
        if (reopen.TryGetValue(requestId, out var re) && re.Date > d) d = re.Date;
        return d.ToString("yyyy-MM-dd");
    }

    // POST /apiHR/Leave/admin-reapprove — HR mở ký lại cho các đơn CHỜ DUYỆT đã quá hạn
    [HttpPost("admin-reapprove")]
    public async Task<IActionResult> AdminReapprove([FromBody] AdminBulkDeleteRequest model)
    {
        try
        {
            var ids = (model?.REQUEST_IDS ?? new()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().Take(500).ToList();
            if (ids.Count == 0) return Ok(new { success = false, message = "Chưa chọn đơn" });
            var rules = await _timeRules.GetAllAsync();
            var rows = await _oracleService.ExecuteQueryAsync($@"
                SELECT L.REQUEST_ID, L.LEAVE_TYPE, L.FROM_DATE, R.STATUS
                  FROM HRMS.HR_LEAVE_REQUEST L JOIN HRMS.HR_REQUEST R ON R.REQUEST_ID = L.REQUEST_ID
                 WHERE L.REQUEST_ID IN ({string.Join(",", ids.Select((_, i) => ":ID" + i))})",
                r => (Id: r["REQUEST_ID"].ToString()!, Type: r["LEAVE_TYPE"]?.ToString() ?? "", From: Convert.ToDateTime(r["FROM_DATE"]), Status: r["STATUS"]?.ToString()),
                ids.Select((id, i) => new OracleParameter("ID" + i, id)).ToArray());
            // Chỉ đơn CHỜ DUYỆT đã quá hạn ký (đơn còn trong hạn / đã duyệt / đã từ chối thì bỏ qua)
            var ok = rows.Where(x => x.Status == "PENDING"
                                  && (DateTime.Today - x.From.Date).Days > (rules.TryGetValue(x.Type, out var rr) ? rr.BackDays : 0))
                         .Select(x => x.Id).ToList();
            if (ok.Count == 0) return Ok(new { success = false, message = "Không có đơn nào chờ duyệt đã quá hạn ký trong các đơn đã chọn" });
            int n = await _oracleService.ExecuteNonQueryAsync($@"
                UPDATE HRMS.HR_LEAVE_REQUEST SET REAPPROVE_UNTIL = TRUNC(SYSDATE) + {ReapproveDays}, REAPPROVE_BY = :A, REAPPROVE_DT = SYSDATE
                 WHERE REQUEST_ID IN ({string.Join(",", ok.Select((_, i) => ":ID" + i))})",
                new[] { new OracleParameter("A", model!.ACTOR_EMPCD ?? "") }.Concat(ok.Select((id, i) => new OracleParameter("ID" + i, id))).ToArray());
            int skip = ids.Count - n;
            return Ok(new { success = true, total = n,
                message = $"Đã mở ký lại {n} đơn tới hết ngày {DateTime.Today.AddDays(ReapproveDays):dd/MM/yyyy}" + (skip > 0 ? $" — bỏ qua {skip} đơn không phải chờ duyệt quá hạn" : "") });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // GET /apiHR/Leave/admin-confirmed-leaves
    [HttpGet("admin-confirmed-leaves")]
    public async Task<IActionResult> GetAdminConfirmedLeaves(
        string? dept_id = null, string? line_id = null, string? work_id = null,
        string? date_from = null, string? date_to = null, string? status = null,
        string? search = null,
        int page = 1, int page_size = 50)
    {
        try
        {
            DateTime? dFrom = null, dTo = null;
            if (!string.IsNullOrEmpty(date_from) && DateTime.TryParse(date_from, out var df)) dFrom = df;
            if (!string.IsNullOrEmpty(date_to)   && DateTime.TryParse(date_to,   out var dt)) dTo   = dt;

            var validStatuses = new[] { "PENDING", "APPROVED", "ASSIGNED" };
            string? statusFilter = !string.IsNullOrEmpty(status) && validStatuses.Contains(status.ToUpper())
                ? status.ToUpper() : null;

            const string baseSql = @"
                SELECT R.REQUEST_ID, L.EMPCD, EC.CNAME EMP_NAME,
                       EC.DEPTCD DEPT_ID, B.DEPTNM DEPT_NAME,
                       EC.LINECD LINE_ID, B.TEAMNM LINE_NAME,
                       EC.WORKCD WORK_ID, B.WORKNM WORK_NAME,
                       L.LEAVE_TYPE, L.SOURCE, L.FROM_DATE, L.TO_DATE, L.TOTAL_DAYS, L.REASON,
                       R.STATUS, L.CONFIRM_STATUS, R.FINAL_DATE, R.FINAL_APPROVER, R.CREATED_DATE, L.REAPPROVE_UNTIL,
                       COUNT(*) OVER () TOTAL_CNT
                FROM HRMS.HR_REQUEST R
                JOIN HRMS.HR_LEAVE_REQUEST L ON L.REQUEST_ID = R.REQUEST_ID
                JOIN HRMS.ECM100 EC           ON EC.EMPCD    = L.EMPCD
                LEFT JOIN HRMS.EAM410 B       ON B.DEPTCD = EC.DEPTCD AND B.LINECD = EC.LINECD AND B.WORKCD = EC.WORKCD
                WHERE R.REQUEST_TYPE = 'LEAVE'
                  AND R.STATUS != 'REJECTED'
                  AND (:ST_FLAG  IS NULL OR R.STATUS      = :ST_VAL)
                  AND (:DPT_FLAG IS NULL OR EC.DEPTCD    = :DPT_VAL)
                  AND (:LN_FLAG  IS NULL OR EC.LINECD    = :LN_VAL)
                  AND (:WK_FLAG   IS NULL OR EC.WORKCD    = :WK_VAL)
                  AND (:SRCH_FLAG IS NULL OR UPPER(L.EMPCD) LIKE :SRCH_VAL)
                  AND (:FR_FLAG   IS NULL OR L.TO_DATE   >= :FR_VAL)
                  AND (:TO_FLAG   IS NULL OR L.FROM_DATE < :TO_VAL + 1)";

            OracleParameter[] MakePs() => new[]
            {
                new OracleParameter("ST_FLAG",  (object?)(statusFilter != null ? "Y" : null) ?? DBNull.Value),
                new OracleParameter("ST_VAL",   (object?)statusFilter ?? DBNull.Value),
                new OracleParameter("DPT_FLAG", (object?)(dept_id != null ? "Y" : null) ?? DBNull.Value),
                new OracleParameter("DPT_VAL",  (object?)dept_id ?? DBNull.Value),
                new OracleParameter("LN_FLAG",  (object?)(line_id != null ? "Y" : null) ?? DBNull.Value),
                new OracleParameter("LN_VAL",   (object?)line_id ?? DBNull.Value),
                new OracleParameter("WK_FLAG",   (object?)(work_id != null ? "Y" : null) ?? DBNull.Value),
                new OracleParameter("WK_VAL",    (object?)work_id ?? DBNull.Value),
                new OracleParameter("SRCH_FLAG", (object?)(!string.IsNullOrEmpty(search) ? "Y" : null) ?? DBNull.Value),
                new OracleParameter("SRCH_VAL",  (object?)(!string.IsNullOrEmpty(search) ? "%" + search.ToUpper() + "%" : null) ?? DBNull.Value),
                new OracleParameter("FR_FLAG",   (object?)(dFrom != null ? "Y" : null) ?? DBNull.Value),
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
                    LEAVE_TYPE     = r["LEAVE_TYPE"]?.ToString(),
                    SOURCE         = r["SOURCE"]?.ToString(),
                    FROM_DATE      = r["FROM_DATE"]    == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["FROM_DATE"]),
                    TO_DATE        = r["TO_DATE"]      == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["TO_DATE"]),
                    TOTAL_DAYS     = r["TOTAL_DAYS"]   == DBNull.Value ? (decimal?)null  : Convert.ToDecimal(r["TOTAL_DAYS"]),
                    REASON         = r["REASON"]?.ToString(),
                    STATUS         = r["STATUS"]?.ToString(),
                    CONFIRM_STATUS = r["CONFIRM_STATUS"]?.ToString(),
                    FINAL_DATE     = r["FINAL_DATE"]   == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["FINAL_DATE"]),
                    FINAL_APPROVER = r["FINAL_APPROVER"]?.ToString(),
                    CREATED_DATE   = r["CREATED_DATE"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["CREATED_DATE"]),
                    REAPPROVE_UNTIL = r["REAPPROVE_UNTIL"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["REAPPROVE_UNTIL"]),
                }, dataPs.ToArray());
            total = rows.FirstOrDefault()?.TOTAL_CNT ?? 0;
            if (total == 0)
                return Ok(new { success = true, total = 0, page, page_size, total_pages = 0, data = Array.Empty<object>() });

            // Chờ duyệt mà quá hạn ký (ngày nghỉ + khai lùi, hoặc hạn HR mở ký lại đã hết) -> HR bấm "Yêu cầu ký lại"
            var lvRules = await _timeRules.GetAllAsync();
            var data = rows.Select(x =>
            {
                bool late = x.STATUS == "PENDING" && x.FROM_DATE != null
                    && (DateTime.Today - x.FROM_DATE.Value.Date).Days > (lvRules.TryGetValue(x.LEAVE_TYPE ?? "", out var lr) ? lr.BackDays : 0);
                bool reopened = x.REAPPROVE_UNTIL?.Date >= DateTime.Today;
                return new { x.REQUEST_ID, x.EMPCD, x.EMP_NAME, x.DEPT_ID, x.DEPT_NAME, x.LINE_ID, x.LINE_NAME, x.WORK_ID, x.WORK_NAME,
                             x.LEAVE_TYPE, x.SOURCE, x.FROM_DATE, x.TO_DATE, x.TOTAL_DAYS, x.REASON, x.STATUS, x.CONFIRM_STATUS,
                             x.FINAL_DATE, x.FINAL_APPROVER, x.CREATED_DATE, x.REAPPROVE_UNTIL,
                             APPROVE_EXPIRED = late && !reopened, REAPPROVE_OPEN = late && reopened };
            }).ToList();

            return Ok(new { success = true, total, page, page_size, total_pages = (int)Math.Ceiling((double)total / page_size), data });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // POST /apiHR/Leave/admin-delete-leaves
    [HttpPost("admin-delete-leaves")]
    public async Task<IActionResult> AdminDeleteLeaves([FromBody] AdminBulkDeleteRequest model)
    {
        if (model.REQUEST_IDS == null || model.REQUEST_IDS.Count == 0)
            return Ok(new { success = false, message = "Không có đơn nào được chọn" });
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
            // ORA-50030 "OracleParameter object is already contained in a collection"). Bug thật
            // 2026-10-13: dùng lại chung 1 mảng idParams cho cả SELECT lẫn DELETE bên dưới.
            OracleParameter[] MakeIdParams() => model.REQUEST_IDS.Select((id, i) => new OracleParameter($"ID{i}", id)).ToArray();
            var placeholders = string.Join(",", model.REQUEST_IDS.Select((_, i) => $":ID{i}"));

            // CT (Công tác): mỗi đơn có thể kéo theo 1-2 Gate Pass tự tạo (GP_REQUEST_ID = ngày đi,
            // GP_REQUEST_ID_RETURN = ngày về) — lấy trước khi xoá đơn nghỉ, nếu không xoá theo thì
            // Gate Pass auto này bị mồ côi, vẫn APPROVED/còn hiệu lực mà không ai biết thuộc đơn CT
            // nào nữa (bug phát hiện 2026-10-10, cùng lớp với Delete() tự-xoá đã xử lý ở trên).
            var gpIdRows = await _oracleService.ExecuteQueryAsync($@"
                SELECT GP_REQUEST_ID, GP_REQUEST_ID_RETURN FROM HRMS.HR_LEAVE_REQUEST
                WHERE REQUEST_ID IN ({placeholders})",
                r => new {
                    GpRequestId       = r["GP_REQUEST_ID"]?.ToString(),
                    GpRequestIdReturn = r["GP_REQUEST_ID_RETURN"]?.ToString()
                },
                MakeIdParams());
            var gpIds = gpIdRows
                .SelectMany(x => new[] { x.GpRequestId, x.GpRequestIdReturn })
                .Where(id => !string.IsNullOrEmpty(id))
                .Distinct()
                .ToList();

            var deletedCount = new OracleParameter("DELETED_COUNT", OracleDbType.Int32) { Direction = System.Data.ParameterDirection.Output };

            await _oracleService.ExecuteNonQueryAsync($@"
                BEGIN
                    DELETE FROM HRMS.HR_LEAVE_REQUEST WHERE REQUEST_ID IN ({placeholders});
                    DELETE FROM HRMS.HR_REQUEST        WHERE REQUEST_ID IN ({placeholders}) AND REQUEST_TYPE = 'LEAVE';
                    :DELETED_COUNT := SQL%ROWCOUNT;
                    COMMIT;
                END;", MakeIdParams().Append(deletedCount).ToArray());

            foreach (var gpId in gpIds)
            {
                await _oracleService.ExecuteNonQueryAsync(
                    "DELETE FROM HRMS.HR_GATEPASS_REQUEST WHERE REQUEST_ID = :REQUEST_ID",
                    new OracleParameter("REQUEST_ID", gpId));
                await _oracleService.ExecuteNonQueryAsync(
                    "DELETE FROM HRMS.HR_REQUEST WHERE REQUEST_ID = :REQUEST_ID",
                    new OracleParameter("REQUEST_ID", gpId));
            }

            int total = int.Parse(deletedCount.Value?.ToString() ?? "0");
            return Ok(new { success = true, message = $"Đã xóa {total} đơn nghỉ phép khỏi hệ thống", total_deleted = total });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // GET /apiHR/Leave/sunday-allowed?empCd=xxx
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("sunday-allowed")]
    public async Task<IActionResult> SundayAllowed([FromQuery] string empCd)
    {
        if (string.IsNullOrWhiteSpace(empCd))
            return Ok(new { allowed = false });
        var rows = await _oracleService.ExecuteQueryAsync<int>(
            "SELECT 1 FROM HRMS.HR_SUNDAY_LEAVE_ALLOWED WHERE EMPCD = :EMPCD AND IS_ACTIVE = 1",
            r => 1,
            new OracleParameter("EMPCD", empCd));
        return Ok(new { allowed = rows.Count > 0 });
    }

    // ─────────────────────────────────────────────────────────────────────────
    // GET /apiHR/Leave/sunday-list
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet("sunday-list")]
    public async Task<IActionResult> SundayList(
        [FromQuery] string? deptCd, [FromQuery] string? lineCd,
        [FromQuery] string? workCd, [FromQuery] string? search)
    {
        var where = new List<string> { "S.IS_ACTIVE = 1" };
        var pms   = new List<OracleParameter>();
        if (!string.IsNullOrWhiteSpace(deptCd)) { where.Add("EC.DEPTCD = :DEPTCD"); pms.Add(new OracleParameter("DEPTCD", deptCd)); }
        if (!string.IsNullOrWhiteSpace(lineCd)) { where.Add("EC.LINECD = :LINECD"); pms.Add(new OracleParameter("LINECD", lineCd)); }
        if (!string.IsNullOrWhiteSpace(workCd)) { where.Add("EC.WORKCD = :WORKCD"); pms.Add(new OracleParameter("WORKCD", workCd)); }
        if (!string.IsNullOrWhiteSpace(search)) {
            where.Add("(S.EMPCD LIKE :SEARCH OR UPPER(EC.CNAME) LIKE UPPER(:SEARCH))");
            pms.Add(new OracleParameter("SEARCH", "%" + search.Trim() + "%"));
        }
        var sql = $@"
            SELECT S.EMPCD, EC.CNAME EMP_NAME,
                   EC.DEPTCD DEPT_ID, B.DEPTNM DEPT_NAME,
                   EC.LINECD LINE_ID, B.TEAMNM LINE_NAME,
                   EC.WORKCD WORK_ID, B.WORKNM WORK_NAME,
                   TO_CHAR(S.INST_DT,'DD/MM/YYYY') INST_DT
            FROM HRMS.HR_SUNDAY_LEAVE_ALLOWED S
            JOIN  HRMS.ECM100 EC ON EC.EMPCD = S.EMPCD
            LEFT JOIN HRMS.EAM410 B ON B.DEPTCD = EC.DEPTCD AND B.LINECD = EC.LINECD AND B.WORKCD = EC.WORKCD
            WHERE {string.Join(" AND ", where)}
            ORDER BY S.INST_DT DESC, S.EMPCD";
        var data = await _oracleService.ExecuteQueryAsync(sql, r => new {
            EMPCD     = r["EMPCD"]?.ToString(),
            EMP_NAME  = r["EMP_NAME"]?.ToString(),
            DEPT_NAME = r["DEPT_NAME"]?.ToString(),
            LINE_NAME = r["LINE_NAME"]?.ToString(),
            WORK_NAME = r["WORK_NAME"]?.ToString(),
            DEPT_ID   = r["DEPT_ID"]?.ToString(),
            LINE_ID   = r["LINE_ID"]?.ToString(),
            WORK_ID   = r["WORK_ID"]?.ToString(),
            INST_DT   = r["INST_DT"]?.ToString()
        }, pms.ToArray());
        return Ok(new { success = true, data });
    }

    // ─────────────────────────────────────────────────────────────────────────
    // POST /apiHR/Leave/sunday-add
    // ─────────────────────────────────────────────────────────────────────────
    [HttpPost("sunday-add")]
    public async Task<IActionResult> SundayAdd([FromBody] SundayActionRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.EmpCd))
            return Ok(new { success = false, message = "Mã nhân viên không hợp lệ" });

        var empCheck = await _oracleService.ExecuteQueryAsync<int>(
            "SELECT 1 FROM HRMS.ECM100 WHERE EMPCD = :EMPCD AND ROWNUM = 1",
            r => 1, new OracleParameter("EMPCD", req.EmpCd.Trim()));
        if (empCheck.Count == 0)
            return Ok(new { success = false, message = $"Không tìm thấy nhân viên {req.EmpCd}" });

        await _oracleService.ExecuteNonQueryAsync(@"
            MERGE INTO HRMS.HR_SUNDAY_LEAVE_ALLOWED T
            USING (SELECT :EMPCD EMPCD FROM DUAL) S ON (T.EMPCD = S.EMPCD)
            WHEN MATCHED     THEN UPDATE SET IS_ACTIVE=1, UPDT_ID=:LOGIN, UPDT_DT=SYSDATE
            WHEN NOT MATCHED THEN INSERT (EMPCD,IS_ACTIVE,INST_ID,INST_DT) VALUES (:EMPCD,1,:LOGIN,SYSDATE)",
            new OracleParameter("EMPCD", req.EmpCd.Trim()),
            new OracleParameter("LOGIN", req.LoginUser ?? "HR"));

        return Ok(new { success = true, message = $"Đã thêm nhân viên {req.EmpCd}" });
    }

    // ─────────────────────────────────────────────────────────────────────────
    // POST /apiHR/Leave/sunday-remove
    // ─────────────────────────────────────────────────────────────────────────
    [HttpPost("sunday-remove")]
    public async Task<IActionResult> SundayRemove([FromBody] SundayActionRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.EmpCd))
            return Ok(new { success = false, message = "Mã nhân viên không hợp lệ" });

        await _oracleService.ExecuteNonQueryAsync(
            "UPDATE HRMS.HR_SUNDAY_LEAVE_ALLOWED SET IS_ACTIVE=0, UPDT_ID=:LOGIN, UPDT_DT=SYSDATE WHERE EMPCD=:EMPCD",
            new OracleParameter("LOGIN", req.LoginUser ?? "HR"),
            new OracleParameter("EMPCD", req.EmpCd.Trim()));

        return Ok(new { success = true, message = $"Đã xoá nhân viên {req.EmpCd}" });
    }

    // ─────────────────────────────────────────────────────────────────────────
    // POST /apiHR/Leave/sunday-bulk-remove
    // ─────────────────────────────────────────────────────────────────────────
    [HttpPost("sunday-bulk-remove")]
    public async Task<IActionResult> SundayBulkRemove([FromBody] SundayBulkRemoveRequest req)
    {
        if (req.EmpCds == null || req.EmpCds.Count == 0)
            return Ok(new { success = false, message = "Danh sách rỗng" });

        var login = req.LoginUser ?? "HR";
        int count = 0;
        foreach (var empCd in req.EmpCds.Select(x => x.Trim()).Where(x => !string.IsNullOrEmpty(x)).Distinct())
        {
            await _oracleService.ExecuteNonQueryAsync(
                "UPDATE HRMS.HR_SUNDAY_LEAVE_ALLOWED SET IS_ACTIVE=0, UPDT_ID=:LOGIN, UPDT_DT=SYSDATE WHERE EMPCD=:EMPCD",
                new OracleParameter("LOGIN", login),
                new OracleParameter("EMPCD", empCd));
            count++;
        }
        return Ok(new { success = true, message = $"Đã xoá {count} nhân viên" });
    }

    // ─────────────────────────────────────────────────────────────────────────
    // POST /apiHR/Leave/sunday-import
    // ─────────────────────────────────────────────────────────────────────────
    [HttpPost("sunday-import")]
    public async Task<IActionResult> SundayImport([FromBody] SundayImportRequest req)
    {
        if (req.Items == null || req.Items.Count == 0)
            return Ok(new { success = false, message = "Danh sách rỗng" });

        var results = new List<object>();
        foreach (var empCd in req.Items.Select(x => x.Trim()).Where(x => !string.IsNullOrEmpty(x)).Distinct())
        {
            var empCheck = await _oracleService.ExecuteQueryAsync<int>(
                "SELECT 1 FROM HRMS.ECM100 WHERE EMPCD = :EMPCD AND ROWNUM = 1",
                r => 1, new OracleParameter("EMPCD", empCd));
            if (empCheck.Count == 0) { results.Add(new { empCd, success = false, message = "Không tìm thấy NV" }); continue; }

            await _oracleService.ExecuteNonQueryAsync(@"
                MERGE INTO HRMS.HR_SUNDAY_LEAVE_ALLOWED T
                USING (SELECT :EMPCD EMPCD FROM DUAL) S ON (T.EMPCD = S.EMPCD)
                WHEN MATCHED     THEN UPDATE SET IS_ACTIVE=1, UPDT_ID=:LOGIN, UPDT_DT=SYSDATE
                WHEN NOT MATCHED THEN INSERT (EMPCD,IS_ACTIVE,INST_ID,INST_DT) VALUES (:EMPCD,1,:LOGIN,SYSDATE)",
                new OracleParameter("EMPCD", empCd),
                new OracleParameter("LOGIN", req.LoginUser ?? "HR"));
            results.Add(new { empCd, success = true, message = "OK" });
        }
        return Ok(new { success = true, results });
    }

    // ─────────────────────────────────────────────────────────────────────────
    // AL Deadline: STIME của ca ngày FROM_DATE - 6h.
    // Fair cho ca đêm: K3 22:30 → deadline 16:30 cùng ngày (không phải 00:00 hôm trước).
    // Nếu user chưa được xếp lịch ca cho ngày đó → fallback: chỉ chặn from <= today.
    // ─────────────────────────────────────────────────────────────────────────
    private record AlDeadlineCheck(bool Allowed, string? Message, DateTime? Deadline, string ShiftCd, string ShiftStart);

    // hours / typeName: luật "trước giờ vào ca N giờ" dùng chung cho mọi loại HR cài (2026-12-01); AL mặc định 6 giờ.
    private async Task<AlDeadlineCheck> CheckAlDeadlineAsync(string empcd, DateTime fromDate, double hours = 6, string typeName = "Phép năm")
    {
        // Lấy shift ngày FROM_DATE.
        // Union EBM300 + EBM300_WAIT vì lịch tương lai có thể chưa finalize
        // (giống ShiftLookupService.GetShiftForDateAsync).
        const string sql = @"
            SELECT T.SHIFTCD, S.STIME FROM (
                SELECT SHIFTCD FROM HRMS.EBM300      WHERE EMPCD = :EMPCD  AND DAT = :FROM_DATE  AND ROWNUM = 1
                UNION ALL
                SELECT SHIFTCD FROM HRMS.EBM300_WAIT WHERE EMPCD = :EMPCD1 AND DAT = :FROM_DATE1 AND ROWNUM = 1
            ) T
            JOIN HRMS.EBM100 S ON S.SHIFTCD = T.SHIFTCD
            WHERE ROWNUM = 1";

        var rows = await _oracleService.ExecuteQueryAsync(sql, r => new
        {
            SHIFTCD = r["SHIFTCD"]?.ToString() ?? "",
            STIME   = r["STIME"]?.ToString()   ?? "",
        },
        new OracleParameter("EMPCD",      empcd),
        new OracleParameter("FROM_DATE",  OracleDbType.Date) { Value = fromDate.Date },
        new OracleParameter("EMPCD1",     empcd),
        new OracleParameter("FROM_DATE1", OracleDbType.Date) { Value = fromDate.Date });

        var shift = rows.FirstOrDefault();

        // Fallback: chưa có lịch ca ngày đó → phải đăng ký trước ít nhất ceil(N/24) ngày (tối thiểu 1; N = 6 như cũ -> 1 ngày).
        // Trước đây luôn 1 ngày bất kể N: HR đặt 48 giờ mà ngày đó chưa xếp ca thì vẫn đăng ký trước 1 ngày được.
        int noShiftDays = Math.Max(1, (int)Math.Ceiling(hours / 24));
        if (shift == null || shift.STIME.Length != 4)
        {
            if (fromDate.Date < DateTime.Today.AddDays(noShiftDays))
                return new AlDeadlineCheck(false,
                    $"{typeName} phải đăng ký trước ít nhất {noShiftDays} ngày (chưa có lịch ca ngày này).",
                    null, "", "");
            return new AlDeadlineCheck(true, null, null, "", "");
        }

        if (!int.TryParse(shift.STIME.Substring(0, 2), out var hh) ||
            !int.TryParse(shift.STIME.Substring(2, 2), out var mm))
        {
            // STIME format lạ → fallback
            if (fromDate.Date < DateTime.Today.AddDays(noShiftDays))
                return new AlDeadlineCheck(false,
                    $"{typeName} phải đăng ký trước ít nhất {noShiftDays} ngày.", null, shift.SHIFTCD, "");
            return new AlDeadlineCheck(true, null, null, shift.SHIFTCD, "");
        }

        var shiftStart  = fromDate.Date.AddHours(hh).AddMinutes(mm);
        var deadline    = shiftStart.AddHours(-hours);   // mặc định -6h (AL), HR chỉnh ở Thời hạn đăng ký nghỉ
        var shiftStartStr = $"{hh:D2}:{mm:D2}";

        if (DateTime.Now > deadline)
        {
            string msg = $"Đã qua giờ đăng ký {typeName.ToLower()} cho ngày {fromDate:dd/MM/yyyy}. " +
                         $"Ca {shift.SHIFTCD} bắt đầu {shiftStartStr}, hạn đăng ký: {deadline:HH:mm dd/MM/yyyy}.";
            return new AlDeadlineCheck(false, msg, deadline, shift.SHIFTCD, shiftStartStr);
        }

        return new AlDeadlineCheck(true, null, deadline, shift.SHIFTCD, shiftStartStr);
    }

    // ── Thời hạn đăng ký nghỉ (HR tự cài, 2026-12-01) ─────────────────────────────────────────

    // GET /apiHR/Leave/date-rule?empcd=&leave_type= → ngày nhỏ nhất NV được chọn + mô tả luật (giao diện khoá lịch)
    [HttpGet("date-rule")]
    public async Task<IActionResult> GetDateRule(string empcd, string leave_type)
    {
        try
        {
            if (string.IsNullOrEmpty(empcd) || string.IsNullOrEmpty(leave_type)) return Ok(new { success = false, message = "Thiếu tham số" });
            var rule = await _timeRules.GetAsync(leave_type);
            var min = await MinSelectableDateAsync(empcd, leave_type);
            return Ok(new { success = true, minDate = min.ToString("yyyy-MM-dd"), rule = LeaveTimeRuleService.Describe(rule) });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // GET /apiHR/Leave/check-date?empcd=&leave_type=&from_date= → kiểm tra 1 ngày theo đúng luật server (trước khi gửi đơn)
    [HttpGet("check-date")]
    public async Task<IActionResult> CheckDate(string empcd, string leave_type, string from_date)
    {
        try
        {
            if (string.IsNullOrEmpty(empcd) || !DateTime.TryParse(from_date, out var d)) return Ok(new { success = false, message = "Ngày không hợp lệ" });
            var err = await ValidateSelfLeaveDateRulesAsync(empcd, leave_type ?? "", d);
            return Ok(new { success = true, allowed = err == null, message = err });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // GET /apiHR/Leave/time-rules → luật từng loại nghỉ (trang HR)
    [HttpGet("time-rules")]
    public async Task<IActionResult> GetTimeRules()
    {
        try
        {
            var map = await _timeRules.GetAllAsync();
            var types = NewLeaveTypeNames.Keys.Concat(map.Keys).Distinct().ToList();
            var data = types.Select(t =>
            {
                var r = map.TryGetValue(t, out var x) ? x : new LeaveTimeRuleService.Rule(t, LeaveTimeRuleService.DaysBefore, 0, 0);
                return new { leaveType = t, name = NewLeaveTypeNames.GetValueOrDefault(t, t), mode = r.Mode, value = r.Value, backDays = r.BackDays,
                             text = LeaveTimeRuleService.Describe(r), updtId = r.UpdtId, updtDt = r.UpdtDt?.ToString("dd/MM/yyyy HH:mm") };
            }).ToList();
            return Ok(new { success = true, tableReady = await _timeRules.TableReadyAsync(), data, log = await _timeRules.LogAsync(50) });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    public sealed class TimeRuleSaveRequest
    {
        public List<TimeRuleItem> Items { get; set; } = new();
        public string? ActorEmpCd { get; set; }
    }
    // BackDays nhận decimal để số lẻ không làm hỏng cả body (trước: 1.5 -> binding lỗi -> "Không có dữ liệu"); kiểm nguyên ở dưới
    public sealed class TimeRuleItem { public string LeaveType { get; set; } = ""; public string Mode { get; set; } = ""; public decimal Value { get; set; } public decimal BackDays { get; set; } }

    // POST /apiHR/Leave/time-rules/save — chỉ HR/Admin (web chặn)
    [HttpPost("time-rules/save")]
    public async Task<IActionResult> SaveTimeRules([FromBody] TimeRuleSaveRequest req)
    {
        try
        {
            if (req?.Items == null || req.Items.Count == 0) return Ok(new { success = false, message = "Không có dữ liệu" });
            var badBack = req.Items.FirstOrDefault(i => i.BackDays != Math.Floor(i.BackDays) || i.BackDays < 0);
            if (badBack != null) return Ok(new { success = false, message = $"{badBack.LeaveType}: số ngày khai lùi phải là số nguyên từ 0" });
            var err = await _timeRules.SaveAsync(req.Items.Select(i => new LeaveTimeRuleService.Rule(i.LeaveType?.Trim().ToUpper() ?? "", i.Mode ?? "", i.Value, (int)i.BackDays)).ToList(),
                                                 string.IsNullOrWhiteSpace(req.ActorEmpCd) ? "SYSTEM" : req.ActorEmpCd.Trim());
            return Ok(new { success = err == null, message = err ?? "Đã lưu — áp dụng ngay cho đơn tạo / sửa từ bây giờ" });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // GET /apiHR/Leave/al-deadline?empcd=&from_date=YYYY-MM-DD
    // Frontend gọi trước khi enable nút Submit để UX không bị lỡ deadline
    [HttpGet("al-deadline")]
    public async Task<IActionResult> GetAlDeadline(string empcd, string from_date)
    {
        try
        {
            if (string.IsNullOrEmpty(empcd))
                return Ok(new { success = false, message = "Thiếu mã nhân viên" });
            if (!DateTime.TryParse(from_date, out var fromDate))
                return Ok(new { success = false, message = "Ngày không hợp lệ" });

            var alRule = await _timeRules.GetAsync("AL");
            var chk = alRule.Mode == LeaveTimeRuleService.HoursBeforeShift
                ? await CheckAlDeadlineAsync(empcd, fromDate, (double)alRule.Value)
                : new AlDeadlineCheck(await ValidateSelfLeaveDateRulesAsync(empcd, "AL", fromDate) == null,
                                      await ValidateSelfLeaveDateRulesAsync(empcd, "AL", fromDate), null, "", "");
            return Ok(new
            {
                success     = true,
                allowed     = chk.Allowed,
                message     = chk.Message,
                deadline    = chk.Deadline?.ToString("yyyy-MM-dd HH:mm"),
                shift_cd    = chk.ShiftCd,
                shift_start = chk.ShiftStart
            });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // GET /apiHR/Leave/same-day-deadline?empcd=&leave_type=&from_date=YYYY-MM-DD
    // Frontend gọi khi NV chọn loại NL/SI hoặc DT/VS/KT với FROM_DATE = hôm nay, để tự động dời
    // min date sang ngày mai nếu đã quá hạn (giống hệt cơ chế al-deadline) — tránh bug UI vẫn
    // cho chọn hôm nay dù ca đã bắt đầu (NL/SI) / đã hết ca (DT/VS/KT), Submit() sẽ chặn ở server.
    [HttpGet("same-day-deadline")]
    public async Task<IActionResult> GetSameDayDeadline(string empcd, string leave_type, string from_date)
    {
        try
        {
            if (string.IsNullOrEmpty(empcd))
                return Ok(new { success = false, message = "Thiếu mã nhân viên" });
            if (!DateTime.TryParse(from_date, out var fromDate))
                return Ok(new { success = false, message = "Ngày không hợp lệ" });

            string leaveTypeName = NewLeaveTypeNames.GetValueOrDefault(leave_type, leave_type);
            var ssRule = await _timeRules.GetAsync(leave_type ?? "");
            string? error = SameDayShiftStartTypes.Contains(leave_type)
                ? await CheckSameDayShiftStartAsync(empcd, fromDate, leaveTypeName,
                    ssRule.Mode == LeaveTimeRuleService.UntilShiftStart ? (double)ssRule.Value : 0)
                : SameDaySuddenLeaveTypes.Contains(leave_type)
                    ? await CheckSameDayShiftEndAsync(empcd, fromDate, leaveTypeName)
                    : null;

            return Ok(new { success = true, allowed = error == null, message = error });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }
}

public class SundayActionRequest     { public string EmpCd { get; set; } = ""; public string? LoginUser { get; set; } }
public class SundayBulkRemoveRequest { public List<string> EmpCds { get; set; } = new(); public string? LoginUser { get; set; } }
public class SundayImportRequest     { public List<string> Items  { get; set; } = new(); public string? LoginUser { get; set; } }

// ── TEMP TEST: remove after testing ──────────────────────────────────────────
