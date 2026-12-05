using HR_api.Data;
using Oracle.ManagedDataAccess.Client;

namespace HR_api.HostedServices;

// Chạy 1 lần/ngày lúc 2h sáng (user 05/12/2026: "1 ngày 1 lần cho nhẹ máy"; quét toàn bộ bảng ~3 giây): xoá hội thoại hộp thư KHÔNG còn nội dung nào của người thật, sau 1 tiếng không hoạt động —
// làm rác danh sách/dashboard/báo cáo CSR:
//   1) Không có tin nhắn người thật (chỉ có tin SYS, vd tin đóng hội thoại): NV bấm tạo rồi bỏ đi.
//   2) NV hỏi rồi THU HỒI hết (mọi tin của NV đã xoá / rỗng) và HR/CSR chưa trả lời tin nào (user chốt 05/12/2026:
//      "hỏi xong thu hồi cũng xoá luôn"). Hội thoại đã có tin HR/CSR/Admin thì giữ — kể cả khi NV thu hồi.
// Mỗi hội thoại xoá trong 1 transaction, KHOÁ dòng hội thoại rồi kiểm tra lại điều kiện ngay trước khi xoá:
// NV vừa gửi tin mới thì giữ nguyên. File đính kèm chỉ xoá dòng DB (file trên ổ không đụng tới).
public class InquiryEmptyCleanupService : BackgroundService
{
    private const double EmptyAgeHours = 1;

    // Bảng con có INQUIRY_ID (HR_INQUIRY_MSG xoá sau cùng — ATTACH / MSG_REF trỏ tới MSG)
    private static readonly string[] ChildTables =
    {
        "HR_INQUIRY_READER", "HR_INQUIRY_DRAFT", "HR_INQUIRY_REMIND_LOG", "HR_INQUIRY_ATTACH", "HR_INQUIRY_MSG_REF", "HR_INQUIRY_COOP",
    };

    // Điều kiện "trống" (alias i): không còn tin nào của người thật có nội dung, chưa có tin HR/CSR/Admin,
    // và đã 1 tiếng không hoạt động. Tin "có nội dung" = chưa thu hồi VÀ (ảnh/file hoặc chữ không rỗng).
    private const string EmptyCondition = @"
            NOT EXISTS (SELECT 1 FROM HRMS.HR_INQUIRY_MSG m
                         WHERE m.INQUIRY_ID = i.ID AND m.SENDER_TYPE <> 'SYS' AND m.IS_DELETED = 0
                           AND (m.MSG_TYPE <> 'TEXT' OR TRIM(DBMS_LOB.SUBSTR(m.CONTENT, 200, 1)) IS NOT NULL))
        AND NOT EXISTS (SELECT 1 FROM HRMS.HR_INQUIRY_MSG m
                         WHERE m.INQUIRY_ID = i.ID AND m.SENDER_TYPE IN ('HR', 'ADMIN'))
        AND NVL(i.LAST_MSG_DT, i.INST_DT) < SYSDATE - :HRS / 24
        AND i.INST_DT < SYSDATE - :HRS2 / 24";

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<InquiryEmptyCleanupService> _log;
    private static bool? _coopExists;
    private const int RunHour = 2;   // giờ chạy hằng ngày (giờ server)

    public InquiryEmptyCleanupService(IServiceScopeFactory scopeFactory, ILogger<InquiryEmptyCleanupService> log)
    {
        _scopeFactory = scopeFactory;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            // Chờ tới 2h sáng kế tiếp
            var now = DateTime.Now;
            var next = now.Date.AddHours(RunHour);
            if (next <= now) next = next.AddDays(1);
            try { await Task.Delay(next - now, stop); }
            catch (TaskCanceledException) { break; }

            try { await TickAsync(); }
            catch (Exception ex) { _log.LogError(ex, "InquiryEmptyCleanup tick failed"); }
        }
    }

    private static OracleParameter[] AgeParams() => new[]
    {
        new OracleParameter("HRS", EmptyAgeHours), new OracleParameter("HRS2", EmptyAgeHours)
    };

    private async Task TickAsync()
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OracleService>();

        // HR_INQUIRY_COOP có thể chưa tạo ở môi trường cũ
        _coopExists ??= (await db.ExecuteQueryAsync(
            "SELECT COUNT(*) C FROM ALL_TABLES WHERE OWNER = 'HRMS' AND TABLE_NAME = 'HR_INQUIRY_COOP'",
            r => Convert.ToInt32(r["C"]))).FirstOrDefault() > 0;
        var children = ChildTables.Where(t => t != "HR_INQUIRY_COOP" || _coopExists == true).ToArray();

        var ids = await db.ExecuteQueryAsync($"SELECT i.ID FROM HRMS.HR_INQUIRY i WHERE {EmptyCondition}",
            r => Convert.ToInt64(r["ID"]), AgeParams());
        if (ids.Count > 0) _log.LogInformation("InquiryEmptyCleanup: {N} hội thoại trống / đã thu hồi", ids.Count);

        foreach (var id in ids)
        {
            try
            {
                await using var tx = await db.BeginTransactionAsync();
                // Khoá hội thoại rồi kiểm tra lại — NV / CSR vừa gửi tin thì bỏ qua
                var still = await db.ExecuteQueryAsync(tx,
                    $"SELECT i.ID FROM HRMS.HR_INQUIRY i WHERE i.ID = :ID AND {EmptyCondition} FOR UPDATE OF i.ID NOWAIT",
                    r => 1, new[] { new OracleParameter("ID", id) }.Concat(AgeParams()).ToArray());
                if (still.Count == 0) continue;

                foreach (var t in children)
                    await db.ExecuteNonQueryAsync(tx, $"DELETE FROM HRMS.{t} WHERE INQUIRY_ID = :ID", new OracleParameter("ID", id));
                int msgs = await db.ExecuteNonQueryAsync(tx, "DELETE FROM HRMS.HR_INQUIRY_MSG WHERE INQUIRY_ID = :ID", new OracleParameter("ID", id));
                int rows = await db.ExecuteNonQueryAsync(tx, "DELETE FROM HRMS.HR_INQUIRY WHERE ID = :ID", new OracleParameter("ID", id));
                await tx.CommitAsync();
                if (rows > 0) _log.LogInformation("Inquiry {Id} → auto deleted (empty / recalled, {Msgs} msgs)", id, msgs);
            }
            catch (OracleException ex) when (ex.Number == 54) { /* đang có người thao tác (NOWAIT) — lần sau thử lại */ }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Inquiry {Id} empty cleanup failed", id);
            }
        }
    }
}
