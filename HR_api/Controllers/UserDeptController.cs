using Microsoft.AspNetCore.Mvc;
using Oracle.ManagedDataAccess.Client;
using HR_api.Data;
using HR_api.Models.UserDept;

namespace HR_api.Controllers;

[ApiController]
[Route("apiHR/[controller]")]
public class UserDeptController : ControllerBase
{
    private readonly OracleService _oracleService;

    public UserDeptController(OracleService oracleService)
    {
        _oracleService = oracleService;
    }

    // GET /apiHR/UserDept?empcd=&deptcd=&linecd=&workcd=&page=&page_size=
    [HttpGet]
    public async Task<IActionResult> GetList(
        string? empcd     = null,
        string? deptcd    = null,
        string? linecd    = null,
        string? workcd    = null,
        int     page      = 1,
        int     page_size = 50,
        string? issue     = null)
    {
        try
        {
            int offset = (page - 1) * page_size;
            int maxRn  = offset + page_size;

            string fromSql = @"
                FROM HRMS.HR_USERS_DEPT D
                LEFT JOIN HRMS.ECM100 E ON E.EMPCD = D.EMPCD
                LEFT JOIN HRMS.EAM410 B ON B.DEPTCD = D.DEPTCD AND B.LINECD = D.LINECD AND B.WORKCD = D.WORKCD
                LEFT JOIN HRMS.HR_USERS U ON U.EMPCD = D.EMPCD
                LEFT JOIN HRMS.HR_ROLES RR ON RR.ID = U.ROLE_ID";

            string whereSql = @"
                WHERE (:EMPCD_FLAG IS NULL OR UPPER(D.EMPCD) LIKE :EMPCD_VAL)
                  AND (:DEPT_FLAG  IS NULL OR D.DEPTCD = :DEPT_VAL)
                  AND (:LINE_FLAG  IS NULL OR D.LINECD = :LINE_VAL)
                  AND (:WORK_FLAG  IS NULL OR D.WORKCD = :WORK_VAL)"
                // 24/12/2026 lọc dòng cần xem lại: tổ không còn dùng (EAM410 USEYN<>'Y' / không có) hoặc NV đã nghỉ / không có hồ sơ
                + (issue == "invalid" ? " AND NVL(B.USEYN, 'N') <> 'Y'"
                 : issue == "resigned" ? " AND NVL(E.JEAJIKGB, 'N') <> 'Y'"
                 : issue == "any" ? " AND (NVL(B.USEYN, 'N') <> 'Y' OR NVL(E.JEAJIKGB, 'N') <> 'Y')" : "");

            var baseParams = new List<OracleParameter>
            {
                new OracleParameter("EMPCD_FLAG", OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(empcd)  ? null : "Y") ?? DBNull.Value },
                new OracleParameter("EMPCD_VAL",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(empcd)  ? null : "%" + empcd.ToUpper() + "%") ?? DBNull.Value },
                new OracleParameter("DEPT_FLAG",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(deptcd) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("DEPT_VAL",   OracleDbType.Varchar2) { Value = (object?)deptcd ?? DBNull.Value },
                new OracleParameter("LINE_FLAG",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(linecd) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("LINE_VAL",   OracleDbType.Varchar2) { Value = (object?)linecd ?? DBNull.Value },
                new OracleParameter("WORK_FLAG",  OracleDbType.Varchar2) { Value = (object?)(string.IsNullOrEmpty(workcd) ? null : "Y") ?? DBNull.Value },
                new OracleParameter("WORK_VAL",   OracleDbType.Varchar2) { Value = (object?)workcd ?? DBNull.Value }
            };

            string sqlCount = $"SELECT COUNT(*) CNT {fromSql} {whereSql}";
            var countRows = await _oracleService.ExecuteQueryAsync(sqlCount,
                r => Convert.ToInt32(r["CNT"]),
                baseParams.Select(p => (OracleParameter)p.Clone()).ToArray());
            int total = countRows.FirstOrDefault();

            if (total == 0)
                return Ok(new { success = true, total = 0, page, page_size, total_pages = 0, data = new List<object>() });

            string sqlData = $@"
                SELECT * FROM (
                    SELECT T.*, ROW_NUMBER() OVER (ORDER BY T.EMPCD, T.DEPTCD, T.LINECD) RN
                    FROM (
                        SELECT D.EMPCD, D.DEPTCD, D.LINECD, D.WORKCD,
                               E.CNAME       EMP_NAME,
                               B.DEPTNM      DEPT_NAME,
                               B.TEAMNM      LINE_NAME,
                               B.WORKNM      WORK_NAME,
                               RR.ROLE_NAME,
                               B.USEYN, E.JEAJIKGB, CASE WHEN E.EMPCD IS NULL THEN 0 ELSE 1 END HAS_EMP,
                               D.CREATEDATE, D.CREATEBY, D.UPDATEDATE, D.UPDATEBY
                        {fromSql} {whereSql}
                    ) T
                ) WHERE RN > :R_MIN AND RN <= :R_MAX";

            var dataParams = baseParams.Select(p => (OracleParameter)p.Clone()).ToList();
            dataParams.Add(new OracleParameter("R_MIN", offset));
            dataParams.Add(new OracleParameter("R_MAX", maxRn));

            var rows = await _oracleService.ExecuteQueryAsync(sqlData, r => new
            {
                EMPCD       = r["EMPCD"]?.ToString(),
                EMP_NAME    = r["EMP_NAME"]?.ToString(),
                ROLE_NAME   = r["ROLE_NAME"]?.ToString(),
                DEPTCD      = r["DEPTCD"]?.ToString(),
                DEPT_NAME   = r["DEPT_NAME"]?.ToString(),
                LINECD      = r["LINECD"]?.ToString(),
                LINE_NAME   = r["LINE_NAME"]?.ToString(),
                WORKCD      = r["WORKCD"]?.ToString(),
                WORK_NAME   = r["WORK_NAME"]?.ToString(),
                ISSUE       = Issue(r),
                CREATEDATE  = r["CREATEDATE"] == DBNull.Value ? null : ((DateTime)r["CREATEDATE"]).ToString("yyyy-MM-dd"),
                CREATEBY    = r["CREATEBY"]?.ToString(),
                UPDATEDATE  = r["UPDATEDATE"] == DBNull.Value ? null : ((DateTime)r["UPDATEDATE"]).ToString("yyyy-MM-dd"),
                UPDATEBY    = r["UPDATEBY"]?.ToString()
            }, dataParams.ToArray());

            return Ok(new
            {
                success     = true,
                total,
                page,
                page_size,
                total_pages = (int)Math.Ceiling((double)total / page_size),
                data        = rows
            });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // POST /apiHR/UserDept/import
    [HttpPost("import")]
    public async Task<IActionResult> Import([FromBody] UserDeptImportRequest req)
    {
        try
        {
            if (req?.Rows == null || req.Rows.Count == 0)
                return Ok(new { success = false, message = "Không có dữ liệu" });

            int inserted = 0, skipped = 0;
            string createdBy = req.CreatedBy?.Trim() ?? "SYSTEM";

            string mergeSql = @"
                MERGE INTO HRMS.HR_USERS_DEPT T
                USING (SELECT :EMPCD EMPCD, :DEPTCD DEPTCD, :LINECD LINECD, :WORKCD WORKCD FROM DUAL) S
                ON (    T.EMPCD  = S.EMPCD
                    AND T.DEPTCD = S.DEPTCD
                    AND (T.LINECD = S.LINECD OR (T.LINECD IS NULL AND S.LINECD IS NULL))
                    AND (T.WORKCD = S.WORKCD OR (T.WORKCD IS NULL AND S.WORKCD IS NULL)))
                WHEN MATCHED THEN
                    UPDATE SET T.UPDATEDATE = SYSDATE, T.UPDATEBY = :UPDATED_BY
                WHEN NOT MATCHED THEN
                    INSERT (EMPCD, DEPTCD, LINECD, WORKCD, CREATEDATE, CREATEBY)
                    VALUES (S.EMPCD, S.DEPTCD, S.LINECD, S.WORKCD, SYSDATE, :CREATED_BY)";

            foreach (var row in req.Rows)
            {
                if (string.IsNullOrWhiteSpace(row.EMPCD) || string.IsNullOrWhiteSpace(row.DEPTCD))
                { skipped++; continue; }

                int n = await _oracleService.ExecuteNonQueryAsync(mergeSql,
                    new OracleParameter("EMPCD",       OracleDbType.Varchar2) { Value = row.EMPCD.Trim() },
                    new OracleParameter("DEPTCD",      OracleDbType.Varchar2) { Value = row.DEPTCD.Trim() },
                    new OracleParameter("LINECD",      OracleDbType.Varchar2) { Value = (object?)(row.LINECD?.Trim()) ?? DBNull.Value },
                    new OracleParameter("WORKCD",      OracleDbType.Varchar2) { Value = (object?)(row.WORKCD?.Trim()) ?? DBNull.Value },
                    new OracleParameter("UPDATED_BY",  OracleDbType.Varchar2) { Value = createdBy },
                    new OracleParameter("CREATED_BY",  OracleDbType.Varchar2) { Value = createdBy });

                if (n > 0) inserted++; else skipped++;
            }

            return Ok(new { success = true, inserted, skipped,
                            message = $"Đã thêm {inserted} dòng, bỏ qua {skipped} dòng (trùng hoặc thiếu dữ liệu)" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // GET /apiHR/UserDept/filter-scope?empcd=
    // empcd = null/empty → toàn công ty (EAM410)
    // empcd có giá trị     → scope của user đó (HR_USERS_DEPT)
    [HttpGet("filter-scope")]
    public async Task<IActionResult> GetFilterScope(string? empcd)
    {
        string sql;
        OracleParameter[] ps;

        if (string.IsNullOrEmpty(empcd))
        {
            sql = @"
                SELECT DISTINCT DEPTCD, MAX(DEPTNM) DEPT_NAME,
                                LINECD, MAX(TEAMNM) LINE_NAME,
                                WORKCD, MAX(WORKNM) WORK_NAME
                FROM HRMS.EAM410
                WHERE USEYN = 'Y'
                  AND DEPTCD IS NOT NULL AND LINECD IS NOT NULL AND WORKCD IS NOT NULL
                GROUP BY DEPTCD, LINECD, WORKCD
                ORDER BY DEPTCD, LINECD, WORKCD";
            ps = Array.Empty<OracleParameter>();
        }
        else
        {
            sql = @"
                SELECT UD.DEPTCD, B.DEPTNM DEPT_NAME, UD.LINECD, B.TEAMNM LINE_NAME, UD.WORKCD, B.WORKNM WORK_NAME
                FROM HRMS.HR_USERS_DEPT UD
                LEFT JOIN HRMS.EAM410 B
                    ON B.DEPTCD = UD.DEPTCD AND B.LINECD = UD.LINECD AND B.WORKCD = UD.WORKCD
                WHERE UD.EMPCD = :EMPCD
                ORDER BY UD.DEPTCD, UD.LINECD, UD.WORKCD";
            ps = new[] { new OracleParameter("EMPCD", empcd) };
        }

        var data = await _oracleService.ExecuteQueryAsync(sql, r => new
        {
            DEPTCD    = r["DEPTCD"]?.ToString(),
            DEPT_NAME = r["DEPT_NAME"]?.ToString(),
            LINECD    = r["LINECD"]?.ToString(),
            LINE_NAME = r["LINE_NAME"]?.ToString(),
            WORKCD    = r["WORKCD"]?.ToString(),
            WORK_NAME = r["WORK_NAME"]?.ToString()
        }, ps);

        return Ok(new { success = true, data });
    }

    // GET /apiHR/UserDept/dept-options
    [HttpGet("dept-options")]
    public async Task<IActionResult> GetDeptOptions()
    {
        string sql = @"SELECT DISTINCT DEPTCD, MAX(DEPTNM) DEPTNM
                       FROM HRMS.EAM410 WHERE USEYN='Y' AND DEPTCD IS NOT NULL
                       GROUP BY DEPTCD ORDER BY DEPTCD";
        var data = await _oracleService.ExecuteQueryAsync(sql,
            r => new { id = r["DEPTCD"]?.ToString(), text = r["DEPTNM"]?.ToString() });
        return Ok(data);
    }

    // GET /apiHR/UserDept/line-options?deptcds=A01001,A02001
    [HttpGet("line-options")]
    public async Task<IActionResult> GetLineOptions(string? deptcds)
    {
        if (string.IsNullOrEmpty(deptcds)) return Ok(new List<object>());
        var depts = deptcds.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim()).Where(s => !string.IsNullOrEmpty(s)).ToList();
        if (depts.Count == 0) return Ok(new List<object>());

        var p = depts.Select((d, i) => new OracleParameter($"D{i}", OracleDbType.Varchar2) { Value = d }).ToArray();
        string inClause = string.Join(",", p.Select(x => $":{x.ParameterName}"));
        string sql = $@"SELECT DISTINCT LINECD, MAX(TEAMNM) TEAMNM
                        FROM HRMS.EAM410 WHERE USEYN='Y' AND LINECD IS NOT NULL AND DEPTCD IN ({inClause})
                        GROUP BY LINECD ORDER BY LINECD";
        var data = await _oracleService.ExecuteQueryAsync(sql,
            r => new { id = r["LINECD"]?.ToString(), text = r["TEAMNM"]?.ToString() }, p);
        return Ok(data);
    }

    // GET /apiHR/UserDept/work-options?deptcds=...&linecds=...
    [HttpGet("work-options")]
    public async Task<IActionResult> GetWorkOptions(string? deptcds, string? linecds)
    {
        if (string.IsNullOrEmpty(deptcds) || string.IsNullOrEmpty(linecds)) return Ok(new List<object>());
        var depts = deptcds.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim()).Where(s => !string.IsNullOrEmpty(s)).ToList();
        var lines = linecds.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim()).Where(s => !string.IsNullOrEmpty(s)).ToList();
        if (depts.Count == 0 || lines.Count == 0) return Ok(new List<object>());

        var dp = depts.Select((d, i) => new OracleParameter($"D{i}", OracleDbType.Varchar2) { Value = d }).ToList();
        var lp = lines.Select((l, i) => new OracleParameter($"L{i}", OracleDbType.Varchar2) { Value = l }).ToList();
        string dIn = string.Join(",", dp.Select(x => $":{x.ParameterName}"));
        string lIn = string.Join(",", lp.Select(x => $":{x.ParameterName}"));
        string sql = $@"SELECT DISTINCT WORKCD, MAX(WORKNM) WORKNM
                        FROM HRMS.EAM410 WHERE USEYN='Y' AND WORKCD IS NOT NULL
                          AND DEPTCD IN ({dIn}) AND LINECD IN ({lIn})
                        GROUP BY WORKCD ORDER BY WORKCD";
        var data = await _oracleService.ExecuteQueryAsync(sql,
            r => new { id = r["WORKCD"]?.ToString(), text = r["WORKNM"]?.ToString() },
            dp.Concat(lp).ToArray());
        return Ok(data);
    }

    // POST /apiHR/UserDept/manual
    [HttpPost("manual")]
    public async Task<IActionResult> ManualCreate([FromBody] UserDeptManualRequest req)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(req?.EmpCd))
                return Ok(new { success = false, message = "Thiếu mã nhân viên" });
            if (!req.DeptCds.Any())
                return Ok(new { success = false, message = "Chưa chọn bộ phận" });
            if (!req.LineCds.Any())
                return Ok(new { success = false, message = "Chưa chọn line" });
            if (!req.WorkCds.Any())
                return Ok(new { success = false, message = "Chưa chọn nhóm việc" });

            var dp = req.DeptCds.Select((d, i) => new OracleParameter($"D{i}", OracleDbType.Varchar2) { Value = d }).ToList();
            var lp = req.LineCds.Select((l, i) => new OracleParameter($"L{i}", OracleDbType.Varchar2) { Value = l }).ToList();
            var wp = req.WorkCds.Select((w, i) => new OracleParameter($"W{i}", OracleDbType.Varchar2) { Value = w }).ToList();
            string dIn = string.Join(",", dp.Select(x => $":{x.ParameterName}"));
            string lIn = string.Join(",", lp.Select(x => $":{x.ParameterName}"));
            string wIn = string.Join(",", wp.Select(x => $":{x.ParameterName}"));

            string querySql = $@"SELECT DEPTCD, LINECD, WORKCD FROM HRMS.EAM410
                                  WHERE USEYN='Y' AND DEPTCD IN ({dIn}) AND LINECD IN ({lIn}) AND WORKCD IN ({wIn})";
            var matched = await _oracleService.ExecuteQueryAsync(querySql, r => new
            {
                DEPTCD = r["DEPTCD"]?.ToString(),
                LINECD = r["LINECD"]?.ToString(),
                WORKCD = r["WORKCD"]?.ToString()
            }, dp.Concat(lp).Concat(wp).ToArray());

            if (!matched.Any())
                return Ok(new { success = false, message = "Không tìm thấy tổ hợp hợp lệ trong EAM410" });

            string createdBy = req.CreatedBy?.Trim() ?? "SYSTEM";
            string mergeSql = @"
                MERGE INTO HRMS.HR_USERS_DEPT T
                USING (SELECT :EMPCD EMPCD, :DEPTCD DEPTCD, :LINECD LINECD, :WORKCD WORKCD FROM DUAL) S
                ON (    T.EMPCD  = S.EMPCD
                    AND T.DEPTCD = S.DEPTCD
                    AND (T.LINECD = S.LINECD OR (T.LINECD IS NULL AND S.LINECD IS NULL))
                    AND (T.WORKCD = S.WORKCD OR (T.WORKCD IS NULL AND S.WORKCD IS NULL)))
                WHEN NOT MATCHED THEN
                    INSERT (EMPCD, DEPTCD, LINECD, WORKCD, CREATEDATE, CREATEBY)
                    VALUES (S.EMPCD, S.DEPTCD, S.LINECD, S.WORKCD, SYSDATE, :CREATED_BY)";

            int inserted = 0, skipped = 0;
            foreach (var row in matched)
            {
                int n = await _oracleService.ExecuteNonQueryAsync(mergeSql,
                    new OracleParameter("EMPCD",      OracleDbType.Varchar2) { Value = req.EmpCd.Trim() },
                    new OracleParameter("DEPTCD",     OracleDbType.Varchar2) { Value = row.DEPTCD },
                    new OracleParameter("LINECD",     OracleDbType.Varchar2) { Value = (object?)row.LINECD ?? DBNull.Value },
                    new OracleParameter("WORKCD",     OracleDbType.Varchar2) { Value = (object?)row.WORKCD ?? DBNull.Value },
                    new OracleParameter("CREATED_BY", OracleDbType.Varchar2) { Value = createdBy });
                if (n > 0) inserted++; else skipped++;
            }

            return Ok(new { success = true, inserted, skipped, total_matched = matched.Count,
                            message = $"Đã thêm {inserted} dòng, bỏ qua {skipped} dòng (trùng)" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    private static string? Issue(System.Data.Common.DbDataReader r) =>
        Convert.ToInt32(r["HAS_EMP"]) == 0 ? "Không có hồ sơ NV"
        : (r["JEAJIKGB"] == DBNull.Value || r["JEAJIKGB"].ToString() != "Y") ? "NV đã nghỉ"
        : (r["USEYN"] == DBNull.Value || r["USEYN"].ToString() != "Y") ? "Tổ không còn dùng" : null;

    // Xoá đúng 1 dòng (LINECD / WORKCD trống so khớp trống) — dùng chung cho xoá 1 dòng / nhiều dòng / sửa NV
    private const string DeleteOneSql = @"DELETE FROM HRMS.HR_USERS_DEPT
        WHERE EMPCD = :EMPCD AND DEPTCD = :DEPTCD
          AND NVL(LINECD, '~') = NVL(:LINECD, '~') AND NVL(WORKCD, '~') = NVL(:WORKCD, '~')";
    private static OracleParameter[] TupleParams(string empcd, string deptcd, string? linecd, string? workcd) => new[]
    {
        new OracleParameter("EMPCD", empcd.Trim()), new OracleParameter("DEPTCD", deptcd.Trim()),
        new OracleParameter("LINECD", OracleDbType.Varchar2) { Value = string.IsNullOrWhiteSpace(linecd) ? DBNull.Value : linecd.Trim() },
        new OracleParameter("WORKCD", OracleDbType.Varchar2) { Value = string.IsNullOrWhiteSpace(workcd) ? DBNull.Value : workcd.Trim() }
    };

    // GET /apiHR/UserDept/user?empcd= — toàn bộ phạm vi của 1 NV (màn hình Sửa)
    [HttpGet("user")]
    public async Task<IActionResult> GetUser(string empcd)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(empcd)) return Ok(new { success = false, message = "Thiếu mã NV" });
            var emp = (await _oracleService.ExecuteQueryAsync(@"
                SELECT E.EMPCD, E.CNAME, E.JEAJIKGB, RR.ROLE_NAME FROM HRMS.ECM100 E
                  LEFT JOIN HRMS.HR_USERS U ON U.EMPCD = E.EMPCD LEFT JOIN HRMS.HR_ROLES RR ON RR.ID = U.ROLE_ID
                 WHERE E.EMPCD = :E",
                r => new { EMPCD = r["EMPCD"].ToString(), EMP_NAME = r["CNAME"]?.ToString(), ACTIVE = r["JEAJIKGB"]?.ToString() == "Y", ROLE_NAME = r["ROLE_NAME"]?.ToString() },
                new OracleParameter("E", empcd.Trim()))).FirstOrDefault();
            var rows = await _oracleService.ExecuteQueryAsync(@"
                SELECT D.DEPTCD, D.LINECD, D.WORKCD, B.DEPTNM, B.TEAMNM, B.WORKNM, B.USEYN, E.JEAJIKGB,
                       CASE WHEN E.EMPCD IS NULL THEN 0 ELSE 1 END HAS_EMP
                  FROM HRMS.HR_USERS_DEPT D
                  LEFT JOIN HRMS.ECM100 E ON E.EMPCD = D.EMPCD
                  LEFT JOIN HRMS.EAM410 B ON B.DEPTCD = D.DEPTCD AND B.LINECD = D.LINECD AND B.WORKCD = D.WORKCD
                 WHERE D.EMPCD = :E ORDER BY D.DEPTCD, D.LINECD, D.WORKCD",
                r => new
                {
                    DEPTCD = r["DEPTCD"]?.ToString(), LINECD = r["LINECD"] == DBNull.Value ? null : r["LINECD"].ToString(),
                    WORKCD = r["WORKCD"] == DBNull.Value ? null : r["WORKCD"].ToString(),
                    DEPT_NAME = r["DEPTNM"]?.ToString(), LINE_NAME = r["TEAMNM"]?.ToString(), WORK_NAME = r["WORKNM"]?.ToString(), ISSUE = Issue(r)
                }, new OracleParameter("E", empcd.Trim()));
            return Ok(new { success = true, emp, data = rows });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    public class TupleRow { public string? EMPCD { get; set; } public string? DEPTCD { get; set; } public string? LINECD { get; set; } public string? WORKCD { get; set; } }
    public class SaveUserRequest
    {
        public string? EmpCd { get; set; } public string? Actor { get; set; } public bool ReplaceAll { get; set; }
        public List<TupleRow> Remove { get; set; } = new();
        public List<string> DeptCds { get; set; } = new(); public List<string> LineCds { get; set; } = new(); public List<string> WorkCds { get; set; } = new();
    }

    // POST /apiHR/UserDept/save-user — Sửa phạm vi 1 NV trong 1 transaction (24/12/2026):
    // bỏ các dòng Remove (hoặc xoá hết nếu ReplaceAll = tạo lại từ đầu) rồi thêm tổ hợp bộ phận × line × nhóm việc còn dùng trong EAM410.
    [HttpPost("save-user")]
    public async Task<IActionResult> SaveUser([FromBody] SaveUserRequest req)
    {
        try
        {
            var empcd = req?.EmpCd?.Trim();
            if (string.IsNullOrEmpty(empcd)) return Ok(new { success = false, message = "Thiếu mã NV" });
            string actor = req!.Actor?.Trim() ?? "SYSTEM";
            bool wantAdd = req.DeptCds.Any() || req.LineCds.Any() || req.WorkCds.Any();
            if (wantAdd && (!req.DeptCds.Any() || !req.LineCds.Any() || !req.WorkCds.Any()))
                return Ok(new { success = false, message = "Thêm phạm vi cần chọn đủ bộ phận, line và nhóm việc" });

            var add = new List<(string D, string? L, string? W)>();
            if (wantAdd)
            {
                var dp = req.DeptCds.Select((d, i) => new OracleParameter($"D{i}", d)).ToList();
                var lp = req.LineCds.Select((l, i) => new OracleParameter($"L{i}", l)).ToList();
                var wp = req.WorkCds.Select((w, i) => new OracleParameter($"W{i}", w)).ToList();
                add = await _oracleService.ExecuteQueryAsync($@"SELECT DEPTCD, LINECD, WORKCD FROM HRMS.EAM410
                     WHERE USEYN = 'Y' AND DEPTCD IN ({string.Join(",", dp.Select(x => ":" + x.ParameterName))})
                       AND LINECD IN ({string.Join(",", lp.Select(x => ":" + x.ParameterName))})
                       AND WORKCD IN ({string.Join(",", wp.Select(x => ":" + x.ParameterName))})",
                    r => (r["DEPTCD"].ToString()!, r["LINECD"] == DBNull.Value ? null : r["LINECD"].ToString(), r["WORKCD"] == DBNull.Value ? null : r["WORKCD"].ToString()),
                    dp.Concat(lp).Concat(wp).ToArray());
                if (add.Count == 0) return Ok(new { success = false, message = "Không có tổ hợp bộ phận / line / nhóm việc nào còn dùng" });
            }
            if (!req.ReplaceAll && req.Remove.Count == 0 && add.Count == 0) return Ok(new { success = false, message = "Không có thay đổi" });

            await using var tx = await _oracleService.BeginTransactionAsync();
            int removed = 0, inserted = 0;
            if (req.ReplaceAll)
                removed = await _oracleService.ExecuteNonQueryAsync(tx, "DELETE FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :EMPCD", new OracleParameter("EMPCD", empcd));
            else
                foreach (var t in req.Remove.Where(t => !string.IsNullOrWhiteSpace(t.DEPTCD)))
                    removed += await _oracleService.ExecuteNonQueryAsync(tx, DeleteOneSql, TupleParams(empcd, t.DEPTCD!, t.LINECD, t.WORKCD));
            foreach (var (d, l, w) in add)
                inserted += await _oracleService.ExecuteNonQueryAsync(tx, @"
                    MERGE INTO HRMS.HR_USERS_DEPT T
                    USING (SELECT :EMPCD EMPCD, :DEPTCD DEPTCD, :LINECD LINECD, :WORKCD WORKCD FROM DUAL) S
                    ON (T.EMPCD = S.EMPCD AND T.DEPTCD = S.DEPTCD AND NVL(T.LINECD, '~') = NVL(S.LINECD, '~') AND NVL(T.WORKCD, '~') = NVL(S.WORKCD, '~'))
                    WHEN NOT MATCHED THEN INSERT (EMPCD, DEPTCD, LINECD, WORKCD, CREATEDATE, CREATEBY)
                        VALUES (S.EMPCD, S.DEPTCD, S.LINECD, S.WORKCD, SYSDATE, :CREATED_BY)",
                    TupleParams(empcd, d, l, w).Append(new OracleParameter("CREATED_BY", actor)).ToArray());
            await tx.CommitAsync();
            return Ok(new { success = true, removed, inserted, message = $"Đã lưu: bỏ {removed} dòng, thêm {inserted} dòng" });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    public class DeleteManyRequest { public List<TupleRow> Rows { get; set; } = new(); }

    // POST /apiHR/UserDept/delete-many — xoá nhiều dòng đã chọn (mỗi dòng so khớp đủ mã NV + bộ phận + line + nhóm việc)
    [HttpPost("delete-many")]
    public async Task<IActionResult> DeleteMany([FromBody] DeleteManyRequest req)
    {
        try
        {
            var rows = (req?.Rows ?? new()).Where(t => !string.IsNullOrWhiteSpace(t.EMPCD) && !string.IsNullOrWhiteSpace(t.DEPTCD)).ToList();
            if (rows.Count == 0) return Ok(new { success = false, message = "Chưa chọn dòng nào" });
            if (rows.Count > 2000) return Ok(new { success = false, message = "Tối đa 2.000 dòng mỗi lần" });
            await using var tx = await _oracleService.BeginTransactionAsync();
            int n = 0;
            foreach (var t in rows) n += await _oracleService.ExecuteNonQueryAsync(tx, DeleteOneSql, TupleParams(t.EMPCD!, t.DEPTCD!, t.LINECD, t.WORKCD));
            await tx.CommitAsync();
            return Ok(new { success = true, deleted = n, message = $"Đã xoá {n} dòng" });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // DELETE /apiHR/UserDept?empcd=&deptcd=&linecd=&workcd=  (all=true: xoá hết phạm vi của NV)
    // 24/12/2026: trước đây thiếu line / nhóm việc là rơi xuống nhánh "xoá hết của NV" — bấm xoá 1 dòng mất sạch phạm vi.
    [HttpDelete]
    public async Task<IActionResult> Delete(
        string  empcd,
        string? deptcd = null,
        string? linecd = null,
        string? workcd = null,
        bool    all    = false)
    {
        try
        {
            if (string.IsNullOrEmpty(empcd))
                return Ok(new { success = false, message = "Thiếu EMPCD" });
            int deleted;
            if (all)
                deleted = await _oracleService.ExecuteNonQueryAsync("DELETE FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :EMPCD", new OracleParameter("EMPCD", empcd.Trim()));
            else if (!string.IsNullOrEmpty(deptcd))
                deleted = await _oracleService.ExecuteNonQueryAsync(DeleteOneSql, TupleParams(empcd, deptcd, linecd, workcd));
            else
                return Ok(new { success = false, message = "Thiếu bộ phận của dòng cần xoá" });
            return Ok(new { success = true, deleted });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }
}
