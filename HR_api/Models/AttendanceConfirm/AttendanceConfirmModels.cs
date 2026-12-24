namespace HR_api.Models.AttendanceConfirm;

// 1 dòng danh sách "cần xác nhận" — join live ADD_TIME + ECM100/EAM410 + LEFT JOIN HR_ATT_CONFIRM.
public class AttendanceMissingItem
{
    public string  EMPCD           { get; set; } = "";
    public string? EMP_NAME        { get; set; }
    public string  WORK_DATE       { get; set; } = "";   // yyyy-MM-dd
    public string? DEPT_ID         { get; set; }
    public string? DEPT_NAME       { get; set; }
    public string? LINE_ID         { get; set; }
    public string? LINE_NAME       { get; set; }
    public string? WORK_ID         { get; set; }
    public string? WORK_NAME       { get; set; }

    public string? ERP_TIME_IN     { get; set; }         // HH:mm hoặc null nếu thiếu
    public string? ERP_TIME_OUT    { get; set; }
    // Giờ gợi ý mặc định khi ERP_TIME_IN/OUT null — lấy theo giờ ca làm việc (STIME/ETIME), cộng
    // thêm giờ tăng ca trước/sau nếu ERP có log — để NV chỉ cần xác nhận, khỏi gõ tay từ đầu.
    public string? SUGGESTED_TIME_IN  { get; set; }
    public string? SUGGESTED_TIME_OUT { get; set; }
    // Giờ ra theo đơn RA CỔNG (về luôn, đã duyệt) cùng ngày — NV thiếu giờ ra mà có đơn ra cổng thì lấy giờ này (24/12/2026)
    public string? GATEPASS_TIME_OUT { get; set; }
    public string  MISSING_TYPE    { get; set; } = "";    // IN | OUT | BOTH
    public string? SHIFT_CD        { get; set; }
    public string? SHIFT_STIME     { get; set; }          // HH:mm — giờ bắt đầu ca chính (EBM100.STIME)
    public string? SHIFT_ETIME     { get; set; }          // HH:mm — giờ kết thúc ca chính (EBM100.ETIME)
    public bool    IS_NIGHT_SHIFT  { get; set; }          // STIME > ETIME (ca qua đêm)
    public string? REASON          { get; set; }
    public decimal? OVER_TIME      { get; set; }

    // Trạng thái xác nhận (null nếu chưa từng có ai khởi tạo)
    public int?     CONFIRM_ID       { get; set; }
    public string?  CONFIRM_STATUS   { get; set; }
    public string?  WORKER_TIME_IN   { get; set; }
    public string?  WORKER_TIME_OUT  { get; set; }
    public string?  CONFIRM_TIME_IN  { get; set; }
    public string?  CONFIRM_TIME_OUT { get; set; }
    // Giờ ra rơi sang HÔM SAU (tăng ca / ca đêm qua 0h) — màn hình + Excel ghi rõ để bộ phận chấm công
    // nhập ERP đúng ngày (24/12/2026: 151 bản đã chốt có giờ ra hôm sau mà chỉ hiện "01:00")
    public bool     WORKER_OUT_NEXT_DAY  { get; set; }
    public bool     CONFIRM_OUT_NEXT_DAY { get; set; }
    public string?  CONFIRM_OUT_FULL     { get; set; }   // "16/10/2026 01:00"
    public string?  SHIFT_TYPE       { get; set; }
    // Tăng ca thật lấy live từ EBM300/EBM300_WAIT (yêu cầu 2026-09-22) — CHỈ populate cho
    // GetMissingListAsync (list quản lý/HR/Clerk); GetMyDayAsync tính suggestion trực tiếp không
    // cần 2 field này. > 0 nghĩa là có tăng ca, dùng để nới trần/sàn giờ chọn + cảnh báo NV có
    // tăng ca mà chưa chấm công đủ.
    public decimal? OT_BEFORE_HOURS  { get; set; }
    public decimal? OT_AFTER_HOURS   { get; set; }
    public string?  WORKER_NOTE      { get; set; }   // ghi chú của công nhân (bước 1)
    public string?  NOTE             { get; set; }   // ghi chú của quản lý (bước 2)
    public string?  REQUESTED_BY     { get; set; }
    public string?  REQUESTED_DATE   { get; set; }
    public string?  CONFIRMED_BY     { get; set; }
    public string?  CONFIRMED_BY_NAME{ get; set; }   // họ tên người xác nhận (CNAME, đọc theo font VNI)
    public string?  CONFIRMED_DATE   { get; set; }

    public int TOTAL_COUNT { get; set; }
}

public class AttendanceMissingListResponse
{
    public bool    success     { get; set; } = true;
    public string? message     { get; set; }
    public object? summary     { get; set; }
    public int     total       { get; set; }
    public int     page        { get; set; }
    public int     page_size   { get; set; }
    public int     total_pages { get; set; }
    // Chỉ true khi caller là quản lý thật (Supervisor+) trong đúng scope của danh sách đang xem —
    // Admin/HR luôn false, không được bấm Xác nhận thay (yêu cầu HR 2026-09-18).
    public bool    can_confirm { get; set; }
    public List<AttendanceMissingItem> data { get; set; } = new();
}

// HR/Admin đã gửi yêu cầu "xác nhận bổ sung" tăng ca (HR_OT_REQUEST.CONFIRM_STATUS='SUPP_PEND') cho
// NV — Clerk/Supervisor/DeputyManager/Manager cần thấy trong đúng scope dept/line/work của mình để
// biết mà nhắc NV đăng nhập app tự xác nhận (yêu cầu HR 2026-09-30). Chỉ thông tin, không thao tác
// được ở đây — việc ký vẫn do chính NV tự làm ở OT/OtConfirmForm.
public class OtSuppPendingItem
{
    public string  EMPCD      { get; set; } = "";
    public string? EMP_NAME   { get; set; }
    public string? DEPT_NAME  { get; set; }
    public string? LINE_NAME  { get; set; }
    public string? WORK_NAME  { get; set; }
    public string  WORK_DATE  { get; set; } = ""; // yyyy-MM-dd
    public decimal? OT_HOURS  { get; set; }
    public string  SUPP_DEADLINE { get; set; } = ""; // yyyy-MM-dd
    // PENDING = còn chờ NV tự ký; DONE = NV đã bổ sung ký xong (yêu cầu 2026-10-01: cần thấy luôn
    // trạng thái đã ký, không chỉ trạng thái đang chờ).
    public string  STATUS     { get; set; } = "PENDING";
    public string? CONFIRMED_DATE { get; set; } // yyyy-MM-dd HH:mm, chỉ có khi STATUS = DONE
}

public class OtSuppPendingListResponse
{
    public bool    success { get; set; } = true;
    public string? message { get; set; }
    public List<OtSuppPendingItem> data { get; set; } = new();
}

public class SimpleApiResponse
{
    public bool    success { get; set; }
    public string? message { get; set; }
}

public class RemindSuppOtRequest
{
    public string EMPCD       { get; set; } = "";
    public string WORK_DATE   { get; set; } = ""; // yyyy-MM-dd
    public string ACTOR_EMPCD { get; set; } = "";
    public string? VIEW       { get; set; }      // "hr" = trang HR, "mgr" = trang quản lý
}

// Bước 1 — công nhân khai giờ vào/ra thực tế cho 1 ngày
public class WorkerSubmitRequest
{
    public string  EMPCD      { get; set; } = "";
    public string  WORK_DATE  { get; set; } = "";   // yyyy-MM-dd
    public string? TIME_IN    { get; set; }         // HH:mm
    public string? TIME_OUT   { get; set; }         // HH:mm
    public string? NOTE       { get; set; }         // ghi chú của công nhân (vd lý do quên bấm giờ)
    // SHIFT_TYPE KHÔNG do NV chọn — server tự detect từ log tăng ca ERP (xem DetermineShiftTypeAsync).
}

// Bước 2 — quản lý/Admin/HR xem lại, có thể sửa, ghi chú, chốt
public class ManagerConfirmRequest
{
    public int     CONFIRM_ID    { get; set; }
    public string  ACTOR_EMPCD   { get; set; } = "";
    public string? TIME_IN       { get; set; }
    public string? TIME_OUT      { get; set; }
    public string? NOTE          { get; set; }
    public string  STATUS        { get; set; } = "CONFIRMED"; // CONFIRMED | REJECTED
}

// HR/Admin yêu cầu làm lại 1 bản ghi ĐÃ CONFIRMED (NV/quản lý khai sai, phát hiện sau khi đã chốt) —
// chuyển về REJECTED để NV tự khai lại, quản lý phải xác nhận lại từ đầu (không tự CONFIRMED).
public class HrRequestRedoRequest
{
    public int    CONFIRM_ID  { get; set; }
    public string ACTOR_EMPCD { get; set; } = "";
    public string NOTE        { get; set; } = "";
}

// Admin/HR/Clerk chọn record ERP (chưa có row app) để gửi thông báo "yêu cầu xác nhận"
public class RequestConfirmRequest
{
    public string  EMPCD       { get; set; } = "";
    public string  WORK_DATE   { get; set; } = "";
    public string  ACTOR_EMPCD { get; set; } = "";
}

public class RequestConfirmBulkRequest
{
    public List<RequestConfirmRequest> ITEMS { get; set; } = new();
}

// 1 ngày công nhân cần tự khai/khai lại — dùng cho badge menu + list gợi ý ngày trên WorkerForm.
public class MyPendingDayItem
{
    public string WORK_DATE     { get; set; } = "";   // yyyy-MM-dd
    public string CONFIRM_STATUS{ get; set; } = "";   // MISSING | PENDING_WORKER | REJECTED
    public string MISSING_TYPE  { get; set; } = "";   // IN | OUT | BOTH
}

public class AttendanceConfirmActionResult
{
    public string  EMPCD     { get; set; } = "";
    public string? WORK_DATE { get; set; }
    public bool    OK        { get; set; }
    public bool    SKIPPED   { get; set; }
    public string? MESSAGE   { get; set; }
}

public class AttendanceConfirmResponse
{
    public bool    success { get; set; }
    public string? message { get; set; }
    public int     processed { get; set; }
    public int     skipped   { get; set; }
    public int     failed    { get; set; }
    public List<AttendanceConfirmActionResult> results { get; set; } = new();
}

public class AttConfirmLogEntry
{
    public string  ACTION      { get; set; } = string.Empty;
    public string? OLD_STATUS  { get; set; }
    public string? NEW_STATUS  { get; set; }
    public string? DETAIL      { get; set; }
    public string? ACTOR_EMPCD { get; set; }
    public string? ACTOR_NAME  { get; set; }
    public DateTime INST_DT    { get; set; }
}
