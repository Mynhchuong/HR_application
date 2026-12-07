using HR_api.Data;
using HR_api.Helpers;
using Oracle.ManagedDataAccess.Client;

namespace HR_api.Services;

// Theo dõi nghỉ hưu (07/12/2026, file HR "THEO DÕI NGHỈ HƯU") — ngày đủ tuổi / nghỉ hưu tính từ ECM100 (RetirementCalc),
// HR_RETIREMENT_TRACK chỉ lưu phần HR ghi tay (tiếp tục làm sau tuổi hưu, đơn nghỉ hưu, ghi chú),
// HR_RETIREMENT_CONFIG.NOTICE_DAYS = số ngày HR mời NV trao đổi trước ngày đủ tuổi (HR cài; bảng chưa tạo -> 45).
public class RetirementService
{
    private readonly OracleService _db;
    public RetirementService(OracleService db) => _db = db;

    public const int NoticeDaysDefault = 45;

    // Nhóm chức danh như file HR (đối chiếu ECM100.JIKWICD với cột Position, 07/12/2026); mã >= 96 = chức danh Hàn (Expat)
    public static string PositionGroup(string? jikwicd)
    {
        if (!int.TryParse(jikwicd, out var c)) return "WORKER";
        if (c >= 96) return "EXPAT";
        return c switch
        {
            10 => "WORKER",
            22 or 25 or 28 or 29 or 31 or 33 or 34 => "TEAMLEAD",   // Team Leader / V. Team Leader / RQC
            30 => "STAFF",
            24 or 36 or 50 => "SUPERVISOR",                        // Supervisor / Prod Supervisor
            20 or 26 or 27 or 35 or 40 or 41 or 90 => "MANAGER",   // Manager / S. Manager / Prod Manager / Director
            _ => "STAFF"
        };
    }

    public async Task<int> NoticeDaysAsync()
    {
        try
        {
            var v = (await _db.ExecuteQueryAsync("SELECT NOTICE_DAYS FROM HRMS.HR_RETIREMENT_CONFIG WHERE ID = 1",
                r => Convert.ToInt32(r["NOTICE_DAYS"]))).FirstOrDefault();
            return v > 0 ? v : NoticeDaysDefault;
        }
        catch { return NoticeDaysDefault; }   // bảng chưa tạo
    }

    public async Task<(bool ok, string msg)> SetNoticeDaysAsync(int days, string actor)
    {
        if (days is < 1 or > 365) return (false, "Số ngày phải từ 1 đến 365");
        int n = await _db.ExecuteNonQueryAsync("UPDATE HRMS.HR_RETIREMENT_CONFIG SET NOTICE_DAYS = :D, UPDT_ID = :A, UPDT_DT = SYSDATE WHERE ID = 1",
            new OracleParameter("D", days), new OracleParameter("A", actor));
        if (n == 0)
            await _db.ExecuteNonQueryAsync("INSERT INTO HRMS.HR_RETIREMENT_CONFIG (ID, NOTICE_DAYS, UPDT_ID, UPDT_DT) VALUES (1, :D, :A, SYSDATE)",
                new OracleParameter("D", days), new OracleParameter("A", actor));
        return (true, $"Đã lưu: mời trao đổi trước {days} ngày");
    }

    // Danh sách NV đang làm (hoặc 1 NV) + ngày nghỉ hưu tính sẵn. CNAME / tên bộ phận để nguyên (VNI) — HR_web đổi Unicode.
    public async Task<List<Dictionary<string, object?>>> ListAsync(string? empcd = null)
    {
        int notice = await NoticeDaysAsync();
        bool trackReady = true;
        string sql(bool withTrack) => $@"
            SELECT E.EMPCD, E.CNAME, E.SEXGB, E.BIRTHDAT, E.IGENTDAT, E.JIKWICD, E.JEAJIKGB,
                   E.DEPTCD, E.LINECD, E.WORKCD, B.DEPTNM, B.TEAMNM, B.WORKNM
                   {(withTrack ? ", T.CONTINUE_WORK, T.LETTER_SUBMITTED, T.LETTER_DATE, T.REMARK, T.BIRTH_FIX, T.UPDT_ID, T.UPDT_DT" : "")}
              FROM HRMS.ECM100 E
              LEFT JOIN (SELECT DEPTCD, LINECD, WORKCD, MAX(DEPTNM) DEPTNM, MAX(TEAMNM) TEAMNM, MAX(WORKNM) WORKNM
                           FROM HRMS.EAM410 GROUP BY DEPTCD, LINECD, WORKCD) B
                     ON B.DEPTCD = E.DEPTCD AND B.LINECD = E.LINECD AND B.WORKCD = E.WORKCD
              {(withTrack ? "LEFT JOIN HRMS.HR_RETIREMENT_TRACK T ON T.EMPCD = E.EMPCD" : "")}
             WHERE {(empcd == null ? "E.JEAJIKGB = 'Y'" : "E.EMPCD = :E")}";
        // Tham số tạo mới mỗi lần — OracleParameter không dùng lại được cho câu thứ 2 (ORA-50030)
        OracleParameter[] Ps() => empcd == null ? Array.Empty<OracleParameter>() : new[] { new OracleParameter("E", empcd) };
        List<Dictionary<string, object?>> rows;
        try { rows = await _db.ExecuteQueryAsync(sql(true), Map, Ps()); }
        catch (OracleException ex) when (ex.Number == 942) { trackReady = false; rows = await _db.ExecuteQueryAsync(sql(false), Map, Ps()); }   // bảng chưa tạo

        var today = DateTime.Today;
        foreach (var d in rows)
        {
            // Ngày sinh HR sửa (ERP sai) được ưu tiên — file HR có ~21 NV như vậy
            DateTime? birth = trackReady && d.GetValueOrDefault("BIRTH_FIX") is string bf && DateTime.TryParse(bf, out var bfd) ? bfd
                            : RetirementCalc.ParseYmd(d["BIRTHDAT"]?.ToString());
            var calc = RetirementCalc.Compute(d["SEXGB"]?.ToString(), birth);
            bool cont = trackReady && d["CONTINUE_WORK"]?.ToString() == "Y";
            d["POS_GROUP"]   = PositionGroup(d["JIKWICD"]?.ToString());
            d["CONTINUE"]    = cont;
            d["LETTER"]      = trackReady && d["LETTER_SUBMITTED"]?.ToString() == "Y";
            d["AGE_TEXT"]    = calc?.AgeText;
            d["REACH_DATE"]  = calc?.ReachDate.ToString("yyyy-MM-dd");
            d["RETIRE_DATE"] = calc?.RetireDate.ToString("yyyy-MM-dd");
            DateTime? noticeDt = calc?.ReachDate.AddDays(-notice);
            d["NOTICE_DATE"] = noticeDt?.ToString("yyyy-MM-dd");
            // Trạng thái: tiếp tục làm sau tuổi hưu > đã đủ tuổi > đến hạn mời trao đổi > sắp tới hạn (30 ngày) > bình thường
            d["STATUS"] = calc == null ? "NODATA"
                : cont ? "CONTINUE"
                : today >= calc.ReachDate ? "PAST"
                : today >= noticeDt ? "NOTICE_DUE"
                : (noticeDt!.Value - today).TotalDays <= 30 ? "NOTICE_SOON"
                : "NORMAL";
            foreach (var k in new[] { "CONTINUE_WORK", "LETTER_SUBMITTED", "JEAJIKGB" }) d.Remove(k);
        }
        return rows;
    }

    private static Dictionary<string, object?> Map(OracleDataReader r)
    {
        var d = new Dictionary<string, object?>();
        for (int i = 0; i < r.FieldCount; i++)
        {
            var v = r.GetValue(i);
            d[r.GetName(i)] = v == DBNull.Value ? null : v is DateTime dt ? dt.ToString("yyyy-MM-dd") : v;
        }
        return d;
    }

    // HR ghi tay cho 1 NV (MERGE: chưa có dòng thì tạo)
    // keepRemark: nhập từ file Excel -> không đè ghi chú HR đã gõ trên trang
    // birthFix: ngày sinh HR sửa (trống = dùng ERP)
    public async Task<(bool ok, string msg)> UpdateAsync(string empcd, bool cont, bool letter, string? letterDate, string? remark, string actor,
                                                         bool keepRemark = false, string? birthFix = null)
    {
        if (string.IsNullOrWhiteSpace(empcd)) return (false, "Thiếu mã NV");
        DateTime? bfx = null;
        if (!string.IsNullOrWhiteSpace(birthFix))
        {
            if (!DateTime.TryParse(birthFix, out var b) || b.Year < 1930 || b > DateTime.Today.AddYears(-15)) return (false, "Ngày sinh sửa không hợp lệ");
            bfx = b.Date;
        }
        DateTime? ld = null;
        if (letter && !string.IsNullOrWhiteSpace(letterDate))
        {
            if (!DateTime.TryParse(letterDate, out var x)) return (false, "Ngày nộp đơn không hợp lệ");
            ld = x.Date;
        }
        remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim();
        if (remark?.Length > 500) remark = remark[..500];
        await _db.ExecuteNonQueryAsync(@"
            MERGE INTO HRMS.HR_RETIREMENT_TRACK T USING (SELECT :E EMPCD FROM DUAL) S ON (T.EMPCD = S.EMPCD)
            WHEN MATCHED THEN UPDATE SET CONTINUE_WORK = :C, LETTER_SUBMITTED = :L, LETTER_DATE = :LD,
                                         REMARK = CASE WHEN :KR = 'Y' THEN T.REMARK ELSE :R END, BIRTH_FIX = :BF, UPDT_ID = :A, UPDT_DT = SYSDATE
            WHEN NOT MATCHED THEN INSERT (EMPCD, CONTINUE_WORK, LETTER_SUBMITTED, LETTER_DATE, REMARK, BIRTH_FIX, UPDT_ID, UPDT_DT)
                                  VALUES (:E, :C, :L, :LD, :R, :BF, :A, SYSDATE)",
            new OracleParameter("E", empcd.Trim()), new OracleParameter("C", cont ? "Y" : "N"), new OracleParameter("L", letter ? "Y" : "N"),
            new OracleParameter("LD", OracleDbType.Date) { Value = (object?)ld ?? DBNull.Value },
            new OracleParameter("R", OracleDbType.NVarchar2) { Value = (object?)remark ?? DBNull.Value },
            new OracleParameter("A", actor), new OracleParameter("KR", keepRemark ? "Y" : "N"),
            new OracleParameter("BF", OracleDbType.Date) { Value = (object?)bfx ?? DBNull.Value });
        return (true, "Đã cập nhật");
    }
}
