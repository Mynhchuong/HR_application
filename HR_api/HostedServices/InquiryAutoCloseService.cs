using HR_api.Data;
using HR_api.Helpers;
using HR_api.Models.Notification;
using Oracle.ManagedDataAccess.Client;

namespace HR_api.HostedServices;

// Tự kết thúc hội thoại hộp thư đã NGƯNG CHAT (CSR yêu cầu 14/12/2026: "đoạn chat ngưng 1 tuần thì hệ thống tự kết thúc").
// Chạy 1 lần/ngày lúc 3h sáng (sau InquiryEmptyCleanupService 2h). Điều kiện:
//   - đang MỞ, hội thoại thật (DIRECT / ANON — không đụng AI chat),
//   - tin cuối (không tính tin hệ thống, không tính tin đã thu hồi) cách đây ≥ Inquiry:AutoCloseDays ngày (mặc định 7),
//   - tin cuối là của HR / CSR / Admin: đã trả lời rồi, NV im lặng. NV hỏi mà CHƯA ai trả lời thì GIỮ MỞ — vẫn cần trả lời
//     (nằm ở chỉ số "Quá hạn trả lời"), không để hệ thống tự đóng mất câu hỏi của công nhân.
// Đóng giống HR đóng tay: STATUS = CLOSED + tin hệ thống "đã kết thúc" + báo NV (hội thoại công khai) theo mẫu INQUIRY_CLOSED_HR.
// CLOSED_BY_TYPE chỉ nhận HR | EMP | ADMIN | CSR (ràng buộc DB) -> lưu ADMIN, CLOSED_BY = 'SYSTEM' để báo cáo / tra cứu tách được.
// Tắt bằng Inquiry:AutoCloseEnabled = false (appsettings.Development.json để false: local dùng chung DB thật).
public class InquiryAutoCloseService : BackgroundService
{
    private const int RunHour = 3;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _config;
    private readonly ILogger<InquiryAutoCloseService> _log;

    public InquiryAutoCloseService(IServiceScopeFactory scopeFactory, IConfiguration config, ILogger<InquiryAutoCloseService> log)
    {
        _scopeFactory = scopeFactory;
        _config = config;
        _log = log;
    }

    private int Days => Math.Clamp(_config.GetValue<int?>("Inquiry:AutoCloseDays") ?? 7, 1, 90);
    private bool Enabled => _config.GetValue<bool?>("Inquiry:AutoCloseEnabled") ?? true;

    // alias i = HR_INQUIRY. Tin cuối thật (không SYS, chưa thu hồi) phải của HR / ADMIN và cũ hơn :DAYS ngày.
    private const string Condition = @"
            i.STATUS = 'OPEN' AND i.CHAT_TYPE IN ('DIRECT', 'ANON')
        AND NVL(i.LAST_MSG_DT, i.INST_DT) < SYSDATE - :DAYS1
        AND (SELECT MAX(m.SENDER_TYPE) KEEP (DENSE_RANK LAST ORDER BY m.SENT_DT, m.ID)
               FROM HRMS.HR_INQUIRY_MSG m
              WHERE m.INQUIRY_ID = i.ID AND m.IS_DELETED = 0 AND m.SENDER_TYPE <> 'SYS') IN ('HR', 'ADMIN')
        AND NOT EXISTS (SELECT 1 FROM HRMS.HR_INQUIRY_MSG m
                         WHERE m.INQUIRY_ID = i.ID AND m.IS_DELETED = 0 AND m.SENDER_TYPE <> 'SYS' AND m.SENT_DT >= SYSDATE - :DAYS2)";

    private OracleParameter[] DayParams() => new[] { new OracleParameter("DAYS1", Days), new OracleParameter("DAYS2", Days) };

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            var now = DateTime.Now;
            var next = now.Date.AddHours(RunHour);
            if (next <= now) next = next.AddDays(1);
            try { await Task.Delay(next - now, stop); }
            catch (TaskCanceledException) { break; }

            if (!Enabled) continue;
            try { await TickAsync(stop); }
            catch (Exception ex) { _log.LogError(ex, "InquiryAutoClose tick failed"); }
        }
    }

    private async Task TickAsync(CancellationToken stop)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OracleService>();
        var noti = scope.ServiceProvider.GetRequiredService<NotificationHelper>();
        string note = $"Tự kết thúc: {Days} ngày không có tin nhắn mới";

        var ids = await db.ExecuteQueryAsync($"SELECT i.ID FROM HRMS.HR_INQUIRY i WHERE {Condition}",
            r => Convert.ToInt64(r["ID"]), DayParams());
        if (ids.Count > 0) _log.LogInformation("InquiryAutoClose: {N} hội thoại ngưng chat ≥ {D} ngày", ids.Count, Days);

        foreach (var id in ids)
        {
            if (stop.IsCancellationRequested) return;
            try
            {
                string? empCd = null, inqNo = null;
                await using (var tx = await db.BeginTransactionAsync())
                {
                    // Khoá rồi kiểm lại — NV / HR vừa nhắn tin hoặc vừa đóng tay thì bỏ qua
                    var row = (await db.ExecuteQueryAsync(tx,
                        $"SELECT i.ID, i.EMPCD, i.CHAT_TYPE, i.INQUIRY_NO FROM HRMS.HR_INQUIRY i WHERE i.ID = :ID AND {Condition} FOR UPDATE OF i.STATUS NOWAIT",
                        r => (Emp: r["EMPCD"] == DBNull.Value ? null : r["EMPCD"].ToString(), Type: r["CHAT_TYPE"]?.ToString(), No: r["INQUIRY_NO"]?.ToString()),
                        new[] { new OracleParameter("ID", id) }.Concat(DayParams()).ToArray())).FirstOrDefault();
                    if (row.Type == null) continue;

                    int n = await db.ExecuteNonQueryAsync(tx, @"
                        UPDATE HRMS.HR_INQUIRY
                           SET STATUS = 'CLOSED', CLOSED_DT = SYSDATE, CLOSED_BY = 'SYSTEM', CLOSED_BY_NAME = N'Hệ thống',
                               CLOSED_BY_TYPE = 'ADMIN', CLOSE_NOTE = :NOTE
                         WHERE ID = :ID AND STATUS = 'OPEN'",
                        new OracleParameter("NOTE", OracleDbType.NVarchar2) { Value = note }, new OracleParameter("ID", id));
                    if (n == 0) continue;
                    await db.ExecuteNonQueryAsync(tx, @"
                        INSERT INTO HRMS.HR_INQUIRY_MSG
                            (INQUIRY_ID, SENDER_TYPE, SENDER_CD, SENDER_NAME, MSG_TYPE, CONTENT, IS_READ_HR, IS_READ_EMP, IS_DELETED, SENT_DT)
                        VALUES (:ID, 'SYS', 'SYSTEM', N'Hệ thống', 'SYSTEM', :CONTENT, 1, 1, 0, SYSDATE)",
                        new OracleParameter("ID", id),
                        new OracleParameter("CONTENT", OracleDbType.NVarchar2)
                            { Value = $"Cuộc hội thoại đã tự kết thúc vì {Days} ngày không có tin nhắn mới. Cần hỏi thêm, bạn tạo hội thoại mới nhé." });
                    await tx.CommitAsync();
                    if (row.Type == "DIRECT") { empCd = row.Emp; inqNo = row.No; }
                }

                _log.LogInformation("Inquiry {Id} → tự kết thúc (ngưng chat ≥ {D} ngày)", id, Days);

                // Bản nháp trả lời còn chờ duyệt / bị trả lại của hội thoại này -> huỷ (không treo ở "nháp chờ duyệt"); chưa có bảng nháp thì bỏ qua
                try
                {
                    await db.ExecuteNonQueryAsync("UPDATE HRMS.HR_INQUIRY_DRAFT SET STATUS = 'DISMISSED' WHERE INQUIRY_ID = :ID AND STATUS IN ('PENDING','RETURNED')",
                        new OracleParameter("ID", id));
                }
                catch (OracleException ex) when (ex.Number == 942) { }

                // Báo NV (chỉ hội thoại công khai) — cùng mẫu khi HR đóng tay
                if (!string.IsNullOrEmpty(empCd))
                {
                    try
                    {
                        var ph = new Dictionary<string, string> { { "closerName", "HR" }, { "inquiryNo", inqNo ?? "" } };
                        var (tVi, bVi, tEn, bEn) = await noti.GetTemplateAsync("INQUIRY_CLOSED_HR", ph);
                        await noti.SendNotificationAsync(new SendNotificationRequest
                        {
                            TITLE = tVi, BODY = bVi, TITLE_EN = tEn, BODY_EN = bEn,
                            NOTI_TYPE = "EMPCD", TARGET_VAL = empCd, LINK_ACTION = $"inquiry/{id}", CREATED_BY = "SYSTEM"
                        });
                    }
                    catch (Exception ex) { _log.LogWarning(ex, "Inquiry {Id} auto-close: gửi thông báo lỗi", id); }
                }
            }
            catch (OracleException ex) when (ex.Number == 54) { /* đang có người thao tác (NOWAIT) — ngày mai thử lại */ }
            catch (Exception ex) { _log.LogWarning(ex, "Inquiry {Id} auto-close failed", id); }
        }
    }
}
