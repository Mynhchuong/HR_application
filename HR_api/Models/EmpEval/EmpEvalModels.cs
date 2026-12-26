namespace HR_api.Models.EmpEval;

// Bộ quy tắc đánh giá (1 phiên bản) — HR_EVAL_RULESET + HR_EVAL_RULE_ITEM + HR_EVAL_CRITERIA
public class EvalRuleset
{
    public int     ID             { get; set; }
    public string  FORM_TYPE      { get; set; } = "RENEW";   // RENEW | PROBATION
    public int     VERSION_NO     { get; set; }
    public int     DAYS_BEFORE    { get; set; } = 30;
    public int     DAYS_PER_LEVEL { get; set; } = 3;
    public decimal? PASS_WORKER   { get; set; }
    public decimal? PASS_STAFF    { get; set; }
    public decimal? PASS_MANAGER  { get; set; }
    // Chính sách HR tự đặt (01/12/2026) — đọc từ DB NULL thì lấy theo Defaults
    public string? NEXT_TERM_1       { get; set; }   // RENEW: HĐ sau HĐ có thời hạn lần 1; PROBATION: HĐ sau thử việc đạt (1Y..5Y | KXD)
    public string? NEXT_TERM_2       { get; set; }   // RENEW: HĐ sau HĐ có thời hạn từ lần 2
    public int?    LONG_LEAVE_DAYS   { get; set; }   // cờ nghỉ dài: nghỉ >= N ngày ...
    public int?    LONG_LEAVE_WINDOW { get; set; }   // ... trong M ngày gần nhất
    public int?    PROB_DEFAULT_DAYS { get; set; }   // ERP trống ngày hết thử việc -> ngày vào + N
    public string? STAFF_DEPTS       { get; set; }   // phòng văn phòng, cách nhau dấu phẩy
    // Hệ thống quyết định kết quả (02/12/2026, xem EmpEvalDecision) — mặc định = cách chốt cũ
    public string? DEC_MODE      { get; set; } = "GATE";   // GATE (2 cửa) | MIX (gộp điểm)
    public decimal? MIX_HR_PCT   { get; set; } = 50;       // MIX: % điểm nhân sự
    public string? DEC_PASS_NO   { get; set; } = "HR";     // NS đạt + QL không đồng ý: RENEW | NOT_RENEW | HR
    public string? DEC_FAIL_YES  { get; set; } = "HR";     // NS rớt + QL đồng ý
    public string? MGR_AGG       { get; set; } = "LAST";   // LAST | ANY_NO | MAJORITY
    public string? NO_RESPONSE   { get; set; } = "HR";     // không cấp nào chấm: HR | AGREE | DISAGREE
    public string? AUTO_FINAL    { get; set; } = "N";      // Y = hệ thống tự chốt
    // Điểm cộng (05/12/2026) — khoá học HR chọn + HR cộng tay, cộng vào điểm nhân sự (tối đa 100)
    public decimal? BONUS_MAX    { get; set; } = 10;       // tổng điểm cộng tối đa / hồ sơ
    // Kiểu chấm theo TỪNG CÂU (EvalCriterion.SCALE_TYPE, 24/12/2026). SCALE_PCTS = % điểm mỗi mức dùng chung:
    // "L4=0,40,75,100;L5=0,25,50,75,100". SCALE_TYPE ở phiên bản chỉ còn để đọc bản lưu trong ngày (kiểu chung) — không ghi nữa.
    public string? SCALE_TYPE    { get; set; }
    public string? SCALE_PCTS    { get; set; }
    public List<EvalBonusCourse> BONUS_COURSES { get; set; } = new();
    public string? NOTE           { get; set; }
    public string? INST_ID        { get; set; }
    public string? INST_DT        { get; set; }
    public List<EvalRuleItem>  ITEMS    { get; set; } = new();
    public List<EvalCriterion> CRITERIA { get; set; } = new();
}

public class EvalRuleItem
{
    public string   ITEM_CD     { get; set; } = "";
    public bool     IS_ACTIVE   { get; set; } = true;
    public int      SORT_ORDER  { get; set; }
    public int      WINDOW_DAYS { get; set; }
    public decimal? P1          { get; set; }
    public decimal? P2          { get; set; }
    public decimal? P3          { get; set; }
    public string?  CODES       { get; set; }   // DISCIPLINE: mã KL không tính (% = khớp mọi ký tự); ATTENDANCE: mã nghỉ tính
}

// Khoá học được cộng điểm khi NV hoàn thành trong thời hạn HĐ đang đánh giá
public class EvalBonusCourse
{
    public int     COURSE_ID { get; set; }
    public decimal POINTS    { get; set; }
    public string? TITLE     { get; set; }   // chỉ để hiển thị
}

public class EvalCriterion
{
    public int     SEQ        { get; set; }
    public string  NAME_VI    { get; set; } = "";
    public string? NAME_EN    { get; set; }
    public string? NAME_KO    { get; set; }
    public string  SCORE_TYPE { get; set; } = "YESNO";   // YESNO | POINT
    public decimal WEIGHT     { get; set; }
    public string? SCALE_TYPE { get; set; }   // YESNO | L4 | L5 | POINT — trống = mặc định theo loại (tái ký YESNO, thử việc POINT)
    // Câu mô tả từng mức (thang L4/L5), mỗi mức 1 dòng — mức 1 ở dòng đầu
    public string? ANCHORS_VI { get; set; }
    public string? ANCHORS_EN { get; set; }
    public string? ANCHORS_KO { get; set; }
}

// HR lưu quy tắc = tạo phiên bản mới
public class EvalRulesetSaveRequest
{
    public EvalRuleset? RULESET    { get; set; }
    public string?      ACTOR_EMPCD { get; set; }
}

// "Tính thử" quy tắc CHƯA lưu trên vài NV thật (HR đối chiếu trước khi lưu phiên bản mới)
public class EvalHrPreviewRequest
{
    public EvalRuleset?  RULESET { get; set; }
    public List<string>  EMPCDS  { get; set; } = new();
    public string        WINDOW  { get; set; } = "RULE";   // RULE | CONTRACT | 6M
}

// ── Kết quả tính điểm nhân sự ──────────────────────────────────────────────

public class EvalHrScore
{
    public string   EMPCD        { get; set; } = "";
    public string?  DEPTCD       { get; set; }
    public bool     IS_STAFF     { get; set; }            // A01001 -> ngưỡng nhân viên
    public string   END_DATE     { get; set; } = "";      // ngày hết HĐ dùng làm mốc (yyyy-MM-dd)
    public int      RULESET_ID   { get; set; }
    public int      VERSION_NO   { get; set; }
    public List<EvalHrItemScore> ITEMS { get; set; } = new();
    public decimal  HR_SCORE     { get; set; }            // trung bình các mục đang bật
    public decimal? PASS_LINE    { get; set; }
    public bool     HR_PASS      { get; set; }            // điểm >= ngưỡng (dưới ngưỡng mới rớt — bảng HR 28/11)
}

public class EvalHrItemScore
{
    public string   ITEM_CD     { get; set; } = "";
    public string   ITEM_NAME   { get; set; } = "";
    public string   PERIOD_FROM { get; set; } = "";
    public string   PERIOD_TO   { get; set; } = "";
    public decimal  COUNT       { get; set; }            // số ngày / số lần
    public decimal  SCORE       { get; set; }
    public string   RULE_TEXT   { get; set; } = "";      // diễn giải cách tính để HR đối chiếu
    public List<EvalHrDetail> DETAILS { get; set; } = new();
}

// Chi tiết từng ngày vi phạm — HR bấm xem
public class EvalHrDetail
{
    public string  DATE    { get; set; } = "";
    public string? KIND    { get; set; }      // mã nghỉ / mã kỷ luật / ...
    public decimal? VALUE  { get; set; }      // số phút trễ-sớm / số tháng kỷ luật
    public decimal  MINUS  { get; set; }      // điểm bị trừ do dòng này
    public string? NOTE    { get; set; }
}

// ── Hồ sơ đánh giá (bước 2) ────────────────────────────────────────────────

public class EvalCaseIdsRequest
{
    public List<int> IDS         { get; set; } = new();
    public string?   REASON      { get; set; }        // huỷ
    public string?   ACTOR_EMPCD { get; set; }
}

public class EvalRecalcRequest
{
    public string? WINDOW      { get; set; }          // RULE | CONTRACT | 6M; trống = giữ kỳ đã lưu của hồ sơ (cập nhật hàng loạt)
    public string? ACTOR_EMPCD { get; set; }
}

// ── Quản lý chấm (bước 3) ──────────────────────────────────────────────────

public class EvalAnswerInput
{
    public int     CRIT_SEQ { get; set; }
    public decimal VAL      { get; set; }   // RENEW: 1 Có / 0 Không | PROBATION: điểm 0..tỉ trọng
}

public class EvalTaskInput
{
    public int     SEQ         { get; set; }
    public string? TASK_NAME   { get; set; }
    public string? TASK_DETAIL { get; set; }
    // bản tiếng Anh cho Expat chấm sau (26/12/2026, cột đã có từ 02/12)
    public string? TASK_NAME_EN   { get; set; }
    public string? TASK_DETAIL_EN { get; set; }
}

public class EvalSubmitRequest
{
    public int                   CASE_ID     { get; set; }
    public string?               APPROVER    { get; set; }   // web gán = người đăng nhập
    public bool                  CONFIRM_ALL { get; set; }   // giữ nguyên kết quả cấp trước
    public List<EvalAnswerInput> ANSWERS     { get; set; } = new();
    public string?               AGREE       { get; set; }   // RENEW: Y đồng ý ký HĐ / N không
    public string?               REMARK      { get; set; }
    public List<EvalTaskInput>   TASKS       { get; set; } = new();   // thử việc, cấp chấm chi tiết đầu tiên
    public string?               JOB_DESC_VI { get; set; }   // tái ký + IS_STAFF, cấp chấm chi tiết đầu tiên
    public string?               JOB_DESC_EN { get; set; }
}

public class EvalBulkConfirmRequest
{
    public List<int> CASE_IDS { get; set; } = new();
    public string?   APPROVER { get; set; }
}

// ── HR xử lý cuối (bước 4) ─────────────────────────────────────────────────

public class EvalDayToggleRequest
{
    public int     DAY_ID      { get; set; }
    public bool    EXCLUDED    { get; set; }
    public string? NOTE        { get; set; }
    public string? ACTOR_EMPCD { get; set; }
}

public class EvalDayAddRequest
{
    public string   ITEM_CD     { get; set; } = "";
    public string   DAT         { get; set; } = "";     // yyyy-MM-dd
    public decimal? VAL         { get; set; }           // phút trễ-sớm / số tháng kỷ luật / BONUS: số điểm cộng
    public string?  NOTE        { get; set; }
    public string?  ACTOR_EMPCD { get; set; }
}

public class EvalDayDeleteRequest
{
    public int     DAY_ID      { get; set; }
    public string? ACTOR_EMPCD { get; set; }
}

public class EvalRedoRequest
{
    public int     LEVEL_SEQ   { get; set; }
    public string  DUE         { get; set; } = "";     // yyyy-MM-dd — hạn mới HR nhập
    public string? NOTE        { get; set; }
    public string? ACTOR_EMPCD { get; set; }
}

public class EvalFinalizeRequest
{
    public List<int> IDS         { get; set; } = new();
    public string?   RESULT      { get; set; }   // null = theo đề xuất (chỉ hồ sơ không lệch); RENEW|NOT_RENEW|PASS|FAIL
    public string?   NOTE        { get; set; }
    public string?   ACTOR_EMPCD { get; set; }
}

// NV xác nhận tái ký HĐ (10/12/2026) — EMPCD do HR_web gán từ phiên đăng nhập, không nhận từ trình duyệt
public class EvalWorkerAnswerRequest
{
    public int     CASE_ID { get; set; }
    public string? EMPCD   { get; set; }
    public string? CHOICE  { get; set; }   // AGREE | DISAGREE
    public string? CHANNEL { get; set; }   // APP | WEB
}

// HR "Gửi lại" xác nhận tái ký — DUE yyyy-MM-dd (hôm nay .. +WorkerResendMaxDays, được sau ngày hết HĐ)
public class EvalWorkerResendRequest
{
    public List<int> IDS         { get; set; } = new();
    public string?   DUE         { get; set; }
    public string?   ACTOR_EMPCD { get; set; }
}
