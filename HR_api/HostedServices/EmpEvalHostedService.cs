using HR_api.Services;

namespace HR_api.HostedServices;

// Đánh giá tái ký HĐ / thử việc — job 10 phút (EmpEvalCaseService):
//   1. NV đã nghỉ việc -> huỷ hồ sơ đang mở
//   2. Cấp quá hạn -> tự chuyển cấp trên ("Cấp dưới chưa đánh giá"); còn < 24 giờ -> nhắc 1 lần (7h–20h)
//   3. Tạo hồ sơ mới cho HĐ / thử việc sắp hết hạn (không trùng nhờ UNIQUE EMPCD + loại + ngày hết hạn)
//   4. NV xác nhận tái ký (10/12/2026, EmpEvalWorkerConfirmService): quá hạn -> NORESP; gửi NV từ END-10 (7h–20h);
//      nhắc 1 lần trước hạn. Chỉ chạy khi EmpEval:WorkerConfirmEnabled=true + đã có cột WK_* + mẫu EVAL_WK_ASK đang bật;
//      bọc try/catch riêng — lỗi ở bước này không chặn các bước trên.
// Chỉ chạy khi bật EmpEval:JobEnabled=true (tạm tắt cả Production tới khi go-live; test local dùng chung DB thật).
// Chưa tạo bảng (create_emp_eval_rules.sql + create_emp_eval_cases.sql) thì bỏ qua êm.
public class EmpEvalHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<EmpEvalHostedService> _log;
    private readonly IWebHostEnvironment _env;
    private readonly IConfiguration _config;

    public EmpEvalHostedService(IServiceScopeFactory scopeFactory, ILogger<EmpEvalHostedService> log,
                                IWebHostEnvironment env, IConfiguration config)
    {
        _scopeFactory = scopeFactory; _log = log; _env = env; _config = config;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        // TẠM TẮT 01/12/2026 (đánh giá HĐ chưa publish): chỉ chạy khi bật EmpEval:JobEnabled=true, kể cả Production.
        // Khi go-live: thêm "EmpEval": { "JobEnabled": true } vào appsettings.json bản publish.
        if (!string.Equals(_config["EmpEval:JobEnabled"], "true", StringComparison.OrdinalIgnoreCase))
        {
            _log.LogInformation("EmpEvalHostedService disabled (EmpEval:JobEnabled != true)");
            return;
        }
        try { await Task.Delay(TimeSpan.FromSeconds(45), stop); } catch (TaskCanceledException) { return; }

        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var svc = scope.ServiceProvider.GetRequiredService<EmpEvalCaseService>();
                if (await svc.TablesReadyAsync())
                {
                    await svc.CancelResignedAsync();
                    await svc.EscalateAsync();
                    // Hồ sơ vừa hết cấp (chấm xong / quá hạn) -> tự chốt nếu HR bật trên Quy tắc
                    try
                    {
                        int auto = await scope.ServiceProvider.GetRequiredService<EmpEvalHrService>().AutoFinalizeAsync();
                        if (auto > 0) _log.LogInformation("EmpEval: hệ thống tự chốt {N} hồ sơ", auto);
                    }
                    catch (Exception ex) { _log.LogError(ex, "EmpEval auto-final failed"); }   // không chặn nhắc hạn / tạo danh sách
                    await svc.RemindDueSoonAsync();
                    var (renew, prob) = await svc.GenerateAsync();
                    if (renew + prob > 0) _log.LogInformation("EmpEval: tạo {Renew} hồ sơ tái ký, {Prob} thử việc", renew, prob);
                    try
                    {
                        var (noResp, sent, reminded) = await scope.ServiceProvider.GetRequiredService<EmpEvalWorkerConfirmService>().TickAsync();
                        if (noResp + sent + reminded > 0)
                            _log.LogInformation("EmpEval NV xác nhận: gửi {Sent}, nhắc {Remind}, không phản hồi {NoResp}", sent, reminded, noResp);
                    }
                    catch (Exception ex) { _log.LogError(ex, "EmpEval worker-confirm failed"); }
                }
            }
            catch (Exception ex) { _log.LogError(ex, "EmpEval tick failed"); }

            try { await Task.Delay(TimeSpan.FromMinutes(10), stop); }
            catch (TaskCanceledException) { break; }
        }
    }
}
