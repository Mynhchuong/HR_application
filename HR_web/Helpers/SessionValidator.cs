using System.Security.Claims;
using HR_web.API.Service;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace HR_web.Helpers;

// Kiểm tra định kỳ giữa phiên xem tài khoản còn active không (HR_USERS.IS_ACTIVE + ECM100.JEAJIKGB),
// để tự động logout ngay khi HR cho nghỉ việc thay vì phải chờ cookie hết hạn 24h.
public static class SessionValidator
{
    private static readonly TimeSpan RecheckInterval = TimeSpan.FromMinutes(15);

    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var identity = context.Principal?.Identity as ClaimsIdentity;
        if (identity == null || !identity.IsAuthenticated)
            return;

        var lastCheckClaim = identity.FindFirst(AuthHelper.LastActiveCheckClaimType)?.Value;
        var lastCheck = DateTimeOffset.MinValue;
        if (lastCheckClaim != null)
            DateTimeOffset.TryParse(lastCheckClaim, out lastCheck);

        if (DateTimeOffset.UtcNow - lastCheck < RecheckInterval)
            return;

        var empCd = identity.Name;
        if (string.IsNullOrEmpty(empCd))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        var accountService = context.HttpContext.RequestServices.GetRequiredService<AccountService>();
        var (active, signature) = await accountService.CheckSessionAsync(empCd);

        if (!active)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        // HR xoá chữ ký (trang Quản lý chữ ký) → cờ trên DB = N: cập nhật vào cookie để RequireUpdateProfileFilter bắt
        // ký lại ngay (trước phải chờ đăng nhập lại, tối đa 24h). Chiều N → Y cũng đồng bộ luôn.
        if (signature is "Y" or "N") AuthHelper.TrySetSignatureFlag(identity, signature);

        // Cập nhật mốc check gần nhất, KHÔNG đổi ExpiresUtc (giữ nguyên hạn tuyệt đối 24h)
        var oldClaim = identity.FindFirst(AuthHelper.LastActiveCheckClaimType);
        if (oldClaim != null) identity.RemoveClaim(oldClaim);
        identity.AddClaim(new Claim(AuthHelper.LastActiveCheckClaimType, DateTimeOffset.UtcNow.ToString("o")));

        context.ShouldRenew = true;
    }
}
