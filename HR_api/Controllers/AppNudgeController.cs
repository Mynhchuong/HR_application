using Microsoft.AspNetCore.Mvc;
using Oracle.ManagedDataAccess.Client;
using HR_api.Data;

namespace HR_api.Controllers;

// Nhắc cài app khi NV dùng web trên điện thoại (yêu cầu 2026-12-11, Scripts/create_app_nudge.sql):
// HR_web hiện popup "Cài app My Samho" cho NV mở bằng Safari / Chrome; mọi lựa chọn (trừ Nhắn Nhân sự) đều
// đăng xuất. API này giữ công tắc bật / tắt (riêng iPhone, Android) + nhật ký thao tác cho trang Báo cáo thiết bị.
// Chưa chạy DDL -> config trả ready=false (web coi như tắt), log bỏ qua êm.
[ApiController]
[Route("apiHR/[controller]")]
public class AppNudgeController : ControllerBase
{
    private readonly OracleService _db;
    public AppNudgeController(OracleService db) { _db = db; }

    private static readonly string[] Actions = { "SHOW", "INSTALL", "NO_LINK", "OLD_LINK", "HAVE_APP", "SKIP", "MSG_HR" };
    private static bool MissingTable(Exception ex) => ex is OracleException oe && oe.Number == 942;

    // GET apiHR/AppNudge/config
    [HttpGet("config")]
    public async Task<IActionResult> GetConfig()
    {
        try
        {
            var row = (await _db.ExecuteQueryAsync(
                "SELECT IOS_ON, ANDROID_ON, UPDATED_BY, UPDATED_DT FROM HRMS.HR_APP_NUDGE_CONFIG WHERE ID = 1",
                r => new
                {
                    iosOn     = r["IOS_ON"] != DBNull.Value && Convert.ToInt32(r["IOS_ON"]) == 1,
                    androidOn = r["ANDROID_ON"] != DBNull.Value && Convert.ToInt32(r["ANDROID_ON"]) == 1,
                    updatedBy = r["UPDATED_BY"] == DBNull.Value ? null : r["UPDATED_BY"].ToString(),
                    updatedDt = r["UPDATED_DT"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["UPDATED_DT"])
                })).FirstOrDefault();
            // Không có dòng -> coi như TẮT (ngược với Hỏi AI: popup này đăng xuất NV nên lỗi phải nghiêng về tắt)
            return Ok(new { success = true, ready = true, iosOn = row?.iosOn ?? false, androidOn = row?.androidOn ?? false,
                            updatedBy = row?.updatedBy, updatedDt = row?.updatedDt });
        }
        catch (Exception ex) when (MissingTable(ex)) { return Ok(new { success = true, ready = false, iosOn = false, androidOn = false }); }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    public class SetConfigBody { public bool IosOn { get; set; } public bool AndroidOn { get; set; } public string? Actor { get; set; } }

    // POST apiHR/AppNudge/set-config — web đã chặn quyền (Admin / HR)
    [HttpPost("set-config")]
    public async Task<IActionResult> SetConfig([FromBody] SetConfigBody body)
    {
        try
        {
            int n = await _db.ExecuteNonQueryAsync(@"
                UPDATE HRMS.HR_APP_NUDGE_CONFIG SET IOS_ON = :I, ANDROID_ON = :A, UPDATED_BY = :U, UPDATED_DT = SYSDATE WHERE ID = 1",
                new OracleParameter("I", body.IosOn ? 1 : 0), new OracleParameter("A", body.AndroidOn ? 1 : 0),
                new OracleParameter("U", (object?)body.Actor ?? DBNull.Value));
            if (n == 0)
                await _db.ExecuteNonQueryAsync(@"
                    INSERT INTO HRMS.HR_APP_NUDGE_CONFIG (ID, IOS_ON, ANDROID_ON, UPDATED_BY, UPDATED_DT) VALUES (1, :I, :A, :U, SYSDATE)",
                    new OracleParameter("I", body.IosOn ? 1 : 0), new OracleParameter("A", body.AndroidOn ? 1 : 0),
                    new OracleParameter("U", (object?)body.Actor ?? DBNull.Value));
            return Ok(new { success = true });
        }
        catch (Exception ex) when (MissingTable(ex)) { return Ok(new { success = false, message = "Chưa tạo bảng cấu hình (create_app_nudge.sql)" }); }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    public class LogBody { public string? Empcd { get; set; } public string? Platform { get; set; } public string? Action { get; set; } }

    // POST apiHR/AppNudge/log — SHOW chỉ ghi 1 lần / NV / ngày (popup hiện mỗi lần mở trang)
    [HttpPost("log")]
    public async Task<IActionResult> Log([FromBody] LogBody body)
    {
        try
        {
            string emp = (body.Empcd ?? "").Trim(), pf = (body.Platform ?? "").Trim().ToUpper(), act = (body.Action ?? "").Trim().ToUpper();
            if (emp.Length == 0 || pf is not ("IOS" or "ANDROID") || !Actions.Contains(act))
                return Ok(new { success = false, message = "Tham số không hợp lệ" });
            string guard = act == "SHOW"
                ? @" WHERE NOT EXISTS (SELECT 1 FROM HRMS.HR_APP_NUDGE_LOG
                                        WHERE EMPCD = :E2 AND ACTION = 'SHOW' AND INST_DT >= TRUNC(SYSDATE))"
                : "";
            var ps = new List<OracleParameter> { new("E", emp), new("P", pf), new("A", act) };
            if (act == "SHOW") ps.Add(new OracleParameter("E2", emp));
            await _db.ExecuteNonQueryAsync($@"
                INSERT INTO HRMS.HR_APP_NUDGE_LOG (EMPCD, PLATFORM, ACTION) SELECT :E, :P, :A FROM DUAL{guard}", ps.ToArray());
            return Ok(new { success = true });
        }
        catch (Exception ex) when (MissingTable(ex)) { return Ok(new { success = true, skipped = true }); }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // GET apiHR/AppNudge/last-act?empcd= — bao nhiêu PHÚT kể từ lần cuối NV bấm 1 lựa chọn có đăng xuất (cài / đã cài / bỏ qua) trong 24 giờ qua.
    // Sửa 14/12/2026: trước đây đăng nhập lại là popup hiện tiếp -> NV không cài được app (máy cũ, quên Apple ID, link
    // lỗi...) kẹt vòng lặp đăng xuất (12-13/12 có người lặp 50 lần). Web dựa vào mốc này để nghỉ nhắc vài tiếng
    // (AppNudge:CooldownHours trong appsettings — 14/12 đặt 1 tiếng cho phiền để NV cài app). "Nhắn Nhân sự" không tính (không đăng xuất).
    [HttpGet("last-act")]
    public async Task<IActionResult> LastAct(string? empcd)
    {
        try
        {
            string emp = (empcd ?? "").Trim();
            if (emp.Length == 0) return Ok(new { success = false, message = "Thiếu mã NV" });
            // Trả SỐ PHÚT đã qua (tính bằng SYSDATE của DB), không trả mốc giờ: đồng hồ DB và máy chạy web lệch nhau
            // (đo 14/12/2026: DB chậm ~6,5 phút) -> so mốc DB với DateTime.Now của web sẽ sai thời gian nghỉ nhắc
            var mins = (await _db.ExecuteQueryAsync(@"
                SELECT ROUND((SYSDATE - MAX(INST_DT)) * 1440, 1) M FROM HRMS.HR_APP_NUDGE_LOG
                 WHERE EMPCD = :E AND INST_DT >= SYSDATE - 1 AND ACTION IN ('INSTALL', 'OLD_LINK', 'HAVE_APP', 'SKIP')",
                r => r["M"] == DBNull.Value ? (double?)null : Convert.ToDouble(r["M"]), new OracleParameter("E", emp))).FirstOrDefault();
            return Ok(new { success = true, minutesAgo = mins });
        }
        catch (Exception ex) when (MissingTable(ex)) { return Ok(new { success = true, minutesAgo = (double?)null }); }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // GET apiHR/AppNudge/report?from=&to=&deptcd=&linecd=&workcd=&search=&action=&page=&page_size=
    //   summary: số NGƯỜI theo từng thao tác trong khoảng ngày + CONVERTED (người đã thấy popup mà lần đăng nhập gần
    //            nhất là bằng app — HR_USERS.LAST_DEVICE_TYPE APP_IOS / APP_ANDROID)
    //   data   : 1 dòng / NV — thao tác gần nhất (không tính SHOW), số ngày thấy popup, số lần bỏ qua / cài
    [HttpGet("report")]
    public async Task<IActionResult> Report(string? from = null, string? to = null, string? deptcd = null, string? linecd = null,
                                            string? workcd = null, string? search = null, string? action = null, int page = 1, int page_size = 50)
    {
        try
        {
            DateTime f = DateTime.TryParse(from, out var fd) ? fd.Date : DateTime.Today.AddDays(-30);
            DateTime t = (DateTime.TryParse(to, out var td) ? td.Date : DateTime.Today).AddDays(1);
            if (page <= 0) page = 1;
            if (page_size <= 0 || page_size > 5000) page_size = 50;

            var psOrg = new List<OracleParameter> { new("F", OracleDbType.Date) { Value = f }, new("T", OracleDbType.Date) { Value = t } };
            // wOrg: bộ phận / line / nhóm việc / tìm — dùng cho cả tổng hợp lẫn danh sách
            string wOrg = "";
            if (!string.IsNullOrWhiteSpace(deptcd)) { wOrg += " AND A.DEPTCD = :DP"; psOrg.Add(new OracleParameter("DP", deptcd.Trim())); }
            if (!string.IsNullOrWhiteSpace(linecd)) { wOrg += " AND A.LINECD = :LN"; psOrg.Add(new OracleParameter("LN", linecd.Trim())); }
            if (!string.IsNullOrWhiteSpace(workcd)) { wOrg += " AND A.WORKCD = :WK"; psOrg.Add(new OracleParameter("WK", workcd.Trim())); }
            if (!string.IsNullOrWhiteSpace(search))
            {
                wOrg += " AND (UPPER(TRIM(U.FULL_NAME)) LIKE UPPER(:Q) OR UPPER(TRIM(P.EMPCD)) LIKE UPPER(:Q))";
                psOrg.Add(new OracleParameter("Q", $"%{search.Trim()}%"));
            }
            // wAct: ô lọc thao tác (thẻ số liệu HR bấm) — CHỈ cho danh sách, tổng hợp luôn đếm đủ các thẻ
            string wAct = "";
            var psList = psOrg.ToList();
            string act = (action ?? "").Trim().ToUpper();
            // Cờ H_<ACTION> tính sẵn trong P (whitelist Actions -> ghép tên cột an toàn, không cần tham số)
            if (Actions.Contains(act) && act != "SHOW") wAct = $" AND PP.H_{act} = 1";
            else if (act == "CONVERTED") wAct = " AND PP.LAST_DEVICE_TYPE IN ('APP_IOS','APP_ANDROID')";

            // PP = 1 dòng / NV trong khoảng ngày, đã lọc bộ phận / tìm — tính 1 lần, tổng hợp + danh sách đọc lại
            // (Oracle 10g: WITH + ROW_NUMBER, không FETCH FIRST)
            string baseSql = $@"
                WITH L AS (SELECT ID, EMPCD, PLATFORM, ACTION, INST_DT FROM HRMS.HR_APP_NUDGE_LOG WHERE INST_DT >= :F AND INST_DT < :T),
                     P AS (SELECT EMPCD, MAX(INST_DT) LAST_DT,
                                  SUM(CASE WHEN ACTION = 'SHOW' THEN 1 ELSE 0 END) N_SHOW,
                                  SUM(CASE WHEN ACTION = 'SKIP' THEN 1 ELSE 0 END) N_SKIP,
                                  SUM(CASE WHEN ACTION IN ('INSTALL','OLD_LINK') THEN 1 ELSE 0 END) N_INSTALL,
                                  MAX(CASE WHEN ACTION = 'INSTALL'  THEN 1 ELSE 0 END) H_INSTALL,
                                  MAX(CASE WHEN ACTION = 'NO_LINK'  THEN 1 ELSE 0 END) H_NO_LINK,
                                  MAX(CASE WHEN ACTION = 'OLD_LINK' THEN 1 ELSE 0 END) H_OLD_LINK,
                                  MAX(CASE WHEN ACTION = 'HAVE_APP' THEN 1 ELSE 0 END) H_HAVE_APP,
                                  MAX(CASE WHEN ACTION = 'SKIP'     THEN 1 ELSE 0 END) H_SKIP,
                                  MAX(CASE WHEN ACTION = 'MSG_HR'   THEN 1 ELSE 0 END) H_MSG_HR
                             FROM L GROUP BY EMPCD),
                     LA AS (SELECT EMPCD, ACTION, ROW_NUMBER() OVER (PARTITION BY EMPCD ORDER BY INST_DT DESC, ID DESC) RN FROM L WHERE ACTION <> 'SHOW'),
                     LP AS (SELECT EMPCD, PLATFORM, ROW_NUMBER() OVER (PARTITION BY EMPCD ORDER BY INST_DT DESC, ID DESC) RN FROM L),
                     PP AS (SELECT P.EMPCD, U.FULL_NAME, B.DEPTNM DEPT_NAME, B.TEAMNM LINE_NAME, B.WORKNM WORK_NAME,
                                   LP.PLATFORM, LA.ACTION LAST_ACTION, P.LAST_DT, P.N_SHOW, P.N_SKIP, P.N_INSTALL,
                                   P.H_INSTALL, P.H_NO_LINK, P.H_OLD_LINK, P.H_HAVE_APP, P.H_SKIP, P.H_MSG_HR,
                                   U.LAST_DEVICE_TYPE, U.LAST_DEVICE_DT
                              FROM P
                              JOIN LP ON LP.EMPCD = P.EMPCD AND LP.RN = 1
                              LEFT JOIN LA ON LA.EMPCD = P.EMPCD AND LA.RN = 1
                              LEFT JOIN HRMS.HR_USERS U ON U.EMPCD = P.EMPCD
                              LEFT JOIN HRMS.ECM100 A ON A.EMPCD = P.EMPCD
                              LEFT JOIN (SELECT DEPTCD, LINECD, WORKCD, MAX(DEPTNM) DEPTNM, MAX(TEAMNM) TEAMNM, MAX(WORKNM) WORKNM
                                           FROM HRMS.EAM410 GROUP BY DEPTCD, LINECD, WORKCD) B
                                     ON B.DEPTCD = A.DEPTCD AND B.LINECD = A.LINECD AND B.WORKCD = A.WORKCD
                             WHERE 1 = 1 {wOrg})";
            OracleParameter[] Clone(IEnumerable<OracleParameter> src) => src.Select(p => (OracleParameter)p.Clone()).ToArray();

            // Tổng hợp: số người có từng thao tác + tổng số người + số người đã chuyển sang app. 1 SELECT đọc PP đúng 1 lần —
            // Oracle 10g báo ORA-32036 khi WITH bị dùng nhiều lần qua UNION ALL (đã gặp lúc test 11/12/2026)
            var sumRow = (await _db.ExecuteQueryAsync($@"{baseSql}
                SELECT COUNT(*) PEOPLE, NVL(SUM(H_INSTALL),0) INSTALL, NVL(SUM(H_NO_LINK),0) NO_LINK, NVL(SUM(H_OLD_LINK),0) OLD_LINK,
                       NVL(SUM(H_HAVE_APP),0) HAVE_APP, NVL(SUM(H_SKIP),0) SKIP, NVL(SUM(H_MSG_HR),0) MSG_HR,
                       NVL(SUM(CASE WHEN LAST_DEVICE_TYPE IN ('APP_IOS','APP_ANDROID') THEN 1 ELSE 0 END),0) CONVERTED
                  FROM PP",
                r => Enumerable.Range(0, r.FieldCount).ToDictionary(i => r.GetName(i), i => Convert.ToInt32(r.GetValue(i))),
                Clone(psOrg))).FirstOrDefault() ?? new();
            var summary = sumRow.Select(kv => new { action = kv.Key, n = kv.Value }).ToList();

            // Danh sách + tổng số dòng (COUNT(*) OVER) trong 1 lần gọi
            var dps = Clone(psList).ToList();
            dps.Add(new OracleParameter("MAX_ROW", page * page_size));
            dps.Add(new OracleParameter("MIN_ROW", (page - 1) * page_size + 1));
            int total = 0;
            var data = await _db.ExecuteQueryAsync($@"{baseSql}
                SELECT * FROM (
                    SELECT Z.*, ROWNUM RNUM FROM (
                        SELECT PP.*, COUNT(*) OVER () TOTAL_ROWS FROM PP WHERE 1 = 1 {wAct} ORDER BY PP.LAST_DT DESC, PP.EMPCD
                    ) Z WHERE ROWNUM <= :MAX_ROW
                ) WHERE RNUM >= :MIN_ROW",
                r =>
                {
                    total = Convert.ToInt32(r["TOTAL_ROWS"]);
                    return new
                    {
                        EmpCd      = r["EMPCD"]?.ToString(),
                        FullName   = r["FULL_NAME"]?.ToString(),
                        FullNameU  = HR_api.Tpm.VniConverter.ToUnicode(r["FULL_NAME"] == DBNull.Value ? null : r["FULL_NAME"].ToString()),
                        DeptName   = r["DEPT_NAME"] == DBNull.Value ? null : r["DEPT_NAME"].ToString(),
                        LineName   = r["LINE_NAME"] == DBNull.Value ? null : r["LINE_NAME"].ToString(),
                        WorkName   = r["WORK_NAME"] == DBNull.Value ? null : r["WORK_NAME"].ToString(),
                        Platform   = r["PLATFORM"]?.ToString(),
                        LastAction = r["LAST_ACTION"] == DBNull.Value ? null : r["LAST_ACTION"].ToString(),
                        LastDt     = r["LAST_DT"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["LAST_DT"]),
                        NShow      = Convert.ToInt32(r["N_SHOW"]),
                        NSkip      = Convert.ToInt32(r["N_SKIP"]),
                        NInstall   = Convert.ToInt32(r["N_INSTALL"]),
                        DeviceType = r["LAST_DEVICE_TYPE"] == DBNull.Value ? null : r["LAST_DEVICE_TYPE"].ToString(),
                        DeviceDt   = r["LAST_DEVICE_DT"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["LAST_DEVICE_DT"])
                    };
                }, dps.ToArray());
            // Trang vượt quá số dòng (vd đổi lọc khi đang ở trang 3) -> không có dòng nào để đọc tổng: đếm riêng
            if (data.Count == 0 && page > 1)
                total = (await _db.ExecuteQueryAsync($"{baseSql} SELECT COUNT(*) N FROM PP WHERE 1 = 1 {wAct}",
                    r => Convert.ToInt32(r["N"]), Clone(psList))).FirstOrDefault();

            return Ok(new { success = true, ready = true, summary, data, total, page, page_size,
                            total_pages = (int)Math.Ceiling((double)total / page_size) });
        }
        catch (Exception ex) when (MissingTable(ex)) { return Ok(new { success = true, ready = false, summary = Array.Empty<object>(), data = Array.Empty<object>(), total = 0 }); }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }
}
