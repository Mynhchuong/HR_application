using HR_api.Data;

namespace HR_api.Services;

// Dọn NV đã nghỉ (ECM100.JEAJIKGB <> 'Y') — 24/12/2026 nối Tài khoản / Phân quyền phạm vi / Phân công đánh giá / Sơ đồ:
//   - HR_USERS: khoá (IS_ACTIVE = 0), không xoá — giữ lịch sử, mở lại được nếu đi làm lại.
//   - HR_USERS_DEPT: xoá phạm vi (người nghỉ không duyệt gì nữa; đi làm lại HR thêm lại ở /UserDept).
//     Chỉ xoá khi CÓ hồ sơ ECM100 mà đã nghỉ — mã không có hồ sơ (tài khoản đặc biệt) để HR tự xem ở bộ lọc "Cần xem lại".
//   - HR_EVAL_ASSIGN: KHÔNG tự xoá (xoá thì hồ sơ đánh giá bỏ qua cấp đó) — trang Phân công đã báo đỏ + lọc "có người đã nghỉ".
//   - HR_ORG_NODE: không đụng — sơ đồ đã hiện hộp đỏ để HR thay người.
// Gọi từ: account/sync-resigned (HR mở Quản lý tài khoản) + ResignedCleanupService (hằng ngày 2h30).
public static class ResignedCleanup
{
    public static async Task<(int Disabled, int ScopeRemoved)> RunAsync(OracleService db)
    {
        int disabled = await db.ExecuteNonQueryAsync(@"
            UPDATE HRMS.HR_USERS SET IS_ACTIVE = 0, UPDT_ID = 'SYSTEM', UPDT_DT = SYSDATE
             WHERE IS_ACTIVE = 1
               AND EMPCD IN (SELECT EMPCD FROM HRMS.ECM100 WHERE NVL(JEAJIKGB, 'N') != 'Y')");
        int scope = await db.ExecuteNonQueryAsync(@"
            DELETE FROM HRMS.HR_USERS_DEPT
             WHERE EMPCD IN (SELECT EMPCD FROM HRMS.ECM100 WHERE NVL(JEAJIKGB, 'N') != 'Y')");
        if (disabled > 0 || scope > 0)
            Console.WriteLine($"[ResignedCleanup] khoá {disabled} tài khoản, xoá {scope} dòng phạm vi của NV đã nghỉ");
        return (disabled, scope);
    }
}
