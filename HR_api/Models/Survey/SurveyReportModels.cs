namespace HR_api.Models.Survey;

public class SurveyReportOverviewModel
{
    public int       SURVEY_ID          { get; set; }
    public string    TITLE              { get; set; } = "";
    public string    SURVEY_TYPE        { get; set; } = "";
    public string    LANG               { get; set; } = "";
    public string    STATUS             { get; set; } = "";
    public DateTime? START_DATE         { get; set; }
    public DateTime? END_DATE           { get; set; }

    public int TOTAL_RECIPIENTS   { get; set; }
    public int SUBMITTED_COUNT    { get; set; }
    public int AUTO_SUBMIT_COUNT  { get; set; }
    public int ILLITERATE_COUNT   { get; set; }
    public int IN_PROGRESS_COUNT  { get; set; }
    public int NOT_STARTED_COUNT  { get; set; }

    public List<SurveyReportQuestionModel> QUESTIONS { get; set; } = new();
}

public class SurveyReportQuestionModel
{
    public int      QUESTION_ID   { get; set; }
    public string   QUESTION_TEXT { get; set; } = "";
    public string   QUESTION_TYPE { get; set; } = "";
    public int      DISPLAY_ORDER { get; set; }
    public decimal  POINTS        { get; set; }
    public List<SurveyReportOptionModel> OPTIONS { get; set; } = new();
    public int[]?   RATING_DIST   { get; set; }   // Rating: 5 buckets [1sao..5sao]
    public int      TEXT_COUNT    { get; set; }
    public string?  IMAGE_FILE    { get; set; }
    public int?     SHOW_IF_QID   { get; set; }
    public string?  SHOW_IF_OPTS  { get; set; }
    public string?  SHOW_IF_LABEL { get; set; }   // "Chỉ hỏi người chọn "A" ở câu 2"
}

public class SurveyReportOptionModel
{
    public int    OPTION_ID   { get; set; }
    public string OPTION_TEXT { get; set; } = "";
    public string? IMAGE_FILE { get; set; }
    public int    COUNT       { get; set; }
}

public class SurveyReportTextAnswerModel
{
    public int       RESPONSE_ID { get; set; }
    public string    EMPCD       { get; set; } = "";
    public string?   FULL_NAME   { get; set; }
    public string?   ANSWER_TEXT { get; set; }
    public DateTime? INST_DT     { get; set; }
}

public class SurveyOptionRespondentModel
{
    public string    EMPCD     { get; set; } = "";
    public string?   FULL_NAME { get; set; }
    public string?   DEPTCD    { get; set; }
    public string?   LINECD    { get; set; }
    public string?   WORKCD    { get; set; }
    public string?   DEPT_NAME { get; set; }
    public string?   LINE_NAME { get; set; }
    public string?   WORK_NAME { get; set; }
    public DateTime? SUBMIT_DT { get; set; }
}

public class SurveyReportQuizModel
{
    public int      SURVEY_ID  { get; set; }
    public decimal  AVG_SCORE  { get; set; }
    public int      PASS_COUNT { get; set; }
    public int      FAIL_COUNT { get; set; }
    public List<SurveyReportQuizUserModel> USERS { get; set; } = new();
}

public class SurveyReportQuizUserModel
{
    public string    EMPCD     { get; set; } = "";
    public string?   FULL_NAME { get; set; }
    public string?   DEPTCD    { get; set; }
    public string?   LINECD    { get; set; }
    public string?   WORKCD    { get; set; }
    public string?   DEPT_NAME { get; set; }
    public string?   LINE_NAME { get; set; }
    public string?   WORK_NAME { get; set; }
    public string    STATUS    { get; set; } = "";
    public decimal?  SCORE     { get; set; }
    public decimal?  MAX_SCORE { get; set; }
    public int?      IS_PASS   { get; set; }
    public DateTime? SUBMIT_DT { get; set; }
}

public class SurveyReportIlliterateModel
{
    public string    EMPCD          { get; set; } = "";
    public string?   FULL_NAME      { get; set; }
    public string?   DEPTCD         { get; set; }
    public string?   LINECD         { get; set; }
    public string?   WORKCD         { get; set; }
    public DateTime  EFFECTIVE_DATE { get; set; }
    public string?   NOTE           { get; set; }
    public DateTime? INST_DT        { get; set; }
}

public class SurveyParticipantModel
{
    public string    EMPCD     { get; set; } = "";
    public string?   FULL_NAME { get; set; }
    public string?   DEPTCD    { get; set; }
    public string?   LINECD    { get; set; }
    public string?   WORKCD    { get; set; }
    public string?   DEPT_NAME { get; set; }
    public string?   LINE_NAME { get; set; }
    public string?   WORK_NAME { get; set; }
    public string    STATUS    { get; set; } = "NOT_STARTED";
    public decimal?  SCORE     { get; set; }
    public decimal?  MAX_SCORE { get; set; }
    public int?      IS_PASS   { get; set; }
    public DateTime? SUBMIT_DT { get; set; }
    public DateTime? START_DT  { get; set; }
}

public class SurveyParticipantPageModel
{
    public List<SurveyParticipantModel> ITEMS      { get; set; } = new();
    public int                          TOTAL      { get; set; }
    public int                          PAGE       { get; set; }
    public int                          PAGE_SIZE  { get; set; }
}

public class SurveyParticipantDetailModel
{
    public SurveyParticipantModel    INFO      { get; set; } = new();
    public List<SurveyQuestionModel> QUESTIONS { get; set; } = new();
    public List<SurveyAnswerModel>   ANSWERS   { get; set; } = new();
}

public class SurveyFullAnswerRecordModel
{
    public string    EMPCD       { get; set; } = "";
    public string?   FULL_NAME   { get; set; }
    public string?   DEPTCD      { get; set; }
    public string?   DEPT_NAME   { get; set; }
    public string?   LINECD      { get; set; }
    public string?   LINE_NAME   { get; set; }
    public string?   WORKCD      { get; set; }
    public string?   WORK_NAME   { get; set; }
    public DateTime? SUBMIT_DT   { get; set; }
    public int       QUESTION_ID { get; set; }
    public string?   ANSWER_TEXT { get; set; }
}

// Sheet "Cần cập nhật" — NV báo SAI thông tin cá nhân (câu CONFIRM_PERSONAL), hoặc tự khai do
// HR quên điền dữ liệu gốc. Dùng cho ReportExport (yêu cầu 2026-10-22).
public class SurveyPersonalDataUpdateModel
{
    public string  EMPCD         { get; set; } = "";
    public string?  FULL_NAME    { get; set; }
    public string  QUESTION_TEXT { get; set; } = "";
    public string? OLD_VALUE     { get; set; }   // HR đã import từ Excel, null nếu thiếu
    public string? NEW_VALUE     { get; set; }   // NV khai (sửa lại hoặc tự nhập)
    public string  KIND          { get; set; } = "";   // "Báo sai" | "Tự khai do thiếu dữ liệu"
}

// Report so sánh theo phòng / chuyền / tổ (yêu cầu HR 23/12/2026). 1 dòng = 1 tổ (DEPTCD+LINECD+WORKCD
// hiện tại trong ECM100); trả TỔNG + SỐ ĐẾM (không trả trung bình) để web cộng dồn lên chuyền / phòng.
public class SurveyGroupStatModel
{
    public string? DEPTCD      { get; set; }
    public string? DEPT_NAME   { get; set; }
    public string? LINECD      { get; set; }
    public string? LINE_NAME   { get; set; }
    public string? WORKCD      { get; set; }
    public string? WORK_NAME   { get; set; }
    public int     TOTAL       { get; set; }   // người nhận
    public int     SUBMITTED   { get; set; }   // đã nộp + tự nộp lúc hết hạn
    public int     ILLITERATE  { get; set; }
    public int     PENDING     { get; set; }   // chưa làm + đang làm dở
    public decimal SUM_SCORE   { get; set; }   // QUIZ
    public int     SCORED      { get; set; }
    public int     PASS_COUNT  { get; set; }
    public decimal MAX_SCORE   { get; set; }
    // Câu đánh giá sao: QUESTION_ID → [tổng sao, số người trả lời]
    public Dictionary<int, decimal[]> RATING { get; set; } = new();
}
