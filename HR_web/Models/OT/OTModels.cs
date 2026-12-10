namespace HR_web.Models.OT;

public class OTTodayModel
{
    public string? EMPCD { get; set; }
    public DateTime? WORK_DATE { get; set; }
    public decimal? OT_HOURS { get; set; }
    public string? OT_BEFORE { get; set; }
    public string? OT_BEFORE_TIME { get; set; }
    public string? OT_AFTER { get; set; }
    public string? OT_AFTER_TIME { get; set; }
    public string? OT_REST { get; set; }
    public string? HAS_OT { get; set; }
    public decimal SUM_WEEK { get; set; }
    public decimal SUM_MONTH { get; set; }
    public decimal SUM_YEAR { get; set; }
    public string? CONFIRM_STATUS { get; set; }
    public DateTime? CONFIRM_DATE { get; set; }
    public DateTime? START_OT { get; set; }
    public DateTime? END_OT { get; set; }
    public DateTime? SHIFT_END { get; set; }   // giờ tan ca — mốc khoá cho OT trước ca
    public bool IS_EDITABLE { get; set; } = true;
    public bool HOURS_UPDATED { get; set; }
    public decimal? PREV_OT_HOURS { get; set; }
    public bool IS_SUPPLEMENT { get; set; }
    public DateTime? SUPP_DEADLINE { get; set; }
    public bool COMP_TIME_REQUIRED { get; set; }
}

public class OTConfirmRequest
{
    public string? EMPCD { get; set; }
    public string? CONFIRM_STATUS { get; set; }
    public string? WORK_DATE { get; set; }
    public decimal? OT_HOURS { get; set; }
}

public class OTConfirmResponse
{
    public bool success { get; set; }
    public string? message { get; set; }
    public string? request_id { get; set; }
}

public class OTClerkModel
{
    public string? EMPCD { get; set; }
    public string? EMP_NAME { get; set; }
    public string? DEPT_ID { get; set; }
    public string? DEPT_NAME { get; set; }
    public string? LINE_ID { get; set; }
    public string? LINE_NAME { get; set; }
    public string? WORK_ID { get; set; }
    public string? WORK_NAME { get; set; }
    public decimal? OT_HOURS { get; set; }
    public string? OT_BEFORE { get; set; }
    public string? OT_AFTER { get; set; }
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

public class OTClerkPagedResponse
{
    public bool success { get; set; }
    public string? message { get; set; }
    public string? dept_id { get; set; }
    public string? line_id { get; set; }
    public bool is_office { get; set; }
    public int total { get; set; }
    public int page { get; set; }
    public int page_size { get; set; }
    public int total_pages { get; set; }
    public OTClerkSummary? summary { get; set; }
    public List<OTClerkModel>? data { get; set; }
}

public class OTClerkResponse
{
    public bool success { get; set; }
    public string? dept_id { get; set; }
    public OTClerkSummary? summary { get; set; }
    public List<OTClerkModel>? data { get; set; }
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
    public DateTime? WORK_DATE { get; set; }   // ngày tăng ca — HR xem nhiều ngày (10/12/2026)
    public string? EMPCD { get; set; }
    public string? EMP_NAME { get; set; }
    public string? DEPT_ID { get; set; }
    public string? DEPT_NAME { get; set; }
    public string? LINE_ID { get; set; }
    public string? LINE_NAME { get; set; }
    public string? WORK_ID { get; set; }
    public string? WORK_NAME { get; set; }
    public string? OT_TYPE { get; set; }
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
    public bool COMP_TIME_REQUIRED { get; set; }
    public bool IS_SUPPLEMENT { get; set; }
    public DateTime? SUPP_DEADLINE { get; set; }
}

public class OtLogEntry
{
    public string? ACTION { get; set; }
    public string? OLD_STATUS { get; set; }
    public string? NEW_STATUS { get; set; }
    public decimal? OLD_HOURS { get; set; }
    public decimal? NEW_HOURS { get; set; }
    public string? ACTOR_EMPCD { get; set; }
    public string? ACTOR_NAME { get; set; }
    public DateTime INST_DT { get; set; }
}

public class OtLogResponse
{
    public bool success { get; set; }
    public string? message { get; set; }
    public List<OtLogEntry>? data { get; set; }
}

public class OTHRGlobalSummary
{
    public int TOTAL { get; set; }
    public int CONFIRMED { get; set; }
    public int REJECTED { get; set; }
    public int PENDING { get; set; }
}

public class OTHRDetailPagedResponse
{
    public bool success { get; set; }
    public string? message { get; set; }
    public int page { get; set; }
    public int page_size { get; set; }
    public int total { get; set; }
    public int total_pages { get; set; }
    public OTHRGlobalSummary? summary { get; set; }
    public List<OTHRDetailModel>? data { get; set; }
}

public class OTResponse<T>
{
    public bool success { get; set; }
    public string? message { get; set; }
    public T? data { get; set; }
}

// ─────────────────────────────────────────────────────────────
// Admin OT Management (bulk)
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

// Ký giùm nhiều NV × nhiều ngày (import Excel)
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
    public bool SKIPPED { get; set; }
    public string? WORK_DATE { get; set; }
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

public class OTAdminSetCompTimeRequest
{
    public string EMPCD { get; set; } = string.Empty;
    public string? WORK_DATE { get; set; }
    public bool REQUIRED { get; set; }
    public string? ACTOR_EMPCD { get; set; }
}

public class OTSimpleResponse
{
    public bool success { get; set; }
    public string? message { get; set; }
}
