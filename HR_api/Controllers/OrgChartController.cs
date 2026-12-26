using Microsoft.AspNetCore.Mvc;
using Oracle.ManagedDataAccess.Client;
using HR_api.Data;
using HR_api.Helpers;
using HR_api.Models.Notification;

namespace HR_api.Controllers;

// Sơ đồ tổ chức (12/12/2026, Scripts/create_org_chart.sql) — thay 3 file Excel vẽ tay (FTY / OFFICE / PRODUCTION).
// Ai xem sơ đồ nào (yêu cầu HR):
//   - HR / Admin: tất cả. Expat: sơ đồ toàn nhà máy (FTY) + sơ đồ khớp bộ phận / phạm vi của mình.
//   - Quản lý / thư ký (có phạm vi HR_USERS_DEPT): sơ đồ khớp bộ phận / line / nhóm của hồ sơ HOẶC phạm vi được phân quyền.
//   - Công nhân (không có phạm vi): chỉ khi HR bật HR_ORG_CONFIG.WORKER_VIEW, chỉ sơ đồ khớp bộ phận / line / nhóm của mình.
//   Khớp = HR_ORG_CHART_SCOPE cùng DEPTCD, LINECD / WORKCD trống (tất cả) hoặc bằng nhau. OFFICE STAFF gắn theo line nên
//   "staff line của ai người đó xem". Sơ đồ FTY chỉ HR / Admin / Expat.
// Quản lý / thư ký đề xuất sửa (HR_ORG_CHANGE) -> HR duyệt mới đổi sơ đồ. Tên / ảnh / đã nghỉ lấy từ ECM100.
[ApiController]
[Route("apiHR/[controller]")]
public class OrgChartController : ControllerBase
{
    private readonly OracleService _db;
    private readonly NotificationHelper _noti;
    private readonly IWebHostEnvironment _env;
    private readonly IConfiguration _cfg;
    public OrgChartController(OracleService db, NotificationHelper noti, IWebHostEnvironment env, IConfiguration cfg)
    { _db = db; _noti = noti; _env = env; _cfg = cfg; }

    // Thông báo (mẫu ORG_PROPOSE / ORG_DECIDED ở /NotiTemplate — HR tắt mẫu = không gửi). Ngoài Production chỉ gửi cho
    // OrgChart:NotifyTestEmpCds (local dùng chung DB thật -> không báo người thật). Lỗi không chặn thao tác chính.
    private async Task NotifyAsync(string key, IEnumerable<string> targets, Dictionary<string, string> ph, int chartId, string by, Dictionary<string, string>? phEn = null)
    {
        try
        {
            if (!await _noti.IsTemplateActiveAsync(key)) return;
            var allow = (_cfg["OrgChart:NotifyTestEmpCds"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
            var (title, body, titleEn, bodyEn) = await _noti.GetTemplateAsync(key, ph, phEn);
            foreach (var t in targets.Distinct())
            {
                if (!_env.IsProduction() && !allow.Contains(t)) continue;
                await _noti.SendNotificationAsync(new SendNotificationRequest
                {
                    TITLE = title, BODY = body, TITLE_EN = titleEn, BODY_EN = bodyEn,
                    NOTI_TYPE = "EMPCD", TARGET_VAL = t, LINK_ACTION = $"ORGCHART:{chartId}", CREATED_BY = by
                });
            }
        }
        catch (Exception ex) { Console.Error.WriteLine($"[OrgChart] thông báo {key} lỗi: {ex.Message}"); }
    }

    // NV có vai trò HR (role chính hoặc role phòng), đang hoạt động — người nhận đề xuất mới
    private async Task<List<string>> HrEmpcdsAsync() => await _db.ExecuteQueryAsync(@"
        SELECT U.EMPCD FROM HRMS.HR_USERS U
          LEFT JOIN HRMS.HR_ROLES R ON R.ID = U.ROLE_ID
          LEFT JOIN HRMS.HR_DEPT_ROLES DR ON DR.ID = U.DEPT_ROLE_ID
         WHERE U.IS_ACTIVE = 1 AND (R.ROLE_NAME = 'HR' OR DR.ROLE_NAME = 'HR')",
        r => r["EMPCD"].ToString()!);

    private static bool MissingTable(Exception ex) => ex is OracleException oe && oe.Number == 942;

    // ── Người xem: vai trò + có phạm vi phân quyền không ──────────────────────────────────────────
    private record Viewer(string Empcd, bool IsHr, bool IsExpat, bool HasScope);

    private async Task<Viewer?> GetViewerAsync(string? empcd)
    {
        if (string.IsNullOrWhiteSpace(empcd)) return null;
        empcd = empcd.Trim();
        var roles = await DeptRoleHelper.GetRoleNamesAsync(_db, empcd);
        bool hasScope = (await _db.ExecuteQueryAsync("SELECT COUNT(*) C FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :E AND ROWNUM = 1",
            r => Convert.ToInt32(r["C"]), new OracleParameter("E", empcd))).FirstOrDefault() > 0;
        return new Viewer(empcd, roles.Contains("HR") || roles.Contains("Admin"), roles.Contains("Expat"), hasScope);
    }

    private async Task<bool> WorkerViewOnAsync()
    {
        try
        {
            return (await _db.ExecuteQueryAsync("SELECT WORKER_VIEW FROM HRMS.HR_ORG_CONFIG WHERE ID = 1",
                r => Convert.ToInt32(r["WORKER_VIEW"]))).FirstOrDefault() == 1;
        }
        catch { return false; }
    }

    // Mệnh đề lọc sơ đồ người xem được (alias C = HR_ORG_CHART). null = xem tất cả.
    private async Task<(string? sql, List<OracleParameter> ps, bool none)> VisibleFilterAsync(Viewer v)
    {
        var ps = new List<OracleParameter>();
        if (v.IsHr) return (null, ps, false);
        bool useScope = v.HasScope || v.IsExpat;
        if (!useScope && !await WorkerViewOnAsync()) return ("", ps, true);   // công nhân, HR chưa bật
        // X = bộ phận / line / nhóm của hồ sơ (+ phạm vi phân quyền với quản lý / thư ký / Expat)
        string xSql = "SELECT DEPTCD, LINECD, WORKCD FROM HRMS.ECM100 WHERE EMPCD = :VE1"
                    + (useScope ? " UNION ALL SELECT DEPTCD, LINECD, WORKCD FROM HRMS.HR_USERS_DEPT WHERE EMPCD = :VE2" : "");
        ps.Add(new OracleParameter("VE1", v.Empcd));
        if (useScope) ps.Add(new OracleParameter("VE2", v.Empcd));
        string match = $@"EXISTS (SELECT 1 FROM HRMS.HR_ORG_CHART_SCOPE S, ({xSql}) X
                                   WHERE S.CHART_ID = C.ID AND S.DEPTCD = X.DEPTCD
                                     AND (S.LINECD IS NULL OR X.LINECD IS NULL OR S.LINECD = X.LINECD)
                                     AND (S.WORKCD IS NULL OR X.WORKCD IS NULL OR S.WORKCD = X.WORKCD))";
        string sql = v.IsExpat ? $"(C.KIND = 'FTY' OR {match})" : $"(C.KIND <> 'FTY' AND {match})";
        return (sql, ps, false);
    }

    // GET apiHR/OrgChart/charts?empcd= — danh sách sơ đồ người này xem được
    [HttpGet("charts")]
    public async Task<IActionResult> GetCharts(string empcd)
    {
        try
        {
            var v = await GetViewerAsync(empcd);
            if (v == null) return Ok(new { success = false, message = "Chưa đăng nhập" });
            var (filter, ps, none) = await VisibleFilterAsync(v);
            bool canPropose = v.HasScope || v.IsHr;
            if (none) return Ok(new { success = true, ready = true, data = Array.Empty<object>(), workerOff = true, isHr = v.IsHr, canPropose });
            var rows = await _db.ExecuteQueryAsync($@"
                SELECT C.ID, C.CHART_KEY, C.NAME, C.KIND, C.REVISION_NO, C.REVISED_DT,
                       (SELECT COUNT(*) FROM HRMS.HR_ORG_NODE N WHERE N.CHART_ID = C.ID AND N.IS_ACTIVE = 1 AND N.NODE_TYPE <> 'GROUP') NODES,
                       (SELECT COUNT(*) FROM HRMS.HR_ORG_CHANGE G WHERE G.CHART_ID = C.ID AND G.STATUS = 'PENDING') PENDING,
                       (SELECT COUNT(*) FROM HRMS.HR_ORG_NODE N LEFT JOIN HRMS.ECM100 E ON E.EMPCD = N.EMPCD
                         WHERE N.CHART_ID = C.ID AND N.IS_ACTIVE = 1 AND N.EMPCD IS NOT NULL AND NVL(E.JEAJIKGB, 'N') <> 'Y') RESIGNED,
                       C.IS_ACTIVE
                  FROM HRMS.HR_ORG_CHART C
                 WHERE {(v.IsHr ? "1 = 1" : "C.IS_ACTIVE = 1")} {(filter == null ? "" : "AND " + filter)}
                 ORDER BY C.SORT_ORDER, C.NAME",
                r => new
                {
                    id = Convert.ToInt32(r["ID"]), key = r["CHART_KEY"].ToString(), name = r["NAME"].ToString(), kind = r["KIND"].ToString(),
                    revision = Convert.ToInt32(r["REVISION_NO"]),
                    revisedDt = r["REVISED_DT"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["REVISED_DT"]),
                    nodes = Convert.ToInt32(r["NODES"]), pending = Convert.ToInt32(r["PENDING"]),
                    resigned = Convert.ToInt32(r["RESIGNED"]), active = Convert.ToInt32(r["IS_ACTIVE"]) == 1
                }, ps.ToArray());
            // sơ đồ "của mình" = khớp bộ phận / line của hồ sơ (để trang mở sẵn)
            var mine = await _db.ExecuteQueryAsync(@"
                SELECT C.ID FROM HRMS.HR_ORG_CHART C
                 WHERE C.IS_ACTIVE = 1 AND C.KIND <> 'FTY' AND EXISTS (
                       SELECT 1 FROM HRMS.HR_ORG_CHART_SCOPE S, HRMS.ECM100 E
                        WHERE S.CHART_ID = C.ID AND E.EMPCD = :E AND S.DEPTCD = E.DEPTCD
                          AND (S.LINECD IS NULL OR S.LINECD = E.LINECD) AND (S.WORKCD IS NULL OR S.WORKCD = E.WORKCD))
                 ORDER BY C.SORT_ORDER",
                r => Convert.ToInt32(r["ID"]), new OracleParameter("E", v.Empcd));
            return Ok(new { success = true, ready = true, data = rows, mineId = mine.FirstOrDefault(), isHr = v.IsHr, canPropose });
        }
        catch (Exception ex) when (MissingTable(ex)) { return Ok(new { success = true, ready = false, data = Array.Empty<object>() }); }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    private async Task<bool> CanSeeChartAsync(Viewer v, int chartId)
    {
        var (filter, ps, none) = await VisibleFilterAsync(v);
        if (none) return false;
        ps.Add(new OracleParameter("CID", chartId));
        return (await _db.ExecuteQueryAsync($"SELECT COUNT(*) N FROM HRMS.HR_ORG_CHART C WHERE C.ID = :CID {(v.IsHr ? "" : "AND C.IS_ACTIVE = 1")} {(filter == null ? "" : "AND " + filter)}",
            r => Convert.ToInt32(r["N"]), ps.ToArray())).FirstOrDefault() > 0;
    }

    // GET apiHR/OrgChart/chart?id=&empcd= — 1 sơ đồ + các hộp (tên / chức vụ / còn làm lấy từ hồ sơ)
    [HttpGet("chart")]
    public async Task<IActionResult> GetChart(int id, string empcd)
    {
        try
        {
            var v = await GetViewerAsync(empcd);
            if (v == null) return Ok(new { success = false, message = "Chưa đăng nhập" });
            if (!await CanSeeChartAsync(v, id)) return Ok(new { success = false, message = "Bạn không có quyền xem sơ đồ này" });
            var chart = (await _db.ExecuteQueryAsync("SELECT ID, CHART_KEY, NAME, KIND, REVISION_NO, REVISED_DT, REVISED_BY FROM HRMS.HR_ORG_CHART WHERE ID = :ID",
                r => new
                {
                    id = Convert.ToInt32(r["ID"]), key = r["CHART_KEY"].ToString(), name = r["NAME"].ToString(), kind = r["KIND"].ToString(),
                    revision = Convert.ToInt32(r["REVISION_NO"]),
                    revisedDt = r["REVISED_DT"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["REVISED_DT"]),
                    revisedBy = r["REVISED_BY"] == DBNull.Value ? null : r["REVISED_BY"].ToString()
                }, new OracleParameter("ID", id))).FirstOrDefault();
            var nodes = await _db.ExecuteQueryAsync(@"
                SELECT N.ID, N.PARENT_ID, N.NODE_TYPE, N.LEVEL_NAME, N.TITLE, N.EMPCD, N.SORT_ORDER,
                       E.CNAME, E.JEAJIKGB, NVL(JK.VNFNM, JK.ENGFNM) POSITION_NAME,
                       (SELECT COUNT(*) FROM HRMS.HR_ORG_CHANGE G WHERE G.NODE_ID = N.ID AND G.STATUS = 'PENDING') PENDING
                  FROM HRMS.HR_ORG_NODE N
                  LEFT JOIN HRMS.ECM100 E ON E.EMPCD = N.EMPCD
                  LEFT JOIN HRMS.SAD100 JK ON JK.CODETP = 'E103' AND JK.CODEID = E.JIKWICD
                 WHERE N.CHART_ID = :ID AND N.IS_ACTIVE = 1
                 ORDER BY N.SORT_ORDER, N.ID",
                r => new
                {
                    id = Convert.ToInt32(r["ID"]),
                    parentId = r["PARENT_ID"] == DBNull.Value ? (int?)null : Convert.ToInt32(r["PARENT_ID"]),
                    type = r["NODE_TYPE"].ToString(),
                    level = r["LEVEL_NAME"] == DBNull.Value ? null : r["LEVEL_NAME"].ToString(),
                    title = r["TITLE"] == DBNull.Value ? null : r["TITLE"].ToString(),
                    empcd = r["EMPCD"] == DBNull.Value ? null : r["EMPCD"].ToString(),
                    name = r["CNAME"] == DBNull.Value ? null : r["CNAME"].ToString(),                  // font VNI (web dùng .vni-font)
                    nameU = HR_api.Tpm.VniConverter.ToUnicode(r["CNAME"] == DBNull.Value ? null : r["CNAME"].ToString()),
                    position = r["POSITION_NAME"] == DBNull.Value ? null : r["POSITION_NAME"].ToString(),
                    // có mã mà không thấy trong hồ sơ hoặc đã nghỉ việc -> hộp đỏ, quản lý báo sửa
                    resigned = r["EMPCD"] != DBNull.Value && (r["JEAJIKGB"] == DBNull.Value || r["JEAJIKGB"].ToString() != "Y"),
                    sort = Convert.ToInt32(r["SORT_ORDER"]),
                    pending = Convert.ToInt32(r["PENDING"])
                }, new OracleParameter("ID", id));
            // gợi ý ô "Cấp bậc" khi sửa / đề xuất: các cấp đang dùng trên mọi sơ đồ (gõ thống nhất, khỏi mỗi người một kiểu)
            var levels = await _db.ExecuteQueryAsync(@"
                SELECT LEVEL_NAME FROM HRMS.HR_ORG_NODE WHERE IS_ACTIVE = 1 AND LEVEL_NAME IS NOT NULL
                 GROUP BY LEVEL_NAME ORDER BY COUNT(*) DESC", r => r["LEVEL_NAME"].ToString()!);
            return Ok(new { success = true, chart, nodes, levels, canPropose = v.HasScope || v.IsHr, isHr = v.IsHr });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // ── Công tắc công nhân xem ────────────────────────────────────────────────────────────────────
    [HttpGet("config")]
    public async Task<IActionResult> GetConfig()
    {
        try { return Ok(new { success = true, workerView = await WorkerViewOnAsync() }); }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    public class SetConfigBody { public bool WorkerView { get; set; } public string? Actor { get; set; } }

    [HttpPost("set-config")]
    public async Task<IActionResult> SetConfig([FromBody] SetConfigBody b)
    {
        try
        {
            var v = await GetViewerAsync(b.Actor);
            if (v == null || !v.IsHr) return Ok(new { success = false, message = "Chỉ HR được đổi" });
            await _db.ExecuteNonQueryAsync("UPDATE HRMS.HR_ORG_CONFIG SET WORKER_VIEW = :W, UPDATED_BY = :U, UPDATED_DT = SYSDATE WHERE ID = 1",
                new OracleParameter("W", b.WorkerView ? 1 : 0), new OracleParameter("U", v.Empcd));
            return Ok(new { success = true });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // ── Đề xuất sửa (quản lý / thư ký / HR) ──────────────────────────────────────────────────────
    // ADD_GROUP (26/12/2026): thư ký / quản lý đề xuất thêm hộp Nhóm (Division / Section…) dưới 1 hộp — cần ALTER CHK_HR_ORG_CHANGE_ACT (note.txt)
    private static readonly string[] Actions = { "CHANGE_EMP", "SET_VACANT", "EDIT_TITLE", "ADD", "ADD_GROUP", "REMOVE", "OTHER" };

    public class ProposeBody
    {
        public int ChartId { get; set; } public int? NodeId { get; set; } public string? Action { get; set; }
        public string? NewEmpcd { get; set; } public string? NewLevel { get; set; } public string? NewTitle { get; set; }
        public string? Note { get; set; } public string? ReqBy { get; set; }
    }

    [HttpPost("propose")]
    public async Task<IActionResult> Propose([FromBody] ProposeBody b)
    {
        try
        {
            var v = await GetViewerAsync(b.ReqBy);
            if (v == null || !(v.HasScope || v.IsHr)) return Ok(new { success = false, message = "Chỉ quản lý / thư ký được đề xuất sửa" });
            if (!await CanSeeChartAsync(v, b.ChartId)) return Ok(new { success = false, message = "Bạn không có quyền với sơ đồ này" });
            string act = (b.Action ?? "").Trim().ToUpperInvariant();
            if (!Actions.Contains(act)) return Ok(new { success = false, message = "Thao tác không hợp lệ" });
            if (act != "OTHER" && b.NodeId == null) return Ok(new { success = false, message = "Chưa chọn vị trí" });
            if (b.NodeId != null && (await _db.ExecuteQueryAsync("SELECT COUNT(*) N FROM HRMS.HR_ORG_NODE WHERE ID = :N AND CHART_ID = :C AND IS_ACTIVE = 1",
                    r => Convert.ToInt32(r["N"]), new OracleParameter("N", b.NodeId), new OracleParameter("C", b.ChartId))).FirstOrDefault() == 0)
                return Ok(new { success = false, message = "Vị trí không còn trên sơ đồ" });
            string? emp = string.IsNullOrWhiteSpace(b.NewEmpcd) ? null : b.NewEmpcd.Trim();
            if (act == "CHANGE_EMP" && emp == null) return Ok(new { success = false, message = "Nhập mã NV mới" });
            if (emp != null && (await _db.ExecuteQueryAsync("SELECT COUNT(*) N FROM HRMS.ECM100 WHERE EMPCD = :E AND JEAJIKGB = 'Y'",
                    r => Convert.ToInt32(r["N"]), new OracleParameter("E", emp))).FirstOrDefault() == 0)
                return Ok(new { success = false, message = $"Không tìm thấy NV đang làm mã {emp}" });
            if (act == "OTHER" && string.IsNullOrWhiteSpace(b.Note)) return Ok(new { success = false, message = "Ghi nội dung cần sửa" });
            if (act == "ADD_GROUP")
            {
                if (string.IsNullOrWhiteSpace(b.NewTitle)) return Ok(new { success = false, message = "Nhập tên Division / nhóm" });
                emp = null;   // hộp nhóm không gắn người
            }
            if (b.NodeId != null && act is ("CHANGE_EMP" or "SET_VACANT")
                && (await _db.ExecuteQueryAsync("SELECT NODE_TYPE FROM HRMS.HR_ORG_NODE WHERE ID = :N", r => r["NODE_TYPE"].ToString(),
                        new OracleParameter("N", b.NodeId))).FirstOrDefault() == "GROUP")
                return Ok(new { success = false, message = "Hộp nhóm (khối / phòng / khu vực) không gắn người — dùng \"Thêm vị trí bên dưới\"" });
            try
            {
                await _db.ExecuteNonQueryAsync(@"
                    INSERT INTO HRMS.HR_ORG_CHANGE (CHART_ID, NODE_ID, ACTION, NEW_EMPCD, NEW_LEVEL, NEW_TITLE, NOTE, REQ_BY)
                    VALUES (:C, :N, :A, :E, :L, :T, :NT, :R)",
                    new OracleParameter("C", b.ChartId), new OracleParameter("N", (object?)b.NodeId ?? DBNull.Value), new OracleParameter("A", act),
                    new OracleParameter("E", (object?)emp ?? DBNull.Value),
                    new OracleParameter("L", OracleDbType.NVarchar2) { Value = (object?)Cut(b.NewLevel, 60) ?? DBNull.Value },
                    new OracleParameter("T", OracleDbType.NVarchar2) { Value = (object?)Cut(b.NewTitle, 200) ?? DBNull.Value },
                    new OracleParameter("NT", OracleDbType.NVarchar2) { Value = (object?)Cut(b.Note, 1000) ?? DBNull.Value },
                    new OracleParameter("R", v.Empcd));
            }
            catch (Exception ex) when (act == "ADD_GROUP" && ex.Message.Contains("ORA-02290"))
            {
                return Ok(new { success = false, message = "Chức năng thêm Division chưa bật trên máy chủ (chờ IT cập nhật DB)" });
            }
            var chartName = (await _db.ExecuteQueryAsync("SELECT NAME FROM HRMS.HR_ORG_CHART WHERE ID = :C", r => r["NAME"].ToString()!,
                new OracleParameter("C", b.ChartId))).FirstOrDefault() ?? "";
            await NotifyAsync("ORG_PROPOSE", await HrEmpcdsAsync(), new Dictionary<string, string>
                { ["chartName"] = chartName, ["empName"] = HR_api.Tpm.VniConverter.ToUnicode(await _noti.GetEmpNameAsync(v.Empcd)), ["empCd"] = v.Empcd }, b.ChartId, v.Empcd);
            return Ok(new { success = true, message = "Đã gửi đề xuất, chờ HR duyệt" });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    private static string? Cut(string? s, int n) { s = s?.Trim(); return string.IsNullOrEmpty(s) ? null : (s.Length > n ? s[..n] : s); }

    // GET apiHR/OrgChart/changes?status=PENDING&empcd= — HR xem hàng chờ (người thường chỉ thấy đề xuất của mình)
    [HttpGet("changes")]
    public async Task<IActionResult> GetChanges(string empcd, string? status = "PENDING", int? chartId = null)
    {
        try
        {
            var v = await GetViewerAsync(empcd);
            if (v == null) return Ok(new { success = false, message = "Chưa đăng nhập" });
            var ps = new List<OracleParameter>();
            string w = "WHERE 1 = 1";
            if (!string.IsNullOrWhiteSpace(status)) { w += " AND G.STATUS = :ST"; ps.Add(new OracleParameter("ST", status.Trim().ToUpperInvariant())); }
            if (chartId != null) { w += " AND G.CHART_ID = :CI"; ps.Add(new OracleParameter("CI", chartId)); }
            if (!v.IsHr) { w += " AND G.REQ_BY = :RB"; ps.Add(new OracleParameter("RB", v.Empcd)); }
            var rows = await _db.ExecuteQueryAsync($@"
                SELECT * FROM (
                    SELECT G.ID, G.CHART_ID, C.NAME CHART_NAME, G.NODE_ID, G.ACTION, G.NEW_EMPCD, G.NEW_LEVEL, G.NEW_TITLE, G.NOTE,
                           G.REQ_BY, G.REQ_DT, G.STATUS, G.DECIDED_BY, G.DECIDED_DT, G.HR_NOTE,
                           N.LEVEL_NAME CUR_LEVEL, N.TITLE CUR_TITLE, N.EMPCD CUR_EMPCD, N.NODE_TYPE CUR_TYPE,
                           EC.CNAME CUR_NAME, EN.CNAME NEW_NAME, ER.CNAME REQ_NAME
                      FROM HRMS.HR_ORG_CHANGE G
                      JOIN HRMS.HR_ORG_CHART C ON C.ID = G.CHART_ID
                      LEFT JOIN HRMS.HR_ORG_NODE N ON N.ID = G.NODE_ID
                      LEFT JOIN HRMS.ECM100 EC ON EC.EMPCD = N.EMPCD
                      LEFT JOIN HRMS.ECM100 EN ON EN.EMPCD = G.NEW_EMPCD
                      LEFT JOIN HRMS.ECM100 ER ON ER.EMPCD = G.REQ_BY
                     {w}
                     ORDER BY G.REQ_DT DESC
                ) WHERE ROWNUM <= 300",
                r => new
                {
                    id = Convert.ToInt32(r["ID"]), chartId = Convert.ToInt32(r["CHART_ID"]), chartName = r["CHART_NAME"].ToString(),
                    nodeId = r["NODE_ID"] == DBNull.Value ? (int?)null : Convert.ToInt32(r["NODE_ID"]), action = r["ACTION"].ToString(),
                    newEmpcd = S(r["NEW_EMPCD"]), newName = U(r["NEW_NAME"]), newLevel = S(r["NEW_LEVEL"]), newTitle = S(r["NEW_TITLE"]), note = S(r["NOTE"]),
                    reqBy = r["REQ_BY"].ToString(), reqName = U(r["REQ_NAME"]), reqDt = Convert.ToDateTime(r["REQ_DT"]), status = r["STATUS"].ToString(),
                    decidedBy = S(r["DECIDED_BY"]), decidedDt = r["DECIDED_DT"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["DECIDED_DT"]), hrNote = S(r["HR_NOTE"]),
                    curLevel = S(r["CUR_LEVEL"]), curTitle = S(r["CUR_TITLE"]), curEmpcd = S(r["CUR_EMPCD"]), curType = S(r["CUR_TYPE"]), curName = U(r["CUR_NAME"])
                }, ps.ToArray());
            return Ok(new { success = true, data = rows });
        }
        catch (Exception ex) when (MissingTable(ex)) { return Ok(new { success = true, data = Array.Empty<object>() }); }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    private static string? S(object v) => v == DBNull.Value ? null : v?.ToString();
    private static string? U(object v) => HR_api.Tpm.VniConverter.ToUnicode(S(v));   // tên ECM100 (font VNI) -> Unicode

    public class DecideBody { public int Id { get; set; } public bool Approve { get; set; } public string? HrNote { get; set; } public string? Actor { get; set; } }

    // POST apiHR/OrgChart/decide — HR duyệt (áp vào sơ đồ, tăng số lần sửa) hoặc từ chối
    [HttpPost("decide")]
    public async Task<IActionResult> Decide([FromBody] DecideBody b)
    {
        try
        {
            var v = await GetViewerAsync(b.Actor);
            if (v == null || !v.IsHr) return Ok(new { success = false, message = "Chỉ HR được duyệt" });
            await using var tx = await _db.BeginTransactionAsync();
            var g = (await _db.ExecuteQueryAsync(tx, @"
                SELECT CHART_ID, NODE_ID, ACTION, NEW_EMPCD, NEW_LEVEL, NEW_TITLE, STATUS, REQ_BY FROM HRMS.HR_ORG_CHANGE WHERE ID = :ID FOR UPDATE",
                r => new
                {
                    Chart = Convert.ToInt32(r["CHART_ID"]), Node = r["NODE_ID"] == DBNull.Value ? (int?)null : Convert.ToInt32(r["NODE_ID"]),
                    Act = r["ACTION"].ToString()!, Emp = S(r["NEW_EMPCD"]), Lvl = S(r["NEW_LEVEL"]), Ttl = S(r["NEW_TITLE"]), St = r["STATUS"].ToString(),
                    ReqBy = r["REQ_BY"].ToString()!
                }, new OracleParameter("ID", b.Id))).FirstOrDefault();
            if (g == null) return Ok(new { success = false, message = "Không tìm thấy đề xuất" });
            if (g.St != "PENDING") return Ok(new { success = false, message = "Đề xuất đã được xử lý" });
            if (b.Approve)
            {
                if (g.Node != null && (await _db.ExecuteQueryAsync(tx, "SELECT COUNT(*) N FROM HRMS.HR_ORG_NODE WHERE ID = :N AND CHART_ID = :C AND IS_ACTIVE = 1",
                        r => Convert.ToInt32(r["N"]), new OracleParameter("N", g.Node), new OracleParameter("C", g.Chart))).FirstOrDefault() == 0)
                    return Ok(new { success = false, message = "Vị trí này đã bị xoá khỏi sơ đồ — hãy từ chối đề xuất" });
                if (g.Emp != null && (await _db.ExecuteQueryAsync(tx, "SELECT COUNT(*) N FROM HRMS.ECM100 WHERE EMPCD = :E AND JEAJIKGB = 'Y'",
                        r => Convert.ToInt32(r["N"]), new OracleParameter("E", g.Emp))).FirstOrDefault() == 0)
                    return Ok(new { success = false, message = $"NV {g.Emp} không còn làm việc — hãy từ chối đề xuất" });
                await ApplyAsync(tx, g.Chart, g.Node, g.Act, g.Emp, g.Lvl, g.Ttl, v.Empcd);
                await BumpRevisionAsync(tx, g.Chart, v.Empcd);
            }
            await _db.ExecuteNonQueryAsync(tx, @"
                UPDATE HRMS.HR_ORG_CHANGE SET STATUS = :S, DECIDED_BY = :U, DECIDED_DT = SYSDATE, HR_NOTE = :N WHERE ID = :ID",
                new OracleParameter("S", b.Approve ? "APPLIED" : "REJECTED"), new OracleParameter("U", v.Empcd),
                new OracleParameter("N", OracleDbType.NVarchar2) { Value = (object?)Cut(b.HrNote, 500) ?? DBNull.Value },
                new OracleParameter("ID", b.Id));
            await tx.CommitAsync();
            var chartName = (await _db.ExecuteQueryAsync("SELECT NAME FROM HRMS.HR_ORG_CHART WHERE ID = :C", r => r["NAME"].ToString()!,
                new OracleParameter("C", g.Chart))).FirstOrDefault() ?? "";
            await NotifyAsync("ORG_DECIDED", new[] { g.ReqBy }, new Dictionary<string, string>
                { ["chartName"] = chartName, ["result"] = b.Approve ? "đã được duyệt" : "bị từ chối", ["hrNote"] = string.IsNullOrWhiteSpace(b.HrNote) ? "" : " HR: " + b.HrNote.Trim() }, g.Chart, v.Empcd,
                new Dictionary<string, string> { ["chartName"] = chartName, ["result"] = b.Approve ? "approved" : "rejected", ["hrNote"] = string.IsNullOrWhiteSpace(b.HrNote) ? "" : " HR: " + b.HrNote.Trim() });
            return Ok(new { success = true });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // Áp 1 thay đổi vào sơ đồ (dùng cho duyệt đề xuất)
    private async Task ApplyAsync(OracleTxScope tx, int chartId, int? nodeId, string act, string? emp, string? lvl, string? ttl, string actor)
    {
        switch (act)
        {
            case "CHANGE_EMP":
                await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_ORG_NODE SET EMPCD = :E, NODE_TYPE = 'PERSON', UPDT_ID = :U, UPDT_DT = SYSDATE WHERE ID = :N",
                    new OracleParameter("E", emp), new OracleParameter("U", actor), new OracleParameter("N", nodeId));
                if (lvl != null || ttl != null) await EditTitleAsync(tx, nodeId!.Value, lvl, ttl, actor);
                break;
            case "SET_VACANT":
                await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_ORG_NODE SET EMPCD = NULL, NODE_TYPE = 'VACANT', UPDT_ID = :U, UPDT_DT = SYSDATE WHERE ID = :N",
                    new OracleParameter("U", actor), new OracleParameter("N", nodeId));
                break;
            case "EDIT_TITLE":
                await EditTitleAsync(tx, nodeId!.Value, lvl, ttl, actor);
                break;
            case "ADD":
                await _db.ExecuteNonQueryAsync(tx, @"
                    INSERT INTO HRMS.HR_ORG_NODE (CHART_ID, PARENT_ID, NODE_TYPE, LEVEL_NAME, TITLE, EMPCD, SORT_ORDER, UPDT_ID)
                    VALUES (:C, :P, :T, :L, :TT, :E,
                            NVL((SELECT MAX(SORT_ORDER) + 1 FROM HRMS.HR_ORG_NODE WHERE CHART_ID = :C2 AND PARENT_ID = :P2), 0), :U)",
                    new OracleParameter("C", chartId), new OracleParameter("P", nodeId), new OracleParameter("T", emp == null ? "VACANT" : "PERSON"),
                    new OracleParameter("L", OracleDbType.NVarchar2) { Value = (object?)lvl ?? DBNull.Value },
                    new OracleParameter("TT", OracleDbType.NVarchar2) { Value = (object?)ttl ?? DBNull.Value },
                    new OracleParameter("E", (object?)emp ?? DBNull.Value),
                    new OracleParameter("C2", chartId), new OracleParameter("P2", nodeId), new OracleParameter("U", actor));
                break;
            case "ADD_GROUP":
                // cấp bậc: theo đề xuất, không ghi thì lấy theo các nhóm cùng cấp trên (vd Division / Section), không có thì "Division"
                var grpLvl = lvl ?? (await _db.ExecuteQueryAsync(tx, @"
                        SELECT LEVEL_NAME FROM (SELECT LEVEL_NAME, COUNT(*) N FROM HRMS.HR_ORG_NODE
                         WHERE PARENT_ID = :P AND NODE_TYPE = 'GROUP' AND IS_ACTIVE = 1 AND LEVEL_NAME IS NOT NULL GROUP BY LEVEL_NAME ORDER BY N DESC) WHERE ROWNUM = 1",
                        r => r["LEVEL_NAME"]?.ToString(), new OracleParameter("P", nodeId))).FirstOrDefault() ?? "Division";
                await _db.ExecuteNonQueryAsync(tx, @"
                    INSERT INTO HRMS.HR_ORG_NODE (CHART_ID, PARENT_ID, NODE_TYPE, LEVEL_NAME, TITLE, EMPCD, SORT_ORDER, UPDT_ID)
                    VALUES (:C, :P, 'GROUP', :L, :TT, NULL,
                            NVL((SELECT MAX(SORT_ORDER) + 1 FROM HRMS.HR_ORG_NODE WHERE CHART_ID = :C2 AND PARENT_ID = :P2), 0), :U)",
                    new OracleParameter("C", chartId), new OracleParameter("P", nodeId),
                    new OracleParameter("L", OracleDbType.NVarchar2) { Value = grpLvl },
                    new OracleParameter("TT", OracleDbType.NVarchar2) { Value = (object?)ttl ?? DBNull.Value },
                    new OracleParameter("C2", chartId), new OracleParameter("P2", nodeId), new OracleParameter("U", actor));
                break;
            case "REMOVE":
                await RemoveNodeAsync(tx, nodeId!.Value, actor);
                break;
            // OTHER: HR tự sửa tay theo ghi chú, duyệt chỉ để đánh dấu đã xử lý
        }
    }

    private async Task EditTitleAsync(OracleTxScope tx, int nodeId, string? lvl, string? ttl, string actor) =>
        await _db.ExecuteNonQueryAsync(tx, @"
            UPDATE HRMS.HR_ORG_NODE SET LEVEL_NAME = NVL(:L, LEVEL_NAME), TITLE = NVL(:T, TITLE), UPDT_ID = :U, UPDT_DT = SYSDATE WHERE ID = :N",
            new OracleParameter("L", OracleDbType.NVarchar2) { Value = (object?)lvl ?? DBNull.Value },
            new OracleParameter("T", OracleDbType.NVarchar2) { Value = (object?)ttl ?? DBNull.Value },
            new OracleParameter("U", actor), new OracleParameter("N", nodeId));

    // Bỏ 1 hộp: ẩn hộp, các hộp con chuyển lên cấp trên của nó (không mất người bên dưới)
    private async Task RemoveNodeAsync(OracleTxScope tx, int nodeId, string actor)
    {
        await _db.ExecuteNonQueryAsync(tx, @"
            UPDATE HRMS.HR_ORG_NODE SET PARENT_ID = (SELECT PARENT_ID FROM HRMS.HR_ORG_NODE WHERE ID = :N1), UPDT_ID = :U, UPDT_DT = SYSDATE
             WHERE PARENT_ID = :N2 AND IS_ACTIVE = 1",
            new OracleParameter("N1", nodeId), new OracleParameter("U", actor), new OracleParameter("N2", nodeId));
        await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_ORG_NODE SET IS_ACTIVE = 0, UPDT_ID = :U, UPDT_DT = SYSDATE WHERE ID = :N",
            new OracleParameter("U", actor), new OracleParameter("N", nodeId));
    }

    // Nhóm "Chưa xếp chỗ" (tạo khi nhập Excel) hết người thì tự ẩn — sau khi nhập hoặc HR kéo người cuối cùng ra
    private async Task HideEmptyUnplacedAsync(OracleTxScope tx, int chartId, string actor) =>
        await _db.ExecuteNonQueryAsync(tx, @"
            UPDATE HRMS.HR_ORG_NODE G SET G.IS_ACTIVE = 0, G.UPDT_ID = :U, G.UPDT_DT = SYSDATE
             WHERE G.CHART_ID = :C AND G.IS_ACTIVE = 1 AND G.NODE_TYPE = 'GROUP' AND G.PARENT_ID IS NULL AND G.TITLE = :T
               AND NOT EXISTS (SELECT 1 FROM HRMS.HR_ORG_NODE N WHERE N.PARENT_ID = G.ID AND N.IS_ACTIVE = 1)",
            new OracleParameter("U", actor), new OracleParameter("C", chartId), new OracleParameter("T", OracleDbType.NVarchar2) { Value = UnplacedTitle });

    // Mọi thao tác sửa sơ đồ đều đi qua đây -> dọn luôn nhóm "Chưa xếp chỗ" đã hết người (kéo thả / sửa / xoá / nhập)
    private async Task BumpRevisionAsync(OracleTxScope tx, int chartId, string actor)
    {
        await HideEmptyUnplacedAsync(tx, chartId, actor);
        await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_ORG_CHART SET REVISION_NO = REVISION_NO + 1, REVISED_DT = SYSDATE, REVISED_BY = :U WHERE ID = :C",
            new OracleParameter("U", actor), new OracleParameter("C", chartId));
    }

    // ── HR sửa trực tiếp 1 hộp (không qua đề xuất) ───────────────────────────────────────────────
    public class NodeBody
    {
        public int ChartId { get; set; } public int? Id { get; set; } public int? ParentId { get; set; } public string? Type { get; set; }
        public string? Level { get; set; } public string? Title { get; set; } public string? Empcd { get; set; } public int? Sort { get; set; }
        public bool Delete { get; set; } public string? Actor { get; set; }
    }

    [HttpPost("node-save")]
    public async Task<IActionResult> SaveNode([FromBody] NodeBody b)
    {
        try
        {
            var v = await GetViewerAsync(b.Actor);
            if (v == null || !v.IsHr) return Ok(new { success = false, message = "Chỉ HR được sửa trực tiếp" });
            string type = (b.Type ?? "PERSON").ToUpperInvariant();
            if (type is not ("PERSON" or "VACANT" or "GROUP")) return Ok(new { success = false, message = "Loại hộp không hợp lệ" });
            string? emp = type == "PERSON" && !string.IsNullOrWhiteSpace(b.Empcd) ? b.Empcd.Trim() : null;
            if (emp != null && (await _db.ExecuteQueryAsync("SELECT COUNT(*) N FROM HRMS.ECM100 WHERE EMPCD = :E", r => Convert.ToInt32(r["N"]),
                    new OracleParameter("E", emp))).FirstOrDefault() == 0)
                return Ok(new { success = false, message = $"Không tìm thấy mã NV {emp}" });
            await using var tx = await _db.BeginTransactionAsync();
            async Task<bool> InChart(int nid) => (await _db.ExecuteQueryAsync(tx,
                "SELECT COUNT(*) N FROM HRMS.HR_ORG_NODE WHERE ID = :N AND CHART_ID = :C AND IS_ACTIVE = 1",
                r => Convert.ToInt32(r["N"]), new OracleParameter("N", nid), new OracleParameter("C", b.ChartId))).FirstOrDefault() > 0;
            if (b.Id != null && !await InChart(b.Id.Value)) return Ok(new { success = false, message = "Hộp không thuộc sơ đồ này" });
            if (!b.Delete && b.ParentId != null && !await InChart(b.ParentId.Value)) return Ok(new { success = false, message = "Cấp trên phải nằm trong cùng sơ đồ" });
            if (b.Delete && b.Id != null) await RemoveNodeAsync(tx, b.Id.Value, v.Empcd);
            else if (b.Id != null)
            {
                // không cho tự làm cha của chính mình / của con cháu mình
                if (b.ParentId != null && await IsDescendantAsync(tx, b.ParentId.Value, b.Id.Value))
                    return Ok(new { success = false, message = "Không thể đặt cấp trên là chính hộp này hoặc hộp bên dưới nó" });
                await _db.ExecuteNonQueryAsync(tx, @"
                    UPDATE HRMS.HR_ORG_NODE SET PARENT_ID = :P, NODE_TYPE = :T, LEVEL_NAME = :L, TITLE = :TT, EMPCD = :E,
                           SORT_ORDER = NVL(:S, SORT_ORDER), UPDT_ID = :U, UPDT_DT = SYSDATE
                     WHERE ID = :ID AND CHART_ID = :C",
                    new OracleParameter("P", (object?)b.ParentId ?? DBNull.Value), new OracleParameter("T", type),
                    new OracleParameter("L", OracleDbType.NVarchar2) { Value = (object?)Cut(b.Level, 60) ?? DBNull.Value },
                    new OracleParameter("TT", OracleDbType.NVarchar2) { Value = (object?)Cut(b.Title, 200) ?? DBNull.Value },
                    new OracleParameter("E", (object?)emp ?? DBNull.Value), new OracleParameter("S", (object?)b.Sort ?? DBNull.Value),
                    new OracleParameter("U", v.Empcd), new OracleParameter("ID", b.Id), new OracleParameter("C", b.ChartId));
            }
            var outId = new OracleParameter("OUT_ID", OracleDbType.Decimal, System.Data.ParameterDirection.Output);
            if (b.Id == null && !b.Delete)
                await _db.ExecuteNonQueryAsync(tx, @"
                    INSERT INTO HRMS.HR_ORG_NODE (CHART_ID, PARENT_ID, NODE_TYPE, LEVEL_NAME, TITLE, EMPCD, SORT_ORDER, UPDT_ID)
                    VALUES (:C, :P, :T, :L, :TT, :E, NVL(:S, 0), :U) RETURNING ID INTO :OUT_ID",
                    new OracleParameter("C", b.ChartId), new OracleParameter("P", (object?)b.ParentId ?? DBNull.Value), new OracleParameter("T", type),
                    new OracleParameter("L", OracleDbType.NVarchar2) { Value = (object?)Cut(b.Level, 60) ?? DBNull.Value },
                    new OracleParameter("TT", OracleDbType.NVarchar2) { Value = (object?)Cut(b.Title, 200) ?? DBNull.Value },
                    new OracleParameter("E", (object?)emp ?? DBNull.Value), new OracleParameter("S", (object?)b.Sort ?? DBNull.Value),
                    new OracleParameter("U", v.Empcd), outId);
            await BumpRevisionAsync(tx, b.ChartId, v.Empcd);
            await tx.CommitAsync();
            int? newId = outId.Value is Oracle.ManagedDataAccess.Types.OracleDecimal od && !od.IsNull ? (int)od.Value : null;
            return Ok(new { success = true, id = newId ?? b.Id });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    public class DeleteManyBody { public int ChartId { get; set; } public List<int>? Ids { get; set; } public string? Actor { get; set; } }

    // POST apiHR/OrgChart/node-delete-many — HR xoá nhiều hộp 1 lần (yêu cầu 22/12/2026). Mỗi hộp xử lý y như "Xoá hộp":
    // ẩn hộp, cấp dưới chuyển lên cấp trên của nó (không mất ai). Chọn cả cha lẫn con thì con lên tiếp cấp trên còn lại.
    // Cả lượt chung 1 transaction + 1 lần tăng số lần sửa sơ đồ.
    [HttpPost("node-delete-many")]
    public async Task<IActionResult> DeleteNodes([FromBody] DeleteManyBody b)
    {
        try
        {
            var v = await GetViewerAsync(b.Actor);
            if (v == null || !v.IsHr) return Ok(new { success = false, message = "Chỉ HR được xoá hộp" });
            var ids = (b.Ids ?? new()).Distinct().ToList();
            if (ids.Count == 0) return Ok(new { success = false, message = "Chưa chọn hộp nào" });
            await using var tx = await _db.BeginTransactionAsync();
            int n = 0;
            foreach (var id in ids)
            {
                bool inChart = (await _db.ExecuteQueryAsync(tx,
                    "SELECT COUNT(*) N FROM HRMS.HR_ORG_NODE WHERE ID = :N AND CHART_ID = :C AND IS_ACTIVE = 1",
                    r => Convert.ToInt32(r["N"]), new OracleParameter("N", id), new OracleParameter("C", b.ChartId))).FirstOrDefault() > 0;
                if (!inChart) continue;
                await RemoveNodeAsync(tx, id, v.Empcd);
                n++;
            }
            if (n == 0) return Ok(new { success = false, message = "Các hộp đã chọn không còn trong sơ đồ này" });
            await BumpRevisionAsync(tx, b.ChartId, v.Empcd);
            await tx.CommitAsync();
            return Ok(new { success = true, deleted = n, message = $"Đã xoá {n} hộp" });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // ── Thao tác nhanh cho HR (22/12/2026: HR báo thêm / sửa / chuyển khó) ───────────────────────────────

    public class AddRow { public string? Empcd { get; set; } public string? Level { get; set; } public string? Title { get; set; } }
    public class AddManyBody { public int ChartId { get; set; } public int? ParentId { get; set; } public List<AddRow>? Rows { get; set; } public bool Commit { get; set; } public string? Actor { get; set; } }

    // POST apiHR/OrgChart/node-add-many — thêm 1 hoặc nhiều người làm cấp dưới của ParentId (dán danh sách cả tổ / ô thêm nhanh).
    // Commit=false: chỉ tra tên + báo lỗi từng dòng để HR xem trước; Commit=true: thêm hết (chỉ khi không dòng nào lỗi), xếp cuối nhóm.
    // Dòng không có mã = vị trí trống (giữ cấp bậc / chức năng).
    [HttpPost("node-add-many")]
    public async Task<IActionResult> AddNodes([FromBody] AddManyBody b)
    {
        try
        {
            var v = await GetViewerAsync(b.Actor);
            if (v == null || !v.IsHr) return Ok(new { success = false, message = "Chỉ HR được sửa trực tiếp" });
            var rows = (b.Rows ?? new()).Select(r => new AddRow { Empcd = r.Empcd?.Trim(), Level = Cut(r.Level?.Trim(), 60), Title = Cut(r.Title?.Trim(), 200) })
                                        .Where(r => !string.IsNullOrEmpty(r.Empcd) || !string.IsNullOrEmpty(r.Level) || !string.IsNullOrEmpty(r.Title)).ToList();
            if (rows.Count == 0) return Ok(new { success = false, message = "Chưa có dòng nào" });
            if (rows.Count > 300) return Ok(new { success = false, message = "Tối đa 300 dòng mỗi lần" });

            // tên + đang làm của các mã (IN tối đa 1000 -> chia 500)
            var info = new Dictionary<string, (string? Name, bool Active)>();
            foreach (var chunk in rows.Where(r => !string.IsNullOrEmpty(r.Empcd)).Select(r => r.Empcd!).Distinct().Chunk(500))
            {
                var ps = chunk.Select((e, i) => new OracleParameter($"E{i}", e)).ToArray();
                foreach (var x in await _db.ExecuteQueryAsync($"SELECT EMPCD, CNAME, JEAJIKGB FROM HRMS.ECM100 WHERE EMPCD IN ({string.Join(",", ps.Select(p => ":" + p.ParameterName))})",
                             r => (E: r["EMPCD"].ToString()!, N: U(r["CNAME"]), A: S(r["JEAJIKGB"]) == "Y"), ps))
                    info[x.E] = (x.N, x.A);
            }
            var inChartNow = (await _db.ExecuteQueryAsync("SELECT EMPCD FROM HRMS.HR_ORG_NODE WHERE CHART_ID = :C AND IS_ACTIVE = 1 AND EMPCD IS NOT NULL",
                r => r["EMPCD"].ToString()!, new OracleParameter("C", b.ChartId))).ToHashSet();
            var seen = new HashSet<string>();
            var result = rows.Select((r, i) =>
            {
                string? err = null, warn = null; string? name = null;
                if (!string.IsNullOrEmpty(r.Empcd))
                {
                    if (!info.TryGetValue(r.Empcd, out var x)) err = "Không có mã NV này";
                    else { name = x.Name; if (!x.Active) warn = "NV đã nghỉ việc"; }
                    if (!seen.Add(r.Empcd)) err ??= "Mã bị lặp trong danh sách";
                    else if (inChartNow.Contains(r.Empcd)) warn = (warn == null ? "" : warn + "; ") + "Đã có trong sơ đồ này";
                }
                return new { row = i + 1, empcd = r.Empcd, name, level = r.Level, title = r.Title, error = err, warning = warn };
            }).ToList();
            int errs = result.Count(x => x.error != null);
            if (!b.Commit) return Ok(new { success = true, committed = false, errors = errs, data = result });
            if (errs > 0) return Ok(new { success = false, message = $"Còn {errs} dòng lỗi — sửa rồi thêm lại", data = result });

            await using var tx = await _db.BeginTransactionAsync();
            if (b.ParentId != null && (await _db.ExecuteQueryAsync(tx, "SELECT COUNT(*) N FROM HRMS.HR_ORG_NODE WHERE ID = :N AND CHART_ID = :C AND IS_ACTIVE = 1",
                    r => Convert.ToInt32(r["N"]), new OracleParameter("N", b.ParentId), new OracleParameter("C", b.ChartId))).FirstOrDefault() == 0)
                return Ok(new { success = false, message = "Cấp trên không thuộc sơ đồ này" });
            int sort = (await _db.ExecuteQueryAsync(tx, $"SELECT NVL(MAX(SORT_ORDER), -10) M FROM HRMS.HR_ORG_NODE WHERE CHART_ID = :C AND IS_ACTIVE = 1 AND {(b.ParentId == null ? "PARENT_ID IS NULL" : "PARENT_ID = :P")}",
                r => Convert.ToInt32(r["M"]), b.ParentId == null ? new[] { new OracleParameter("C", b.ChartId) } : new[] { new OracleParameter("C", b.ChartId), new OracleParameter("P", b.ParentId) })).FirstOrDefault();
            var ids = new List<int>();
            foreach (var r in rows)
            {
                sort += 10;
                var outId = new OracleParameter("OUT_ID", OracleDbType.Decimal, System.Data.ParameterDirection.Output);
                await _db.ExecuteNonQueryAsync(tx, @"
                    INSERT INTO HRMS.HR_ORG_NODE (CHART_ID, PARENT_ID, NODE_TYPE, LEVEL_NAME, TITLE, EMPCD, SORT_ORDER, UPDT_ID)
                    VALUES (:C, :P, :T, :L, :TT, :E, :S, :U) RETURNING ID INTO :OUT_ID",
                    new OracleParameter("C", b.ChartId), new OracleParameter("P", (object?)b.ParentId ?? DBNull.Value),
                    new OracleParameter("T", string.IsNullOrEmpty(r.Empcd) ? "VACANT" : "PERSON"),
                    new OracleParameter("L", OracleDbType.NVarchar2) { Value = (object?)r.Level ?? DBNull.Value },
                    new OracleParameter("TT", OracleDbType.NVarchar2) { Value = (object?)r.Title ?? DBNull.Value },
                    new OracleParameter("E", string.IsNullOrEmpty(r.Empcd) ? DBNull.Value : r.Empcd), new OracleParameter("S", sort),
                    new OracleParameter("U", v.Empcd), outId);
                if (outId.Value is Oracle.ManagedDataAccess.Types.OracleDecimal od && !od.IsNull) ids.Add((int)od.Value);
            }
            await BumpRevisionAsync(tx, b.ChartId, v.Empcd);
            await tx.CommitAsync();
            return Ok(new { success = true, committed = true, ids, message = $"Đã thêm {ids.Count} hộp" });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // ── Nhập Excel sơ đồ theo DANH SÁCH NGƯỜI (viết lại 25/12/2026) ─────────────────────────────────────────────
    // Bản 24/12 (mỗi hộp 1 dòng, cấp trên = STT dòng, cột "Mã hộp", file = toàn bộ sơ đồ) quá dễ hỏng: HR không biết Mã hộp,
    // dán danh sách đè cột A–G, để trống STT cấp trên -> lưu là PHẲNG cả sơ đồ + gán nhầm hộp (file P1 của HR 25/12).
    // Giờ chỉ đọc theo MÃ NV: Mã NV · Mã NV cấp trên (tuỳ chọn) · Cấp bậc · Chức năng · Xoá (X).
    //  - Người đã có trong sơ đồ: ô trống = giữ như cũ; có Mã NV cấp trên khác hiện tại -> chuyển xuống dưới người đó.
    //  - Người mới: có cấp trên -> vào dưới cấp trên; không -> nhóm "Chưa xếp chỗ" (HR kéo thả trên sơ đồ).
    //  - KHÔNG tự ẩn ai vắng mặt trong file; chỉ ẩn dòng ghi X (cấp dưới của người bị ẩn lên cấp trên kế tiếp).
    //  - Hộp Trống / Nhóm không có trong file -> giữ nguyên. Commit chỉ khi hết lỗi + sơ đồ chưa đổi từ lúc xem trước.
    //  - 26/12/2026 cột "Nhóm / Division": người vào hộp Nhóm cùng tên ngay dưới cấp trên (cấp trên trong file, hoặc cấp trên
    //    hiện tại nếu để trống); cấp trên đó chưa có nhóm tên này -> TẠO hộp Nhóm mới. Ô trống = giữ như cũ.
    public class ImportRow
    {
        public int RowNo { get; set; } public string? Empcd { get; set; } public string? Boss { get; set; }
        public string? Level { get; set; } public string? Title { get; set; } public bool Delete { get; set; }
        public string? Group { get; set; }
    }
    public class ImportBody { public int ChartId { get; set; } public int? FileChartId { get; set; } public List<ImportRow>? Rows { get; set; }
        public bool Commit { get; set; } public int? Revision { get; set; } public string? Actor { get; set; } }

    const string UnplacedTitle = "Chưa xếp chỗ";

    [HttpPost("node-import")]
    public async Task<IActionResult> ImportNodes([FromBody] ImportBody b)
    {
        try
        {
            var v = await GetViewerAsync(b.Actor);
            if (v == null || !v.IsHr) return Ok(new { success = false, message = "Chỉ HR được nhập sơ đồ" });
            if (b.FileChartId != null && b.FileChartId != b.ChartId)
            {
                var other = (await _db.ExecuteQueryAsync("SELECT NAME FROM HRMS.HR_ORG_CHART WHERE ID = :C", r => r["NAME"].ToString(),
                    new OracleParameter("C", b.FileChartId))).FirstOrDefault();
                return Ok(new { success = false, message = $"File này tải từ sơ đồ “{other ?? "khác"}” — mở đúng sơ đồ đó rồi nhập, hoặc tải mẫu của sơ đồ đang mở" });
            }
            var chartRev = (await _db.ExecuteQueryAsync("SELECT REVISION_NO FROM HRMS.HR_ORG_CHART WHERE ID = :C", r => (int?)Convert.ToInt32(r["REVISION_NO"]),
                new OracleParameter("C", b.ChartId))).FirstOrDefault();
            if (chartRev == null) return Ok(new { success = false, message = "Không tìm thấy sơ đồ" });

            var rows = (b.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.Empcd)).Select(r => new ImportRow
            {
                RowNo = r.RowNo, Empcd = r.Empcd!.Trim(), Boss = string.IsNullOrWhiteSpace(r.Boss) ? null : r.Boss.Trim(),
                Level = Cut(r.Level, 60), Title = Cut(r.Title, 200), Delete = r.Delete, Group = Cut(r.Group, 200)
            }).ToList();
            if (rows.Count == 0) return Ok(new { success = false, message = "File không có dòng nào có Mã NV" });
            if (rows.Count > 3000) return Ok(new { success = false, message = "Tối đa 3.000 dòng mỗi lần nhập" });

            // hộp đang có
            var cur = (await _db.ExecuteQueryAsync(@"
                SELECT N.ID, N.PARENT_ID, N.NODE_TYPE, N.LEVEL_NAME, N.TITLE, N.EMPCD, N.SORT_ORDER, E.CNAME
                  FROM HRMS.HR_ORG_NODE N LEFT JOIN HRMS.ECM100 E ON E.EMPCD = N.EMPCD
                 WHERE N.CHART_ID = :C AND N.IS_ACTIVE = 1 ORDER BY N.SORT_ORDER, N.ID",
                r => new
                {
                    Id = Convert.ToInt32(r["ID"]), Parent = r["PARENT_ID"] == DBNull.Value ? (int?)null : Convert.ToInt32(r["PARENT_ID"]),
                    Type = r["NODE_TYPE"].ToString()!, Level = S(r["LEVEL_NAME"]), Title = S(r["TITLE"]), Empcd = S(r["EMPCD"]),
                    Sort = Convert.ToInt32(r["SORT_ORDER"]), Name = U(r["CNAME"])
                }, new OracleParameter("C", b.ChartId))).ToDictionary(x => x.Id);
            // cấp trên "thật" của 1 hộp = người gần nhất phía trên (bỏ qua hộp Trống / Nhóm)
            string? EffBoss(int id)
            {
                var p = cur[id].Parent; int guard = 0;
                while (p is int pid && cur.TryGetValue(pid, out var pn) && guard++ < 200)
                {
                    if (pn.Type == "PERSON" && !string.IsNullOrEmpty(pn.Empcd)) return pn.Empcd;
                    p = pn.Parent;
                }
                return null;
            }
            // hộp người gần nhất phía trên ("root" nếu không có) và hộp Nhóm gần nhất trước khi gặp người đó
            string PersonKeyAbove(int id)
            {
                var p = cur[id].Parent; int guard = 0;
                while (p is int pid && cur.TryGetValue(pid, out var pn) && guard++ < 200)
                {
                    if (pn.Type == "PERSON" && !string.IsNullOrEmpty(pn.Empcd)) return "n" + pid;
                    p = pn.Parent;
                }
                return "root";
            }
            int? GroupAbove(int id)
            {
                var p = cur[id].Parent; int guard = 0;
                while (p is int pid && cur.TryGetValue(pid, out var pn) && guard++ < 200)
                {
                    if (pn.Type == "PERSON" && !string.IsNullOrEmpty(pn.Empcd)) return null;
                    if (pn.Type == "GROUP") return pid;
                    p = pn.Parent;
                }
                return null;
            }
            static string GNorm(string? g) => System.Text.RegularExpressions.Regex.Replace((g ?? "").Trim(), @"\s+", " ").ToUpperInvariant();
            string GName(int gid) => cur[gid].Title ?? cur[gid].Level ?? "";
            var boxesOf = cur.Values.Where(c => c.Type == "PERSON" && !string.IsNullOrEmpty(c.Empcd))
                             .GroupBy(c => c.Empcd!).ToDictionary(g => g.Key, g => g.Select(c => c.Id).ToList());

            // tên + đang làm; Excel hay rớt số 0 đầu -> thử bản đệm đủ 8 số
            static string Pad(string e) => e.All(char.IsDigit) && e.Length < 8 ? e.PadLeft(8, '0') : e;
            var info = new Dictionary<string, (string? Name, bool Active)>();
            var codes = rows.SelectMany(r => new[] { r.Empcd!, Pad(r.Empcd!), r.Boss ?? "", Pad(r.Boss ?? "") }).Where(x => x != "").Distinct().ToList();
            foreach (var chunk in codes.Chunk(500))
            {
                var ps = chunk.Select((e, k) => new OracleParameter($"E{k}", e)).ToArray();
                foreach (var x in await _db.ExecuteQueryAsync($"SELECT EMPCD, CNAME, JEAJIKGB FROM HRMS.ECM100 WHERE EMPCD IN ({string.Join(",", ps.Select(q => ":" + q.ParameterName))})",
                             r => (E: r["EMPCD"].ToString()!, N: U(r["CNAME"]), A: S(r["JEAJIKGB"]) == "Y"), ps))
                    info[x.E] = (x.N, x.A);
            }
            string Norm(string e) => info.ContainsKey(e) ? e : info.ContainsKey(Pad(e)) ? Pad(e) : boxesOf.ContainsKey(Pad(e)) ? Pad(e) : e;

            // từng dòng -> hộp (khóa: "n{id}" hộp cũ, "w{emp}" hộp mới)
            var used = new Dictionary<string, int>();   // emp -> số dòng đã khớp (1 người đứng nhiều hộp: dòng thứ k khớp hộp thứ k)
            var res = new List<(ImportRow R, string Emp, string? Name, string? BossEmp, string? BossName, int? Keep, string Key, string? Err, string? Warn)>();
            var fileEmps = rows.Where(r => !r.Delete).Select(r => Norm(r.Empcd!)).ToHashSet();
            // người được ghi làm cấp trên của ai đó trong file (người mới không ghi cấp trên mà là sếp -> đặt trên cùng, không vào "Chưa xếp chỗ")
            var fileBosses = rows.Where(r => !r.Delete && !string.IsNullOrWhiteSpace(r.Boss)).Select(r => Norm(r.Boss!)).ToHashSet();
            bool chartEmpty = !boxesOf.Any();
            foreach (var r in rows)
            {
                string emp = Norm(r.Empcd!); string? err = null, warn = null, name = null;
                if (info.TryGetValue(emp, out var me)) { name = me.Name; if (!me.Active) warn = "NV đã nghỉ việc"; }
                else if (!boxesOf.ContainsKey(emp)) err = $"Không có mã NV {r.Empcd}";
                string? boss = r.Boss == null ? null : Norm(r.Boss); string? bossName = null;
                if (boss != null)
                {
                    if (boss == emp) err ??= "Cấp trên là chính người này";
                    else if (!boxesOf.ContainsKey(boss) && !fileEmps.Contains(boss)) err ??= $"Cấp trên {r.Boss} không có trong sơ đồ / file";
                    bossName = info.TryGetValue(boss, out var bi) ? bi.Name : null;
                }
                int k = used.GetValueOrDefault(emp); used[emp] = k + 1;
                int? keep = boxesOf.TryGetValue(emp, out var bx) && k < bx.Count ? bx[k] : null;
                if (k > 0 && keep == null) warn = (warn == null ? "" : warn + "; ") + "Mã NV này có 2 dòng trong file — sẽ thêm 1 hộp nữa cho người này (xoá bớt 1 dòng nếu gõ trùng)";
                if (r.Delete && keep == null) warn = (warn == null ? "" : warn + "; ") + "Không có trong sơ đồ — bỏ qua cột Xoá";
                res.Add((r, emp, name, boss, bossName, keep, keep is int kid ? "n" + kid : "w" + emp + "#" + k, err, warn));
            }

            // hộp "Chưa xếp chỗ" có sẵn?
            int? unplacedId = cur.Values.Where(c => c.Type == "GROUP" && c.Parent == null && c.Title == UnplacedTitle).Select(c => (int?)c.Id).FirstOrDefault();
            // hộp đích của 1 mã NV cấp trên: hộp cũ đầu tiên, hoặc hộp mới của người đó trong file
            string? TargetKey(string bossEmp) =>
                boxesOf.TryGetValue(bossEmp, out var bb) ? "n" + bb[0] : res.Where(x => x.Emp == bossEmp && x.Keep == null && !x.R.Delete).Select(x => x.Key).FirstOrDefault();

            // hành động + cha mới (để kiểm vòng lặp)
            var finalParent = cur.Values.ToDictionary(c => "n" + c.Id, c => c.Parent is int pp ? "n" + pp : null);

            // hộp Nhóm theo (hộp cấp trên, tên): có sẵn -> "n{id}"; chưa có -> khóa "g{cấp trên}|{tên}", tạo lúc lưu
            var curGroups = cur.Values.Where(c => c.Type == "GROUP" && !(c.Parent == null && c.Title == UnplacedTitle)).ToList();
            var newGroups = new Dictionary<string, (string? ParentKey, string Title, string Level)>();
            string GroupKey(string bossKey, string name)
            {
                var hit = curGroups.FirstOrDefault(c => PersonKeyAbove(c.Id) == bossKey && GNorm(c.Title ?? c.Level) == GNorm(name));
                if (hit != null) return "n" + hit.Id;
                var key = "g" + bossKey + "|" + GNorm(name);
                if (!newGroups.ContainsKey(key))
                {
                    // cấp bậc hộp mới: theo các nhóm cùng cấp trên (vd Division / Section), không có thì "Division"
                    var lvl = curGroups.Where(c => PersonKeyAbove(c.Id) == bossKey && !string.IsNullOrEmpty(c.Level) && !string.IsNullOrEmpty(c.Title))
                                       .GroupBy(c => c.Level!).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "Division";
                    newGroups[key] = (bossKey == "root" ? null : bossKey, name.Trim(), lvl);
                    finalParent[key] = bossKey == "root" ? null : bossKey;
                }
                return key;
            }
            // "Tên (mã)" của hộp người: hộp cũ hoặc người mới trong file
            string BossLabel(string key) => key.StartsWith("n") && cur.TryGetValue(int.Parse(key[1..]), out var bn)
                ? $"{bn.Name ?? bn.Empcd} {bn.Empcd}".Trim()
                : res.Where(r => r.Key == key).Select(r => $"{r.Name ?? r.Emp} {r.Emp}".Trim()).FirstOrDefault() ?? key;
            string GroupLabel(string key) => key.StartsWith("g") ? $"nhóm mới “{newGroups[key].Title}”" : $"nhóm “{GName(int.Parse(key[1..]))}”";
            var acts = new List<(int I, string Action, string? NewParentKey, bool Unplaced, string? Change)>();
            for (int i = 0; i < res.Count; i++)
            {
                var x = res[i];
                if (x.Err != null) { acts.Add((i, "", null, false, null)); continue; }
                if (x.R.Delete) { acts.Add((i, x.Keep != null ? "remove" : "same", null, false, null)); continue; }
                string? np = x.BossEmp != null ? TargetKey(x.BossEmp) : null;
                if (x.Keep is int id)
                {
                    var c = cur[id]; var ch = new List<string>();
                    // khác chữ hoa/thường hoặc khoảng trắng thừa ("PROD SUPERVISOR" / "Prod Supervisor") = như cũ, không tính là sửa
                    static bool Same(string? a, string? b) => string.Equals(System.Text.RegularExpressions.Regex.Replace((a ?? "").Trim(), @"\s+", " "),
                                                                            System.Text.RegularExpressions.Regex.Replace((b ?? "").Trim(), @"\s+", " "), StringComparison.OrdinalIgnoreCase);
                    bool lvlCh = x.R.Level != null && !Same(x.R.Level, c.Level), ttlCh = x.R.Title != null && !Same(x.R.Title, c.Title);
                    if (lvlCh) ch.Add($"Cấp bậc: {c.Level ?? "—"} → {x.R.Level}");
                    if (ttlCh) ch.Add($"Chức năng: {c.Title ?? "—"} → {x.R.Title}");
                    if (!lvlCh || !ttlCh) res[i] = x = x with { R = new ImportRow { RowNo = x.R.RowNo, Empcd = x.R.Empcd, Boss = x.R.Boss, Delete = x.R.Delete, Group = x.R.Group,
                                                                                     Level = lvlCh ? x.R.Level : null, Title = ttlCh ? x.R.Title : null } };
                    bool move = x.BossEmp != null && x.BossEmp != EffBoss(id);
                    string? newPar = np;
                    if (move) ch.Insert(0, $"Cấp trên: {EffBoss(id) ?? "—"} → {x.BossEmp}");
                    if (x.R.Group != null)
                    {
                        var gk = GroupKey(move ? np! : PersonKeyAbove(id), x.R.Group);
                        if (move || !(GroupAbove(id) is int cg && "n" + cg == gk))
                        {
                            ch.Insert(move ? 1 : 0, $"Vào {GroupLabel(gk)}" + (!move && GroupAbove(id) is int og ? $" (đang ở “{GName(og)}”)" : ""));
                            move = true; newPar = gk;
                        }
                    }
                    if (move) finalParent["n" + id] = newPar;
                    acts.Add((i, move ? "move" : ch.Count > 0 ? "edit" : "same", move ? newPar : null, false, ch.Count > 0 ? string.Join(" · ", ch) : null));
                }
                else
                {
                    // không ghi cấp trên: là sếp của người khác trong file / sơ đồ đang trống -> hộp trên cùng; còn lại -> "Chưa xếp chỗ"
                    bool top = np == null && (fileBosses.Contains(x.Emp) || chartEmpty);
                    bool unpl = np == null && !top;
                    string? gNote = null;
                    if (x.R.Group != null)
                    {
                        if (np != null) { np = GroupKey(np, x.R.Group); gNote = $"Vào {GroupLabel(np)}"; }
                        else res[i] = x = x with { Warn = (x.Warn == null ? "" : x.Warn + "; ") + "Có ghi Nhóm nhưng không ghi Mã NV cấp trên — không biết nhóm nằm dưới ai, bỏ qua cột Nhóm" };
                    }
                    finalParent[x.Key] = np ?? (top ? null : "unplaced");
                    acts.Add((i, "add", np, unpl, unpl ? "Vào nhóm “Chưa xếp chỗ” — kéo vào đúng chỗ trên sơ đồ" : top ? "Đặt ở trên cùng sơ đồ" : gNote));
                }
            }
            // ẩn hộp: cấp dưới lên cấp trên của hộp bị ẩn
            foreach (var a in acts.Where(a => a.Action == "remove"))
            {
                var key = "n" + res[a.I].Keep; var up = finalParent.GetValueOrDefault(key);
                foreach (var kv in finalParent.Where(kv => kv.Value == key).ToList()) finalParent[kv.Key] = up;
                finalParent.Remove(key);
            }
            // vòng lặp cấp trên (A dưới B, B dưới A)
            for (int a = 0; a < acts.Count; a++)
            {
                if (acts[a].Action is not ("move" or "add")) continue;
                // chỉ báo dòng NẰM TRONG vòng lặp (đi lên lại gặp chính nó); dòng chỉ đi ngang qua vòng lặp của người khác thì không
                var start = res[acts[a].I].Key; var seen = new HashSet<string>(); var p = finalParent.GetValueOrDefault(start); bool loop = false;
                while (p != null && p != "unplaced" && finalParent.ContainsKey(p) && seen.Add(p)) { if (p == start) { loop = true; break; } p = finalParent[p]; }
                if (loop) { var x = res[acts[a].I]; res[acts[a].I] = x with { Err = "Cấp trên bị vòng lặp (người này đang là cấp trên của cấp trên mới)" }; acts[a] = (acts[a].I, "", null, false, null); }
            }

            var data = acts.Select(a => { var x = res[a.I]; return new
            {
                // hiển thị đúng giá trị trong file (x.R đã bỏ phần trùng hiện tại để lúc lưu không ghi đè)
                row = x.R.RowNo, empcd = x.Emp, name = x.Name, boss = x.BossEmp, bossName = x.BossName, level = rows[a.I].Level, title = rows[a.I].Title, group = rows[a.I].Group,
                action = x.Err == null ? a.Action : null, change = a.Change, error = x.Err, warning = x.Warn
            }; }).ToList();
            int errs = data.Count(x => x.error != null);
            // chỉ tạo nhóm mới còn người vào (dòng lỗi / vòng lặp đã bỏ)
            var usedGroups = acts.Where(a => res[a.I].Err == null && a.Action is "add" or "move" && a.NewParentKey != null && a.NewParentKey.StartsWith("g"))
                                 .Select(a => a.NewParentKey!).ToHashSet();
            foreach (var k in newGroups.Keys.Where(k => !usedGroups.Contains(k)).ToList()) newGroups.Remove(k);
            var summary = new
            {
                add = data.Count(x => x.action == "add"), edit = data.Count(x => x.action == "edit"), move = data.Count(x => x.action == "move"),
                same = data.Count(x => x.action == "same"), remove = data.Count(x => x.action == "remove"), errors = errs,
                warnings = data.Count(x => x.warning != null), unplaced = acts.Count(a => a.Unplaced && res[a.I].Err == null),
                newGroups = newGroups.Values.Select(g => g.ParentKey == null ? g.Title : $"{g.Title} (dưới {BossLabel(g.ParentKey)})").ToList(),
                untouched = cur.Values.Count(c => c.Type == "PERSON" && !string.IsNullOrEmpty(c.Empcd) && !res.Any(x => x.Keep == c.Id))
            };
            if (!b.Commit) return Ok(new { success = true, committed = false, revision = chartRev, summary, data });
            if (errs > 0) return Ok(new { success = false, message = $"Còn {errs} dòng lỗi — sửa file rồi nhập lại", summary, data });
            if (b.Revision != null && b.Revision != chartRev)
                return Ok(new { success = false, message = "Sơ đồ vừa được sửa sau lúc xem trước — bấm Xem trước lại rồi lưu" });

            await using var tx = await _db.BeginTransactionAsync();
            var maxSort = cur.Values.GroupBy(c => c.Parent ?? 0).ToDictionary(g => g.Key, g => g.Max(c => c.Sort));
            int NextSort(int? parent) { var k = parent ?? 0; var s2 = maxSort.GetValueOrDefault(k, -10) + 10; maxSort[k] = s2; return s2; }
            async Task<int> Insert(int? parent, string type, string? emp, string? lvl, string? ttl)
            {
                var outId = new OracleParameter("OUT_ID", OracleDbType.Decimal, System.Data.ParameterDirection.Output);
                await _db.ExecuteNonQueryAsync(tx, @"
                    INSERT INTO HRMS.HR_ORG_NODE (CHART_ID, PARENT_ID, NODE_TYPE, LEVEL_NAME, TITLE, EMPCD, SORT_ORDER, UPDT_ID)
                    VALUES (:C, :P, :T, :L, :TT, :E, :S, :U) RETURNING ID INTO :OUT_ID",
                    new OracleParameter("C", b.ChartId), new OracleParameter("P", (object?)parent ?? DBNull.Value), new OracleParameter("T", type),
                    OracleNv(lvl)("L"), OracleNv(ttl)("TT"), new OracleParameter("E", (object?)emp ?? DBNull.Value), new OracleParameter("S", NextSort(parent)),
                    new OracleParameter("U", v.Empcd), outId);
                return (int)((Oracle.ManagedDataAccess.Types.OracleDecimal)outId.Value).Value;
            }
            var idOf = cur.Keys.ToDictionary(id => "n" + id, id => id);
            // thêm hộp mới: cấp trên trước, cấp dưới sau (cấp trên cũng có thể là người mới trong file).
            // Nhóm "Chưa xếp chỗ" tạo SAU các hộp khác để nằm cuối sơ đồ.
            var pending = acts.Where(a => a.Action == "add").ToList(); int added = 0;
            var pendingGroups = newGroups.ToList(); int groupsAdded = 0;
            for (int pass = 0; (pending.Count > 0 || pendingGroups.Count > 0) && pass < 50; pass++)
            {
                // nhóm mới trước (cấp trên của nhóm có thể là người mới trong file -> chờ người đó được tạo ở vòng trước)
                foreach (var g in pendingGroups.ToList())
                {
                    int? gp = null;
                    if (g.Value.ParentKey != null) { if (!idOf.TryGetValue(g.Value.ParentKey, out var gpid)) continue; gp = gpid; }
                    idOf[g.Key] = await Insert(gp, "GROUP", null, g.Value.Level, g.Value.Title);
                    pendingGroups.Remove(g); groupsAdded++;
                }
                if (pending.All(a => a.Unplaced) && unplacedId == null)
                    unplacedId = await Insert(null, "GROUP", null, null, UnplacedTitle);
                foreach (var a in pending.ToList())
                {
                    int? parent;
                    if (a.Unplaced) { if (unplacedId == null) continue; parent = unplacedId; }
                    else if (a.NewParentKey == null) parent = null;   // hộp trên cùng
                    else if (idOf.TryGetValue(a.NewParentKey, out var pid)) parent = pid;
                    else continue;
                    var x = res[a.I];
                    idOf[x.Key] = await Insert(parent, "PERSON", x.Emp, x.R.Level, x.R.Title);
                    pending.Remove(a); added++;
                }
            }
            // nhóm mới mà cấp trên là người được CHUYỂN (không phải thêm) đã có sẵn idOf -> vòng trên đã tạo; còn sót thì báo
            if (pendingGroups.Count > 0) throw new Exception("Không tạo được nhóm: " + string.Join(", ", pendingGroups.Select(g => g.Value.Title)));
            int moved = 0, edited = 0;
            foreach (var a in acts.Where(a => a.Action is "move" or "edit"))
            {
                var x = res[a.I]; int id = x.Keep!.Value;
                int? newParent = a.Action == "move" && a.NewParentKey != null ? idOf[a.NewParentKey] : cur[id].Parent;
                bool mv = a.Action == "move";
                await _db.ExecuteNonQueryAsync(tx, $@"
                    UPDATE HRMS.HR_ORG_NODE SET {(mv ? "PARENT_ID = :P, SORT_ORDER = :S, " : "")}LEVEL_NAME = NVL(:L, LEVEL_NAME), TITLE = NVL(:TT, TITLE),
                           UPDT_ID = :U, UPDT_DT = SYSDATE WHERE ID = :ID AND CHART_ID = :C",
                    (mv ? new[] { new OracleParameter("P", (object?)newParent ?? DBNull.Value), new OracleParameter("S", NextSort(newParent)) } : Array.Empty<OracleParameter>())
                    .Concat(new[] { OracleNv(x.R.Level)("L"), OracleNv(x.R.Title)("TT"), new OracleParameter("U", v.Empcd), new OracleParameter("ID", id), new OracleParameter("C", b.ChartId) }).ToArray());
                if (mv) moved++; else edited++;
            }
            int removedN = 0;
            foreach (var a in acts.Where(a => a.Action == "remove")) { await RemoveNodeAsync(tx, res[a.I].Keep!.Value, v.Empcd); removedN++; }
            await BumpRevisionAsync(tx, b.ChartId, v.Empcd);
            await tx.CommitAsync();
            return Ok(new { success = true, committed = true,
                message = $"Đã nhập: thêm {added}, chuyển {moved}, sửa {edited}, ẩn {removedN}" + (groupsAdded > 0 ? $", tạo {groupsAdded} nhóm mới" : "") + (summary.unplaced > 0 ? $" — {summary.unplaced} người ở nhóm “{UnplacedTitle}”, kéo vào đúng chỗ" : "") });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    private static Func<string, OracleParameter> OracleNv(string? v) => n => new OracleParameter(n, OracleDbType.NVarchar2) { Value = (object?)v ?? DBNull.Value };

    public class PlaceBody { public int ChartId { get; set; } public int Id { get; set; } public int? ParentId { get; set; } public int? BeforeId { get; set; } public string? Actor { get; set; } }

    // POST apiHR/OrgChart/node-place — kéo thả: đặt hộp Id làm cấp dưới của ParentId (null = gốc), đứng ngay trước BeforeId
    // (null = cuối nhóm). Đổi cấp trên + thứ tự trong 1 lần, đánh lại thứ tự cả nhóm mới 0, 10, 20...
    [HttpPost("node-place")]
    public async Task<IActionResult> PlaceNode([FromBody] PlaceBody b)
    {
        try
        {
            var v = await GetViewerAsync(b.Actor);
            if (v == null || !v.IsHr) return Ok(new { success = false, message = "Chỉ HR được sửa trực tiếp" });
            await using var tx = await _db.BeginTransactionAsync();
            async Task<bool> InChart(int nid) => (await _db.ExecuteQueryAsync(tx,
                "SELECT COUNT(*) N FROM HRMS.HR_ORG_NODE WHERE ID = :N AND CHART_ID = :C AND IS_ACTIVE = 1",
                r => Convert.ToInt32(r["N"]), new OracleParameter("N", nid), new OracleParameter("C", b.ChartId))).FirstOrDefault() > 0;
            if (!await InChart(b.Id)) return Ok(new { success = false, message = "Hộp không thuộc sơ đồ này" });
            if (b.ParentId != null)
            {
                // Hoàn tác đưa người về nhóm "Chưa xếp chỗ" đã tự ẩn (hết người) -> mở lại nhóm (25/12/2026)
                await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_ORG_NODE SET IS_ACTIVE = 1, UPDT_ID = :U, UPDT_DT = SYSDATE WHERE ID = :N AND CHART_ID = :C AND IS_ACTIVE = 0 AND NODE_TYPE = 'GROUP' AND TITLE = :T",
                    new OracleParameter("U", v.Empcd), new OracleParameter("N", b.ParentId), new OracleParameter("C", b.ChartId),
                    new OracleParameter("T", OracleDbType.NVarchar2) { Value = UnplacedTitle });
                if (!await InChart(b.ParentId.Value)) return Ok(new { success = false, message = "Cấp trên không thuộc sơ đồ này" });
                if (await IsDescendantAsync(tx, b.ParentId.Value, b.Id)) return Ok(new { success = false, message = "Không thể đặt vào chính hộp này hoặc hộp bên dưới nó" });
            }
            var sib = (await _db.ExecuteQueryAsync(tx, $@"
                SELECT ID FROM HRMS.HR_ORG_NODE WHERE CHART_ID = :C AND IS_ACTIVE = 1 AND ID <> :ME AND {(b.ParentId == null ? "PARENT_ID IS NULL" : "PARENT_ID = :P")}
                 ORDER BY SORT_ORDER, ID",
                r => Convert.ToInt32(r["ID"]),
                b.ParentId == null ? new[] { new OracleParameter("C", b.ChartId), new OracleParameter("ME", b.Id) }
                                   : new[] { new OracleParameter("C", b.ChartId), new OracleParameter("ME", b.Id), new OracleParameter("P", b.ParentId) })).ToList();
            int at = b.BeforeId == null ? -1 : sib.IndexOf(b.BeforeId.Value);
            if (at < 0) sib.Add(b.Id); else sib.Insert(at, b.Id);
            await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_ORG_NODE SET PARENT_ID = :P, UPDT_ID = :U, UPDT_DT = SYSDATE WHERE ID = :N",
                new OracleParameter("P", (object?)b.ParentId ?? DBNull.Value), new OracleParameter("U", v.Empcd), new OracleParameter("N", b.Id));
            for (int k = 0; k < sib.Count; k++)
                await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_ORG_NODE SET SORT_ORDER = :S WHERE ID = :N",
                    new OracleParameter("S", k * 10), new OracleParameter("N", sib[k]));
            await BumpRevisionAsync(tx, b.ChartId, v.Empcd);
            await tx.CommitAsync();
            return Ok(new { success = true });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    public class MoveBody { public int ChartId { get; set; } public int Id { get; set; } public int Dir { get; set; } public string? Actor { get; set; } }

    // POST apiHR/OrgChart/node-move — HR đổi chỗ 1 hộp với hộp bên cạnh cùng cấp trên (Dir -1 sang trái, +1 sang phải).
    // Đánh lại thứ tự cả nhóm anh em 0, 10, 20... rồi hoán vị trí -> HR không phải nhập số.
    [HttpPost("node-move")]
    public async Task<IActionResult> MoveNode([FromBody] MoveBody b)
    {
        try
        {
            var v = await GetViewerAsync(b.Actor);
            if (v == null || !v.IsHr) return Ok(new { success = false, message = "Chỉ HR được sửa trực tiếp" });
            await using var tx = await _db.BeginTransactionAsync();
            var parent = (await _db.ExecuteQueryAsync(tx, "SELECT PARENT_ID FROM HRMS.HR_ORG_NODE WHERE ID = :N AND CHART_ID = :C AND IS_ACTIVE = 1",
                r => (Found: true, P: r["PARENT_ID"] == DBNull.Value ? (int?)null : Convert.ToInt32(r["PARENT_ID"])),
                new OracleParameter("N", b.Id), new OracleParameter("C", b.ChartId))).FirstOrDefault();
            if (!parent.Found) return Ok(new { success = false, message = "Hộp không thuộc sơ đồ này" });
            var sib = await _db.ExecuteQueryAsync(tx, $@"
                SELECT ID FROM HRMS.HR_ORG_NODE WHERE CHART_ID = :C AND IS_ACTIVE = 1 AND {(parent.P == null ? "PARENT_ID IS NULL" : "PARENT_ID = :P")}
                 ORDER BY SORT_ORDER, ID",
                r => Convert.ToInt32(r["ID"]),
                parent.P == null ? new[] { new OracleParameter("C", b.ChartId) } : new[] { new OracleParameter("C", b.ChartId), new OracleParameter("P", parent.P) });
            int i = sib.IndexOf(b.Id), j = i + (b.Dir < 0 ? -1 : 1);
            if (j < 0 || j >= sib.Count) return Ok(new { success = false, message = b.Dir < 0 ? "Hộp đã ở ngoài cùng bên trái" : "Hộp đã ở ngoài cùng bên phải" });
            (sib[i], sib[j]) = (sib[j], sib[i]);
            for (int k = 0; k < sib.Count; k++)
                await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_ORG_NODE SET SORT_ORDER = :S WHERE ID = :N",
                    new OracleParameter("S", k * 10), new OracleParameter("N", sib[k]));
            await BumpRevisionAsync(tx, b.ChartId, v.Empcd);
            await tx.CommitAsync();
            return Ok(new { success = true });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // ── Cài đặt sơ đồ (HR): tên / loại / ẩn hiện / thứ tự + phạm vi xem (bộ phận / line / nhóm việc) ──
    // GET apiHR/OrgChart/chart-settings?empcd= — mọi sơ đồ (cả đang ẩn) + phạm vi + danh mục bộ phận/line/nhóm (EAM410) cho ô chọn
    [HttpGet("chart-settings")]
    public async Task<IActionResult> GetChartSettings(string empcd)
    {
        try
        {
            var v = await GetViewerAsync(empcd);
            if (v == null || !v.IsHr) return Ok(new { success = false, message = "Chỉ HR được cài đặt sơ đồ" });
            static string? S(object o) => o == DBNull.Value ? null : o.ToString();
            var charts = await _db.ExecuteQueryAsync(@"
                SELECT C.ID, C.NAME, C.KIND, C.SORT_ORDER, C.IS_ACTIVE,
                       (SELECT COUNT(*) FROM HRMS.HR_ORG_NODE N WHERE N.CHART_ID = C.ID AND N.IS_ACTIVE = 1) NODES
                  FROM HRMS.HR_ORG_CHART C ORDER BY C.SORT_ORDER, C.NAME",
                r => new { id = Convert.ToInt32(r["ID"]), name = r["NAME"].ToString(), kind = r["KIND"].ToString(),
                           sort = Convert.ToInt32(r["SORT_ORDER"]), active = Convert.ToInt32(r["IS_ACTIVE"]) == 1, nodes = Convert.ToInt32(r["NODES"]) });
            var scopes = await _db.ExecuteQueryAsync("SELECT CHART_ID, DEPTCD, LINECD, WORKCD FROM HRMS.HR_ORG_CHART_SCOPE ORDER BY CHART_ID, DEPTCD, LINECD, WORKCD",
                r => new { chartId = Convert.ToInt32(r["CHART_ID"]), dept = r["DEPTCD"].ToString(), line = S(r["LINECD"]), work = S(r["WORKCD"]) });
            var org = await _db.ExecuteQueryAsync(@"
                SELECT DEPTCD, MAX(DEPTNM) DEPTNM, LINECD, MAX(TEAMNM) TEAMNM, WORKCD, MAX(WORKNM) WORKNM
                  FROM HRMS.EAM410 WHERE USEYN = 'Y' AND DEPTCD IS NOT NULL
                 GROUP BY DEPTCD, LINECD, WORKCD ORDER BY DEPTCD, LINECD, WORKCD",
                r => new { d = r["DEPTCD"].ToString(), dn = S(r["DEPTNM"]), l = S(r["LINECD"]), ln = S(r["TEAMNM"]), w = S(r["WORKCD"]), wn = S(r["WORKNM"]) });
            return Ok(new { success = true, charts, scopes, org });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    public class ScopeRow { public string? Dept { get; set; } public string? Line { get; set; } public string? Work { get; set; } }
    public class ChartSaveBody
    {
        public int? Id { get; set; } public string? Name { get; set; } public string? Kind { get; set; } public bool Active { get; set; } = true;
        public int Sort { get; set; } public List<ScopeRow>? Scopes { get; set; } public string? Actor { get; set; }
    }

    // POST apiHR/OrgChart/chart-save — sửa / tạo sơ đồ; phạm vi xem thay toàn bộ bằng danh sách gửi lên
    [HttpPost("chart-save")]
    public async Task<IActionResult> SaveChart([FromBody] ChartSaveBody b)
    {
        try
        {
            var v = await GetViewerAsync(b.Actor);
            if (v == null || !v.IsHr) return Ok(new { success = false, message = "Chỉ HR được cài đặt sơ đồ" });
            string name = (b.Name ?? "").Trim(), kind = (b.Kind ?? "").Trim().ToUpperInvariant();
            if (name.Length == 0) return Ok(new { success = false, message = "Nhập tên sơ đồ" });
            if (kind is not ("OFFICE" or "PRODUCTION" or "FTY")) return Ok(new { success = false, message = "Loại sơ đồ không hợp lệ" });
            var scopes = (b.Scopes ?? new()).Where(s => !string.IsNullOrWhiteSpace(s.Dept))
                .Select(s => (D: s.Dept!.Trim(), L: string.IsNullOrWhiteSpace(s.Line) ? null : s.Line.Trim(), W: string.IsNullOrWhiteSpace(s.Work) ? null : s.Work.Trim()))
                .Distinct().ToList();
            // sơ đồ thường mà không có phạm vi = không ai ngoài HR thấy -> báo để HR khỏi quên (FTY không cần: HR + Expat)
            if (kind != "FTY" && scopes.Count == 0 && b.Active) return Ok(new { success = false, message = "Thêm ít nhất 1 bộ phận được xem (hoặc ẩn sơ đồ)" });
            await using var tx = await _db.BeginTransactionAsync();
            int id;
            if (b.Id != null)
            {
                int n = await _db.ExecuteNonQueryAsync(tx, @"
                    UPDATE HRMS.HR_ORG_CHART SET NAME = :NM, KIND = :K, IS_ACTIVE = :A, SORT_ORDER = :S, REVISED_DT = SYSDATE, REVISED_BY = :U WHERE ID = :ID",
                    new OracleParameter("NM", OracleDbType.NVarchar2) { Value = Cut(name, 200) }, new OracleParameter("K", kind),
                    new OracleParameter("A", b.Active ? 1 : 0), new OracleParameter("S", b.Sort), new OracleParameter("U", v.Empcd), new OracleParameter("ID", b.Id));
                if (n == 0) return Ok(new { success = false, message = "Không tìm thấy sơ đồ" });
                id = b.Id.Value;
            }
            else
            {
                var outId = new OracleParameter("OUT_ID", OracleDbType.Decimal, System.Data.ParameterDirection.Output);
                await _db.ExecuteNonQueryAsync(tx, @"
                    INSERT INTO HRMS.HR_ORG_CHART (CHART_KEY, NAME, KIND, SORT_ORDER, IS_ACTIVE, REVISION_NO, REVISED_DT, REVISED_BY)
                    VALUES (:KEY, :NM, :K, :S, :A, 0, SYSDATE, :U) RETURNING ID INTO :OUT_ID",
                    new OracleParameter("KEY", "C" + DateTime.Now.ToString("yyMMddHHmmssfff")),
                    new OracleParameter("NM", OracleDbType.NVarchar2) { Value = Cut(name, 200) }, new OracleParameter("K", kind),
                    new OracleParameter("S", b.Sort), new OracleParameter("A", b.Active ? 1 : 0), new OracleParameter("U", v.Empcd), outId);
                id = (int)((Oracle.ManagedDataAccess.Types.OracleDecimal)outId.Value).Value;
            }
            await _db.ExecuteNonQueryAsync(tx, "DELETE FROM HRMS.HR_ORG_CHART_SCOPE WHERE CHART_ID = :C", new OracleParameter("C", id));
            foreach (var s in scopes)
                await _db.ExecuteNonQueryAsync(tx, "INSERT INTO HRMS.HR_ORG_CHART_SCOPE (CHART_ID, DEPTCD, LINECD, WORKCD) VALUES (:C, :D, :L, :W)",
                    new OracleParameter("C", id), new OracleParameter("D", s.D),
                    new OracleParameter("L", (object?)s.L ?? DBNull.Value), new OracleParameter("W", (object?)s.W ?? DBNull.Value));
            await tx.CommitAsync();
            return Ok(new { success = true, id });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    public class ChartMoveBody { public int Id { get; set; } public int Dir { get; set; } public string? Actor { get; set; } }

    // POST apiHR/OrgChart/chart-move — đổi chỗ sơ đồ với sơ đồ đứng trên / dưới trong ô chọn (đánh lại 0, 10, 20...)
    [HttpPost("chart-move")]
    public async Task<IActionResult> MoveChart([FromBody] ChartMoveBody b)
    {
        try
        {
            var v = await GetViewerAsync(b.Actor);
            if (v == null || !v.IsHr) return Ok(new { success = false, message = "Chỉ HR được cài đặt sơ đồ" });
            await using var tx = await _db.BeginTransactionAsync();
            var ids = await _db.ExecuteQueryAsync(tx, "SELECT ID FROM HRMS.HR_ORG_CHART ORDER BY SORT_ORDER, NAME", r => Convert.ToInt32(r["ID"]));
            int i = ids.IndexOf(b.Id), j = i + (b.Dir < 0 ? -1 : 1);
            if (i < 0) return Ok(new { success = false, message = "Không tìm thấy sơ đồ" });
            if (j < 0 || j >= ids.Count) return Ok(new { success = false, message = b.Dir < 0 ? "Sơ đồ đã ở đầu danh sách" : "Sơ đồ đã ở cuối danh sách" });
            (ids[i], ids[j]) = (ids[j], ids[i]);
            for (int k = 0; k < ids.Count; k++)
                await _db.ExecuteNonQueryAsync(tx, "UPDATE HRMS.HR_ORG_CHART SET SORT_ORDER = :S WHERE ID = :ID",
                    new OracleParameter("S", k * 10), new OracleParameter("ID", ids[k]));
            await tx.CommitAsync();
            return Ok(new { success = true });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    private async Task<bool> IsDescendantAsync(OracleTxScope tx, int candidate, int nodeId)
    {
        int? cur = candidate;
        for (int i = 0; i < 50 && cur != null; i++)
        {
            if (cur == nodeId) return true;
            cur = (await _db.ExecuteQueryAsync(tx, "SELECT PARENT_ID FROM HRMS.HR_ORG_NODE WHERE ID = :N",
                r => r["PARENT_ID"] == DBNull.Value ? (int?)null : Convert.ToInt32(r["PARENT_ID"]), new OracleParameter("N", cur))).FirstOrDefault();
        }
        return false;
    }
}
