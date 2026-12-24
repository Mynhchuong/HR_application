using HR_api.Data;

namespace HR_api.HostedServices;

// Hằng ngày 2h30 sáng: khoá tài khoản + xoá phạm vi của NV đã nghỉ (Services/ResignedCleanup.cs).
// Trước 24/12/2026 chỉ chạy khi HR mở trang Quản lý tài khoản, còn phạm vi thì không ai dọn.
public class ResignedCleanupService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ResignedCleanupService> _log;
    private static readonly TimeSpan RunAt = new(2, 30, 0);

    public ResignedCleanupService(IServiceScopeFactory scopeFactory, ILogger<ResignedCleanupService> log)
    {
        _scopeFactory = scopeFactory;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            var now = DateTime.Now;
            var next = now.Date.Add(RunAt);
            if (next <= now) next = next.AddDays(1);
            try { await Task.Delay(next - now, stop); }
            catch (TaskCanceledException) { break; }

            try
            {
                using var scope = _scopeFactory.CreateScope();
                await Services.ResignedCleanup.RunAsync(scope.ServiceProvider.GetRequiredService<OracleService>());
            }
            catch (Exception ex) { _log.LogError(ex, "ResignedCleanup tick failed"); }
        }
    }
}
