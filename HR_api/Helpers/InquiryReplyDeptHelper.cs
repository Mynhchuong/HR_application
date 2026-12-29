using Oracle.ManagedDataAccess.Client;
using HR_api.Data;

namespace HR_api.Helpers;

/// <summary>
/// Phòng trả lời Hộp thư (29/12/2026) — đọc từ "Cài đặt trả lời": HR_DEPT_ROLES mã &lt; 100 + HR_INQUIRY_REPLY_CFG.CAN_REPLY = 'Y',
/// trừ Căn tin (tài khoản riêng, không quản lý câu trả lời mẫu). Cache 60 giây. Thay cho danh sách ghi cứng "GA", "Công đoàn"
/// -> thêm phòng mới chỉ cần chạy SQL (xem HR_web/Helpers/InquiryReplyDepts.cs).
/// </summary>
public static class InquiryReplyDeptHelper
{
    private static volatile string[]? _cache;
    private static DateTime _at = DateTime.MinValue;

    public static async Task<string[]> GetNamesAsync(OracleService db)
    {
        if (_cache != null && DateTime.UtcNow - _at < TimeSpan.FromSeconds(60)) return _cache;
        try
        {
            var rows = await db.ExecuteQueryAsync(@"
                SELECT D.ROLE_NAME FROM HRMS.HR_DEPT_ROLES D
                  JOIN HRMS.HR_INQUIRY_REPLY_CFG C ON C.DEPT_ROLE_ID = D.ID
                 WHERE D.ID < :PIC_FROM AND C.CAN_REPLY = 'Y' AND D.ROLE_NAME <> 'Canteen'",
                r => r["ROLE_NAME"]?.ToString() ?? "", new OracleParameter("PIC_FROM", DeptRoleHelper.PicOnlyIdFrom));
            _cache = rows.Where(n => n != "").ToArray();
            _at = DateTime.UtcNow;
        }
        catch { _cache ??= new[] { "HR", "CSR", "GA", "Công đoàn" }; _at = DateTime.UtcNow.AddSeconds(-45); }   // bảng chưa có / lỗi: như trước
        return _cache;
    }
}
