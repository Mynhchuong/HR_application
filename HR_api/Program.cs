using HR_api.Data;
using HR_api.Middleware;
using Microsoft.OpenApi.Models;
using Newtonsoft.Json.Serialization;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers()
    .AddNewtonsoftJson(options =>
    {
        options.SerializerSettings.ContractResolver = new DefaultContractResolver();
    });

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "HR API - Samho", Version = "v1" });
    c.CustomSchemaIds(type => type.FullName);

    // Thêm ô nhập API Key trên Swagger UI
    c.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme
    {
        Name = "X-Api-Key",
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Description = "Nhập API Key vào đây"
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "ApiKey" }
            },
            []
        }
    });
});

builder.Services.AddScoped<OracleService>();
builder.Services.AddHttpClient(); // AI SAMHO - CSR gọi HTTP ra ngoài (AiCsrService)
builder.Services.AddScoped<HR_api.Helpers.NotificationHelper>();
builder.Services.AddScoped<HR_api.Services.NotificationService>();
builder.Services.AddScoped<HR_api.Services.AiCsrService>();
builder.Services.AddScoped<HR_api.Tpm.TpmService>(); // Cầu nối My Samho -> TPM.API (module Tpm/)
builder.Services.AddScoped<HR_api.Services.BulletinService>();
builder.Services.AddHostedService<HR_api.HostedServices.BulletinLifecycleService>();

// ============================================================
// Home page — trang chủ tuỳ biến theo role
// ============================================================
builder.Services.AddMemoryCache();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<HR_api.Helpers.HomeAuditHelper>();
builder.Services.AddScoped<HR_api.Helpers.OtLogHelper>();
builder.Services.AddScoped<HR_api.Services.ShiftLookupService>();
builder.Services.AddScoped<HR_api.Helpers.AttendanceConfirmLogHelper>();
builder.Services.AddScoped<HR_api.Services.AttendanceConfirmService>();
builder.Services.AddScoped<HR_api.Services.PayslipService>();
builder.Services.AddScoped<HR_api.Helpers.GiftLogHelper>();
builder.Services.AddScoped<HR_api.Services.GiftService>();
builder.Services.AddScoped<HR_api.Services.AppLinkService>();
builder.Services.AddScoped<HR_api.Services.KaizenMailService>();
builder.Services.AddScoped<HR_api.Services.CanteenSummaryService>();
builder.Services.AddScoped<HR_api.Services.CanteenDailyMailService>();
builder.Services.AddScoped<HR_api.Services.EmpEvalRuleService>();
builder.Services.AddScoped<HR_api.Services.LeaveTimeRuleService>();   // thời hạn đăng ký nghỉ HR tự cài (2026-12-01)
builder.Services.AddScoped<HR_api.Services.EmpEvalScoreService>();
builder.Services.AddScoped<HR_api.Services.EmpEvalCaseService>();
builder.Services.AddScoped<HR_api.Services.EmpEvalReviewService>();
builder.Services.AddScoped<HR_api.Services.EmpEvalHrService>();
builder.Services.AddScoped<HR_api.Services.EmpEvalWorkerConfirmService>();   // NV xác nhận tái ký HĐ (10/12/2026)
builder.Services.AddScoped<HR_api.Services.RetirementService>();   // Theo dõi nghỉ hưu (07/12/2026)
builder.Services.AddScoped<HR_api.Services.UiThemeService>();      // Giao diện theo mùa (09/12/2026)
builder.Services.AddScoped<HR_api.Services.InquiryReminderService>();   // email nhắc hạn phản hồi hộp thư (Phase 2)
builder.Services.AddScoped<HR_api.Services.HomeBirthdayService>();
builder.Services.AddScoped<HR_api.Services.HomeSummaryService>();
builder.Services.AddScoped<HR_api.Services.HomeService>();
builder.Services.AddScoped<HR_api.Services.HomeMyCalendarService>();
builder.Services.AddScoped<HR_api.Services.HomeAdminService>();
builder.Services.AddScoped<HR_api.Services.ApprovalConfigService>();
builder.Services.AddScoped<HR_api.Services.PopupGateService>();

// ============================================================
// Survey — HR gửi khảo sát / trắc nghiệm cho NV
// ============================================================
builder.Services.AddScoped<HR_api.Services.SurveyAdminService>();
builder.Services.AddScoped<HR_api.Services.SurveyService>();
builder.Services.AddScoped<HR_api.Services.SurveyScopeService>();
builder.Services.AddScoped<HR_api.Services.SurveyRecipientService>();
builder.Services.AddScoped<HR_api.Services.SurveyScoreService>();
builder.Services.AddScoped<HR_api.Services.SurveyExemptService>();
builder.Services.AddScoped<HR_api.Services.SurveyReportService>();
builder.Services.AddHostedService<HR_api.HostedServices.SurveyLifecycleService>();
builder.Services.AddHostedService<HR_api.HostedServices.PayslipLifecycleService>();

// ============================================================
// Training — Course/Class/Enrollment/Session/Material/Q&A/Test (phase 1 + 2 + 3)
// ============================================================
builder.Services.AddScoped<HR_api.Services.TrainingCourseService>();
builder.Services.AddScoped<HR_api.Services.TrainingClassService>();
builder.Services.AddScoped<HR_api.Services.TrainingEnrollmentService>();
builder.Services.AddScoped<HR_api.Services.TrainingSessionService>();
builder.Services.AddScoped<HR_api.Services.TrainingMaterialService>();
builder.Services.AddScoped<HR_api.Services.TrainingVideoProgressService>();
builder.Services.AddScoped<HR_api.Services.TrainingQAService>();
builder.Services.AddScoped<HR_api.Services.TrainingTestService>();
builder.Services.AddScoped<HR_api.Services.TrainingAttemptService>();
builder.Services.AddScoped<HR_api.Services.TrainingReviewService>();
builder.Services.AddScoped<HR_api.Services.TrainingCompletionService>();
builder.Services.AddScoped<HR_api.Services.TrainingReportService>();
builder.Services.AddScoped<HR_api.Services.TrainingNotificationService>();
builder.Services.AddScoped<HR_api.Services.TrainingTeamService>();
builder.Services.AddScoped<HR_api.Helpers.TrainingAuthHelper>();
builder.Services.AddHostedService<HR_api.HostedServices.TrainingLifecycleService>();
builder.Services.AddHostedService<HR_api.HostedServices.TrainingNotificationWorker>();

// Leave — nhắc nộp giấy tờ (Đám tang/Đám cưới/Vợ sanh/Khám thai)
builder.Services.AddHostedService<HR_api.HostedServices.LeaveDocReminderService>();
builder.Services.AddHostedService<HR_api.HostedServices.LeaveApprovalDigestService>();
builder.Services.AddHostedService<HR_api.HostedServices.KaizenWeeklyMailService>();
builder.Services.AddHostedService<HR_api.HostedServices.CanteenDailyMailHostedService>();
builder.Services.AddHostedService<HR_api.HostedServices.EmpEvalHostedService>();
builder.Services.AddHostedService<HR_api.HostedServices.InquiryReminderBackgroundService>();
builder.Services.AddHostedService<HR_api.HostedServices.InquiryEmptyCleanupService>();
builder.Services.AddHostedService<HR_api.HostedServices.InquiryAutoCloseService>();   // tự kết thúc hội thoại ngưng chat ≥ 7 ngày (3h sáng) — CSR 14/12/2026
builder.Services.AddHostedService<HR_api.HostedServices.ResignedCleanupService>();   // khoá TK + xoá phạm vi NV đã nghỉ (2h30) — 24/12/2026
builder.Services.AddHostedService<HR_api.Tpm.TpmMaintSyncService>();
builder.Services.AddSingleton<HR_api.Tpm.TpmBrokenNotifyService>();   // báo phiếu báo hư mới cho bảo trì đúng khu vực (mặc định tắt) — webhook + vòng hỏi thưa
builder.Services.AddHostedService(sp => sp.GetRequiredService<HR_api.Tpm.TpmBrokenNotifyService>());   // đồng bộ danh sách công nhân bảo trì từ TPM (HR_TPM_MAINT)

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAll", policy =>
    {
        policy.AllowAnyOrigin()
              .AllowAnyMethod()
              .AllowAnyHeader();
    });
});

builder.WebHost.UseIISIntegration();

builder.WebHost.ConfigureKestrel(serverOptions =>
{
    serverOptions.Limits.MaxRequestBodySize = 104_857_600; // 100MB
});


// Chạy local trên máy dev (lệnh netlocal, 21/12/2026): local dùng chung DB THẬT -> tắt hết job chạy ngầm của HR_api
// (mail căn tin / Kaizen, nhắc nộp giấy, thông báo đào tạo, đồng bộ TPM...) để không gửi mail / thông báo / ghi DB trùng server.
// Chỉ có tác dụng khi Development VÀ Local:DisableJobs=true — Production không bao giờ vào nhánh này.
// Chỉ gỡ job của HR_api (namespace HR_api.* hoặc đăng ký bằng factory), giữ dịch vụ của framework (máy chủ web, DataProtection).
if (builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("Local:DisableJobs"))
{
    var jobs = builder.Services.Where(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)
        && (d.ImplementationType?.Namespace?.StartsWith("HR_api") == true || d.ImplementationFactory != null)).ToList();
    foreach (var d in jobs) builder.Services.Remove(d);
    Console.WriteLine($"[Local] Đã tắt {jobs.Count} job chạy ngầm (Local:DisableJobs=true)");
}

var app = builder.Build();

// Bảo mật 2026-11-21: trang lỗi chi tiết (stack trace, câu SQL) và Swagger (bản đồ toàn bộ API) chỉ bật
// khi chạy Development. Production trước đây bật cả hai, mà HR_api có lối ra internet (app gọi AppVersion).
if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("swagger/v1/swagger.json", "HR API v1");
        c.RoutePrefix = string.Empty;
    });
}

app.UseStaticFiles();  // serve /uploads/menu/...

app.UseCors("AllowAll");

app.UseMiddleware<ApiKeyMiddleware>();

app.UseAuthorization();

app.MapGet("/check-db", async (OracleService db) =>
{
    try
    {
        await db.ExecuteQueryAsync("SELECT 1 FROM DUAL", r => 1);
        return Results.Ok(new { success = true, message = "Kết nối Oracle 10g THÀNH CÔNG!" });
    }
    catch (Exception ex)
    {
        // Không trả ex.ToString() (lộ chuỗi kết nối/đường dẫn server); /check-db giờ cũng cần API key.
        return Results.Ok(new { success = false, message = "LỖI KẾT NỐI DB: " + ex.Message });
    }
});

app.MapControllers();

app.Run();
