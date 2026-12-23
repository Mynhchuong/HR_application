namespace HR_web.Models.Survey;

// View models — mirror HR_api DTOs cho Report.

public class SurveyReportOverviewModel
{
    public int       SURVEY_ID   { get; set; }
    public string    TITLE       { get; set; } = "";
    public string    SURVEY_TYPE { get; set; } = "";
    public string    LANG        { get; set; } = "";
    public string    STATUS      { get; set; } = "";
    public DateTime? START_DATE  { get; set; }
    public DateTime? END_DATE    { get; set; }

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
    public int[]?   RATING_DIST   { get; set; }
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
    public int     SURVEY_ID  { get; set; }
    public decimal AVG_SCORE  { get; set; }
    public int     PASS_COUNT { get; set; }
    public int     FAIL_COUNT { get; set; }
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

// Exempt (mirror HR_api SurveyExemptModel — cho page /SurveyExempt)
public class SurveyExemptModel
{
    public string    EMPCD          { get; set; } = "";
    public string    EXEMPT_TYPE    { get; set; } = "";
    public string?   NOTE           { get; set; }
    public DateTime  EFFECTIVE_DATE { get; set; }
    public int       IS_ACTIVE      { get; set; } = 1;
    public string?   INST_ID        { get; set; }
    public DateTime? INST_DT        { get; set; }
    public string?   UPDT_ID        { get; set; }
    public DateTime? UPDT_DT        { get; set; }
    public string?   FULL_NAME      { get; set; }
    public string?   DEPTCD         { get; set; }
    public string?   LINECD         { get; set; }
    public string?   WORKCD         { get; set; }
}

public class SurveyReportViewModel
{
    public SurveyReportOverviewModel? Overview     { get; set; }
    public SurveyReportQuizModel?     Quiz         { get; set; }
    public List<SurveyGroupNode>      Groups       { get; set; } = new();   // theo phòng → chuyền → tổ
    public string?                    Error        { get; set; }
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
    public List<SurveyParticipantModel> ITEMS     { get; set; } = new();
    public int                          TOTAL     { get; set; }
    public int                          PAGE      { get; set; }
    public int                          PAGE_SIZE { get; set; }
}

public class SurveyParticipantDetailModel
{
    public SurveyParticipantModel        INFO      { get; set; } = new();
    public List<SurveyParticipantQModel> QUESTIONS { get; set; } = new();
    public List<SurveyParticipantAnswer> ANSWERS   { get; set; } = new();
}

public class SurveyParticipantQModel
{
    public int     ID            { get; set; }
    public string  QUESTION_TEXT { get; set; } = "";
    public string  QUESTION_TYPE { get; set; } = "SINGLE";
    public int     DISPLAY_ORDER { get; set; }
    public decimal POINTS        { get; set; }
    public int     IS_REQUIRED   { get; set; } = 1;
    public List<SurveyParticipantOptionModel> OPTIONS { get; set; } = new();
}

public class SurveyParticipantOptionModel
{
    public int    ID            { get; set; }
    public string OPTION_TEXT   { get; set; } = "";
    public int    DISPLAY_ORDER { get; set; }
    public int?   IS_CORRECT    { get; set; }
}

public class SurveyParticipantAnswer
{
    public int      QUESTION_ID       { get; set; }
    public string?  ANSWER_OPTION_IDS { get; set; }
    public string?  ANSWER_TEXT       { get; set; }
    public decimal? ANSWER_NUMBER     { get; set; }
}

public class SurveyParticipantPageViewModel
{
    public int                   SURVEY_ID    { get; set; }
    public string                TITLE        { get; set; } = "";
    public string                SURVEY_TYPE  { get; set; } = "POLL";
    public SurveyParticipantPageModel Page    { get; set; } = new();
    public string?               FilterDept   { get; set; }
    public string?               FilterLine   { get; set; }
    public string?               FilterWork   { get; set; }
    public string?               FilterEmpcd  { get; set; }
    public string?               FilterStatus { get; set; }
    public List<HR_web.Models.DropdownModel> Depts { get; set; } = new();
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

public class SurveyPersonalDataUpdateModel
{
    public string  EMPCD         { get; set; } = "";
    public string? FULL_NAME     { get; set; }
    public string  QUESTION_TEXT { get; set; } = "";
    public string? OLD_VALUE     { get; set; }
    public string? NEW_VALUE     { get; set; }
    public string  KIND          { get; set; } = "";
}

// Theo phòng / chuyền / tổ — khớp HR_api SurveyGroupStatModel (1 dòng = 1 tổ, web cộng dồn lên chuyền / phòng)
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

// Cây phòng → chuyền → tổ cộng dồn từ các dòng SurveyGroupStatModel. Dùng chung cho trang Report và Excel.
// Mỗi cấp sắp % đã nộp THẤP lên trước để HR thấy ngay chỗ cần đôn đốc.
public class SurveyGroupNode
{
    public int     Level      { get; set; }   // 0 phòng, 1 chuyền, 2 tổ
    public string? DEPTCD     { get; set; }
    public string? LINECD     { get; set; }
    public string? WORKCD     { get; set; }
    public string  Name       { get; set; } = "";
    public int     TOTAL      { get; set; }
    public int     SUBMITTED  { get; set; }
    public int     ILLITERATE { get; set; }
    public int     PENDING    { get; set; }
    public decimal SUM_SCORE  { get; set; }
    public int     SCORED     { get; set; }
    public int     PASS_COUNT { get; set; }
    public Dictionary<int, decimal[]> RATING { get; set; } = new();
    public List<SurveyGroupNode> Children { get; set; } = new();

    public double   DonePct  => TOTAL == 0 ? 0 : Math.Round(SUBMITTED * 100.0 / TOTAL, 1);
    public decimal? AvgScore => SCORED == 0 ? null : Math.Round(SUM_SCORE / SCORED, 1);
    public double?  PassPct  => SCORED == 0 ? null : Math.Round(PASS_COUNT * 100.0 / SCORED, 1);
    public decimal? AvgRating(int qid) =>
        RATING.TryGetValue(qid, out var v) && v.Length == 2 && v[1] > 0 ? Math.Round(v[0] / v[1], 2) : null;

    public static List<SurveyGroupNode> Build(IEnumerable<SurveyGroupStatModel> rows)
    {
        static string Label(string? code, string? name) =>
            string.IsNullOrWhiteSpace(code) ? "(Chưa có)" : string.IsNullOrWhiteSpace(name) ? code : $"{code} · {name}";

        List<SurveyGroupNode> Group(IEnumerable<SurveyGroupStatModel> src, int level)
        {
            Func<SurveyGroupStatModel, string?> key = level switch
            {
                0 => r => r.DEPTCD,
                1 => r => r.LINECD,
                _ => r => r.WORKCD,
            };
            return src.GroupBy(key).Select(g =>
            {
                var f = g.First();
                var n = new SurveyGroupNode
                {
                    Level      = level,
                    DEPTCD     = f.DEPTCD,
                    LINECD     = level >= 1 ? f.LINECD : null,
                    WORKCD     = level >= 2 ? f.WORKCD : null,
                    Name       = level switch
                    {
                        0 => Label(f.DEPTCD, f.DEPT_NAME),
                        1 => Label(f.LINECD, f.LINE_NAME),
                        _ => Label(f.WORKCD, f.WORK_NAME),
                    },
                    TOTAL      = g.Sum(x => x.TOTAL),
                    SUBMITTED  = g.Sum(x => x.SUBMITTED),
                    ILLITERATE = g.Sum(x => x.ILLITERATE),
                    PENDING    = g.Sum(x => x.PENDING),
                    SUM_SCORE  = g.Sum(x => x.SUM_SCORE),
                    SCORED     = g.Sum(x => x.SCORED),
                    PASS_COUNT = g.Sum(x => x.PASS_COUNT),
                };
                foreach (var kv in g.SelectMany(x => x.RATING))
                {
                    var cur = n.RATING.GetValueOrDefault(kv.Key) ?? new decimal[2];
                    n.RATING[kv.Key] = new[] { cur[0] + kv.Value[0], cur[1] + kv.Value[1] };
                }
                if (level < 2) n.Children = Group(g, level + 1);
                return n;
            })
            .OrderBy(n => n.DonePct).ThenBy(n => n.Name)
            .ToList();
        }
        return Group(rows, 0);
    }
}
