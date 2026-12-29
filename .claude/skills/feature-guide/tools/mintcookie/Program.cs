// Tạo cookie đăng nhập HR_web LOCAL để chụp hình hướng dẫn (skill feature-guide). Chỉ dùng với HR_web chạy Development
// (khoá DataProtection ở HR_web/DataProtectionKeys). Mặc định tài khoản của user 24092522; đổi vai trò chỉ để CHỤP màn hình
// xem — không dùng để ghi dữ liệu.  Dùng: dotnet run -- <empcd> <role> [deptRole] [tên] [lang] [filterType] [mã,mã]
// filterType + mã (vd "dept A01001" hoặc "work W123"): phạm vi quản lý như lúc đăng nhập thật -> trang duyệt có dữ liệu để chụp.
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Newtonsoft.Json;

var empcd = args.ElementAtOrDefault(0) ?? "24092522";
var role  = args.ElementAtOrDefault(1) ?? "CSR";
var dept  = args.ElementAtOrDefault(2) is { Length: > 0 } d && d != "-" ? d : null;
var name  = args.ElementAtOrDefault(3) ?? "Nguyen Van A";
var lang  = args.ElementAtOrDefault(4) is { Length: > 0 } l && l != "-" ? l : (role == "Expat" ? "en" : "vi");
var fType = args.ElementAtOrDefault(5);
var fCodes = args.ElementAtOrDefault(6)?.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();

var repo = AppContext.BaseDirectory;
while (repo != null && !Directory.Exists(Path.Combine(repo, "HR_web"))) repo = Path.GetDirectoryName(repo);
if (repo == null) { Console.Error.WriteLine("Không tìm thấy thư mục HR_web"); return 1; }
var keys = Path.Combine(repo, "HR_web", "DataProtectionKeys");

var user = new { EmpCd = empcd, FullName = name, RoleName = role, DeptRoleName = dept, Lang = lang, FilterType = fType, FilterCodes = fCodes };
var claims = new List<Claim>
{
    new(ClaimTypes.Name, empcd), new(ClaimTypes.GivenName, name), new(ClaimTypes.Role, role),
    new("UserInfo", JsonConvert.SerializeObject(user)), new("LastActiveCheck", DateTimeOffset.UtcNow.ToString("o"))
};
if (dept != null && dept != role) claims.Add(new(ClaimTypes.Role, dept));
var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "Cookies"));
var props = new AuthenticationProperties { IsPersistent = true, IssuedUtc = DateTimeOffset.UtcNow, ExpiresUtc = DateTimeOffset.UtcNow.AddHours(24), AllowRefresh = false };

var provider = DataProtectionProvider.Create(new DirectoryInfo(keys), b => b.SetApplicationName("HR_Web"));
var protector = provider.CreateProtector("Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationMiddleware", "Cookies", "v2");
Console.Write(new TicketDataFormat(protector).Protect(new AuthenticationTicket(principal, props, "Cookies")));
return 0;
