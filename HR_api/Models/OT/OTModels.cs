using System;

namespace HR_api.Models.OT;

public class OTTodayModel
{
    public string EMPCD { get; set; } = string.Empty;
    public DateTime? WORK_DATE { get; set; }
    public decimal? OT_HOURS { get; set; }
    public string? OT_BEFORE { get; set; }
    public string? OT_BEFORE_TIME { get; set; }
    public string? OT_AFTER { get; set; }
    public string? OT_AFTER_TIME { get; set; }
    public string? OT_REST { get; set; }
    public string? HAS_OT { get; set; }
    public DateTime? START_OT { get; set; }
    public DateTime? END_OT { get; set; }
    public DateTime? SHIFT_END { get; set; }   // giờ tan ca hôm đó — mốc khoá cho OT trước ca
    public string? CONFIRM_STATUS { get; set; }
    public DateTime? CONFIRM_DATE { get; set; }
    public decimal SUM_WEEK { get; set; }
    public decimal SUM_MONTH { get; set; }
    public decimal SUM_YEAR { get; set; }
    public bool IS_EDITABLE { get; set; } = true;
    public bool HOURS_UPDATED { get; set; }
    public decimal? PREV_OT_HOURS { get; set; }
    // Xác nhận bổ sung (HR yêu cầu 2026-09-12): NV có OT ngày quá khứ chưa kịp tự ký, Admin gửi yêu
    // cầu xác nhận bổ sung (CONFIRM_STATUS='SUPP_PENDING'), hạn 3 ngày kể từ lúc gửi. Còn hạn thì
    // vẫn cho bấm xác nhận dù ngày đã qua (chỉ Đồng ý, không có Từ chối — xem OtConfirmForm.cshtml).
    public bool IS_SUPPLEMENT { get; set; }
    public DateTime? SUPP_DEADLINE { get; set; }
    // HR đánh dấu record này bắt buộc NV xác nhận nhận tăng ca BÙ (nghỉ bù) thay vì/kèm lương OT —
    // hiện nhắc nhở ở OtConfirmForm.cshtml. HR tự bật/tắt qua OtListForAdmin (AdminBulkUpdate).
    public bool COMP_TIME_REQUIRED { get; set; }
}

public class OTClerkModel
{
    public string EMPCD { get; set; } = string.Empty;
    public string? EMP_NAME { get; set; }
    public string? DEPT_ID { get; set; }
    public string? DEPT_NAME { get; set; }
    public string? LINE_ID { get; set; }
    public string? LINE_NAME { get; set; }
    public string? WORK_ID { get; set; }
    public string? WORK_NAME { get; set; }
    public decimal? OT_HOURS { get; set; }
    public string? OT_BEFORE { get; set; }         
    public string? OT_BEFORE_TIME { get; set; }    
    public string? OT_AFTER { get; set; }         
    public string? OT_AFTER_TIME { get; set; }     
    public string? CONFIRM_STATUS { get; set; }
    public DateTime? CONFIRM_DATE { get; set; }
    public DateTime? START_OT { get; set; }
    public DateTime? END_OT { get; set; }
    public int CHANGE_COUNT { get; set; }
}

public class OTClerkSummary
{
    public int TOTAL { get; set; }
    public int CONFIRMED { get; set; }
    public int REJECTED { get; set; }
    public int PENDING { get; set; }
    public bool IS_DONE { get; set; }             
}

public class OTHRSummaryModel
{
    public string? DEPT_ID { get; set; }
    public string? DEPT_NAME { get; set; }    
    public int TOTAL { get; set; }
    public int CONFIRMED { get; set; }
    public int REJECTED { get; set; }
    public int PENDING { get; set; }
    public string? STATUS { get; set; }
}

public class OTHRDetailModel
{
    public DateTime? WORK_DATE { get; set; }   // ngày tăng ca — trang HR xem nhiều ngày (10/12/2026)
    public string EMPCD { get; set; } = string.Empty;
    public string? EMP_NAME { get; set; }
    public string? DEPT_ID { get; set; }
    public string? DEPT_NAME { get; set; }
    public string? LINE_ID { get; set; }
    public string? LINE_NAME { get; set; }
    public string? WORK_ID { get; set; }
    public string? WORK_NAME { get; set; }
    public decimal? OT_HOURS { get; set; }
    public string? OT_BEFORE { get; set; }         
    public string? OT_BEFORE_TIME { get; set; }   
    public string? OT_AFTER { get; set; }          
    public string? OT_AFTER_TIME { get; set; }     
    public string? CONFIRM_STATUS { get; set; }
    public DateTime? CONFIRM_DATE { get; set; }
    public DateTime? START_OT { get; set; }
    public DateTime? END_OT { get; set; }
    public int TOTAL_COUNT { get; set; }
    public int CHANGE_COUNT { get; set; }
    public bool COMP_TIME_REQUIRED { get; set; }
    // Xác nhận bổ sung (HR yêu cầu 2026-09-12): HR đã gửi yêu cầu tự xác nhận cho NV có OT quá khứ
    // chưa kịp ký, còn hạn 3 ngày — xem statusExpr/GetOTHRDetail, cùng logic GetOTToday.
    public bool IS_SUPPLEMENT { get; set; }
    public DateTime? SUPP_DEADLINE { get; set; }
}

public class OtLogEntry
{
    public string ACTION { get; set; } = string.Empty;
    public string? OLD_STATUS { get; set; }
    public string? NEW_STATUS { get; set; }
    public decimal? OLD_HOURS { get; set; }
    public decimal? NEW_HOURS { get; set; }
    public string? ACTOR_EMPCD { get; set; }
    public string? ACTOR_NAME { get; set; }
    public DateTime INST_DT { get; set; }
}

public class OTConfirmRequest
{
    public string EMPCD { get; set; } = string.Empty;
    public string? CONFIRM_STATUS { get; set; }    
    public string? WORK_DATE { get; set; }
    public decimal? OT_HOURS { get; set; }
}

public class OTConfirmResponse
{
    public bool SUCCESS { get; set; }
    public string? MESSAGE { get; set; }
    public string? REQUEST_ID { get; set; }
}

// ─────────────────────────────────────────────────────────────
// Admin OT Management (bulk operations)
// ─────────────────────────────────────────────────────────────
public class OTAdminSignForItem
{
    public string EMPCD { get; set; } = string.Empty;
    public decimal? OT_HOURS { get; set; }
}

public class OTAdminBulkSignForRequest
{
    public string? WORK_DATE { get; set; }
    public string? ACTOR_EMPCD { get; set; }
    public List<OTAdminSignForItem> ITEMS { get; set; } = new();
}

// Ký giùm NHIỀU NV × NHIỀU NGÀY khác nhau (import Excel). Mỗi item mang ngày riêng.
public class OTAdminSignForMultiItem
{
    public string EMPCD { get; set; } = string.Empty;
    public string? WORK_DATE { get; set; }   // yyyy-MM-dd
    public decimal? OT_HOURS { get; set; }
}

public class OTAdminBulkSignForMultiRequest
{
    public string? ACTOR_EMPCD { get; set; }
    public List<OTAdminSignForMultiItem> ITEMS { get; set; } = new();
}

public class OTAdminUpdateItem
{
    public string EMPCD { get; set; } = string.Empty;
    public decimal? OT_HOURS { get; set; }
    public string? CONFIRM_STATUS { get; set; }
    // null = giữ nguyên giá trị hiện có (không đổi) — chỉ ghi đè khi HR chủ động tick/bỏ tick.
    public bool? COMP_TIME_REQUIRED { get; set; }
}

public class OTAdminBulkUpdateRequest
{
    public string? WORK_DATE { get; set; }
    public string? ACTOR_EMPCD { get; set; }
    public List<OTAdminUpdateItem> ITEMS { get; set; } = new();
}

public class OTAdminBulkDeleteRequest
{
    public string? WORK_DATE { get; set; }
    public string? ACTOR_EMPCD { get; set; }
    public List<string> EMPCDS { get; set; } = new();
}

public class OTAdminBulkResult
{
    public string EMPCD { get; set; } = string.Empty;
    public bool OK { get; set; }
    public bool SKIPPED { get; set; }          // bỏ qua (đã ký / không có OT) — khác với lỗi
    public string? WORK_DATE { get; set; }     // yyyy-MM-dd — dùng cho import nhiều ngày
    public string? MESSAGE { get; set; }
}

public class OTAdminBulkResponse
{
    public bool success { get; set; }
    public string? message { get; set; }
    public int processed { get; set; }
    public int skipped { get; set; }
    public int failed { get; set; }
    public List<OTAdminBulkResult> results { get; set; } = new();
}

// HR bật/tắt cờ "yêu cầu xác nhận tăng ca BÙ" cho 1 record OT — tách riêng khỏi AdminBulkUpdate
// (vốn bắt buộc phải kèm OT_HOURS hợp lệ) để HR toggle 1 checkbox không cần đụng tới số giờ.
public class OTAdminSetCompTimeRequest
{
    public string EMPCD { get; set; } = string.Empty;
    public string? WORK_DATE { get; set; }
    public bool REQUIRED { get; set; }
    public string? ACTOR_EMPCD { get; set; }
}
