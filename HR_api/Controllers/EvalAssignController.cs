using Microsoft.AspNetCore.Mvc;
using Oracle.ManagedDataAccess.Client;
using HR_api.Data;
using HR_api.Models.EvalAssign;

namespace HR_api.Controllers;

// Phân công người đánh giá hợp đồng theo tổ (yêu cầu 2026-11-26) — bảng HR_EVAL_ASSIGN
// (Scripts/create_eval_assign.sql). Tách riêng khỏi HR_USERS_DEPT: đổi phân công đánh giá KHÔNG ảnh hưởng
// phạm vi duyệt phép/OT/ra cổng. Mỗi ô (tổ + cấp) đúng 1 người; chuỗi TEAMLEAD -> SUP -> DEPUTY -> MANAGER
// -> EXPAT (EXPAT chỉ tổ thuộc phòng văn phòng — HR đặt ở Quy tắc tái ký, mặc định A01001), ô trống = bỏ qua cấp đó. Phân quyền (chỉ HR/Admin) nằm ở HR_web.
[ApiController]
[Route("apiHR/[controller]")]
public class EvalAssignController : ControllerBase
{
    public static readonly string[] Levels = { "TEAMLEAD", "SUP", "DEPUTY", "MANAGER", "EXPAT" };
    // Role được gán làm người chấm (yêu cầu 2026-11-26). 25/12/2026: thêm Worker — vài tổ trưởng là công nhân,
    // HR gán thì chỉ được thêm trang chấm điểm (menu "Cá nhân"), không có quyền quản lý nào khác.
    public static readonly string[] ManagerRoles = { "Supervisor", "DeputyManager", "Manager", "Expat", "Worker" };
    private const string ManagerRolesSql = "'Supervisor','DeputyManager','Manager','Expat','Worker'";

    private readonly OracleService _db;
    private readonly HR_api.Services.EmpEvalRuleService _rules;
    private readonly HR_api.Services.EmpEvalCaseService _cases;   // báo người vừa được phân công (EVAL_ASSIGNED)

    public EvalAssignController(OracleService db, HR_api.Services.EmpEvalRuleService rules, HR_api.Services.EmpEvalCaseService cases)
    { _db = db; _rules = rules; _cases = cases; }

    // Phòng có cấp Expat = phòng văn phòng trong quy tắc tái ký hiện hành (HR đặt, mặc định A01001).
    // Chỉ nhận mã chữ / số -> ghép thẳng vào SQL an toàn.
    private async Task<List<string>> ExpatDeptsAsync() =>
        HR_api.Services.EmpEvalRuleService.SplitCodes((await _rules.GetCurrentAsync("RENEW")).STAFF_DEPTS)
            .Where(d => System.Text.RegularExpressions.Regex.IsMatch(d, "^[A-Z0-9]{1,10}$")).ToList();
    private static string InSql(List<string> depts) => depts.Count == 0 ? "('-')" : "(" + string.Join(",", depts.Select(d => $"'{d}'")) + ")";

    // Danh sách tổ: tổ đang dùng trong EAM410 + tổ đang có nhân viên (có tổ đã ngưng ở EAM410 mà vẫn còn người)
    // + tổ đã có phân công (kể cả tổ đã ngưng, để HR còn thấy mà xoá)
    private const string BaseCte = @"
        WITH K AS (
            SELECT DEPTCD, LINECD, WORKCD FROM HRMS.EAM410
             WHERE USEYN = 'Y' AND DEPTCD IS NOT NULL AND LINECD IS NOT NULL AND WORKCD IS NOT NULL
            UNION
            SELECT DEPTCD, LINECD, WORKCD FROM HRMS.ECM100
             WHERE JEAJIKGB = 'Y' AND DEPTCD IS NOT NULL AND LINECD IS NOT NULL AND WORKCD IS NOT NULL
            UNION
            SELECT DEPTCD, LINECD, WORKCD FROM HRMS.HR_EVAL_ASSIGN
        ),
        NM AS (
            SELECT DEPTCD, LINECD, WORKCD, MAX(DEPTNM) DEPT_NAME, MAX(TEAMNM) LINE_NAME, MAX(WORKNM) WORK_NAME
              FROM HRMS.EAM410 GROUP BY DEPTCD, LINECD, WORKCD
        ),
        EC AS (
            SELECT DEPTCD, LINECD, WORKCD, COUNT(*) EMP_CNT
              FROM HRMS.ECM100 WHERE JEAJIKGB = 'Y' GROUP BY DEPTCD, LINECD, WORKCD
        ),
        A AS (
            SELECT DEPTCD, LINECD, WORKCD,
                   MAX(CASE WHEN LEVEL_CD = 'TEAMLEAD' THEN EMPCD END) TL,
                   MAX(CASE WHEN LEVEL_CD = 'SUP'      THEN EMPCD END) SUP,
                   MAX(CASE WHEN LEVEL_CD = 'DEPUTY'   THEN EMPCD END) DEP,
                   MAX(CASE WHEN LEVEL_CD = 'MANAGER'  THEN EMPCD END) MGR,
                   MAX(CASE WHEN LEVEL_CD = 'EXPAT'    THEN EMPCD END) EXP
              FROM HRMS.HR_EVAL_ASSIGN GROUP BY DEPTCD, LINECD, WORKCD
        ),
        R AS (
            SELECT K.DEPTCD, K.LINECD, K.WORKCD, NM.DEPT_NAME, NM.LINE_NAME, NM.WORK_NAME,
                   NVL(EC.EMP_CNT, 0) EMP_CNT, A.TL, A.SUP, A.DEP, A.MGR, A.EXP
              FROM K
              LEFT JOIN NM ON NM.DEPTCD = K.DEPTCD AND NM.LINECD = K.LINECD AND NM.WORKCD = K.WORKCD
              LEFT JOIN EC ON EC.DEPTCD = K.DEPTCD AND EC.LINECD = K.LINECD AND EC.WORKCD = K.WORKCD
              LEFT JOIN A  ON A.DEPTCD  = K.DEPTCD AND A.LINECD  = K.LINECD AND A.WORKCD  = K.WORKCD
        )";

    // Lọc chung (không gồm lọc "thiếu cấp") — dùng cho cả danh sách lẫn ô tổng hợp đầu trang
    private const string BaseWhere = @"
        WHERE (:DEPT_F IS NULL OR R.DEPTCD = :DEPT_V)
          AND (:LINE_F IS NULL OR R.LINECD = :LINE_V)
          AND (:WORK_F IS NULL OR R.WORKCD = :WORK_V)
          AND (:HAS_EMP IS NULL OR R.EMP_CNT > 0)
          AND (:EMP_F IS NULL OR UPPER(R.TL) LIKE :EMP_V1 OR UPPER(R.SUP) LIKE :EMP_V2
               OR UPPER(R.DEP) LIKE :EMP_V3 OR UPPER(R.MGR) LIKE :EMP_V4 OR UPPER(R.EXP) LIKE :EMP_V5)";

    private static List<OracleParameter> BaseParams(string? deptcd, string? linecd, string? workcd, string? empcd, bool onlyWithEmp)
    {
        object V(string? s) => string.IsNullOrWhiteSpace(s) ? DBNull.Value : s.Trim();
        object F(string? s) => string.IsNullOrWhiteSpace(s) ? DBNull.Value : "Y";
        object like = string.IsNullOrWhiteSpace(empcd) ? DBNull.Value : "%" + empcd.Trim().ToUpper() + "%";
        var ps = new List<OracleParameter>
        {
            new("DEPT_F", OracleDbType.Varchar2) { Value = F(deptcd) },
            new("DEPT_V", OracleDbType.Varchar2) { Value = V(deptcd) },
            new("LINE_F", OracleDbType.Varchar2) { Value = F(linecd) },
            new("LINE_V", OracleDbType.Varchar2) { Value = V(linecd) },
            new("WORK_F", OracleDbType.Varchar2) { Value = F(workcd) },
            new("WORK_V", OracleDbType.Varchar2) { Value = V(workcd) },
            new("HAS_EMP", OracleDbType.Varchar2) { Value = onlyWithEmp ? "Y" : DBNull.Value },
            new("EMP_F", OracleDbType.Varchar2) { Value = F(empcd) },
        };
        for (int i = 1; i <= 5; i++) ps.Add(new($"EMP_V{i}", OracleDbType.Varchar2) { Value = like });
        return ps;
    }

    // Điều kiện "thiếu cấp": ANY = thiếu ít nhất 1 cấp, RESIGNED = có người đã nghỉ việc. Expat gán được cho mọi phòng (24/12/2026)
    // nhưng chỉ phòng văn phòng mới bị coi là THIẾU khi chưa có Expat — tổ xưởng không có Expat là bình thường
    private static string MissingClause(string? missing, string expatIn) => (missing ?? "").ToUpper() switch
    {
        "TEAMLEAD" => " AND R.TL IS NULL",
        "SUP"      => " AND R.SUP IS NULL",
        "DEPUTY"   => " AND R.DEP IS NULL",
        "MANAGER"  => " AND R.MGR IS NULL",
        "EXPAT"    => $" AND R.DEPTCD IN {expatIn} AND R.EXP IS NULL",
        "ANY"      => $" AND (R.TL IS NULL OR R.SUP IS NULL OR R.DEP IS NULL OR R.MGR IS NULL OR (R.DEPTCD IN {expatIn} AND R.EXP IS NULL))",
        // Có người không còn hợp lệ: đã nghỉ việc, hoặc không còn tài khoản với role quản lý
        "RESIGNED" => $@" AND EXISTS (SELECT 1 FROM HRMS.HR_EVAL_ASSIGN X LEFT JOIN HRMS.ECM100 XE ON XE.EMPCD = X.EMPCD
                                    WHERE X.DEPTCD = R.DEPTCD AND X.LINECD = R.LINECD AND X.WORKCD = R.WORKCD
                                      AND (NVL(XE.JEAJIKGB, 'N') <> 'Y'
                                           OR NOT EXISTS (SELECT 1 FROM HRMS.HR_USERS XU JOIN HRMS.HR_ROLES XR ON XR.ID = XU.ROLE_ID
                                                           WHERE XU.EMPCD = X.EMPCD AND XU.IS_ACTIVE = 1
                                                             AND XR.ROLE_NAME IN ({ManagerRolesSql}))))",
        _ => ""
    };

    // GET /apiHR/EvalAssign?deptcd=&linecd=&workcd=&empcd=&missing=&only_with_emp=Y&page=&page_size=
    [HttpGet]
    public async Task<IActionResult> GetList(
        string? deptcd = null, string? linecd = null, string? workcd = null, string? empcd = null,
        string? missing = null, string? only_with_emp = "Y", int page = 1, int page_size = 50)
    {
        try
        {
            if (page < 1) page = 1;
            page_size = Math.Clamp(page_size, 1, 5000);
            bool onlyWithEmp = !string.Equals(only_with_emp, "N", StringComparison.OrdinalIgnoreCase);

            var expat = await ExpatDeptsAsync();
            string expatIn = InSql(expat);
            string where = BaseWhere + MissingClause(missing, expatIn);

            var total = (await _db.ExecuteQueryAsync($"{BaseCte} SELECT COUNT(*) CNT FROM R {where}",
                r => Convert.ToInt32(r["CNT"]),
                BaseParams(deptcd, linecd, workcd, empcd, onlyWithEmp).ToArray())).FirstOrDefault();

            // Tổng hợp đầu trang: theo bộ lọc dept/line/work/người, KHÔNG theo lọc "thiếu cấp"
            var summary = (await _db.ExecuteQueryAsync($@"{BaseCte}
                SELECT COUNT(*) TOTAL,
                       SUM(CASE WHEN R.TL  IS NULL THEN 1 ELSE 0 END) NO_TL,
                       SUM(CASE WHEN R.SUP IS NULL THEN 1 ELSE 0 END) NO_SUP,
                       SUM(CASE WHEN R.DEP IS NULL THEN 1 ELSE 0 END) NO_DEP,
                       SUM(CASE WHEN R.MGR IS NULL THEN 1 ELSE 0 END) NO_MGR,
                       SUM(CASE WHEN R.DEPTCD IN {expatIn} AND R.EXP IS NULL THEN 1 ELSE 0 END) NO_EXP
                  FROM R {BaseWhere}",
                r => new
                {
                    TOTAL   = Convert.ToInt32(r["TOTAL"]),
                    NO_TL   = r["NO_TL"]  == DBNull.Value ? 0 : Convert.ToInt32(r["NO_TL"]),
                    NO_SUP  = r["NO_SUP"] == DBNull.Value ? 0 : Convert.ToInt32(r["NO_SUP"]),
                    NO_DEP  = r["NO_DEP"] == DBNull.Value ? 0 : Convert.ToInt32(r["NO_DEP"]),
                    NO_MGR  = r["NO_MGR"] == DBNull.Value ? 0 : Convert.ToInt32(r["NO_MGR"]),
                    NO_EXP  = r["NO_EXP"] == DBNull.Value ? 0 : Convert.ToInt32(r["NO_EXP"])
                },
                BaseParams(deptcd, linecd, workcd, empcd, onlyWithEmp).ToArray())).FirstOrDefault();

            if (total == 0)
                return Ok(new { success = true, total = 0, page, page_size, total_pages = 0, summary, expat_depts = expat, data = new List<object>() });

            // Tên + trạng thái nghỉ việc của 5 người (CNAME là font VNI — web bọc class vni-font)
            string sqlData = $@"{BaseCte}
                SELECT * FROM (
                    SELECT Q.*, ROW_NUMBER() OVER (ORDER BY Q.DEPTCD, Q.LINECD, Q.WORKCD) RN FROM (
                        SELECT R.*,
                               E1.CNAME TL_NAME,  E1.JEAJIKGB TL_ACT,  {RoleSub("R.TL")}  TL_ROLE,
                               E2.CNAME SUP_NAME, E2.JEAJIKGB SUP_ACT, {RoleSub("R.SUP")} SUP_ROLE,
                               E3.CNAME DEP_NAME, E3.JEAJIKGB DEP_ACT, {RoleSub("R.DEP")} DEP_ROLE,
                               E4.CNAME MGR_NAME, E4.JEAJIKGB MGR_ACT, {RoleSub("R.MGR")} MGR_ROLE,
                               E5.CNAME EXP_NAME, E5.JEAJIKGB EXP_ACT, {RoleSub("R.EXP")} EXP_ROLE
                          FROM R
                          LEFT JOIN HRMS.ECM100 E1 ON E1.EMPCD = R.TL
                          LEFT JOIN HRMS.ECM100 E2 ON E2.EMPCD = R.SUP
                          LEFT JOIN HRMS.ECM100 E3 ON E3.EMPCD = R.DEP
                          LEFT JOIN HRMS.ECM100 E4 ON E4.EMPCD = R.MGR
                          LEFT JOIN HRMS.ECM100 E5 ON E5.EMPCD = R.EXP
                          {where}
                    ) Q
                ) WHERE RN > :R_MIN AND RN <= :R_MAX";

            var ps = BaseParams(deptcd, linecd, workcd, empcd, onlyWithEmp);
            ps.Add(new OracleParameter("R_MIN", (page - 1) * page_size));
            ps.Add(new OracleParameter("R_MAX", page * page_size));

            static object Cell(OracleDataReader r, string code, string name, string act, string role)
            {
                if (r[code] == DBNull.Value) return null!;
                string? roleName = r[role] == DBNull.Value ? null : r[role].ToString();
                return new
                {
                    EMPCD       = r[code].ToString(),
                    NAME        = r[name] == DBNull.Value ? null : r[name].ToString(),
                    ROLE        = roleName,
                    RESIGNED    = r[act] == DBNull.Value || r[act].ToString() != "Y",
                    NOT_MANAGER = !ManagerRoles.Contains(roleName ?? "")   // bị đổi role sau khi gán -> HR cần đổi người
                };
            }

            var rows = await _db.ExecuteQueryAsync(sqlData, r => new
            {
                DEPTCD    = r["DEPTCD"].ToString(),
                LINECD    = r["LINECD"].ToString(),
                WORKCD    = r["WORKCD"].ToString(),
                DEPT_NAME = r["DEPT_NAME"] == DBNull.Value ? null : r["DEPT_NAME"].ToString(),
                LINE_NAME = r["LINE_NAME"] == DBNull.Value ? null : r["LINE_NAME"].ToString(),
                WORK_NAME = r["WORK_NAME"] == DBNull.Value ? null : r["WORK_NAME"].ToString(),
                EMP_CNT   = Convert.ToInt32(r["EMP_CNT"]),
                TEAMLEAD  = Cell(r, "TL",  "TL_NAME",  "TL_ACT",  "TL_ROLE"),
                SUP       = Cell(r, "SUP", "SUP_NAME", "SUP_ACT", "SUP_ROLE"),
                DEPUTY    = Cell(r, "DEP", "DEP_NAME", "DEP_ACT", "DEP_ROLE"),
                MANAGER   = Cell(r, "MGR", "MGR_NAME", "MGR_ACT", "MGR_ROLE"),
                EXPAT     = Cell(r, "EXP", "EXP_NAME", "EXP_ACT", "EXP_ROLE")
            }, ps.ToArray());

            return Ok(new
            {
                success = true, total, page, page_size,
                total_pages = (int)Math.Ceiling((double)total / page_size),
                summary, expat_depts = expat, data = rows
            });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // GET /apiHR/EvalAssign/emp-search?term= — ô chọn người: chỉ NV đang làm có tài khoản role được chấm (quản lý + Worker)
    [HttpGet("emp-search")]
    public async Task<IActionResult> EmpSearch(string? term)
    {
        if (string.IsNullOrWhiteSpace(term) || term.Trim().Length < 2) return Ok(new List<object>());
        try
        {
            string like = "%" + term.Trim().ToUpper() + "%";
            var data = await _db.ExecuteQueryAsync($@"
                SELECT * FROM (
                    SELECT E.EMPCD, E.CNAME, TO_CHAR(R.ROLE_NAME) ROLE_NAME
                      FROM HRMS.ECM100 E
                      JOIN HRMS.HR_USERS U ON U.EMPCD = E.EMPCD AND U.IS_ACTIVE = 1
                      JOIN HRMS.HR_ROLES R ON R.ID = U.ROLE_ID
                     WHERE E.JEAJIKGB = 'Y'
                       AND R.ROLE_NAME IN ({ManagerRolesSql})
                       AND (UPPER(E.EMPCD) LIKE :T1 OR UPPER(E.CNAME) LIKE :T2)
                     ORDER BY E.EMPCD
                ) WHERE ROWNUM <= 30",
                r => new
                {
                    id   = r["EMPCD"].ToString(),
                    text = $"{r["EMPCD"]} - {r["CNAME"]}",
                    role = r["ROLE_NAME"] == DBNull.Value ? null : r["ROLE_NAME"].ToString()
                },
                new OracleParameter("T1", OracleDbType.Varchar2) { Value = like },
                new OracleParameter("T2", OracleDbType.Varchar2) { Value = like });
            return Ok(data);
        }
        catch { return Ok(new List<object>()); }
    }

    // GET /apiHR/EvalAssign/log?deptcd=&linecd=&workcd= — lịch sử đổi người của 1 tổ
    [HttpGet("log")]
    public async Task<IActionResult> GetLog(string deptcd, string linecd, string workcd)
    {
        try
        {
            var data = await _db.ExecuteQueryAsync(@"
                SELECT * FROM (
                    SELECT L.LEVEL_CD, L.OLD_EMPCD, L.NEW_EMPCD, L.SOURCE, L.ACTOR_EMPCD,
                           TO_CHAR(L.INST_DT, 'DD/MM/YYYY HH24:MI') INST_DT
                      FROM HRMS.HR_EVAL_ASSIGN_LOG L
                     WHERE L.DEPTCD = :D AND L.LINECD = :L AND L.WORKCD = :W
                     ORDER BY L.ID DESC
                ) WHERE ROWNUM <= 200",
                r => new
                {
                    LEVEL_CD    = r["LEVEL_CD"].ToString(),
                    OLD_EMPCD   = r["OLD_EMPCD"] == DBNull.Value ? null : r["OLD_EMPCD"].ToString(),
                    NEW_EMPCD   = r["NEW_EMPCD"] == DBNull.Value ? null : r["NEW_EMPCD"].ToString(),
                    SOURCE      = r["SOURCE"].ToString(),
                    ACTOR_EMPCD = r["ACTOR_EMPCD"] == DBNull.Value ? null : r["ACTOR_EMPCD"].ToString(),
                    INST_DT     = r["INST_DT"].ToString()
                },
                new OracleParameter("D", deptcd?.Trim()),
                new OracleParameter("L", linecd?.Trim()),
                new OracleParameter("W", workcd?.Trim()));
            return Ok(new { success = true, data });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // POST /apiHR/EvalAssign/set — gán / đổi / xoá 1 ô
    [HttpPost("set")]
    public async Task<IActionResult> Set([FromBody] EvalAssignSetRequest req)
    {
        try
        {
            string dept  = Norm(req?.DeptCd);
            string line  = Norm(req?.LineCd);
            string work  = Norm(req?.WorkCd);
            string level = Norm(req?.LevelCd);
            string? emp  = string.IsNullOrWhiteSpace(req?.EmpCd) ? null : Norm(req.EmpCd);
            string actor = string.IsNullOrWhiteSpace(req?.ActorEmpCd) ? "SYSTEM" : req.ActorEmpCd.Trim();

            if (dept == "" || line == "" || work == "")
                return Ok(new { success = false, message = "Thiếu bộ phận / line / tổ" });
            if (!Levels.Contains(level))
                return Ok(new { success = false, message = "Cấp không hợp lệ" });
            // 24/12/2026: cấp Expat gán được cho MỌI phòng (trước chỉ phòng văn phòng A01001)

            var validTeams = await LoadValidTeamsAsync();
            if (!validTeams.Contains(TeamKey(dept, line, work)))
                return Ok(new { success = false, message = "Tổ không tồn tại" });

            if (emp != null)
            {
                var info = (await LoadEmpInfoAsync(new[] { emp })).GetValueOrDefault(emp);
                var err = EmpError(emp, info);
                if (err != null) return Ok(new { success = false, message = err });
            }

            await using var tx = await _db.BeginTransactionAsync();
            var current = (await _db.ExecuteQueryAsync(tx, @"
                SELECT EMPCD FROM HRMS.HR_EVAL_ASSIGN
                 WHERE DEPTCD = :D AND LINECD = :L AND WORKCD = :W AND LEVEL_CD = :LV FOR UPDATE",
                r => r["EMPCD"].ToString(),
                CellParams(dept, line, work, level))).FirstOrDefault();

            if (current == emp)
                return Ok(new { success = true, changed = false, message = "Không có thay đổi" });

            await ApplyAsync(tx, dept, line, work, level, current, emp, "MANUAL", actor);
            await tx.CommitAsync();
            if (emp != null) await _cases.NotifyAssignedAsync(new() { [emp] = new() { (dept, line, work, level) } });
            return Ok(new { success = true, changed = true, message = emp == null ? "Đã xoá" : "Đã lưu" });
        }
        catch (OracleException ex) when (ex.Number == 1)
        {
            return Ok(new { success = false, message = "Ô này vừa được người khác cập nhật, vui lòng tải lại trang" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // POST /apiHR/EvalAssign/import — Commit=false: chỉ kiểm tra + liệt kê thay đổi; Commit=true: ghi DB
    // (chỉ ghi khi KHÔNG có dòng lỗi, tất cả trong 1 transaction). Tổ không có trong file giữ nguyên.
    [HttpPost("import")]
    public async Task<IActionResult> Import([FromBody] EvalAssignImportRequest req)
    {
        try
        {
            var rows  = req?.Rows ?? new();
            string actor = string.IsNullOrWhiteSpace(req?.ActorEmpCd) ? "SYSTEM" : req.ActorEmpCd.Trim();
            var expat = await ExpatDeptsAsync();
            if (rows.Count == 0)
                return Ok(new { success = false, message = "File không có dữ liệu" });

            var validTeams = await LoadValidTeamsAsync();
            var allEmps = rows.SelectMany(r => new[] { r.TeamLead, r.Sup, r.Deputy, r.Manager, r.Expat })
                              .Where(s => !string.IsNullOrWhiteSpace(s)).Select(Norm).Distinct().ToList();
            var empInfo = await LoadEmpInfoAsync(allEmps);
            var current = await LoadAllAssignAsync(null);

            var seen    = new HashSet<string>();
            var results = new List<object>();
            var changes = new List<(string D, string L, string W, string Lv, string? Old, string? New)>();
            int errorRows = 0;

            foreach (var row in rows)
            {
                string dept = Norm(row.DeptCd), line = Norm(row.LineCd), work = Norm(row.WorkCd);
                var errors   = new List<string>();
                var warnings = new List<string>();
                var rowChanges = new List<object>();

                if (dept == "" || line == "" || work == "")
                    errors.Add("Thiếu DEPTCD / LINECD / WORKCD");
                else if (!validTeams.Contains(TeamKey(dept, line, work)))
                    errors.Add("Tổ không tồn tại");
                else if (!seen.Add(TeamKey(dept, line, work)))
                    errors.Add("Tổ bị lặp trong file");

                var values = new Dictionary<string, string?>
                {
                    ["TEAMLEAD"] = Blank(row.TeamLead), ["SUP"] = Blank(row.Sup), ["DEPUTY"] = Blank(row.Deputy),
                    ["MANAGER"]  = Blank(row.Manager),  ["EXPAT"] = Blank(row.Expat)
                };

                foreach (var (lv, val) in values)
                {
                    if (val == null) continue;
                    var err = EmpError(val, empInfo.GetValueOrDefault(val));
                    if (err != null) errors.Add($"{lv}: {err}");
                }

                var dupPeople = values.Where(v => v.Value != null).GroupBy(v => v.Value).Where(g => g.Count() > 1);
                foreach (var g in dupPeople)
                    warnings.Add($"{g.Key} được gán nhiều cấp ({string.Join(", ", g.Select(x => x.Key))})");

                if (errors.Count == 0)
                {
                    foreach (var (lv, val) in values)
                    {
                        var old = current.GetValueOrDefault(CellKey(dept, line, work, lv));
                        if (old == val) continue;
                        changes.Add((dept, line, work, lv, old, val));
                        rowChanges.Add(new
                        {
                            LEVEL_CD = lv, OLD_EMPCD = old, NEW_EMPCD = val,
                            NEW_NAME = val == null ? null : empInfo.GetValueOrDefault(val)?.Name
                        });
                    }
                }
                else errorRows++;

                if (errors.Count > 0 || warnings.Count > 0 || rowChanges.Count > 0)
                    results.Add(new { ROW_NO = row.RowNo, DEPTCD = dept, LINECD = line, WORKCD = work,
                                      ERRORS = errors, WARNINGS = warnings, CHANGES = rowChanges });
            }

            var stats = new
            {
                rows      = rows.Count,
                errorRows,
                adds      = changes.Count(c => c.Old == null),
                updates   = changes.Count(c => c.Old != null && c.New != null),
                deletes   = changes.Count(c => c.New == null)
            };

            if (!req!.Commit)
                return Ok(new { success = true, committed = false, stats, results });

            if (errorRows > 0)
                return Ok(new { success = false, committed = false, stats, results,
                                message = $"Còn {errorRows} dòng lỗi — sửa file rồi import lại" });
            if (changes.Count == 0)
                return Ok(new { success = true, committed = false, stats, results, message = "Không có thay đổi nào" });

            await using var tx = await _db.BeginTransactionAsync();
            // Khoá + đọc lại trong transaction: nếu ai đó vừa sửa tay sau lúc xem trước thì ghi log đúng giá trị cũ
            var fresh = await LoadAllAssignAsync(tx);
            var added = new Dictionary<string, List<(string D, string L, string W, string Lv)>>();
            foreach (var c in changes)
            {
                var old = fresh.GetValueOrDefault(CellKey(c.D, c.L, c.W, c.Lv));
                await ApplyAsync(tx, c.D, c.L, c.W, c.Lv, old, c.New, "IMPORT", actor);
                if (c.New != null && c.New != old)
                {
                    if (!added.TryGetValue(c.New, out var l)) added[c.New] = l = new();
                    l.Add((c.D, c.L, c.W, c.Lv));
                }
            }
            await tx.CommitAsync();
            await _cases.NotifyAssignedAsync(added);

            return Ok(new { success = true, committed = true, stats, results,
                            message = $"Đã lưu: thêm {stats.adds}, đổi {stats.updates}, xoá {stats.deletes}" });
        }
        catch (OracleException ex) when (ex.Number == 1)
        {
            return Ok(new { success = false, message = "Dữ liệu vừa được người khác cập nhật, vui lòng import lại" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    // Role chính (tài khoản đang hoạt động) của người ở 1 ô — NVARCHAR2 nên TO_CHAR
    private static string RoleSub(string col) =>
        $"(SELECT MAX(TO_CHAR(RR.ROLE_NAME)) FROM HRMS.HR_USERS UU JOIN HRMS.HR_ROLES RR ON RR.ID = UU.ROLE_ID WHERE UU.EMPCD = {col} AND UU.IS_ACTIVE = 1)";

    private record EmpInfo(string? Name, bool Active, bool HasAccount, string? RoleName);

    private static string Norm(string? s) => (s ?? "").Trim().ToUpper();
    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : Norm(s);
    private static string TeamKey(string d, string l, string w) => $"{d}|{l}|{w}";
    private static string CellKey(string d, string l, string w, string lv) => $"{d}|{l}|{w}|{lv}";

    private static string? EmpError(string emp, EmpInfo? info)
    {
        if (info == null)      return $"Không tìm thấy mã NV {emp}";
        if (!info.Active)      return $"{emp} đã nghỉ việc";
        if (!info.HasAccount)  return $"{emp} chưa có tài khoản My Samho (hoặc đã bị khoá)";
        if (!ManagerRoles.Contains(info.RoleName ?? ""))
            return $"{emp} không có role được chấm (Supervisor / DeputyManager / Manager / Expat / Worker) — hiện là {(string.IsNullOrEmpty(info.RoleName) ? "chưa có role" : info.RoleName)}";
        return null;
    }

    private static OracleParameter[] CellParams(string d, string l, string w, string lv) => new[]
    {
        new OracleParameter("D",  OracleDbType.Varchar2) { Value = d },
        new OracleParameter("L",  OracleDbType.Varchar2) { Value = l },
        new OracleParameter("W",  OracleDbType.Varchar2) { Value = w },
        new OracleParameter("LV", OracleDbType.Varchar2) { Value = lv }
    };

    // Tổ hợp lệ: đang dùng trong EAM410, hoặc đang có nhân viên, hoặc đã có phân công (để còn xoá được)
    private async Task<HashSet<string>> LoadValidTeamsAsync()
    {
        var list = await _db.ExecuteQueryAsync(@"
            SELECT DEPTCD, LINECD, WORKCD FROM HRMS.EAM410
             WHERE USEYN = 'Y' AND DEPTCD IS NOT NULL AND LINECD IS NOT NULL AND WORKCD IS NOT NULL
            UNION
            SELECT DEPTCD, LINECD, WORKCD FROM HRMS.ECM100
             WHERE JEAJIKGB = 'Y' AND DEPTCD IS NOT NULL AND LINECD IS NOT NULL AND WORKCD IS NOT NULL
            UNION
            SELECT DEPTCD, LINECD, WORKCD FROM HRMS.HR_EVAL_ASSIGN",
            r => TeamKey(r["DEPTCD"].ToString()!, r["LINECD"].ToString()!, r["WORKCD"].ToString()!));
        return list.ToHashSet();
    }

    private async Task<Dictionary<string, EmpInfo>> LoadEmpInfoAsync(IEnumerable<string> empcds)
    {
        var result = new Dictionary<string, EmpInfo>();
        foreach (var chunk in empcds.Distinct().Chunk(500))   // IN tối đa 1000 phần tử
        {
            var ps = chunk.Select((e, i) => new OracleParameter($"E{i}", OracleDbType.Varchar2) { Value = e }).ToArray();
            var rows = await _db.ExecuteQueryAsync($@"
                SELECT E.EMPCD, E.CNAME, E.JEAJIKGB,
                       (SELECT COUNT(*) FROM HRMS.HR_USERS U WHERE U.EMPCD = E.EMPCD AND U.IS_ACTIVE = 1) ACC,
                       (SELECT MAX(TO_CHAR(R.ROLE_NAME)) FROM HRMS.HR_USERS U JOIN HRMS.HR_ROLES R ON R.ID = U.ROLE_ID
                         WHERE U.EMPCD = E.EMPCD AND U.IS_ACTIVE = 1) ROLE_NAME
                  FROM HRMS.ECM100 E
                 WHERE E.EMPCD IN ({string.Join(",", ps.Select(p => ":" + p.ParameterName))})",
                r => (Emp: r["EMPCD"].ToString()!,
                      Info: new EmpInfo(r["CNAME"] == DBNull.Value ? null : r["CNAME"].ToString(),
                                        r["JEAJIKGB"] != DBNull.Value && r["JEAJIKGB"].ToString() == "Y",
                                        Convert.ToInt32(r["ACC"]) > 0,
                                        r["ROLE_NAME"] == DBNull.Value ? null : r["ROLE_NAME"].ToString())),
                ps);
            foreach (var x in rows) result[x.Emp] = x.Info;
        }
        return result;
    }

    private async Task<Dictionary<string, string>> LoadAllAssignAsync(OracleTxScope? tx)
    {
        const string sql = "SELECT DEPTCD, LINECD, WORKCD, LEVEL_CD, EMPCD FROM HRMS.HR_EVAL_ASSIGN";
        Func<OracleDataReader, (string K, string E)> map = r =>
            (CellKey(r["DEPTCD"].ToString()!, r["LINECD"].ToString()!, r["WORKCD"].ToString()!, r["LEVEL_CD"].ToString()!),
             r["EMPCD"].ToString()!);
        var rows = tx == null
            ? await _db.ExecuteQueryAsync(sql, map)
            : await _db.ExecuteQueryAsync(tx, sql + " FOR UPDATE", map);
        return rows.ToDictionary(x => x.K, x => x.E);
    }

    // Ghi 1 thay đổi + log trong cùng transaction (log phục vụ tra cứu ai đổi gì — không fire-and-forget)
    private async Task ApplyAsync(OracleTxScope tx, string d, string l, string w, string lv,
                                  string? oldEmp, string? newEmp, string source, string actor)
    {
        if (newEmp == null)
        {
            await _db.ExecuteNonQueryAsync(tx, @"
                DELETE FROM HRMS.HR_EVAL_ASSIGN
                 WHERE DEPTCD = :D AND LINECD = :L AND WORKCD = :W AND LEVEL_CD = :LV",
                CellParams(d, l, w, lv));
        }
        else
        {
            var ps = CellParams(d, l, w, lv).ToList();
            ps.Add(new OracleParameter("EMP",   OracleDbType.Varchar2) { Value = newEmp });
            ps.Add(new OracleParameter("ACTOR", OracleDbType.Varchar2) { Value = actor });
            await _db.ExecuteNonQueryAsync(tx, @"
                MERGE INTO HRMS.HR_EVAL_ASSIGN T
                USING (SELECT :D DEPTCD, :L LINECD, :W WORKCD, :LV LEVEL_CD FROM DUAL) S
                   ON (T.DEPTCD = S.DEPTCD AND T.LINECD = S.LINECD AND T.WORKCD = S.WORKCD AND T.LEVEL_CD = S.LEVEL_CD)
                 WHEN MATCHED THEN
                      UPDATE SET T.EMPCD = :EMP, T.UPDT_ID = :ACTOR
                 WHEN NOT MATCHED THEN
                      INSERT (DEPTCD, LINECD, WORKCD, LEVEL_CD, EMPCD, INST_ID)
                      VALUES (S.DEPTCD, S.LINECD, S.WORKCD, S.LEVEL_CD, :EMP, :ACTOR)",
                ps.ToArray());
        }

        var lp = CellParams(d, l, w, lv).ToList();
        lp.Add(new OracleParameter("OLD_E", OracleDbType.Varchar2) { Value = (object?)oldEmp ?? DBNull.Value });
        lp.Add(new OracleParameter("NEW_E", OracleDbType.Varchar2) { Value = (object?)newEmp ?? DBNull.Value });
        lp.Add(new OracleParameter("SRC",   OracleDbType.Varchar2) { Value = source });
        lp.Add(new OracleParameter("ACTOR", OracleDbType.Varchar2) { Value = actor });
        await _db.ExecuteNonQueryAsync(tx, @"
            INSERT INTO HRMS.HR_EVAL_ASSIGN_LOG (DEPTCD, LINECD, WORKCD, LEVEL_CD, OLD_EMPCD, NEW_EMPCD, SOURCE, ACTOR_EMPCD)
            VALUES (:D, :L, :W, :LV, :OLD_E, :NEW_E, :SRC, :ACTOR)",
            lp.ToArray());
    }
}
