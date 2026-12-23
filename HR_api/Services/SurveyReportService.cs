using HR_api.Data;
using HR_api.Models.Survey;
using Oracle.ManagedDataAccess.Client;

namespace HR_api.Services;

// Query aggregate report cho SurveyAdmin. Excel export nằm ở HR_web (dùng ClosedXML).
public class SurveyReportService
{
    private readonly OracleService _db;
    public SurveyReportService(OracleService db) { _db = db; }

    // ═══════════════════════════════════════════════════════════════
    //  OVERVIEW: recipient counts + per-question aggregation
    // ═══════════════════════════════════════════════════════════════
    public async Task<SurveyReportOverviewModel?> GetOverviewAsync(int surveyId)
    {
        // Survey meta
        const string sqlS = @"
            SELECT ID, TITLE, SURVEY_TYPE, LANG, STATUS, START_DATE, END_DATE, PASS_SCORE
              FROM HRMS.HR_SURVEY WHERE ID = :ID";
        var survey = (await _db.ExecuteQueryAsync(sqlS, r => new
        {
            Id = Convert.ToInt32(r["ID"]),
            Title = r["TITLE"]?.ToString() ?? "",
            Type = r["SURVEY_TYPE"]?.ToString() ?? "POLL",
            Lang = r["LANG"]?.ToString() ?? "VI",
            Status = r["STATUS"]?.ToString() ?? "",
            Start = r["START_DATE"] as DateTime?,
            End   = r["END_DATE"]   as DateTime?,
            Pass  = r["PASS_SCORE"] is DBNull ? null : (decimal?)Convert.ToDecimal(r["PASS_SCORE"]),
        }, new OracleParameter("ID", surveyId))).FirstOrDefault();
        if (survey == null) return null;

        // Recipient count + response counts by status
        // RECIPIENT_MODE='ALL' → đếm từ ECM100 (active employees), không dùng HR_SURVEY_RECIPIENT
        const string sqlCounts = @"
            SELECT
              CASE WHEN S.RECIPIENT_MODE = 'ALL' THEN
                   (SELECT COUNT(*) FROM HRMS.ECM100 EC
                     WHERE (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                       AND NOT EXISTS (
                           SELECT 1 FROM HRMS.HR_SURVEY_EXEMPT EX
                            WHERE EX.EMPCD = EC.EMPCD
                              AND EX.IS_ACTIVE = 1
                              AND EX.EFFECTIVE_DATE <= TRUNC(SYSDATE)))
              ELSE
                   (SELECT COUNT(*) FROM HRMS.HR_SURVEY_RECIPIENT R WHERE R.SURVEY_ID = S.ID)
              END AS TOTAL,
              (SELECT COUNT(*) FROM HRMS.HR_SURVEY_RESPONSE WHERE SURVEY_ID = :ID AND STATUS = 'SUBMITTED')       AS SUBMITTED,
              (SELECT COUNT(*) FROM HRMS.HR_SURVEY_RESPONSE WHERE SURVEY_ID = :ID AND STATUS = 'AUTO_SUBMITTED')  AS AUTO_SUB,
              (SELECT COUNT(*) FROM HRMS.HR_SURVEY_RESPONSE WHERE SURVEY_ID = :ID AND STATUS = 'ILLITERATE_SKIP') AS ILLITERATE,
              (SELECT COUNT(*) FROM HRMS.HR_SURVEY_RESPONSE WHERE SURVEY_ID = :ID AND STATUS = 'IN_PROGRESS')     AS IN_PROG
            FROM HRMS.HR_SURVEY S
            WHERE S.ID = :ID";
        var counts = (await _db.ExecuteQueryAsync(sqlCounts, r => new
        {
            Total       = Convert.ToInt32(r["TOTAL"]),
            Submitted   = Convert.ToInt32(r["SUBMITTED"]),
            AutoSub     = Convert.ToInt32(r["AUTO_SUB"]),
            Illiterate  = Convert.ToInt32(r["ILLITERATE"]),
            InProgress  = Convert.ToInt32(r["IN_PROG"]),
        }, new OracleParameter("ID", surveyId))).First();

        var overview = new SurveyReportOverviewModel
        {
            SURVEY_ID          = survey.Id,
            TITLE              = survey.Title,
            SURVEY_TYPE        = survey.Type,
            LANG               = survey.Lang,
            STATUS             = survey.Status,
            START_DATE         = survey.Start,
            END_DATE           = survey.End,
            TOTAL_RECIPIENTS   = counts.Total,
            SUBMITTED_COUNT    = counts.Submitted,
            AUTO_SUBMIT_COUNT  = counts.AutoSub,
            ILLITERATE_COUNT   = counts.Illiterate,
            IN_PROGRESS_COUNT  = counts.InProgress,
            NOT_STARTED_COUNT  = Math.Max(0,
                counts.Total - counts.Submitted - counts.AutoSub - counts.Illiterate - counts.InProgress),
        };

        // Per-question aggregation
        const string sqlQ = @"
            SELECT ID, QUESTION_TEXT, QUESTION_TYPE, DISPLAY_ORDER, POINTS, IMAGE_FILE, SHOW_IF_QID, SHOW_IF_OPTS
              FROM HRMS.HR_SURVEY_QUESTION
             WHERE SURVEY_ID = :ID
             ORDER BY DISPLAY_ORDER, ID";
        var questions = await _db.ExecuteQueryAsync(sqlQ, r => new SurveyReportQuestionModel
        {
            IMAGE_FILE    = r["IMAGE_FILE"]   == DBNull.Value ? null : r["IMAGE_FILE"].ToString(),
            SHOW_IF_QID   = r["SHOW_IF_QID"]  == DBNull.Value ? null : Convert.ToInt32(r["SHOW_IF_QID"]),
            SHOW_IF_OPTS  = r["SHOW_IF_OPTS"] == DBNull.Value ? null : r["SHOW_IF_OPTS"].ToString(),
            QUESTION_ID   = Convert.ToInt32(r["ID"]),
            QUESTION_TEXT = r["QUESTION_TEXT"]?.ToString() ?? "",
            QUESTION_TYPE = r["QUESTION_TYPE"]?.ToString() ?? "",
            DISPLAY_ORDER = Convert.ToInt32(r["DISPLAY_ORDER"]),
            POINTS        = Convert.ToDecimal(r["POINTS"] is DBNull ? 0 : r["POINTS"]),
        }, new OracleParameter("ID", surveyId));

        foreach (var q in questions)
        {
            if (q.QUESTION_TYPE is "SINGLE" or "MULTI" or "YESNO" or "DROPDOWN")
                q.OPTIONS = await GetOptionAggregateAsync(q.QUESTION_ID);
            else if (q.QUESTION_TYPE == "RATING")
                q.RATING_DIST = await GetRatingDistributionAsync(q.QUESTION_ID);
            else if (q.QUESTION_TYPE == "TEXT")
                q.TEXT_COUNT = await GetTextCountAsync(q.QUESTION_ID);
        }

        // Câu rẽ nhánh: % trong report tính trên số lượt trả lời câu đó (chỉ người được hỏi — câu bị ẩn đã bị
        // xoá câu trả lời lúc nộp), ghi rõ điều kiện để HR đọc đúng
        var byQid = questions.ToDictionary(x => x.QUESTION_ID);
        foreach (var q in questions)
        {
            if (q.SHOW_IF_QID is not int pid || !byQid.TryGetValue(pid, out var parent)) continue;
            var want = HR_api.Helpers.SurveyBranch.ParseIds(q.SHOW_IF_OPTS);
            var names = parent.OPTIONS.Where(o => want.Contains(o.OPTION_ID)).Select(o => "\"" + o.OPTION_TEXT + "\"");
            q.SHOW_IF_LABEL = $"Chỉ hỏi người chọn {string.Join(" / ", names)} ở câu {parent.DISPLAY_ORDER}";
        }

        overview.QUESTIONS = questions;
        return overview;
    }

    // Đáp án chỉ có ảnh lưu OPTION_TEXT = " " (23/12/2026) → report/Excel gọi là "Hình N" theo thứ tự đáp án
    internal static string OptionLabel(object text, object order)
    {
        var t = text == DBNull.Value ? null : text?.ToString()?.Trim();
        return string.IsNullOrEmpty(t) ? "Hình " + (order == DBNull.Value ? "" : Convert.ToString(order)) : t;
    }

    private async Task<List<SurveyReportOptionModel>> GetOptionAggregateAsync(int questionId)
    {
        // Đếm số lần chọn theo option (parse CSV ANSWER_OPTION_IDS)
        // Đơn giản: load answers + options, aggregate ở app.
        const string sqlO = @"
            SELECT ID, OPTION_TEXT, DISPLAY_ORDER, IMAGE_FILE
              FROM HRMS.HR_SURVEY_OPTION
             WHERE QUESTION_ID = :QID
             ORDER BY DISPLAY_ORDER, ID";
        var opts = await _db.ExecuteQueryAsync(sqlO, r => new
        {
            Id    = Convert.ToInt32(r["ID"]),
            Text  = OptionLabel(r["OPTION_TEXT"], r["DISPLAY_ORDER"]),
            Image = r["IMAGE_FILE"] == DBNull.Value ? null : r["IMAGE_FILE"].ToString(),
        }, new OracleParameter("QID", questionId));

        const string sqlA = @"
            SELECT ANSWER_OPTION_IDS
              FROM HRMS.HR_SURVEY_ANSWER
             WHERE QUESTION_ID = :QID AND ANSWER_OPTION_IDS IS NOT NULL";
        var answers = await _db.ExecuteQueryAsync(sqlA,
            r => r["ANSWER_OPTION_IDS"]?.ToString() ?? "",
            new OracleParameter("QID", questionId));

        // Đếm hit per option
        var counts = new Dictionary<int, int>();
        foreach (var csv in answers)
        {
            foreach (var s in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (int.TryParse(s, out var id))
                    counts[id] = counts.GetValueOrDefault(id) + 1;
            }
        }

        return opts.Select(o => new SurveyReportOptionModel
        {
            OPTION_ID   = o.Id,
            OPTION_TEXT = o.Text,
            IMAGE_FILE  = o.Image,
            COUNT       = counts.GetValueOrDefault(o.Id),
        }).ToList();
    }

    private async Task<int[]> GetRatingDistributionAsync(int questionId)
    {
        const string sql = @"
            SELECT ANSWER_NUMBER
              FROM HRMS.HR_SURVEY_ANSWER
             WHERE QUESTION_ID = :QID AND ANSWER_NUMBER IS NOT NULL";
        var values = await _db.ExecuteQueryAsync(sql,
            r => Convert.ToInt32(r["ANSWER_NUMBER"]),
            new OracleParameter("QID", questionId));

        var dist = new int[5];   // index 0 = 1 sao, index 4 = 5 sao
        foreach (var v in values)
            if (v >= 1 && v <= 5) dist[v - 1]++;
        return dist;
    }

    private async Task<int> GetTextCountAsync(int questionId)
    {
        var rows = await _db.ExecuteQueryAsync(
            "SELECT COUNT(*) AS C FROM HRMS.HR_SURVEY_ANSWER WHERE QUESTION_ID = :QID AND ANSWER_TEXT IS NOT NULL",
            r => Convert.ToInt32(r["C"]),
            new OracleParameter("QID", questionId));
        return rows.First();
    }

    // Trả về list câu trả lời TEXT cho HR đọc chi tiết
    public async Task<List<SurveyReportTextAnswerModel>> GetTextAnswersAsync(int questionId, int page, int pageSize)
    {
        int offset = (page - 1) * pageSize;
        const string sql = @"
            SELECT * FROM (
                SELECT A.ID, A.RESPONSE_ID, R.EMPCD, EC.CNAME AS FULL_NAME,
                       DBMS_LOB.SUBSTR(A.ANSWER_TEXT, 4000, 1) AS ANSWER_TEXT, A.INST_DT,
                       ROW_NUMBER() OVER (ORDER BY A.INST_DT DESC) AS RN
                  FROM HRMS.HR_SURVEY_ANSWER A
                  JOIN HRMS.HR_SURVEY_RESPONSE R ON R.ID = A.RESPONSE_ID
                  LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = R.EMPCD
                 WHERE A.QUESTION_ID = :QID AND A.ANSWER_TEXT IS NOT NULL
            ) WHERE RN > :OFFSET AND RN <= :OFFSET + :PSIZE";
        return await _db.ExecuteQueryAsync(sql, r => new SurveyReportTextAnswerModel
        {
            RESPONSE_ID = Convert.ToInt32(r["RESPONSE_ID"]),
            EMPCD       = r["EMPCD"]?.ToString() ?? "",
            FULL_NAME   = r["FULL_NAME"] as string,
            ANSWER_TEXT = r["ANSWER_TEXT"] is DBNull ? null : r["ANSWER_TEXT"].ToString(),
            INST_DT     = r["INST_DT"] as DateTime?,
        },
            new OracleParameter("QID",    questionId),
            new OracleParameter("OFFSET", offset),
            new OracleParameter("PSIZE",  pageSize));
    }

    // ═══════════════════════════════════════════════════════════════
    //  OPTION RESPONDENTS: ai đã chọn đáp án này
    // ═══════════════════════════════════════════════════════════════
    public async Task<List<SurveyOptionRespondentModel>> GetOptionRespondentsAsync(int optionId)
    {
        const string sql = @"
            SELECT R.EMPCD, EC.CNAME AS FULL_NAME, EC.DEPTCD, EC.LINECD, EC.WORKCD, R.SUBMIT_DT,
                   (SELECT MIN(EA1.DEPTNM) FROM HRMS.EAM410 EA1 WHERE EA1.DEPTCD = EC.DEPTCD AND EA1.USEYN = 'Y') AS DEPT_NAME,
                   (SELECT MIN(EA2.TEAMNM) FROM HRMS.EAM410 EA2 WHERE EA2.DEPTCD = EC.DEPTCD AND EA2.LINECD = EC.LINECD AND EA2.USEYN = 'Y') AS LINE_NAME,
                   (SELECT MIN(EA3.WORKNM) FROM HRMS.EAM410 EA3 WHERE EA3.DEPTCD = EC.DEPTCD AND EA3.LINECD = EC.LINECD AND EA3.WORKCD = EC.WORKCD AND EA3.USEYN = 'Y') AS WORK_NAME
              FROM HRMS.HR_SURVEY_ANSWER A
              JOIN HRMS.HR_SURVEY_RESPONSE R ON R.ID = A.RESPONSE_ID
              LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = R.EMPCD
             WHERE INSTR(',' || A.ANSWER_OPTION_IDS || ',', ',' || TO_CHAR(:OPT_ID) || ',') > 0
             ORDER BY EC.DEPTCD, EC.LINECD, EC.EMPCD";
        return await _db.ExecuteQueryAsync(sql, r => new SurveyOptionRespondentModel
        {
            EMPCD     = r["EMPCD"]?.ToString() ?? "",
            FULL_NAME = r["FULL_NAME"] as string,
            DEPTCD    = r["DEPTCD"]   as string,
            LINECD    = r["LINECD"]   as string,
            WORKCD    = r["WORKCD"]   as string,
            DEPT_NAME = r["DEPT_NAME"] as string,
            LINE_NAME = r["LINE_NAME"] as string,
            WORK_NAME = r["WORK_NAME"] as string,
            SUBMIT_DT = r["SUBMIT_DT"] as DateTime?,
        }, new OracleParameter("OPT_ID", optionId));
    }

    // ═══════════════════════════════════════════════════════════════
    //  QUIZ report: score per user + distribution
    // ═══════════════════════════════════════════════════════════════
    public async Task<SurveyReportQuizModel?> GetQuizReportAsync(int surveyId)
    {
        // Verify QUIZ
        var type = (await _db.ExecuteQueryAsync(
            "SELECT SURVEY_TYPE FROM HRMS.HR_SURVEY WHERE ID = :ID",
            r => r["SURVEY_TYPE"]?.ToString() ?? "POLL",
            new OracleParameter("ID", surveyId))).FirstOrDefault();
        if (type != "QUIZ") return null;

        // Load per-user
        const string sqlU = @"
            SELECT R.EMPCD, EC.CNAME AS FULL_NAME, EC.DEPTCD, EC.LINECD, EC.WORKCD,
                   (SELECT MIN(EA1.DEPTNM) FROM HRMS.EAM410 EA1 WHERE EA1.DEPTCD = EC.DEPTCD AND EA1.USEYN = 'Y') AS DEPT_NAME,
                   (SELECT MIN(EA2.TEAMNM) FROM HRMS.EAM410 EA2 WHERE EA2.DEPTCD = EC.DEPTCD AND EA2.LINECD = EC.LINECD AND EA2.USEYN = 'Y') AS LINE_NAME,
                   (SELECT MIN(EA3.WORKNM) FROM HRMS.EAM410 EA3 WHERE EA3.DEPTCD = EC.DEPTCD AND EA3.LINECD = EC.LINECD AND EA3.WORKCD = EC.WORKCD AND EA3.USEYN = 'Y') AS WORK_NAME,
                   R.STATUS, R.SCORE, R.MAX_SCORE, R.IS_PASS, R.SUBMIT_DT
              FROM HRMS.HR_SURVEY_RESPONSE R
              LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = R.EMPCD
             WHERE R.SURVEY_ID = :ID
               AND R.STATUS IN ('SUBMITTED','AUTO_SUBMITTED')
             ORDER BY R.SCORE DESC NULLS LAST, R.EMPCD";
        var users = await _db.ExecuteQueryAsync(sqlU, r => new SurveyReportQuizUserModel
        {
            EMPCD     = r["EMPCD"]?.ToString() ?? "",
            FULL_NAME = r["FULL_NAME"] as string,
            DEPTCD    = r["DEPTCD"] as string,
            LINECD    = r["LINECD"] as string,
            WORKCD    = r["WORKCD"] as string,
            DEPT_NAME = r["DEPT_NAME"] as string,
            LINE_NAME = r["LINE_NAME"] as string,
            WORK_NAME = r["WORK_NAME"] as string,
            STATUS    = r["STATUS"]?.ToString() ?? "",
            SCORE     = r["SCORE"]     is DBNull ? null : (decimal?)Convert.ToDecimal(r["SCORE"]),
            MAX_SCORE = r["MAX_SCORE"] is DBNull ? null : (decimal?)Convert.ToDecimal(r["MAX_SCORE"]),
            IS_PASS   = r["IS_PASS"]   is DBNull ? null : (int?)Convert.ToInt32(r["IS_PASS"]),
            SUBMIT_DT = r["SUBMIT_DT"] as DateTime?,
        }, new OracleParameter("ID", surveyId));

        var scored   = users.Where(u => u.SCORE.HasValue).ToList();
        var passCnt  = users.Count(u => u.IS_PASS == 1);
        var failCnt  = users.Count(u => u.IS_PASS == 0);
        var avgScore = scored.Count > 0 ? scored.Average(u => u.SCORE!.Value) : 0;

        return new SurveyReportQuizModel
        {
            SURVEY_ID  = surveyId,
            USERS      = users,
            AVG_SCORE  = Math.Round(avgScore, 2),
            PASS_COUNT = passCnt,
            FAIL_COUNT = failCnt,
        };
    }

    // ═══════════════════════════════════════════════════════════════
    //  PARTICIPANTS: list + detail answers
    // ═══════════════════════════════════════════════════════════════

    public async Task<SurveyParticipantPageModel> GetParticipantsAsync(
        int surveyId, string? deptcd, string? linecd, string? workcd, string? empcd, string? status,
        int page, int pageSize)
    {
        page     = Math.Max(1, page);
        pageSize = Math.Max(1, pageSize);
        int startRow = (page - 1) * pageSize;
        int endRow   = page * pageSize;

        // Check RECIPIENT_MODE để chọn base table đúng
        var modeRows = await _db.ExecuteQueryAsync(
            "SELECT RECIPIENT_MODE FROM HRMS.HR_SURVEY WHERE ID = :ID",
            r => r["RECIPIENT_MODE"]?.ToString() ?? "ALL",
            new OracleParameter("ID", surveyId));
        bool isAll = (modeRows.FirstOrDefault() ?? "ALL") == "ALL";

        string activeEmpFilter = @"
                   (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
               AND NOT EXISTS (
                       SELECT 1 FROM HRMS.HR_SURVEY_EXEMPT EX
                        WHERE EX.EMPCD = EC.EMPCD
                          AND EX.IS_ACTIVE = 1
                          AND EX.EFFECTIVE_DATE <= TRUNC(SYSDATE))";

        string filterWhere, countSql, innerSql;

        if (isAll)
        {
            // Base = ECM100 active employees (trừ exempt)
            filterWhere = $@"
             WHERE {activeEmpFilter}
               AND (:P_DEPT IS NULL OR EC.DEPTCD = :P_DEPT)
               AND (:P_LINE IS NULL OR EC.LINECD = :P_LINE)
               AND (:P_WORK IS NULL OR EC.WORKCD = :P_WORK)
               AND (:P_EMP  IS NULL OR EC.EMPCD  = :P_EMP)
               AND (:P_STAT IS NULL OR NVL(RESP.STATUS,'NOT_STARTED') = :P_STAT
                    OR (:P_STAT = 'PENDING' AND NVL(RESP.STATUS,'NOT_STARTED') IN ('NOT_STARTED','IN_PROGRESS')))";

            countSql = @"
            SELECT COUNT(*) AS CNT
              FROM HRMS.ECM100 EC
              LEFT JOIN HRMS.HR_SURVEY_RESPONSE RESP
                     ON RESP.SURVEY_ID = :SID AND RESP.EMPCD = EC.EMPCD" + filterWhere;

            innerSql = @"
                    SELECT EC.EMPCD, EC.CNAME AS FULL_NAME,
                           EC.DEPTCD, EC.LINECD, EC.WORKCD,
                           (SELECT MIN(EA1.DEPTNM) FROM HRMS.EAM410 EA1 WHERE EA1.DEPTCD = EC.DEPTCD AND EA1.USEYN = 'Y') AS DEPT_NAME,
                           (SELECT MIN(EA2.TEAMNM) FROM HRMS.EAM410 EA2 WHERE EA2.DEPTCD = EC.DEPTCD AND EA2.LINECD = EC.LINECD AND EA2.USEYN = 'Y') AS LINE_NAME,
                           (SELECT MIN(EA3.WORKNM) FROM HRMS.EAM410 EA3 WHERE EA3.DEPTCD = EC.DEPTCD AND EA3.LINECD = EC.LINECD AND EA3.WORKCD = EC.WORKCD AND EA3.USEYN = 'Y') AS WORK_NAME,
                           NVL(RESP.STATUS,'NOT_STARTED') AS STATUS,
                           RESP.SCORE, RESP.MAX_SCORE, RESP.IS_PASS,
                           RESP.SUBMIT_DT, RESP.INST_DT AS START_DT
                      FROM HRMS.ECM100 EC
                      LEFT JOIN HRMS.HR_SURVEY_RESPONSE RESP
                             ON RESP.SURVEY_ID = :SID AND RESP.EMPCD = EC.EMPCD" + filterWhere;
        }
        else
        {
            // Base = HR_SURVEY_RECIPIENT (scoped survey)
            filterWhere = @"
             WHERE R.SURVEY_ID = :SID
               AND (:P_DEPT IS NULL OR EC.DEPTCD = :P_DEPT)
               AND (:P_LINE IS NULL OR EC.LINECD = :P_LINE)
               AND (:P_WORK IS NULL OR EC.WORKCD = :P_WORK)
               AND (:P_EMP  IS NULL OR R.EMPCD   = :P_EMP)
               AND (:P_STAT IS NULL OR NVL(RESP.STATUS,'NOT_STARTED') = :P_STAT
                    OR (:P_STAT = 'PENDING' AND NVL(RESP.STATUS,'NOT_STARTED') IN ('NOT_STARTED','IN_PROGRESS')))";

            countSql = @"
            SELECT COUNT(*) AS CNT FROM HRMS.HR_SURVEY_RECIPIENT R
              LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = R.EMPCD
              LEFT JOIN HRMS.HR_SURVEY_RESPONSE RESP
                     ON RESP.SURVEY_ID = R.SURVEY_ID AND RESP.EMPCD = R.EMPCD" + filterWhere;

            innerSql = @"
                    SELECT R.EMPCD, EC.CNAME AS FULL_NAME,
                           EC.DEPTCD, EC.LINECD, EC.WORKCD,
                           (SELECT MIN(EA1.DEPTNM) FROM HRMS.EAM410 EA1 WHERE EA1.DEPTCD = EC.DEPTCD AND EA1.USEYN = 'Y') AS DEPT_NAME,
                           (SELECT MIN(EA2.TEAMNM) FROM HRMS.EAM410 EA2 WHERE EA2.DEPTCD = EC.DEPTCD AND EA2.LINECD = EC.LINECD AND EA2.USEYN = 'Y') AS LINE_NAME,
                           (SELECT MIN(EA3.WORKNM) FROM HRMS.EAM410 EA3 WHERE EA3.DEPTCD = EC.DEPTCD AND EA3.LINECD = EC.LINECD AND EA3.WORKCD = EC.WORKCD AND EA3.USEYN = 'Y') AS WORK_NAME,
                           NVL(RESP.STATUS,'NOT_STARTED') AS STATUS,
                           RESP.SCORE, RESP.MAX_SCORE, RESP.IS_PASS,
                           RESP.SUBMIT_DT, RESP.INST_DT AS START_DT
                      FROM HRMS.HR_SURVEY_RECIPIENT R
                      LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = R.EMPCD
                      LEFT JOIN HRMS.HR_SURVEY_RESPONSE RESP
                             ON RESP.SURVEY_ID = R.SURVEY_ID AND RESP.EMPCD = R.EMPCD" + filterWhere;
        }

        var listSql = @"
            SELECT * FROM (
                SELECT A.*, ROWNUM RN FROM (" + innerSql + @"
                     ORDER BY RESP.SUBMIT_DT DESC NULLS LAST, EC.EMPCD
                ) A WHERE ROWNUM <= :END_ROW
            ) WHERE RN > :START_ROW";

        OracleParameter[] Params() => new[]
        {
            new OracleParameter("SID",    surveyId),
            new OracleParameter("P_DEPT", (object?)deptcd ?? DBNull.Value),
            new OracleParameter("P_LINE", (object?)linecd ?? DBNull.Value),
            new OracleParameter("P_WORK", (object?)workcd ?? DBNull.Value),
            new OracleParameter("P_EMP",  (object?)empcd  ?? DBNull.Value),
            new OracleParameter("P_STAT", (object?)status ?? DBNull.Value),
        };

        var countRows = await _db.ExecuteQueryAsync(countSql, r => Convert.ToInt32(r["CNT"]), Params());
        int total = countRows.FirstOrDefault();

        var listParams = Params().Concat(new[]
        {
            new OracleParameter("END_ROW",   endRow),
            new OracleParameter("START_ROW", startRow),
        }).ToArray();

        var items = await _db.ExecuteQueryAsync(listSql, r => new SurveyParticipantModel
        {
            EMPCD     = r["EMPCD"]?.ToString() ?? "",
            FULL_NAME = r["FULL_NAME"] as string,
            DEPTCD    = r["DEPTCD"] as string,
            LINECD    = r["LINECD"] as string,
            WORKCD    = r["WORKCD"] as string,
            DEPT_NAME = r["DEPT_NAME"] as string,
            LINE_NAME = r["LINE_NAME"] as string,
            WORK_NAME = r["WORK_NAME"] as string,
            STATUS    = r["STATUS"]?.ToString() ?? "NOT_STARTED",
            SCORE     = r["SCORE"]     == DBNull.Value ? null : Convert.ToDecimal(r["SCORE"]),
            MAX_SCORE = r["MAX_SCORE"] == DBNull.Value ? null : Convert.ToDecimal(r["MAX_SCORE"]),
            IS_PASS   = r["IS_PASS"]   == DBNull.Value ? null : Convert.ToInt32(r["IS_PASS"]),
            SUBMIT_DT = r["SUBMIT_DT"] as DateTime?,
            START_DT  = r["START_DT"]  as DateTime?,
        }, listParams);

        return new SurveyParticipantPageModel { ITEMS = items, TOTAL = total, PAGE = page, PAGE_SIZE = pageSize };
    }

    public async Task<SurveyParticipantDetailModel?> GetParticipantAnswersAsync(int surveyId, string empcd)
    {
        // Check mode
        var modeRows = await _db.ExecuteQueryAsync(
            "SELECT RECIPIENT_MODE FROM HRMS.HR_SURVEY WHERE ID = :ID",
            r => r["RECIPIENT_MODE"]?.ToString() ?? "ALL",
            new OracleParameter("ID", surveyId));
        bool isAll = (modeRows.FirstOrDefault() ?? "ALL") == "ALL";

        // info — ALL mode dùng ECM100 làm base, SPECIFIC mode dùng HR_SURVEY_RECIPIENT
        string infoSql = isAll
            ? @"SELECT EC.EMPCD, EC.CNAME AS FULL_NAME, EC.DEPTCD, EC.LINECD, EC.WORKCD,
                       (SELECT MIN(EA1.DEPTNM) FROM HRMS.EAM410 EA1 WHERE EA1.DEPTCD = EC.DEPTCD AND EA1.USEYN = 'Y') AS DEPT_NAME,
                       (SELECT MIN(EA2.TEAMNM) FROM HRMS.EAM410 EA2 WHERE EA2.DEPTCD = EC.DEPTCD AND EA2.LINECD = EC.LINECD AND EA2.USEYN = 'Y') AS LINE_NAME,
                       (SELECT MIN(EA3.WORKNM) FROM HRMS.EAM410 EA3 WHERE EA3.DEPTCD = EC.DEPTCD AND EA3.LINECD = EC.LINECD AND EA3.WORKCD = EC.WORKCD AND EA3.USEYN = 'Y') AS WORK_NAME,
                       NVL(RESP.STATUS,'NOT_STARTED') AS STATUS,
                       RESP.SCORE, RESP.MAX_SCORE, RESP.IS_PASS, RESP.SUBMIT_DT, RESP.INST_DT AS START_DT
                  FROM HRMS.ECM100 EC
                  LEFT JOIN HRMS.HR_SURVEY_RESPONSE RESP ON RESP.SURVEY_ID = :SID AND RESP.EMPCD = EC.EMPCD
                 WHERE EC.EMPCD = :EMPCD AND ROWNUM = 1"
            : @"SELECT R.EMPCD, EC.CNAME AS FULL_NAME, EC.DEPTCD, EC.LINECD, EC.WORKCD,
                       (SELECT MIN(EA1.DEPTNM) FROM HRMS.EAM410 EA1 WHERE EA1.DEPTCD = EC.DEPTCD AND EA1.USEYN = 'Y') AS DEPT_NAME,
                       (SELECT MIN(EA2.TEAMNM) FROM HRMS.EAM410 EA2 WHERE EA2.DEPTCD = EC.DEPTCD AND EA2.LINECD = EC.LINECD AND EA2.USEYN = 'Y') AS LINE_NAME,
                       (SELECT MIN(EA3.WORKNM) FROM HRMS.EAM410 EA3 WHERE EA3.DEPTCD = EC.DEPTCD AND EA3.LINECD = EC.LINECD AND EA3.WORKCD = EC.WORKCD AND EA3.USEYN = 'Y') AS WORK_NAME,
                       NVL(RESP.STATUS,'NOT_STARTED') AS STATUS,
                       RESP.SCORE, RESP.MAX_SCORE, RESP.IS_PASS, RESP.SUBMIT_DT, RESP.INST_DT AS START_DT
                  FROM HRMS.HR_SURVEY_RECIPIENT R
                  LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = R.EMPCD
                  LEFT JOIN HRMS.HR_SURVEY_RESPONSE RESP ON RESP.SURVEY_ID = R.SURVEY_ID AND RESP.EMPCD = R.EMPCD
                 WHERE R.SURVEY_ID = :SID AND R.EMPCD = :EMPCD AND ROWNUM = 1";

        var infoList = await _db.ExecuteQueryAsync(infoSql, r => new SurveyParticipantModel
        {
            EMPCD     = r["EMPCD"]?.ToString() ?? "",
            FULL_NAME = r["FULL_NAME"] as string,
            DEPTCD    = r["DEPTCD"] as string,
            LINECD    = r["LINECD"] as string,
            WORKCD    = r["WORKCD"] as string,
            DEPT_NAME = r["DEPT_NAME"] as string,
            LINE_NAME = r["LINE_NAME"] as string,
            WORK_NAME = r["WORK_NAME"] as string,
            STATUS    = r["STATUS"]?.ToString() ?? "NOT_STARTED",
            SCORE     = r["SCORE"]     == DBNull.Value ? null : Convert.ToDecimal(r["SCORE"]),
            MAX_SCORE = r["MAX_SCORE"] == DBNull.Value ? null : Convert.ToDecimal(r["MAX_SCORE"]),
            IS_PASS   = r["IS_PASS"]   == DBNull.Value ? null : Convert.ToInt32(r["IS_PASS"]),
            SUBMIT_DT = r["SUBMIT_DT"] as DateTime?,
            START_DT  = r["START_DT"]  as DateTime?,
        }, new OracleParameter("SID", surveyId), new OracleParameter("EMPCD", empcd));

        if (!infoList.Any()) return null;
        var info = infoList[0];

        // questions + options (IS_CORRECT visible for admin)
        const string qSql = @"
            SELECT Q.ID, Q.QUESTION_TEXT, Q.QUESTION_TYPE, Q.DISPLAY_ORDER, Q.POINTS, Q.IS_REQUIRED
              FROM HRMS.HR_SURVEY_QUESTION Q
             WHERE Q.SURVEY_ID = :SID
             ORDER BY Q.DISPLAY_ORDER";

        var questions = await _db.ExecuteQueryAsync(qSql, r => new SurveyQuestionModel
        {
            ID            = Convert.ToInt32(r["ID"]),
            SURVEY_ID     = surveyId,
            QUESTION_TEXT = r["QUESTION_TEXT"]?.ToString() ?? "",
            QUESTION_TYPE = r["QUESTION_TYPE"]?.ToString() ?? "SINGLE",
            DISPLAY_ORDER = Convert.ToInt32(r["DISPLAY_ORDER"]),
            POINTS        = r["POINTS"] == DBNull.Value ? 0 : Convert.ToDecimal(r["POINTS"]),
            IS_REQUIRED   = r["IS_REQUIRED"] == DBNull.Value ? 1 : Convert.ToInt32(r["IS_REQUIRED"]),
        }, new OracleParameter("SID", surveyId));

        if (questions.Any())
        {
            const string optSql = @"
                SELECT O.ID, O.QUESTION_ID, O.OPTION_TEXT, O.DISPLAY_ORDER, O.IS_CORRECT
                  FROM HRMS.HR_SURVEY_OPTION O
                 WHERE O.QUESTION_ID IN (
                         SELECT ID FROM HRMS.HR_SURVEY_QUESTION WHERE SURVEY_ID = :SID
                       )
                 ORDER BY O.QUESTION_ID, O.DISPLAY_ORDER";

            var options = await _db.ExecuteQueryAsync(optSql, r => new SurveyOptionModel
            {
                ID            = Convert.ToInt32(r["ID"]),
                QUESTION_ID   = Convert.ToInt32(r["QUESTION_ID"]),
                OPTION_TEXT   = OptionLabel(r["OPTION_TEXT"], r["DISPLAY_ORDER"]),
                DISPLAY_ORDER = Convert.ToInt32(r["DISPLAY_ORDER"]),
                IS_CORRECT    = r["IS_CORRECT"] == DBNull.Value ? null : Convert.ToInt32(r["IS_CORRECT"]),
            }, new OracleParameter("SID", surveyId));

            var optByQ = options.GroupBy(o => o.QUESTION_ID).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var q in questions)
                q.OPTIONS = optByQ.GetValueOrDefault(q.ID) ?? new();
        }

        // answers (if any response)
        var answers = new List<SurveyAnswerModel>();
        const string ansSql = @"
            SELECT A.QUESTION_ID, A.ANSWER_OPTION_IDS,
                   DBMS_LOB.SUBSTR(A.ANSWER_TEXT, 4000, 1) AS ANSWER_TEXT,
                   A.ANSWER_NUMBER
              FROM HRMS.HR_SURVEY_ANSWER A
              JOIN HRMS.HR_SURVEY_RESPONSE R ON R.ID = A.RESPONSE_ID
             WHERE R.SURVEY_ID = :SID AND R.EMPCD = :EMPCD";

        if (info.STATUS != "NOT_STARTED")
        {
            answers = await _db.ExecuteQueryAsync(ansSql, r => new SurveyAnswerModel
            {
                QUESTION_ID       = Convert.ToInt32(r["QUESTION_ID"]),
                ANSWER_OPTION_IDS = r["ANSWER_OPTION_IDS"] as string,
                ANSWER_TEXT       = r["ANSWER_TEXT"] as string,
                ANSWER_NUMBER     = r["ANSWER_NUMBER"] == DBNull.Value ? null : Convert.ToDecimal(r["ANSWER_NUMBER"]),
            }, new OracleParameter("SID", surveyId), new OracleParameter("EMPCD", empcd));
        }

        return new SurveyParticipantDetailModel { INFO = info, QUESTIONS = questions, ANSWERS = answers };
    }

    // ═══════════════════════════════════════════════════════════════
    //  ILLITERATE list — global (không theo survey) hoặc theo survey
    // ═══════════════════════════════════════════════════════════════
    public async Task<List<SurveyReportIlliterateModel>> GetIlliterateListAsync(int? surveyId, string? deptcd, string? linecd, string? workcd)
    {
        var sql = @"
            SELECT EX.EMPCD, EC.CNAME AS FULL_NAME, EC.DEPTCD, EC.LINECD, EC.WORKCD,
                   EX.EFFECTIVE_DATE, EX.NOTE, EX.INST_DT
              FROM HRMS.HR_SURVEY_EXEMPT EX
              LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = EX.EMPCD
             WHERE EX.IS_ACTIVE = 1
               AND EX.EXEMPT_TYPE IN ('ILLITERATE','BOTH')
               AND (:P_DEPT IS NULL OR EC.DEPTCD = :P_DEPT)
               AND (:P_LINE IS NULL OR EC.LINECD = :P_LINE)
               AND (:P_WORK IS NULL OR EC.WORKCD = :P_WORK)";
        if (surveyId.HasValue)
        {
            sql += @"
               AND EXISTS (SELECT 1 FROM HRMS.HR_SURVEY_RESPONSE R
                            WHERE R.EMPCD = EX.EMPCD AND R.SURVEY_ID = :SID
                              AND R.STATUS = 'ILLITERATE_SKIP')";
        }
        sql += " ORDER BY EX.INST_DT DESC";

        var pars = new List<OracleParameter>
        {
            new("P_DEPT", (object?)deptcd ?? DBNull.Value),
            new("P_LINE", (object?)linecd ?? DBNull.Value),
            new("P_WORK", (object?)workcd ?? DBNull.Value),
        };
        if (surveyId.HasValue) pars.Add(new OracleParameter("SID", surveyId.Value));

        return await _db.ExecuteQueryAsync(sql, r => new SurveyReportIlliterateModel
        {
            EMPCD          = r["EMPCD"]?.ToString() ?? "",
            FULL_NAME      = r["FULL_NAME"] as string,
            DEPTCD         = r["DEPTCD"] as string,
            LINECD         = r["LINECD"] as string,
            WORKCD         = r["WORKCD"] as string,
            EFFECTIVE_DATE = Convert.ToDateTime(r["EFFECTIVE_DATE"]),
            NOTE           = r["NOTE"] as string,
            INST_DT        = r["INST_DT"] as DateTime?,
        }, pars.ToArray());
    }

    // ═══════════════════════════════════════════════════════════════
    //  THEO PHÒNG / CHUYỀN / TỔ — tỉ lệ đã nộp, điểm quiz, sao TB (HR 23/12/2026)
    //  Phòng/chuyền/tổ lấy theo ECM100 HIỆN TẠI (HR chốt: NV chuyển phòng tính vào phòng mới).
    //  Tập người nhận giống Overview/Participants: ALL = NV đang làm trừ miễn, còn lại = HR_SURVEY_RECIPIENT.
    // ═══════════════════════════════════════════════════════════════
    public async Task<List<SurveyGroupStatModel>> GetGroupStatsAsync(int surveyId)
    {
        var mode = (await _db.ExecuteQueryAsync(
            "SELECT RECIPIENT_MODE FROM HRMS.HR_SURVEY WHERE ID = :ID",
            r => r["RECIPIENT_MODE"]?.ToString() ?? "ALL",
            new OracleParameter("ID", surveyId))).FirstOrDefault();
        if (mode == null) return new();

        string baseSql = mode == "ALL"
            ? @"SELECT EC.EMPCD, EC.DEPTCD, EC.LINECD, EC.WORKCD FROM HRMS.ECM100 EC
                 WHERE (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                   AND NOT EXISTS (SELECT 1 FROM HRMS.HR_SURVEY_EXEMPT EX
                                    WHERE EX.EMPCD = EC.EMPCD AND EX.IS_ACTIVE = 1
                                      AND EX.EFFECTIVE_DATE <= TRUNC(SYSDATE))"
            : @"SELECT RC.EMPCD, EC.DEPTCD, EC.LINECD, EC.WORKCD FROM HRMS.HR_SURVEY_RECIPIENT RC
                  LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = RC.EMPCD
                 WHERE RC.SURVEY_ID = :ID";

        string sql = $@"
            SELECT G.*,
                   (SELECT MIN(EA1.DEPTNM) FROM HRMS.EAM410 EA1 WHERE EA1.DEPTCD = G.DEPTCD AND EA1.USEYN = 'Y') AS DEPT_NAME,
                   (SELECT MIN(EA2.TEAMNM) FROM HRMS.EAM410 EA2 WHERE EA2.DEPTCD = G.DEPTCD AND EA2.LINECD = G.LINECD AND EA2.USEYN = 'Y') AS LINE_NAME,
                   (SELECT MIN(EA3.WORKNM) FROM HRMS.EAM410 EA3 WHERE EA3.DEPTCD = G.DEPTCD AND EA3.LINECD = G.LINECD AND EA3.WORKCD = G.WORKCD AND EA3.USEYN = 'Y') AS WORK_NAME
              FROM (
                SELECT B.DEPTCD, B.LINECD, B.WORKCD,
                       COUNT(*) AS TOTAL,
                       SUM(CASE WHEN R.STATUS IN ('SUBMITTED','AUTO_SUBMITTED') THEN 1 ELSE 0 END) AS SUBMITTED,
                       SUM(CASE WHEN R.STATUS = 'ILLITERATE_SKIP' THEN 1 ELSE 0 END) AS ILLITERATE,
                       SUM(CASE WHEN R.STATUS IS NULL OR R.STATUS = 'IN_PROGRESS' THEN 1 ELSE 0 END) AS PENDING,
                       SUM(CASE WHEN R.STATUS IN ('SUBMITTED','AUTO_SUBMITTED') THEN NVL(R.SCORE,0) ELSE 0 END) AS SUM_SCORE,
                       SUM(CASE WHEN R.STATUS IN ('SUBMITTED','AUTO_SUBMITTED') AND R.SCORE IS NOT NULL THEN 1 ELSE 0 END) AS SCORED,
                       SUM(CASE WHEN R.STATUS IN ('SUBMITTED','AUTO_SUBMITTED') AND R.IS_PASS = 1 THEN 1 ELSE 0 END) AS PASS_COUNT,
                       MAX(R.MAX_SCORE) AS MAX_SCORE
                  FROM ({baseSql}) B
                  LEFT JOIN HRMS.HR_SURVEY_RESPONSE R ON R.SURVEY_ID = :ID AND R.EMPCD = B.EMPCD
                 GROUP BY B.DEPTCD, B.LINECD, B.WORKCD
              ) G
             ORDER BY G.DEPTCD, G.LINECD, G.WORKCD";

        var rows = await _db.ExecuteQueryAsync(sql, r => new SurveyGroupStatModel
        {
            DEPTCD     = r["DEPTCD"]    as string,
            DEPT_NAME  = r["DEPT_NAME"] as string,
            LINECD     = r["LINECD"]    as string,
            LINE_NAME  = r["LINE_NAME"] as string,
            WORKCD     = r["WORKCD"]    as string,
            WORK_NAME  = r["WORK_NAME"] as string,
            TOTAL      = Convert.ToInt32(r["TOTAL"]),
            SUBMITTED  = Convert.ToInt32(r["SUBMITTED"]),
            ILLITERATE = Convert.ToInt32(r["ILLITERATE"]),
            PENDING    = Convert.ToInt32(r["PENDING"]),
            SUM_SCORE  = Convert.ToDecimal(r["SUM_SCORE"]),
            SCORED     = Convert.ToInt32(r["SCORED"]),
            PASS_COUNT = Convert.ToInt32(r["PASS_COUNT"]),
            MAX_SCORE  = r["MAX_SCORE"] == DBNull.Value ? 0 : Convert.ToDecimal(r["MAX_SCORE"]),
        }, new OracleParameter("ID", surveyId));

        // Sao TB từng câu RATING theo tổ — chỉ bài đã nộp của người trong tập người nhận
        string sqlRating = $@"
            SELECT B.DEPTCD, B.LINECD, B.WORKCD, A.QUESTION_ID,
                   SUM(A.ANSWER_NUMBER) AS S, COUNT(*) AS C
              FROM ({baseSql}) B
              JOIN HRMS.HR_SURVEY_RESPONSE R ON R.SURVEY_ID = :ID AND R.EMPCD = B.EMPCD
                                             AND R.STATUS IN ('SUBMITTED','AUTO_SUBMITTED')
              JOIN HRMS.HR_SURVEY_ANSWER A ON A.RESPONSE_ID = R.ID AND A.ANSWER_NUMBER IS NOT NULL
              JOIN HRMS.HR_SURVEY_QUESTION Q ON Q.ID = A.QUESTION_ID AND Q.QUESTION_TYPE = 'RATING'
             GROUP BY B.DEPTCD, B.LINECD, B.WORKCD, A.QUESTION_ID";
        var ratings = await _db.ExecuteQueryAsync(sqlRating, r => new
        {
            Key = $"{r["DEPTCD"]}|{r["LINECD"]}|{r["WORKCD"]}",
            Qid = Convert.ToInt32(r["QUESTION_ID"]),
            S   = Convert.ToDecimal(r["S"]),
            C   = Convert.ToDecimal(r["C"]),
        }, new OracleParameter("ID", surveyId));

        var byKey = rows.ToDictionary(x => $"{x.DEPTCD}|{x.LINECD}|{x.WORKCD}");
        foreach (var x in ratings)
            if (byKey.TryGetValue(x.Key, out var g)) g.RATING[x.Qid] = new[] { x.S, x.C };

        return rows;
    }

    // ═══════════════════════════════════════════════════════════════
    //  ALL ANSWERS for Excel export: returns per-respondent, per-question answers
    // ═══════════════════════════════════════════════════════════════
    public async Task<List<SurveyFullAnswerRecordModel>> GetAllAnswersAsync(int surveyId)
    {
        const string sqlOpt = @"
            SELECT O.ID, O.OPTION_TEXT, O.DISPLAY_ORDER
              FROM HRMS.HR_SURVEY_OPTION O
              JOIN HRMS.HR_SURVEY_QUESTION Q ON Q.ID = O.QUESTION_ID
             WHERE Q.SURVEY_ID = :SID";
        var optRows = await _db.ExecuteQueryAsync(sqlOpt, r => new
        {
            Id   = Convert.ToInt32(r["ID"]),
            Text = OptionLabel(r["OPTION_TEXT"], r["DISPLAY_ORDER"]),
        }, new OracleParameter("SID", surveyId));
        var optDict = optRows.ToDictionary(o => o.Id, o => o.Text);

        const string sql = @"
            SELECT R.EMPCD, EC.CNAME AS FULL_NAME, EC.DEPTCD, EC.LINECD, EC.WORKCD,
                   (SELECT MIN(EA1.DEPTNM) FROM HRMS.EAM410 EA1 WHERE EA1.DEPTCD = EC.DEPTCD AND EA1.USEYN = 'Y') AS DEPT_NAME,
                   (SELECT MIN(EA2.TEAMNM) FROM HRMS.EAM410 EA2 WHERE EA2.DEPTCD = EC.DEPTCD AND EA2.LINECD = EC.LINECD AND EA2.USEYN = 'Y') AS LINE_NAME,
                   (SELECT MIN(EA3.WORKNM) FROM HRMS.EAM410 EA3 WHERE EA3.DEPTCD = EC.DEPTCD AND EA3.LINECD = EC.LINECD AND EA3.WORKCD = EC.WORKCD AND EA3.USEYN = 'Y') AS WORK_NAME,
                   R.SUBMIT_DT, A.QUESTION_ID, A.ANSWER_OPTION_IDS,
                   DBMS_LOB.SUBSTR(A.ANSWER_TEXT, 4000, 1) AS TEXT_VAL, A.ANSWER_NUMBER
              FROM HRMS.HR_SURVEY_RESPONSE R
              JOIN HRMS.HR_SURVEY_ANSWER A ON A.RESPONSE_ID = R.ID
              LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = R.EMPCD
             WHERE R.SURVEY_ID = :SID
               AND R.STATUS IN ('SUBMITTED','AUTO_SUBMITTED')
             ORDER BY R.SUBMIT_DT DESC NULLS LAST, EC.EMPCD, A.QUESTION_ID";

        return await _db.ExecuteQueryAsync(sql, r =>
        {
            int qid = Convert.ToInt32(r["QUESTION_ID"]);
            string? optIdsStr = r["ANSWER_OPTION_IDS"] as string;
            string? textVal   = r["TEXT_VAL"] is DBNull ? null : r["TEXT_VAL"].ToString();
            decimal? numVal   = r["ANSWER_NUMBER"] is DBNull ? null : (decimal?)Convert.ToDecimal(r["ANSWER_NUMBER"]);

            string displayAns = "";
            if (!string.IsNullOrEmpty(optIdsStr))
            {
                var parts = optIdsStr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var texts = parts.Select(p => int.TryParse(p, out var oid) && optDict.TryGetValue(oid, out var txt) ? txt : p);
                displayAns = string.Join(", ", texts);
            }
            else if (!string.IsNullOrEmpty(textVal))
            {
                displayAns = textVal;
            }
            else if (numVal.HasValue)
            {
                displayAns = numVal.Value + " ⭐";
            }

            return new SurveyFullAnswerRecordModel
            {
                EMPCD       = r["EMPCD"]?.ToString() ?? "",
                FULL_NAME   = r["FULL_NAME"] as string,
                DEPTCD      = r["DEPTCD"] as string,
                DEPT_NAME   = r["DEPT_NAME"] as string,
                LINECD      = r["LINECD"] as string,
                LINE_NAME   = r["LINE_NAME"] as string,
                WORKCD      = r["WORKCD"] as string,
                WORK_NAME   = r["WORK_NAME"] as string,
                SUBMIT_DT   = r["SUBMIT_DT"] as DateTime?,
                QUESTION_ID = qid,
                ANSWER_TEXT = displayAns
            };
        }, new OracleParameter("SID", surveyId));
    }

    // Sheet "Cần cập nhật" (yêu cầu 2026-10-22) — NV báo SAI thông tin cá nhân (ANSWER_NUMBER=2),
    // hoặc tự khai do HR quên điền dữ liệu gốc (ANSWER_NUMBER=3). ANSWER_NUMBER=1 (xác nhận Đúng)
    // không cần HR xử lý gì nên không liệt kê.
    public async Task<List<SurveyPersonalDataUpdateModel>> GetPersonalDataUpdatesAsync(int surveyId)
    {
        const string sql = @"
            SELECT R.EMPCD, EC.CNAME AS FULL_NAME, Q.QUESTION_TEXT,
                   PD.FIELD_VALUE AS OLD_VALUE,
                   DBMS_LOB.SUBSTR(A.ANSWER_TEXT, 4000, 1) AS NEW_VALUE,
                   A.ANSWER_NUMBER
              FROM HRMS.HR_SURVEY_RESPONSE R
              JOIN HRMS.HR_SURVEY_ANSWER   A ON A.RESPONSE_ID = R.ID
              JOIN HRMS.HR_SURVEY_QUESTION Q ON Q.ID = A.QUESTION_ID
              LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = R.EMPCD
              LEFT JOIN HRMS.HR_SURVEY_PERSONAL_DATA PD
                     ON PD.SURVEY_ID = R.SURVEY_ID AND PD.EMPCD = R.EMPCD AND PD.QUESTION_ID = Q.ID
             WHERE R.SURVEY_ID = :SID
               AND Q.QUESTION_TYPE = 'CONFIRM_PERSONAL'
               AND A.ANSWER_NUMBER IN (2, 3)
             ORDER BY R.EMPCD, Q.DISPLAY_ORDER";

        return await _db.ExecuteQueryAsync(sql, r => new SurveyPersonalDataUpdateModel
        {
            EMPCD         = r["EMPCD"]?.ToString() ?? "",
            FULL_NAME     = r["FULL_NAME"] as string,
            QUESTION_TEXT = r["QUESTION_TEXT"]?.ToString() ?? "",
            OLD_VALUE     = r["OLD_VALUE"] as string,
            NEW_VALUE     = r["NEW_VALUE"] is DBNull ? null : r["NEW_VALUE"].ToString(),
            KIND          = Convert.ToInt32(r["ANSWER_NUMBER"]) == 2 ? "Báo sai" : "Tự khai do thiếu dữ liệu",
        }, new OracleParameter("SID", surveyId));
    }
}
