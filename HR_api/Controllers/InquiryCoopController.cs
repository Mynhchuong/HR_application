using HR_api.Data;
using Microsoft.AspNetCore.Mvc;
using Oracle.ManagedDataAccess.Client;

namespace HR_api.Controllers;

/// <summary>
/// Hộp thư phản ánh — nhiều phòng cùng trả lời 1 hội thoại + cài đặt duyệt theo phòng (yêu cầu 2026-11-25).
///   reply-cfg : mỗi phòng (HR_DEPT_ROLES, ID &lt; 100) được trả lời Hộp thư không, gửi thẳng hay phải CSR duyệt, màu nhãn.
///   coop      : phòng PHỐI HỢP của 1 hội thoại (phòng chính vẫn là HR_INQUIRY.PIC_DEPT_ROLE_ID). CSR ráp thẳng (ACTIVE);
///               người phòng đang phụ trách yêu cầu (REQUESTED) → CSR duyệt (ACTIVE) / từ chối (REJECTED).
/// Bảng: Scripts/create_inquiry_coop.sql. Role-gate nằm ở web (HrInquiryController) theo pattern của InquiryController.
/// </summary>
[ApiController]
[Route("apiHR/Inquiry")]
public class InquiryCoopController : ControllerBase
{
    private readonly OracleService _db;
    public InquiryCoopController(OracleService db) { _db = db; }

    // ── Cài đặt trả lời theo phòng ──────────────────────────────────────────────────────────────

    // GET /apiHR/Inquiry/reply-cfg → [{ id, name, canReply, sendDirect, color }] — mọi phòng thật (ID < 100)
    [HttpGet("reply-cfg")]
    public async Task<IActionResult> GetReplyCfg()
    {
        try { return Ok(new { success = true, data = await LoadReplyCfgAsync(_db) }); }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    public sealed record ReplyCfg(int id, string name, bool canReply, bool sendDirect, string color);

    private static string Label(string name) => name == "Canteen" ? "Căn tin" : name;

    private static readonly string[] Palette = { "#2563eb", "#7c3aed", "#0891b2", "#0d9488", "#ea580c", "#db2777", "#65a30d", "#9333ea" };

    internal static async Task<List<ReplyCfg>> LoadReplyCfgAsync(OracleService db)
    {
        return await db.ExecuteQueryAsync(@"
            SELECT D.ID, D.ROLE_NAME, C.CAN_REPLY, C.SEND_DIRECT, C.COLOR
              FROM HRMS.HR_DEPT_ROLES D
              LEFT JOIN HRMS.HR_INQUIRY_REPLY_CFG C ON C.DEPT_ROLE_ID = D.ID
             WHERE D.ID < 100
             ORDER BY D.ID",
            r =>
            {
                int id = Convert.ToInt32(r["ID"]);
                bool isCsr = r["ROLE_NAME"]?.ToString() == "CSR";
                return new ReplyCfg(id, r["ROLE_NAME"]?.ToString() ?? "",
                    isCsr || r["CAN_REPLY"]?.ToString() == "Y",
                    isCsr || r["SEND_DIRECT"]?.ToString() == "Y",     // CSR luôn gửi thẳng
                    r["COLOR"] == DBNull.Value || string.IsNullOrEmpty(r["COLOR"]?.ToString())
                        ? Palette[id % Palette.Length] : r["COLOR"]!.ToString()!);
            });
    }

    // PUT /apiHR/Inquiry/reply-cfg { items:[{ id, canReply, sendDirect, color }], updtId } — chỉ CSR (web chặn)
    [HttpPut("reply-cfg")]
    public async Task<IActionResult> SaveReplyCfg([FromBody] ReplyCfgSaveRequest req)
    {
        try
        {
            if (req?.Items == null || req.Items.Count == 0) return Ok(new { success = false, message = "Không có dữ liệu" });
            var valid = (await LoadReplyCfgAsync(_db)).ToDictionary(x => x.id);
            foreach (var it in req.Items)
            {
                if (!valid.TryGetValue(it.Id, out var cur)) continue;
                if (cur.name == "CSR") continue;   // CSR luôn trả lời + gửi thẳng, không cho tắt (sẽ không còn ai duyệt)
                var color = System.Text.RegularExpressions.Regex.IsMatch(it.Color ?? "", "^#[0-9a-fA-F]{6}$") ? it.Color : cur.color;
                await _db.ExecuteNonQueryAsync(@"
                    MERGE INTO HRMS.HR_INQUIRY_REPLY_CFG T
                    USING (SELECT :ID AS DEPT_ROLE_ID FROM DUAL) S ON (T.DEPT_ROLE_ID = S.DEPT_ROLE_ID)
                    WHEN MATCHED THEN UPDATE SET CAN_REPLY = :CR, SEND_DIRECT = :SD, COLOR = :CL, UPDT_ID = :U, UPDT_DT = SYSDATE
                    WHEN NOT MATCHED THEN INSERT (DEPT_ROLE_ID, CAN_REPLY, SEND_DIRECT, COLOR, UPDT_ID, UPDT_DT)
                                          VALUES (:ID2, :CR2, :SD2, :CL2, :U2, SYSDATE)",
                    new OracleParameter("ID", it.Id),
                    new OracleParameter("CR", it.CanReply ? "Y" : "N"),
                    new OracleParameter("SD", it.SendDirect ? "Y" : "N"),
                    new OracleParameter("CL", color),
                    new OracleParameter("U", (object?)req.UpdtId ?? DBNull.Value),
                    new OracleParameter("ID2", it.Id),
                    new OracleParameter("CR2", it.CanReply ? "Y" : "N"),
                    new OracleParameter("SD2", it.SendDirect ? "Y" : "N"),
                    new OracleParameter("CL2", color),
                    new OracleParameter("U2", (object?)req.UpdtId ?? DBNull.Value));
            }
            return Ok(new { success = true });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // ── Phòng phối hợp ───────────────────────────────────────────────────────────────────────────

    internal static async Task<List<string>> ActiveCoopNamesAsync(OracleService db, long inquiryId)
    {
        try
        {
            return await db.ExecuteQueryAsync(@"
                SELECT D.ROLE_NAME FROM HRMS.HR_INQUIRY_COOP C
                  JOIN HRMS.HR_DEPT_ROLES D ON D.ID = C.DEPT_ROLE_ID
                  JOIN HRMS.HR_INQUIRY I ON I.ID = C.INQUIRY_ID
                 WHERE C.INQUIRY_ID = :ID AND C.STATUS = 'ACTIVE'
                   AND C.DEPT_ROLE_ID <> NVL(I.PIC_DEPT_ROLE_ID, -1)   -- CSR đổi phòng chính sang phòng đang phối hợp
                 ORDER BY C.ID",
                r => r["ROLE_NAME"]?.ToString() ?? "", new OracleParameter("ID", inquiryId));
        }
        catch { return new(); }   // chưa chạy script → không có phòng phối hợp
    }

    // GET /apiHR/Inquiry/{id}/coop → các dòng phối hợp (đang hiệu lực + đang chờ duyệt) của 1 hội thoại
    [HttpGet("{id:long}/coop")]
    public async Task<IActionResult> GetCoop(long id)
    {
        try
        {
            var rows = await _db.ExecuteQueryAsync(@"
                SELECT C.ID, C.DEPT_ROLE_ID, D.ROLE_NAME, C.STATUS, C.REQ_BY, C.REQ_NAME, C.REQ_NOTE, C.REQ_DT,
                       C.DECIDED_NAME, C.DECIDED_DT
                  FROM HRMS.HR_INQUIRY_COOP C
                  JOIN HRMS.HR_DEPT_ROLES D ON D.ID = C.DEPT_ROLE_ID
                  JOIN HRMS.HR_INQUIRY I ON I.ID = C.INQUIRY_ID
                 WHERE C.INQUIRY_ID = :ID AND C.STATUS IN ('ACTIVE','REQUESTED')
                   AND C.DEPT_ROLE_ID <> NVL(I.PIC_DEPT_ROLE_ID, -1)   -- đã thành phòng chính thì không hiện là phối hợp nữa
                 ORDER BY C.ID",
                r => new
                {
                    id = Convert.ToInt64(r["ID"]),
                    deptRoleId = Convert.ToInt32(r["DEPT_ROLE_ID"]),
                    deptName = r["ROLE_NAME"]?.ToString(),
                    status = r["STATUS"]?.ToString(),
                    reqBy = r["REQ_BY"]?.ToString(),
                    reqName = r["REQ_NAME"]?.ToString(),
                    reqNote = r["REQ_NOTE"]?.ToString(),
                    reqDt = r["REQ_DT"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["REQ_DT"]),
                    decidedName = r["DECIDED_NAME"]?.ToString(),
                    decidedDt = r["DECIDED_DT"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["DECIDED_DT"])
                },
                new OracleParameter("ID", id));
            return Ok(new { success = true, data = rows });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // POST /apiHR/Inquiry/{id}/coop { deptRoleId, byCd, byName, note, asRequest }
    //   asRequest=false (CSR): ráp thẳng → ACTIVE (có yêu cầu đang chờ cho phòng đó thì duyệt luôn yêu cầu đó)
    //   asRequest=true  (người phòng đang phụ trách): tạo yêu cầu REQUESTED chờ CSR duyệt
    [HttpPost("{id:long}/coop")]
    public async Task<IActionResult> AddCoop(long id, [FromBody] CoopRequest req)
    {
        try
        {
            if (req == null || req.DeptRoleId <= 0) return Ok(new { success = false, message = "Chưa chọn phòng" });
            var info = (await _db.ExecuteQueryAsync(
                "SELECT STATUS, PIC_DEPT_ROLE_ID FROM HRMS.HR_INQUIRY WHERE ID = :ID",
                r => (Status: r["STATUS"]?.ToString(), Pic: r["PIC_DEPT_ROLE_ID"] == DBNull.Value ? (int?)null : Convert.ToInt32(r["PIC_DEPT_ROLE_ID"])),
                new OracleParameter("ID", id))).FirstOrDefault();
            if (info.Status == null) return Ok(new { success = false, message = "Không tìm thấy hội thoại" });
            if (info.Status != "OPEN") return Ok(new { success = false, message = "Hội thoại đã đóng" });
            if (info.Pic == null) return Ok(new { success = false, message = "Hội thoại chưa có phòng phụ trách chính — CSR phân loại trước" });
            if (info.Pic == req.DeptRoleId) return Ok(new { success = false, message = "Phòng này đang là phòng phụ trách chính" });

            var cfg = (await LoadReplyCfgAsync(_db)).FirstOrDefault(x => x.id == req.DeptRoleId);
            if (cfg == null || !cfg.canReply) return Ok(new { success = false, message = "Phòng này chưa được bật trả lời Hộp thư (Cài đặt trả lời)" });

            var existing = await _db.ExecuteQueryAsync(
                "SELECT ID, STATUS FROM HRMS.HR_INQUIRY_COOP WHERE INQUIRY_ID = :ID AND DEPT_ROLE_ID = :D AND STATUS IN ('ACTIVE','REQUESTED')",
                r => (Id: Convert.ToInt64(r["ID"]), Status: r["STATUS"]?.ToString()),
                new OracleParameter("ID", id), new OracleParameter("D", req.DeptRoleId));
            if (existing.Any(x => x.Status == "ACTIVE")) return Ok(new { success = false, message = $"{Label(cfg.name)} đã đang phối hợp hội thoại này" });

            var note = req.Note?.Trim();
            if (note?.Length > 500) note = note[..500];
            if (req.AsRequest)
            {
                if (existing.Any()) return Ok(new { success = false, message = $"Đã có yêu cầu thêm {Label(cfg.name)} đang chờ CSR duyệt" });
                await _db.ExecuteNonQueryAsync(@"
                    INSERT INTO HRMS.HR_INQUIRY_COOP (INQUIRY_ID, DEPT_ROLE_ID, STATUS, REQ_BY, REQ_NAME, REQ_NOTE, REQ_DT)
                    VALUES (:ID, :D, 'REQUESTED', :BY_CD, :BY_NM, :NOTE, SYSDATE)",
                    new OracleParameter("ID", id), new OracleParameter("D", req.DeptRoleId),
                    new OracleParameter("BY_CD", (object?)req.ByCd ?? DBNull.Value),
                    new OracleParameter("BY_NM", (object?)req.ByName ?? DBNull.Value),
                    new OracleParameter("NOTE", (object?)note ?? DBNull.Value));
                return Ok(new { success = true, message = $"Đã gửi yêu cầu thêm {Label(cfg.name)}, chờ CSR duyệt" });
            }

            if (existing.Count > 0)
                await Decide(existing[0].Id, true, req.ByCd, req.ByName);
            else
                await _db.ExecuteNonQueryAsync(@"
                    INSERT INTO HRMS.HR_INQUIRY_COOP (INQUIRY_ID, DEPT_ROLE_ID, STATUS, REQ_BY, REQ_NAME, REQ_NOTE, REQ_DT,
                                                      DECIDED_BY, DECIDED_NAME, DECIDED_DT)
                    VALUES (:ID, :D, 'ACTIVE', :BY_CD, :BY_NM, :NOTE, SYSDATE, :BY_CD2, :BY_NM2, SYSDATE)",
                    new OracleParameter("ID", id), new OracleParameter("D", req.DeptRoleId),
                    new OracleParameter("BY_CD", (object?)req.ByCd ?? DBNull.Value),
                    new OracleParameter("BY_NM", (object?)req.ByName ?? DBNull.Value),
                    new OracleParameter("NOTE", (object?)note ?? DBNull.Value),
                    new OracleParameter("BY_CD2", (object?)req.ByCd ?? DBNull.Value),
                    new OracleParameter("BY_NM2", (object?)req.ByName ?? DBNull.Value));
            return Ok(new { success = true, message = $"Đã thêm {Label(cfg.name)} phối hợp" });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    private Task<int> Decide(long coopId, bool approve, string? byCd, string? byName) =>
        _db.ExecuteNonQueryAsync(@"
            UPDATE HRMS.HR_INQUIRY_COOP SET STATUS = :ST, DECIDED_BY = :BY_CD, DECIDED_NAME = :BY_NM, DECIDED_DT = SYSDATE
             WHERE ID = :ID AND STATUS = 'REQUESTED'",
            new OracleParameter("ST", approve ? "ACTIVE" : "REJECTED"),
            new OracleParameter("BY_CD", (object?)byCd ?? DBNull.Value),
            new OracleParameter("BY_NM", (object?)byName ?? DBNull.Value),
            new OracleParameter("ID", coopId));

    // POST /apiHR/Inquiry/coop/{coopId}/decide { approve, byCd, byName } — CSR duyệt / từ chối yêu cầu
    [HttpPost("coop/{coopId:long}/decide")]
    public async Task<IActionResult> DecideCoop(long coopId, [FromBody] CoopDecideRequest req)
    {
        try
        {
            int n = await Decide(coopId, req?.Approve == true, req?.ByCd, req?.ByName);
            return Ok(n > 0 ? new { success = true } : (object)new { success = false, message = "Yêu cầu không còn chờ duyệt" });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // POST /apiHR/Inquiry/coop/{coopId}/remove { byCd, byName } — CSR gỡ phòng phối hợp
    [HttpPost("coop/{coopId:long}/remove")]
    public async Task<IActionResult> RemoveCoop(long coopId, [FromBody] CoopDecideRequest req)
    {
        try
        {
            int n = await _db.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_INQUIRY_COOP SET STATUS = 'REMOVED', DECIDED_BY = :BY_CD, DECIDED_NAME = :BY_NM, DECIDED_DT = SYSDATE
                 WHERE ID = :ID AND STATUS = 'ACTIVE'",
                new OracleParameter("BY_CD", (object?)req?.ByCd ?? DBNull.Value),
                new OracleParameter("BY_NM", (object?)req?.ByName ?? DBNull.Value),
                new OracleParameter("ID", coopId));
            return Ok(n > 0 ? new { success = true } : (object)new { success = false, message = "Phòng này không còn phối hợp" });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // GET /apiHR/Inquiry/coop/pending → yêu cầu thêm phòng đang chờ CSR duyệt (danh sách + badge)
    [HttpGet("coop/pending")]
    public async Task<IActionResult> PendingCoop()
    {
        try
        {
            var rows = await _db.ExecuteQueryAsync(@"
                SELECT C.ID, C.INQUIRY_ID, I.INQUIRY_NO, D.ROLE_NAME, C.REQ_NAME, C.REQ_NOTE, C.REQ_DT
                  FROM HRMS.HR_INQUIRY_COOP C
                  JOIN HRMS.HR_INQUIRY I ON I.ID = C.INQUIRY_ID
                  JOIN HRMS.HR_DEPT_ROLES D ON D.ID = C.DEPT_ROLE_ID
                 WHERE C.STATUS = 'REQUESTED' AND I.STATUS = 'OPEN'
                 ORDER BY C.REQ_DT",
                r => new
                {
                    id = Convert.ToInt64(r["ID"]),
                    inquiryId = Convert.ToInt64(r["INQUIRY_ID"]),
                    inquiryNo = r["INQUIRY_NO"]?.ToString(),
                    deptName = r["ROLE_NAME"]?.ToString(),
                    reqName = r["REQ_NAME"]?.ToString(),
                    reqNote = r["REQ_NOTE"]?.ToString(),
                    reqDt = r["REQ_DT"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["REQ_DT"])
                });
            return Ok(new { success = true, data = rows });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }
}

public class ReplyCfgSaveRequest
{
    public List<ReplyCfgItem> Items { get; set; } = new();
    public string? UpdtId { get; set; }
}

public class ReplyCfgItem
{
    public int     Id         { get; set; }
    public bool    CanReply   { get; set; }
    public bool    SendDirect { get; set; }
    public string? Color      { get; set; }
}

public class CoopRequest
{
    public int     DeptRoleId { get; set; }
    public string? ByCd       { get; set; }
    public string? ByName     { get; set; }
    public string? Note       { get; set; }
    public bool    AsRequest  { get; set; }
}

public class CoopDecideRequest
{
    public bool    Approve { get; set; }
    public string? ByCd    { get; set; }
    public string? ByName  { get; set; }
}
