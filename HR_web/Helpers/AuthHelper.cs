using HR_web.Models.Account;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Newtonsoft.Json;
using System.Security.Claims;

namespace HR_web.Helpers;


public static class AuthHelper
{
    private const string UserInfoClaimType = "UserInfo";
    public const string LastActiveCheckClaimType = "LastActiveCheck";


    public static async Task SignInAsync(HttpContext httpContext, UserInfoModel user)
    {
        if (user == null) return;

        var userJson = JsonConvert.SerializeObject(user);

        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.Name, user.EmpCd),
            new Claim(ClaimTypes.GivenName, user.FullName ?? string.Empty),
            new Claim(ClaimTypes.Role, user.RoleName ?? string.Empty),
            new Claim(UserInfoClaimType, userJson),
            new Claim(LastActiveCheckClaimType, DateTimeOffset.UtcNow.ToString("o"))
        };
        // Role phòng ban (HR/CSR...) là MỘT role thứ hai trong cookie: các khóa trang kiểu
        // [Authorize(Roles = "Admin,HR")] cho qua nếu có BẤT KỲ role nào khớp, nên không phải sửa từng controller.
        if (!string.IsNullOrWhiteSpace(user.DeptRoleName) && user.DeptRoleName != user.RoleName)
            claims.Add(new Claim(ClaimTypes.Role, user.DeptRoleName));

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);

        var authProperties = new AuthenticationProperties
        {
            IsPersistent = true, // Cookie sống qua khi đóng trình duyệt/app, nhưng vẫn hết hạn tuyệt đối sau 24h (không sliding)
            ExpiresUtc = DateTimeOffset.UtcNow.AddHours(24),
            AllowRefresh = false
        };

        await httpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            principal,
            authProperties);

        // SignInAsync chỉ ghi cookie, KHÔNG đổi User của request đang chạy. Token antiforgery gắn với danh tính
        // (băm toàn bộ claim) → nếu cùng request này còn vẽ view / cấp token mới (vd Settings/Index đồng bộ phiên,
        // Settings/SetEmpPhoto trả token mới) thì phải theo danh tính MỚI, không thì lần bấm kế tiếp bị 400.
        httpContext.User = principal;
    }

    
    public static async Task SignOutAsync(HttpContext httpContext)
    {
        await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }

    // Đổi cờ SIGNATUREBLOB trong claim UserInfo (SessionValidator gọi khi cờ trên DB khác cookie). Trả true nếu có đổi.
    public static bool TrySetSignatureFlag(ClaimsIdentity identity, string flag)
    {
        var claim = identity.FindFirst(UserInfoClaimType);
        if (claim == null) return false;
        UserInfoModel? user;
        try { user = JsonConvert.DeserializeObject<UserInfoModel>(claim.Value); } catch { return false; }
        if (user == null || user.SIGNATUREBLOB == flag) return false;
        user.SIGNATUREBLOB = flag;
        identity.RemoveClaim(claim);
        identity.AddClaim(new Claim(UserInfoClaimType, JsonConvert.SerializeObject(user)));
        return true;
    }

    /// <summary>
    /// Lấy UserInfoModel từ Claims trong Cookie 
    /// </summary>
    public static UserInfoModel? GetCurrentUser(ClaimsPrincipal principal)
    {
        if (principal?.Identity?.IsAuthenticated != true)
            return null;

        var claim = principal.FindFirst(UserInfoClaimType);
        if (claim == null) return null;

        try
        {
            return JsonConvert.DeserializeObject<UserInfoModel>(claim.Value);
        }
        catch
        {
            return null;
        }
    }

    
    public static async Task UpdateUserSessionAsync(HttpContext httpContext, UserInfoModel updatedUser)
    {
        await SignOutAsync(httpContext);
        await SignInAsync(httpContext, updatedUser);
    }
}
