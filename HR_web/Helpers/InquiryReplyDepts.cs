using HR_web.API.Service;
using HR_web.Models.Account;
using Newtonsoft.Json.Linq;

namespace HR_web.Helpers;

// Phòng ban của Hộp thư — NGUỒN DUY NHẤT (29/12/2026). Trước đây tên phòng ghi cứng ở menu, _Layout, chuyển hướng
// thông báo, quyền câu trả lời mẫu... -> mỗi lần thêm phòng (Công đoàn, An ninh) phải sửa code nhiều chỗ, sót là lỗi.
// Giờ đọc "Cài đặt trả lời" (API Inquiry/reply-cfg = HR_DEPT_ROLES mã < 100 + HR_INQUIRY_REPLY_CFG), cache 60 giây.
//
// THÊM PHÒNG MỚI = CHỈ CHẠY SQL, KHÔNG SỬA CODE:
//   1) INSERT INTO HRMS.HR_DEPT_ROLES (ID, ROLE_NAME) VALUES (<mã < 100>, '<Tên phòng>');
//   2) CSR vào Hộp thư > Cài đặt trả lời bật "Được trả lời" (hoặc INSERT HR_INQUIRY_REPLY_CFG ... CAN_REPLY = 'Y')
//   3) Gán người: Quản lý tài khoản > Role phòng ban (hoặc UPDATE HR_USERS SET DEPT_ROLE_ID = <mã>)
//   -> người đó tự có menu "<Tên phòng> > Hội thoại của phòng" (web + app), số tin chưa đọc, mở được link thông báo,
//      dùng / quản lý câu trả lời mẫu. Riêng công tắc Hỏi AI toàn công ty là quyền riêng (AiToggleDepts), phòng mới không tự có.
public static class InquiryReplyDepts
{
    public sealed record Dept(int Id, string Name, bool CanReply, bool SendDirect, string Color);

    // Dùng khi chưa chạy script / API lỗi lần đầu — đúng như trước khi có trang Cài đặt trả lời
    private static readonly List<Dept> Default = new()
    {
        new(1, "HR", true, true, "#2563eb"), new(2, "CSR", true, true, "#7c3aed"), new(4, "GA", true, false, "#0d9488")
    };
    private static volatile List<Dept>? _cache;
    private static DateTime _at = DateTime.MinValue;
    private static readonly SemaphoreSlim _lock = new(1, 1);

    // Phòng có giao diện riêng (menu Nhân sự / CSR, Căn tin có trang Phản ánh món ăn) — không dùng khối menu chung
    private static readonly HashSet<string> OwnUi = new(StringComparer.Ordinal) { "HR", "CSR", "Canteen" };

    // Quyền RIÊNG: bật/tắt tính năng Hỏi AI cho cả công ty. Ngoài HR / CSR chỉ các phòng ghi ở đây (giữ như trước 29/12/2026).
    // Phòng mới KHÔNG tự có quyền này — muốn cho thì thêm tên vào đây (cố ý bắt sửa code: quyền ảnh hưởng toàn công ty).
    public static readonly string[] AiToggleDepts = { "GA", "Công đoàn" };

    /// <summary>Danh sách đang cache (đồng bộ, cho menu / layout). Gọi <see cref="GetAsync"/> trước để làm mới.</summary>
    public static IReadOnlyList<Dept> Current => _cache ?? Default;

    // Gọi trên đường render mọi trang -> hạn chờ ngắn. Còn hạn (kể cả khi lần trước LỖI và chưa từng có cache) thì không gọi lại:
    // lỗi -> thử lại sau ~15 giây, trong lúc đó dùng bản cũ / Default (trước đây chưa có cache là trang nào cũng gọi lại API).
    private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(3);

    public static async Task<IReadOnlyList<Dept>> GetAsync(InquiryService svc, bool force = false)
    {
        if (!force && DateTime.UtcNow - _at < TimeSpan.FromSeconds(60)) return Current;
        await _lock.WaitAsync();
        try
        {
            if (!force && DateTime.UtcNow - _at < TimeSpan.FromSeconds(60)) return Current;
            var o = JObject.Parse(await svc.GetReplyCfgRawAsync(ApiTimeout));
            if (o["success"]?.Value<bool>() == true && o["data"] is JArray arr && arr.Count > 0)
            {
                _cache = arr.Select(x => new Dept(x["id"]!.Value<int>(), x["name"]?.Value<string>() ?? "",
                    x["canReply"]?.Value<bool>() == true, x["sendDirect"]?.Value<bool>() == true,
                    x["color"]?.Value<string>() ?? "#64748b")).ToList();
                _at = DateTime.UtcNow;
            }
            else _at = DateTime.UtcNow.AddSeconds(-45);   // API trả lỗi: thử lại sau ~15 giây, giữ bản cũ
        }
        catch { _at = DateTime.UtcNow.AddSeconds(-45); }
        finally { _lock.Release(); }
        return Current;
    }

    /// <summary>Phòng "kiểu GA" của người dùng: role phòng ban đang được trả lời, không phải HR / CSR / Căn tin
    /// (các phòng đó có giao diện riêng). null = không thuộc phòng nào như vậy.</summary>
    public static string? ReplyDeptOf(UserInfoModel? u)
        => u?.DeptRoleName is string d && !OwnUi.Contains(d) && Current.Any(x => x.CanReply && x.Name == d) ? d : null;

    /// <summary>Người xử lý Hộp thư công ty: HR, CSR hoặc thuộc 1 phòng được trả lời (không tính tài khoản Căn tin).</summary>
    public static bool IsHandler(UserInfoModel? u) => u != null && (u.HasAnyRole("HR", "CSR") || ReplyDeptOf(u) != null);

    /// <summary>Được bật / tắt Hỏi AI toàn công ty.</summary>
    public static bool CanToggleAi(UserInfoModel? u) => u != null && (u.HasAnyRole("HR", "CSR") || u.HasAnyRole(AiToggleDepts));
}
