using HR_api.Data;
using Microsoft.AspNetCore.Mvc;
using Oracle.ManagedDataAccess.Client;

namespace HR_api.Controllers;

// Nghỉ việc (26/12/2026) — trang HR: đơn xin nghỉ việc (ERP EBM311) + người đã nghỉ (ECM100.RETDAT) để in Quyết định nghỉ việc.
// CHỈ ĐỌC ERP: duyệt / huỷ đơn HR vẫn làm trên ERP. Phân quyền (HR / Admin) nằm ở HR_web như các module khác.
// Chữ trong ERP là font VNI — HR_web đổi sang Unicode trước khi hiển thị / in.
[ApiController]
[Route("apiHR/[controller]")]
public class ResignController : ControllerBase
{
    private readonly OracleService _db;
    public ResignController(OracleService db) => _db = db;

    private static string Like(string? s) => (s ?? "").Trim() + "%";

    // Báo giảm BHXH + số quyết định HR nhập Excel (Scripts/create_resign_bhxh.sql): bản ghi mới nhất của NV cho ĐÚNG lần nghỉ này
    // (RETDAT trùng) hoặc nhập lúc ERP chưa có ngày nghỉ (RETDAT NULL). {0} = cột ngày nghỉ ERP của câu SELECT gọi.
    private const string BhxhMatch = "X.EMPCD = A.EMPCD AND (X.RETDAT IS NULL OR X.RETDAT = {0})";
    private static string BhxhCols(string retdatCol) => $@",
                       (SELECT MAX(X.DECISION_NO) KEEP (DENSE_RANK LAST ORDER BY X.ID) FROM HRMS.HR_RESIGN_BHXH X WHERE {string.Format(BhxhMatch, retdatCol)}) DECISION_NO,
                       (SELECT MAX(X.BHXH_DAT) KEEP (DENSE_RANK LAST ORDER BY X.ID) FROM HRMS.HR_RESIGN_BHXH X WHERE {string.Format(BhxhMatch, retdatCol)}) BHXH_DAT";
    private static string? S(OracleDataReader r, string k) => r[k] == DBNull.Value ? null : r[k].ToString();

    // GET /apiHR/Resign/list?from=yyyyMMdd&to=yyyyMMdd&empcd=&dept=&line=&work= — đơn xin nghỉ việc theo ngày xin nghỉ (SQL resignform của HR)
    [HttpGet("list")]
    public async Task<IActionResult> List(string from, string to, string? empcd, string? dept, string? line, string? work)
    {
        try
        {
            bool hasLog = await HasPrintLogAsync(), hasBhxh = await HasBhxhAsync();
            string printCols = hasLog ? @",
                       (SELECT COUNT(*) FROM HRMS.HR_RESIGN_PRINT_LOG P WHERE P.EMPCD = A.EMPCD AND P.STT = A.STT) PRINT_COUNT,
                       (SELECT TO_CHAR(MAX(P.PRINT_DT), 'YYYY-MM-DD HH24:MI') FROM HRMS.HR_RESIGN_PRINT_LOG P WHERE P.EMPCD = A.EMPCD AND P.STT = A.STT) LAST_PRINT_DT,
                       (SELECT MAX(P.PRINT_BY) KEEP (DENSE_RANK LAST ORDER BY P.PRINT_DT) FROM HRMS.HR_RESIGN_PRINT_LOG P WHERE P.EMPCD = A.EMPCD AND P.STT = A.STT) LAST_PRINT_BY" : "";
            var rows = await _db.ExecuteQueryAsync($@"
                SELECT A.STT, A.EMPCD, B.CNAME, A.INPUT_DAT, A.RESG_DAT, A.TELEPHONE, A.ADDR, A.EMAIL_VS, A.REASON,
                       A.APPROVAL, A.INVALID, A.TAX_COMMIT, C.DEPTNM, C.TEAMNM, C.WORKNM, B.SEXGB, B.IGENTDAT, B.BIRTHDAT, B.RETDAT
                       {printCols}{(hasBhxh ? BhxhCols("B.RETDAT") : "")}
                  FROM HRMS.EBM311 A, HRMS.ECM100 B, HRMS.EAM410 C
                 WHERE A.EMPCD = B.EMPCD
                   AND B.DEPTCD = C.DEPTCD AND B.LINECD = C.LINECD AND B.WORKCD = C.WORKCD
                   AND A.RESG_DAT BETWEEN :FR AND :TT
                   AND A.EMPCD LIKE :E AND B.DEPTCD LIKE :D AND B.LINECD LIKE :L AND B.WORKCD LIKE :W
                 ORDER BY A.RESG_DAT DESC, A.EMPCD",
                r => new
                {
                    STT = S(r, "STT"), EMPCD = S(r, "EMPCD"), CNAME = S(r, "CNAME"), INPUT_DAT = S(r, "INPUT_DAT"), RESG_DAT = S(r, "RESG_DAT"),
                    TELEPHONE = S(r, "TELEPHONE"), ADDR = S(r, "ADDR"), EMAIL_VS = S(r, "EMAIL_VS"), REASON = S(r, "REASON"),
                    APPROVAL = S(r, "APPROVAL"), INVALID = S(r, "INVALID"), TAX_COMMIT = S(r, "TAX_COMMIT"),
                    DEPTNM = S(r, "DEPTNM"), TEAMNM = S(r, "TEAMNM"), WORKNM = S(r, "WORKNM"),
                    SEXGB = S(r, "SEXGB"), IGENTDAT = S(r, "IGENTDAT"), BIRTHDAT = S(r, "BIRTHDAT"), RETDAT = S(r, "RETDAT"),
                    PRINT_COUNT = hasLog ? Convert.ToInt32(r["PRINT_COUNT"]) : (int?)null,
                    LAST_PRINT_DT = hasLog ? S(r, "LAST_PRINT_DT") : null, LAST_PRINT_BY = hasLog ? S(r, "LAST_PRINT_BY") : null,
                    DECISION_NO = hasBhxh ? S(r, "DECISION_NO") : null, BHXH_DAT = hasBhxh ? S(r, "BHXH_DAT") : null
                },
                new OracleParameter("FR", from), new OracleParameter("TT", to), new OracleParameter("E", Like(empcd)),
                new OracleParameter("D", Like(dept)), new OracleParameter("L", Like(line)), new OracleParameter("W", Like(work)));
            return Ok(new { success = true, printLog = hasLog, bhxh = hasBhxh, data = rows });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // GET /apiHR/Resign/retired?from=&to=&empcd=&dept=&line=&work=&empcds=a,b,c — người đã nghỉ (SQL retireform của HR) + dữ liệu in Quyết định:
    // số sổ BHXH (OLDAGE_NO), số định danh (JUMINNO), STT + nơi cư trú lấy từ đơn xin nghỉ MỚI NHẤT còn hiệu lực (EBM311).
    // empcds (in nhiều): bỏ qua lọc ngày, lấy đúng danh sách HR đã tick.
    // bhxh=yyyyMM (lọc theo tháng báo giảm, HR 29/12/2026): bỏ qua lọc ngày nghỉ — có người nghỉ tháng 12, tháng 1 mới báo giảm.
    [HttpGet("retired")]
    public async Task<IActionResult> Retired(string? from, string? to, string? empcd, string? dept, string? line, string? work, string? empcds, string? bhxh)
    {
        try
        {
            var ps = new List<OracleParameter>();
            string where;
            bool hasBhxh = await HasBhxhAsync();
            bool byMonth = hasBhxh && bhxh is { Length: 6 } && bhxh.All(char.IsDigit);
            if (byMonth)
            {
                // xét bản nhập MỚI NHẤT của lần nghỉ này (nhập lại đổi tháng thì chỉ hiện ở tháng mới)
                where = $@"A.EMPCD IN (SELECT X.EMPCD FROM HRMS.HR_RESIGN_BHXH X WHERE SUBSTR(X.BHXH_DAT, 1, 6) = :M)
                       AND SUBSTR((SELECT MAX(X.BHXH_DAT) KEEP (DENSE_RANK LAST ORDER BY X.ID) FROM HRMS.HR_RESIGN_BHXH X WHERE {string.Format(BhxhMatch, "A.RETDAT")}), 1, 6) = :M2";
                ps.Add(new OracleParameter("M", bhxh)); ps.Add(new OracleParameter("M2", bhxh));
            }
            else if (!string.IsNullOrWhiteSpace(empcds))
            {
                var ids = empcds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                .Where(x => x.All(char.IsLetterOrDigit)).Distinct().Take(500).ToList();
                if (ids.Count == 0) return Ok(new { success = true, data = Array.Empty<object>() });
                where = "A.EMPCD IN (" + string.Join(",", ids.Select((_, i) => ":P" + i)) + ")";
                ps.AddRange(ids.Select((x, i) => new OracleParameter("P" + i, x)));
            }
            else
            {
                where = "A.RETDAT BETWEEN :FR AND :TT AND A.EMPCD LIKE :E AND A.DEPTCD LIKE :D AND A.LINECD LIKE :L AND A.WORKCD LIKE :W";
                ps.AddRange(new[] { new OracleParameter("FR", from ?? ""), new OracleParameter("TT", to ?? ""), new OracleParameter("E", Like(empcd)),
                                    new OracleParameter("D", Like(dept)), new OracleParameter("L", Like(line)), new OracleParameter("W", Like(work)) });
            }
            // Log in (Scripts/create_resign_print_log.sql) — chưa chạy script thì bỏ 3 cột này, trang vẫn in được
            bool hasLog = await HasPrintLogAsync();
            string printCols = hasLog ? @",
                       (SELECT COUNT(*) FROM HRMS.HR_RESIGN_PRINT_LOG P WHERE P.EMPCD = A.EMPCD AND (NVL(P.RETDAT, '-') = NVL(A.RETDAT, '-') OR P.STT = (SELECT MAX(R.STT) FROM HRMS.EBM311 R WHERE R.EMPCD = A.EMPCD AND NVL(R.INVALID, 'N') <> 'Y'))) PRINT_COUNT,
                       (SELECT TO_CHAR(MAX(P.PRINT_DT), 'YYYY-MM-DD HH24:MI') FROM HRMS.HR_RESIGN_PRINT_LOG P WHERE P.EMPCD = A.EMPCD AND (NVL(P.RETDAT, '-') = NVL(A.RETDAT, '-') OR P.STT = (SELECT MAX(R.STT) FROM HRMS.EBM311 R WHERE R.EMPCD = A.EMPCD AND NVL(R.INVALID, 'N') <> 'Y'))) LAST_PRINT_DT,
                       (SELECT MAX(P.PRINT_BY) KEEP (DENSE_RANK LAST ORDER BY P.PRINT_DT) FROM HRMS.HR_RESIGN_PRINT_LOG P WHERE P.EMPCD = A.EMPCD AND (NVL(P.RETDAT, '-') = NVL(A.RETDAT, '-') OR P.STT = (SELECT MAX(R.STT) FROM HRMS.EBM311 R WHERE R.EMPCD = A.EMPCD AND NVL(R.INVALID, 'N') <> 'Y'))) LAST_PRINT_BY" : "";
            var rows = await _db.ExecuteQueryAsync($@"
                SELECT A.EMPCD, A.CNAME, A.IGENTDAT, A.BIRTHDAT, A.RETDAT, A.RET_REASON, A.JUMINNO, A.OLDAGE_NO, A.SEXGB, A.DIRECTYN, A.HOMETEL,
                       B.DEPTNM, B.TEAMNM, B.WORKNM, A.ADDRESS_ETC,
                       -- EAM510 khớp nhiều dòng cho 1 cặp tỉnh/xã (SQL gốc phải DISTINCT) -> lấy tên bằng truy vấn con, mỗi NV đúng 1 dòng
                       (SELECT MAX(C.CODE_NAME1_N) FROM HRMS.EAM510 C WHERE C.CODE1_N = A.BONADDR3 AND C.CODE3_N = A.BONADDR1) CODE_NAME1_N,
                       (SELECT MAX(C.CODE_NAME3_N) FROM HRMS.EAM510 C WHERE C.CODE1_N = A.BONADDR3 AND C.CODE3_N = A.BONADDR1) CODE_NAME3_N,
                       (SELECT CD_NM1 FROM APPS.COMM100 WHERE MAJOR_CD = 'R0001' AND MINOR_CD = A.RET_REASON) RET_NEW,
                       (SELECT MAX(R.STT) KEEP (DENSE_RANK LAST ORDER BY R.STT) FROM HRMS.EBM311 R WHERE R.EMPCD = A.EMPCD AND NVL(R.INVALID, 'N') <> 'Y') STT,
                       (SELECT MAX(R.ADDR) KEEP (DENSE_RANK LAST ORDER BY R.STT) FROM HRMS.EBM311 R WHERE R.EMPCD = A.EMPCD AND NVL(R.INVALID, 'N') <> 'Y') RESG_ADDR,
                       (SELECT MAX(R.REASON) KEEP (DENSE_RANK LAST ORDER BY R.STT) FROM HRMS.EBM311 R WHERE R.EMPCD = A.EMPCD AND NVL(R.INVALID, 'N') <> 'Y') RESG_REASON,
                       (SELECT MAX(R.RESG_DAT) KEEP (DENSE_RANK LAST ORDER BY R.STT) FROM HRMS.EBM311 R WHERE R.EMPCD = A.EMPCD AND NVL(R.INVALID, 'N') <> 'Y') RESG_DAT
                       {printCols}{(hasBhxh ? BhxhCols("A.RETDAT") : "")}
                  FROM HRMS.ECM100 A, HRMS.EAM410 B
                 WHERE A.DEPTCD = B.DEPTCD AND A.LINECD = B.LINECD AND A.WORKCD = B.WORKCD
                   AND {where}
                 ORDER BY A.RETDAT DESC, A.EMPCD",
                r => new
                {
                    EMPCD = S(r, "EMPCD"), CNAME = S(r, "CNAME"), IGENTDAT = S(r, "IGENTDAT"), BIRTHDAT = S(r, "BIRTHDAT"), RETDAT = S(r, "RETDAT"),
                    RET_REASON = S(r, "RET_REASON"), RET_NEW = S(r, "RET_NEW"), JUMINNO = S(r, "JUMINNO"), OLDAGE_NO = S(r, "OLDAGE_NO"),
                    SEXGB = S(r, "SEXGB"), DIRECTYN = S(r, "DIRECTYN"), HOMETEL = S(r, "HOMETEL"),
                    DEPTNM = S(r, "DEPTNM"), TEAMNM = S(r, "TEAMNM"), WORKNM = S(r, "WORKNM"),
                    // hộ khẩu: số nhà/ấp (ADDRESS_ETC) - xã (CODE_NAME3_N) - tỉnh (CODE_NAME1_N)
                    ADDRESS_ETC = S(r, "ADDRESS_ETC"), WARD = S(r, "CODE_NAME3_N"), PROVINCE = S(r, "CODE_NAME1_N"),
                    STT = S(r, "STT"), RESG_ADDR = S(r, "RESG_ADDR"), RESG_REASON = S(r, "RESG_REASON"), RESG_DAT = S(r, "RESG_DAT"),
                    SENIORITY = Seniority(S(r, "IGENTDAT"), S(r, "RETDAT")),
                    PRINT_COUNT = hasLog ? Convert.ToInt32(r["PRINT_COUNT"]) : (int?)null,
                    LAST_PRINT_DT = hasLog ? S(r, "LAST_PRINT_DT") : null,
                    LAST_PRINT_BY = hasLog ? S(r, "LAST_PRINT_BY") : null,
                    DECISION_NO = hasBhxh ? S(r, "DECISION_NO") : null, BHXH_DAT = hasBhxh ? S(r, "BHXH_DAT") : null
                }, ps.ToArray());
            return Ok(new { success = true, printLog = hasLog, bhxh = hasBhxh, data = rows });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    private Task<bool> HasPrintLogAsync() => HasTableAsync("HR_RESIGN_PRINT_LOG");
    private Task<bool> HasBhxhAsync() => HasTableAsync("HR_RESIGN_BHXH");
    private async Task<bool> HasTableAsync(string t) =>
        (await _db.ExecuteQueryAsync("SELECT COUNT(*) N FROM ALL_TABLES WHERE OWNER = 'HRMS' AND TABLE_NAME = :T",
            r => Convert.ToInt32(r["N"]), new OracleParameter("T", t))).FirstOrDefault() > 0;
    private async Task<bool> LogHasDecisionNoAsync() =>
        (await _db.ExecuteQueryAsync("SELECT COUNT(*) N FROM ALL_TAB_COLUMNS WHERE OWNER = 'HRMS' AND TABLE_NAME = 'HR_RESIGN_PRINT_LOG' AND COLUMN_NAME = 'DECISION_NO'",
            r => Convert.ToInt32(r["N"]))).FirstOrDefault() > 0;

    public class PrintLogBody { public List<string> EMPCDS { get; set; } = new(); public string? GM_NAME { get; set; } public string? ACTOR_EMPCD { get; set; } }

    // POST /apiHR/Resign/print-log — trang in gọi khi HR bấm In (in lại cũng ghi thêm dòng). Ghi kèm RETDAT + STT hiện tại của NV.
    [HttpPost("print-log")]
    public async Task<IActionResult> PrintLog([FromBody] PrintLogBody b)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(b.ACTOR_EMPCD)) return Ok(new { success = false, message = "Thiếu người in" });
            if (!await HasPrintLogAsync()) return Ok(new { success = false, message = "Chưa tạo bảng log in (Scripts/create_resign_print_log.sql)" });
            int n = 0;
            // số quyết định đã in (bảng báo giảm BHXH) — chỉ ghi khi đã chạy create_resign_bhxh.sql (có cột + có bảng)
            bool withNo = await LogHasDecisionNoAsync() && await HasBhxhAsync();
            string noCol = withNo ? ", DECISION_NO" : "";
            string noVal = withNo ? $@",
                           (SELECT MAX(X.DECISION_NO) KEEP (DENSE_RANK LAST ORDER BY X.ID) FROM HRMS.HR_RESIGN_BHXH X WHERE {string.Format(BhxhMatch, "A.RETDAT")})" : "";
            foreach (var e in b.EMPCDS.Where(x => !string.IsNullOrWhiteSpace(x) && x.All(char.IsLetterOrDigit)).Distinct().Take(500))
                n += await _db.ExecuteNonQueryAsync($@"
                    INSERT INTO HRMS.HR_RESIGN_PRINT_LOG (ID, EMPCD, RETDAT, STT, GM_NAME, PRINT_BY, PRINT_DT{noCol})
                    SELECT HRMS.SEQ_HR_RESIGN_PRINT_LOG.NEXTVAL, A.EMPCD, A.RETDAT,
                           (SELECT MAX(R.STT) FROM HRMS.EBM311 R WHERE R.EMPCD = A.EMPCD AND NVL(R.INVALID, 'N') <> 'Y'), :G, :U, SYSDATE{noVal}
                      FROM HRMS.ECM100 A WHERE A.EMPCD = :E",
                    new OracleParameter("G", OracleDbType.NVarchar2) { Value = (object?)b.GM_NAME?.Trim() ?? DBNull.Value },
                    new OracleParameter("U", b.ACTOR_EMPCD), new OracleParameter("E", e));
            return Ok(new { success = true, count = n });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // GET /apiHR/Resign/bhxh/months — các tháng báo giảm đã nhập (mới nhất trước) + số người, cho ô lọc "Tháng báo giảm"
    [HttpGet("bhxh/months")]
    public async Task<IActionResult> BhxhMonths()
    {
        try
        {
            if (!await HasBhxhAsync()) return Ok(new { success = true, bhxh = false, data = Array.Empty<object>() });
            var rows = await _db.ExecuteQueryAsync(@"
                SELECT SUBSTR(BHXH_DAT, 1, 6) M, COUNT(DISTINCT EMPCD) N FROM HRMS.HR_RESIGN_BHXH
                 GROUP BY SUBSTR(BHXH_DAT, 1, 6) ORDER BY 1 DESC",
                r => new { M = S(r, "M"), N = Convert.ToInt32(r["N"]) });
            return Ok(new { success = true, bhxh = true, data = rows });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    public class BhxhRow { public string EMPCD { get; set; } = ""; public string BHXH_DAT { get; set; } = ""; public string DECISION_NO { get; set; } = ""; }
    public class BhxhImportBody { public List<BhxhRow> ROWS { get; set; } = new(); public bool DRY_RUN { get; set; } public string? ACTOR_EMPCD { get; set; } }

    // POST /apiHR/Resign/bhxh/import — HR nhập Excel báo giảm. DRY_RUN = chỉ kiểm (xem trước): NV có trên ERP không, ngày nghỉ ERP,
    // số QĐ đang có (nhập lại = ghi đè). Lưu: gắn theo RETDAT hiện tại của NV, xoá bản cũ cùng NV + cùng lần nghỉ rồi thêm mới.
    // HR_web đã đọc file, chuẩn hoá ngày (yyyyMMdd) + số QĐ + bỏ dòng trùng trước khi gọi.
    [HttpPost("bhxh/import")]
    public async Task<IActionResult> BhxhImport([FromBody] BhxhImportBody b)
    {
        try
        {
            if (!await HasBhxhAsync()) return Ok(new { success = false, message = "Chưa tạo bảng báo giảm BHXH (Scripts/create_resign_bhxh.sql) — báo IT chạy script." });
            var rows = b.ROWS.Where(x => x.EMPCD.Length is > 0 and <= 20 && x.EMPCD.All(char.IsLetterOrDigit)
                                      && x.BHXH_DAT.Length == 8 && x.BHXH_DAT.All(char.IsDigit) && x.DECISION_NO.Trim().Length is > 0 and <= 40)
                             .Take(3000).ToList();
            if (!b.DRY_RUN && string.IsNullOrWhiteSpace(b.ACTOR_EMPCD)) return Ok(new { success = false, message = "Thiếu người nhập" });
            var result = new List<object>();
            int saved = 0;
            foreach (var x in rows)
            {
                var emp = (await _db.ExecuteQueryAsync($@"
                    SELECT A.CNAME, A.RETDAT,
                           (SELECT MAX(X.DECISION_NO) KEEP (DENSE_RANK LAST ORDER BY X.ID) FROM HRMS.HR_RESIGN_BHXH X WHERE {string.Format(BhxhMatch, "A.RETDAT")}) OLD_NO,
                           (SELECT MAX(X.BHXH_DAT) KEEP (DENSE_RANK LAST ORDER BY X.ID) FROM HRMS.HR_RESIGN_BHXH X WHERE {string.Format(BhxhMatch, "A.RETDAT")}) OLD_DAT
                      FROM HRMS.ECM100 A WHERE A.EMPCD = :E",
                    r => new { CNAME = S(r, "CNAME"), RETDAT = S(r, "RETDAT"), OLD_NO = S(r, "OLD_NO"), OLD_DAT = S(r, "OLD_DAT") },
                    new OracleParameter("E", x.EMPCD))).FirstOrDefault();
                if (emp != null && !b.DRY_RUN)
                {
                    await _db.ExecuteNonQueryAsync("DELETE FROM HRMS.HR_RESIGN_BHXH WHERE EMPCD = :E AND NVL(RETDAT, '-') = NVL(:R, '-')",
                        new OracleParameter("E", x.EMPCD), new OracleParameter("R", (object?)emp.RETDAT ?? DBNull.Value));
                    saved += await _db.ExecuteNonQueryAsync(@"
                        INSERT INTO HRMS.HR_RESIGN_BHXH (ID, EMPCD, RETDAT, BHXH_DAT, DECISION_NO, UPLOAD_BY, UPLOAD_DT)
                        VALUES (HRMS.SEQ_HR_RESIGN_BHXH.NEXTVAL, :E, :R, :D, :N, :U, SYSDATE)",
                        new OracleParameter("E", x.EMPCD), new OracleParameter("R", (object?)emp.RETDAT ?? DBNull.Value),
                        new OracleParameter("D", x.BHXH_DAT), new OracleParameter("N", OracleDbType.NVarchar2) { Value = x.DECISION_NO.Trim() },
                        new OracleParameter("U", b.ACTOR_EMPCD));
                }
                result.Add(new { x.EMPCD, x.BHXH_DAT, x.DECISION_NO, FOUND = emp != null, emp?.CNAME, emp?.RETDAT, emp?.OLD_NO, emp?.OLD_DAT });
            }
            return Ok(new { success = true, saved, data = result });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    // Thâm niên như retireform của HR: số tháng = FLOOR(MONTHS_BETWEEN(RETDAT + 1 tháng, IGENTDAT)) -> <1 mths / 1-3 / 4-6 / 1 year / 2..25 years / >25 years
    private static string? Seniority(string? igent, string? ret)
    {
        if (!DateTime.TryParseExact(igent, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var a)
         || !DateTime.TryParseExact(ret, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var b)) return null;
        b = b.AddMonths(1);
        int m = (b.Year - a.Year) * 12 + b.Month - a.Month;
        // MONTHS_BETWEEN của Oracle: chưa tới ngày trong tháng thì chưa đủ tháng (trừ khi cả 2 là ngày cuối tháng)
        bool bothLast = a.Day == DateTime.DaysInMonth(a.Year, a.Month) && b.Day == DateTime.DaysInMonth(b.Year, b.Month);
        if (b.Day < a.Day && !bothLast) m--;
        return m switch
        {
            < 1 => "<1 mths",
            <= 3 => "1-3 mths",
            <= 6 => "4-6 mths",
            <= 12 => "1 year",
            > 300 => ">25 years",
            _ => $"{(m - 1) / 12 + 1} years"
        };
    }
}
