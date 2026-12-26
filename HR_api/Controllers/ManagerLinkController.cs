using Microsoft.AspNetCore.Mvc;
using Oracle.ManagedDataAccess.Client;
using HR_api.Data;

namespace HR_api.Controllers;

// Nối 4 trang "ai quản lý ai" (24/12/2026): Tài khoản (HR_USERS: vai chính / vai phòng), Phân quyền phạm vi (HR_USERS_DEPT),
// Phân công đánh giá (HR_EVAL_ASSIGN), Sơ đồ tổ chức (HR_ORG_NODE). 4 bảng vẫn tách riêng (phạm vi duyệt ≠ người đánh giá) —
// ở đây chỉ đọc chéo để HR thấy đủ 1 người (person), thấy chỗ lệch (audit) và chuyển giao người cũ -> người mới (handover).
// Quyền HR/Admin kiểm ở HR_web.
[ApiController]
[Route("apiHR/[controller]")]
public class ManagerLinkController : ControllerBase
{
    private readonly OracleService _db;
    private readonly HR_api.Services.EmpEvalCaseService _cases;   // báo người nhận ô đánh giá (EVAL_ASSIGNED)
    public ManagerLinkController(OracleService db, HR_api.Services.EmpEvalCaseService cases) { _db = db; _cases = cases; }

    // Vai dùng phạm vi để duyệt / xác nhận; vai được gán vào phân công đánh giá (EvalAssignController.ManagerRoles)
    public static readonly string[] ScopeRoles = { "Clerk", "Supervisor", "DeputyManager", "Manager", "Expat" };
    public static readonly string[] EvalRoles = EvalAssignController.ManagerRoles;

    private static string? S(object v) => v == DBNull.Value ? null : v?.ToString();
    private static string? U(object v) => HR_api.Tpm.VniConverter.ToUnicode(S(v));

    // GET /apiHR/ManagerLink/person?empcd= — đủ thông tin 1 người trên 4 bảng
    [HttpGet("person")]
    public async Task<IActionResult> Person(string empcd)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(empcd)) return Ok(new { success = false, message = "Thiếu mã NV" });
            empcd = empcd.Trim();
            var E = new OracleParameter("E", empcd);
            var emp = (await _db.ExecuteQueryAsync(@"
                SELECT E.EMPCD, E.CNAME, E.JEAJIKGB, E.DEPTCD, E.LINECD, E.WORKCD, NVL(JK.VNFNM, JK.ENGFNM) POS,
                       (SELECT MAX(B.DEPTNM) FROM HRMS.EAM410 B WHERE B.DEPTCD = E.DEPTCD) DEPTNM,
                       (SELECT MAX(B.TEAMNM) FROM HRMS.EAM410 B WHERE B.DEPTCD = E.DEPTCD AND B.LINECD = E.LINECD) LINENM,
                       (SELECT MAX(B.WORKNM) FROM HRMS.EAM410 B WHERE B.DEPTCD = E.DEPTCD AND B.LINECD = E.LINECD AND B.WORKCD = E.WORKCD) WORKNM
                  FROM HRMS.ECM100 E LEFT JOIN HRMS.SAD100 JK ON JK.CODETP = 'E103' AND JK.CODEID = E.JIKWICD
                 WHERE E.EMPCD = :E",
                r => new
                {
                    empcd = S(r["EMPCD"]), name = U(r["CNAME"]), active = S(r["JEAJIKGB"]) == "Y", position = S(r["POS"]),
                    deptcd = S(r["DEPTCD"]), deptName = S(r["DEPTNM"]), linecd = S(r["LINECD"]), lineName = S(r["LINENM"]),
                    workcd = S(r["WORKCD"]), workName = S(r["WORKNM"])
                }, E)).FirstOrDefault();
            var account = (await _db.ExecuteQueryAsync(@"
                SELECT U.IS_ACTIVE, R.ROLE_NAME, DR.ROLE_NAME DEPT_ROLE, U.LASTED_LOGIN
                  FROM HRMS.HR_USERS U
                  LEFT JOIN HRMS.HR_ROLES R ON R.ID = U.ROLE_ID
                  LEFT JOIN HRMS.HR_DEPT_ROLES DR ON DR.ID = U.DEPT_ROLE_ID
                 WHERE U.EMPCD = :E",
                r => new
                {
                    active = r["IS_ACTIVE"] != DBNull.Value && Convert.ToInt32(r["IS_ACTIVE"]) == 1,
                    role = S(r["ROLE_NAME"]), deptRole = S(r["DEPT_ROLE"]),
                    lastLogin = r["LASTED_LOGIN"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["LASTED_LOGIN"])
                }, new OracleParameter("E", empcd))).FirstOrDefault();
            var scope = await _db.ExecuteQueryAsync(@"
                SELECT D.DEPTCD, D.LINECD, D.WORKCD, B.DEPTNM, B.TEAMNM, B.WORKNM, B.USEYN
                  FROM HRMS.HR_USERS_DEPT D
                  LEFT JOIN HRMS.EAM410 B ON B.DEPTCD = D.DEPTCD AND B.LINECD = D.LINECD AND B.WORKCD = D.WORKCD
                 WHERE D.EMPCD = :E ORDER BY D.DEPTCD, D.LINECD, D.WORKCD",
                r => new
                {
                    deptcd = S(r["DEPTCD"]), linecd = S(r["LINECD"]), workcd = S(r["WORKCD"]),
                    deptName = S(r["DEPTNM"]), lineName = S(r["TEAMNM"]), workName = S(r["WORKNM"]), inUse = S(r["USEYN"]) == "Y"
                }, new OracleParameter("E", empcd));
            var eval = await _db.ExecuteQueryAsync(@"
                SELECT A.DEPTCD, A.LINECD, A.WORKCD, A.LEVEL_CD, NM.DEPTNM, NM.TEAMNM, NM.WORKNM,
                       (SELECT COUNT(*) FROM HRMS.ECM100 X WHERE X.JEAJIKGB = 'Y' AND X.DEPTCD = A.DEPTCD AND X.LINECD = A.LINECD AND X.WORKCD = A.WORKCD) EMP_CNT,
                       CASE WHEN EXISTS (SELECT 1 FROM HRMS.HR_USERS_DEPT D WHERE D.EMPCD = A.EMPCD AND D.DEPTCD = A.DEPTCD
                                           AND D.LINECD = A.LINECD AND D.WORKCD = A.WORKCD) THEN 1 ELSE 0 END IN_SCOPE
                  FROM HRMS.HR_EVAL_ASSIGN A
                  LEFT JOIN (SELECT DEPTCD, LINECD, WORKCD, MAX(DEPTNM) DEPTNM, MAX(TEAMNM) TEAMNM, MAX(WORKNM) WORKNM
                               FROM HRMS.EAM410 GROUP BY DEPTCD, LINECD, WORKCD) NM
                         ON NM.DEPTCD = A.DEPTCD AND NM.LINECD = A.LINECD AND NM.WORKCD = A.WORKCD
                 WHERE A.EMPCD = :E ORDER BY A.DEPTCD, A.LINECD, A.WORKCD, A.LEVEL_CD",
                r => new
                {
                    deptcd = S(r["DEPTCD"]), linecd = S(r["LINECD"]), workcd = S(r["WORKCD"]), level = S(r["LEVEL_CD"]),
                    deptName = S(r["DEPTNM"]), lineName = S(r["TEAMNM"]), workName = S(r["WORKNM"]),
                    empCount = Convert.ToInt32(r["EMP_CNT"]), inScope = Convert.ToInt32(r["IN_SCOPE"]) == 1
                }, new OracleParameter("E", empcd));
            var org = await SafeAsync(() => _db.ExecuteQueryAsync(@"
                SELECT N.ID, N.CHART_ID, C.NAME CHART_NAME, N.LEVEL_NAME, N.TITLE, P.EMPCD P_EMP, PE.CNAME P_NAME, P.TITLE P_TITLE, P.NODE_TYPE P_TYPE
                  FROM HRMS.HR_ORG_NODE N
                  JOIN HRMS.HR_ORG_CHART C ON C.ID = N.CHART_ID
                  LEFT JOIN HRMS.HR_ORG_NODE P ON P.ID = N.PARENT_ID
                  LEFT JOIN HRMS.ECM100 PE ON PE.EMPCD = P.EMPCD
                 WHERE N.EMPCD = :E AND N.IS_ACTIVE = 1 ORDER BY C.SORT_ORDER, C.NAME",
                r => new
                {
                    nodeId = Convert.ToInt32(r["ID"]), chartId = Convert.ToInt32(r["CHART_ID"]), chartName = S(r["CHART_NAME"]),
                    level = S(r["LEVEL_NAME"]), title = S(r["TITLE"]),
                    parent = S(r["P_EMP"]) != null ? (U(r["P_NAME"]) ?? S(r["P_EMP"])) : S(r["P_TITLE"])
                }, new OracleParameter("E", empcd)));
            // hồ sơ đánh giá đang chờ người này chấm (chuyển giao không tự đổi — báo để HR biết)
            var pendingEval = (await SafeAsync(() => _db.ExecuteQueryAsync(
                "SELECT COUNT(*) N FROM HRMS.HR_EVAL_CASE_LEVEL WHERE EMPCD = :E AND STATUS IN ('WAITING','ACTIVE')",
                r => Convert.ToInt32(r["N"]), new OracleParameter("E", empcd)))).FirstOrDefault();

            var role = account?.role;
            var warnings = new List<string>();
            if (emp == null) warnings.Add("Không có hồ sơ NV trong ERP");
            else if (!emp.active) warnings.Add("NV đã nghỉ việc");
            if (account == null) warnings.Add("Chưa có tài khoản My Samho");
            else if (!account.active && emp?.active == true) warnings.Add("Tài khoản đang bị khoá");
            // HR cố ý (24/12/2026): quản lý chỉ chấm đánh giá, không duyệt (có phân công, không phạm vi) / chỉ duyệt, không chấm -> KHÔNG báo
            if (role != null && ScopeRoles.Contains(role) && scope.Count == 0 && eval.Count == 0) warnings.Add($"Vai {role} nhưng chưa có phạm vi lẫn phân công đánh giá — vào trang duyệt sẽ trống");
            if (role != null && !ScopeRoles.Contains(role) && role is not ("HR" or "Admin" or "CSR") && scope.Count > 0) warnings.Add($"Vai {role} không duyệt được nhưng còn {scope.Count} dòng phạm vi");
            if (role != null && !EvalRoles.Contains(role) && eval.Count > 0) warnings.Add($"Vai {role} không vào được trang đánh giá nhưng đang được phân {eval.Count} ô đánh giá");
            if (scope.Any(x => !x.inUse)) warnings.Add($"{scope.Count(x => !x.inUse)} dòng phạm vi trỏ tới tổ không còn dùng");

            return Ok(new { success = true, emp, account, scope, eval, org, pendingEval, warnings, scopeRoles = ScopeRoles, evalRoles = EvalRoles });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // ── Chuyển giao người cũ -> người mới (quản lý nghỉ / chuyển tổ / lên chức) ──────────────────────────────
    public class HandoverBody
    {
        public string? FromEmp { get; set; } public string? ToEmp { get; set; } public string? Actor { get; set; } public bool Commit { get; set; }
        public bool CopyScope { get; set; } = true; public bool RemoveOldScope { get; set; } = true;
        public bool Eval { get; set; } = true; public bool Org { get; set; } = true; public bool PendingEval { get; set; }
    }

    private const string PendingOkSql = @"NOT EXISTS (SELECT 1 FROM HRMS.HR_EVAL_CASE_LEVEL X WHERE X.CASE_ID = L.CASE_ID AND X.EMPCD = :T)
        AND NOT EXISTS (SELECT 1 FROM HRMS.HR_EVAL_CASE K WHERE K.ID = L.CASE_ID AND K.EMPCD = :T2)";

    // POST /apiHR/ManagerLink/handover — Commit=false: xem trước số dòng đổi + cảnh báo; Commit=true: đổi trong 1 transaction.
    // Không tự đổi vai người mới (HR đổi ở Quản lý tài khoản — cảnh báo nếu vai chưa đủ).
    [HttpPost("handover")]
    public async Task<IActionResult> Handover([FromBody] HandoverBody b)
    {
        try
        {
            var from = b.FromEmp?.Trim(); var to = b.ToEmp?.Trim();
            if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to)) return Ok(new { success = false, message = "Chọn người cũ và người mới" });
            if (from == to) return Ok(new { success = false, message = "Người mới trùng người cũ" });
            async Task<(string? Name, bool Active, string? Role, bool AccActive)?> Info(string e) => (await _db.ExecuteQueryAsync(@"
                SELECT E.CNAME, E.JEAJIKGB, R.ROLE_NAME, U.IS_ACTIVE FROM HRMS.ECM100 E
                  LEFT JOIN HRMS.HR_USERS U ON U.EMPCD = E.EMPCD LEFT JOIN HRMS.HR_ROLES R ON R.ID = U.ROLE_ID WHERE E.EMPCD = :E",
                r => ((string? Name, bool Active, string? Role, bool AccActive)?)(U(r["CNAME"]), S(r["JEAJIKGB"]) == "Y", S(r["ROLE_NAME"]),
                     r["IS_ACTIVE"] != DBNull.Value && Convert.ToInt32(r["IS_ACTIVE"]) == 1), new OracleParameter("E", e))).FirstOrDefault();
            var fi = await Info(from); var ti = await Info(to);
            if (ti == null) return Ok(new { success = false, message = $"Không có mã NV {to}" });
            if (!ti.Value.Active) return Ok(new { success = false, message = $"{to} đã nghỉ việc — chọn người khác" });

            async Task<int> N(string sql, params (string, object)[] ps) => (await _db.ExecuteQueryAsync(sql, r => Convert.ToInt32(r["N"]),
                ps.Select(p => new OracleParameter(p.Item1, p.Item2)).ToArray())).FirstOrDefault();
            int scopeOld = await N("SELECT COUNT(*) N FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :F", ("F", from));
            int scopeAdd = await N(@"SELECT COUNT(*) N FROM HRMS.HR_USERS_DEPT O WHERE O.EMPCD = :F AND NOT EXISTS (SELECT 1 FROM HRMS.HR_USERS_DEPT X
                                      WHERE X.EMPCD = :T AND X.DEPTCD = O.DEPTCD AND NVL(X.LINECD, '~') = NVL(O.LINECD, '~') AND NVL(X.WORKCD, '~') = NVL(O.WORKCD, '~'))", ("F", from), ("T", to));
            int scopeNew = await N("SELECT COUNT(*) N FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :T", ("T", to));
            int evalCells = await N("SELECT COUNT(*) N FROM HRMS.HR_EVAL_ASSIGN WHERE EMPCD = :F", ("F", from));
            var orgNodes = await SafeAsync(() => _db.ExecuteQueryAsync(@"
                SELECT N.CHART_ID, C.NAME, N.LEVEL_NAME,
                       (SELECT COUNT(*) FROM HRMS.HR_ORG_NODE X WHERE X.CHART_ID = N.CHART_ID AND X.EMPCD = :T AND X.IS_ACTIVE = 1) DUP
                  FROM HRMS.HR_ORG_NODE N JOIN HRMS.HR_ORG_CHART C ON C.ID = N.CHART_ID WHERE N.EMPCD = :F AND N.IS_ACTIVE = 1",
                r => new { chartId = Convert.ToInt32(r["CHART_ID"]), chartName = S(r["NAME"]), level = S(r["LEVEL_NAME"]), dup = Convert.ToInt32(r["DUP"]) > 0 },
                new OracleParameter("T", to), new OracleParameter("F", from)));
            // Hồ sơ đang chờ: bỏ qua hồ sơ mà người mới đã ở cấp khác / chính là NV được đánh giá (trang chấm tra cấp theo CASE_ID + EMPCD,
            // 1 người 2 cấp trong 1 hồ sơ sẽ chấm sai) — PendingOkSql dùng chung cho đếm + cập nhật
            var pendRows = await SafeAsync(() => _db.ExecuteQueryAsync($@"
                SELECT CASE WHEN {PendingOkSql} THEN 1 ELSE 0 END OK FROM HRMS.HR_EVAL_CASE_LEVEL L WHERE L.EMPCD = :F AND L.STATUS IN ('WAITING','ACTIVE')",
                r => Convert.ToInt32(r["OK"]), new OracleParameter("T", to), new OracleParameter("T2", to), new OracleParameter("F", from)));
            int pending = pendRows.Count(x => x == 1), pendingSkip = pendRows.Count(x => x == 0);
            // ô đánh giá: người mới đã chấm cấp khác cùng tổ -> hồ sơ mới sẽ gộp còn 1 cấp (cấp thấp nhất)
            int evalSameTeam = await N(@"SELECT COUNT(*) N FROM HRMS.HR_EVAL_ASSIGN A WHERE A.EMPCD = :F AND EXISTS (SELECT 1 FROM HRMS.HR_EVAL_ASSIGN X
                                          WHERE X.EMPCD = :T AND X.DEPTCD = A.DEPTCD AND X.LINECD = A.LINECD AND X.WORKCD = A.WORKCD)", ("F", from), ("T", to));

            var warnings = new List<string>();
            var toRole = ti.Value.Role;
            if (toRole == null) warnings.Add($"{to} chưa có tài khoản My Samho");
            else if (!ti.Value.AccActive) warnings.Add($"Tài khoản {to} đang bị khoá");
            if (b.Eval && evalCells > 0 && (toRole == null || !EvalRoles.Contains(toRole)))
                warnings.Add($"{to} đang là vai {toRole ?? "—"}: không vào được trang đánh giá — đổi vai ở Quản lý tài khoản");
            if (b.CopyScope && scopeAdd > 0 && (toRole == null || !(ScopeRoles.Contains(toRole) || toRole is "HR" or "Admin" or "CSR")))
                warnings.Add($"{to} đang là vai {toRole ?? "—"}: có phạm vi nhưng không duyệt được — đổi vai ở Quản lý tài khoản");
            if (b.Org && orgNodes.Any(o => o.dup)) warnings.Add($"{to} đã có sẵn trên sơ đồ {string.Join(", ", orgNodes.Where(o => o.dup).Select(o => o.chartName).Distinct())} — sau khi chuyển sẽ có 2 hộp, nhớ xoá 1");
            if (!b.PendingEval && pending > 0) warnings.Add($"{pending} hồ sơ đánh giá đang chờ {from} chấm sẽ KHÔNG đổi (tick “Chuyển cả hồ sơ đang chờ” để đổi)");
            if (b.PendingEval && pendingSkip > 0) warnings.Add($"{pendingSkip} hồ sơ đang chờ sẽ giữ nguyên {from} vì {to} đã chấm cấp khác trong hồ sơ đó (hoặc là chính NV được đánh giá)");
            if (b.Eval && evalSameTeam > 0) warnings.Add($"{evalSameTeam} tổ {to} đã chấm sẵn ở cấp khác — sau khi chuyển 1 người giữ 2 cấp, hồ sơ mới chỉ chấm 1 lần (cấp thấp nhất)");

            var preview = new
            {
                from = new { empcd = from, name = fi?.Name, active = fi?.Active ?? false, role = fi?.Role },
                to = new { empcd = to, name = ti.Value.Name, role = toRole },
                scopeOld, scopeAdd, scopeNew, evalCells, evalSameTeam, org = orgNodes, pending, pendingSkip, warnings
            };
            if (!b.Commit) return Ok(new { success = true, committed = false, preview });
            bool anything = (b.CopyScope && scopeAdd > 0) || (b.RemoveOldScope && scopeOld > 0) || (b.Eval && evalCells > 0) || (b.Org && orgNodes.Count > 0) || (b.PendingEval && pending > 0);
            if (!anything) return Ok(new { success = false, message = "Không có gì để chuyển" });

            string actor = b.Actor?.Trim() ?? "SYSTEM";
            await using var tx = await _db.BeginTransactionAsync();
            int sAdd = 0, sDel = 0, eUpd = 0, oUpd = 0, pUpd = 0;
            if (b.CopyScope)
                sAdd = await _db.ExecuteNonQueryAsync(tx, @"
                    INSERT INTO HRMS.HR_USERS_DEPT (EMPCD, DEPTCD, LINECD, WORKCD, CREATEDATE, CREATEBY)
                    SELECT :T, O.DEPTCD, O.LINECD, O.WORKCD, SYSDATE, :A FROM HRMS.HR_USERS_DEPT O
                     WHERE O.EMPCD = :F AND NOT EXISTS (SELECT 1 FROM HRMS.HR_USERS_DEPT X WHERE X.EMPCD = :T2 AND X.DEPTCD = O.DEPTCD
                                                         AND NVL(X.LINECD, '~') = NVL(O.LINECD, '~') AND NVL(X.WORKCD, '~') = NVL(O.WORKCD, '~'))",
                    new OracleParameter("T", to), new OracleParameter("A", actor), new OracleParameter("F", from), new OracleParameter("T2", to));
            if (b.RemoveOldScope)
                sDel = await _db.ExecuteNonQueryAsync(tx, "DELETE FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :F", new OracleParameter("F", from));
            var movedCells = new List<(string D, string L, string W, string Lv)>();
            if (b.Eval && evalCells > 0)
            {
                movedCells = await _db.ExecuteQueryAsync(tx, "SELECT DEPTCD, LINECD, WORKCD, LEVEL_CD FROM HRMS.HR_EVAL_ASSIGN WHERE EMPCD = :F",
                    r => (r["DEPTCD"].ToString()!, r["LINECD"].ToString()!, r["WORKCD"].ToString()!, r["LEVEL_CD"].ToString()!),
                    new OracleParameter("F", from));
                await _db.ExecuteNonQueryAsync(tx, @"
                    INSERT INTO HRMS.HR_EVAL_ASSIGN_LOG (DEPTCD, LINECD, WORKCD, LEVEL_CD, OLD_EMPCD, NEW_EMPCD, SOURCE, ACTOR_EMPCD)
                    SELECT DEPTCD, LINECD, WORKCD, LEVEL_CD, EMPCD, :T, 'MANUAL', :A FROM HRMS.HR_EVAL_ASSIGN WHERE EMPCD = :F",
                    new OracleParameter("T", to), new OracleParameter("A", actor), new OracleParameter("F", from));
                eUpd = await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_EVAL_ASSIGN SET EMPCD = :T, UPDT_ID = :A, UPDT_DT = SYSDATE WHERE EMPCD = :F",
                    new OracleParameter("T", to), new OracleParameter("A", actor), new OracleParameter("F", from));
            }
            if (b.Org && orgNodes.Count > 0)
            {
                oUpd = await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_ORG_NODE SET EMPCD = :T, UPDT_ID = :A, UPDT_DT = SYSDATE WHERE EMPCD = :F AND IS_ACTIVE = 1",
                    new OracleParameter("T", to), new OracleParameter("A", actor), new OracleParameter("F", from));
                foreach (var cid in orgNodes.Select(o => o.chartId).Distinct())
                    await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_ORG_CHART SET REVISION_NO = REVISION_NO + 1, REVISED_DT = SYSDATE, REVISED_BY = :A WHERE ID = :C",
                        new OracleParameter("A", actor), new OracleParameter("C", cid));
            }
            if (b.PendingEval && pending > 0)
                pUpd = await _db.ExecuteNonQueryAsync(tx, $"UPDATE HRMS.HR_EVAL_CASE_LEVEL L SET EMPCD = :T0 WHERE L.EMPCD = :F AND L.STATUS IN ('WAITING','ACTIVE') AND {PendingOkSql}",
                    new OracleParameter("T0", to), new OracleParameter("F", from), new OracleParameter("T", to), new OracleParameter("T2", to));
            await tx.CommitAsync();
            if (eUpd > 0) await _cases.NotifyAssignedAsync(new() { [to] = movedCells });
            var parts = new List<string>();
            if (sAdd > 0) parts.Add($"thêm {sAdd} dòng phạm vi cho {to}");
            if (sDel > 0) parts.Add($"bỏ {sDel} dòng phạm vi của {from}");
            if (eUpd > 0) parts.Add($"đổi {eUpd} ô đánh giá");
            if (oUpd > 0) parts.Add($"đổi {oUpd} hộp sơ đồ");
            if (pUpd > 0) parts.Add($"chuyển {pUpd} hồ sơ đang chờ");
            return Ok(new { success = true, committed = true, message = "Đã chuyển giao: " + string.Join(", ", parts) });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // Bảng sơ đồ / hồ sơ đánh giá có thể chưa tạo ở DB cũ (ORA-00942) -> trả rỗng
    private static async Task<List<T>> SafeAsync<T>(Func<Task<List<T>>> f)
    {
        try { return await f(); }
        catch (OracleException oe) when (oe.Number == 942) { return new List<T>(); }
    }
}
