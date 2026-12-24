using HR_web.API.Service;
using HR_web.Helpers;
using HR_web.Models.Account;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HR_web.Controllers;

public class AccountController : Controller
{

    // ─────────────────────────────────────────────────────────────────────────
    // GET /Account/KeepAlive — giữ phiên sống + cấp token chống giả mạo MỚI.
    //
    // Ca thật: HR soạn bản tin cả tiếng đồng hồ rồi bấm Lưu thì bị "Thao tác đã hết hiệu lực",
    // mất sạch bài đang gõ (phản ánh 2026-11-16). Trang mở lâu mà không gọi server lần nào thì
    // token nhúng trong form cũ dần, trong khi SessionValidator cứ 15 phút lại cấp lại cookie
    // đăng nhập — lệch nhau là Antiforgery từ chối.
    //
    // Trang nào có form soạn thảo lâu thì gọi định kỳ hàm này rồi thay token mới vào form.
    // Trả token mới thay vì chỉ "ping" để sửa tận gốc, không chỉ gia hạn phiên.
    // ─────────────────────────────────────────────────────────────────────────
    [HttpGet]
    [Microsoft.AspNetCore.Authorization.Authorize]   // lớp này không có [Authorize] cấp class (còn trang Đăng nhập)
    public IActionResult KeepAlive([FromServices] Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery)
    {
        var tokens = antiforgery.GetAndStoreTokens(HttpContext);
        return Json(new { ok = true, token = tokens.RequestToken });
    }

    private readonly AccountService _service;
    private readonly ILogger<AccountController> _logger;

    public AccountController(AccountService service, ILogger<AccountController> logger)
    {
        _service = service;
        _logger  = logger;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Trang Đăng nhập tách làm 2 bản (yêu cầu 2026-11-16): máy tính và điện thoại khác nhau quá
    // nhiều để 1 trang gánh cả hai cho tối ưu.
    //   Login.cshtml       — web máy tính (bố cục 2 cột).
    //   LoginMobile.cshtml — điện thoại + app My Samho trong WebView (một cột, ô nhập to, safe-area,
    //                        bỏ hiệu ứng nhoè kính cho máy cấu hình thấp).
    // Dùng lại DeviceDetector đang chạy sẵn ở bước đăng nhập — app tự ghi đè User-Agent nên phân biệt
    // "mở bằng app" vs "mở bằng trình duyệt điện thoại" là chắc chắn, không đoán theo bề rộng màn hình.
    // POST khi sai mật khẩu cũng phải trả về ĐÚNG bản này, nếu không NV bấm sai 1 lần là nhảy sang
    // giao diện của khổ màn hình kia.
    // ─────────────────────────────────────────────────────────────────────────
    private string LoginViewName()
        => DeviceDetector.Classify(Request.Headers.UserAgent.ToString()) == DeviceDetector.WebDesktop
            ? "Login"
            : "LoginMobile";

    private const string AfterLoginKey = "AfterLoginUrl";

    // ─────────────────────────────────────────────
    // GET: /Account/Login
    // ─────────────────────────────────────────────
    [HttpGet]
    [AllowAnonymous]
    public IActionResult Login()
    {
        // Chỉ trang lấy link cài app iOS (AppVersionController.IosLink) được "đăng nhập xong quay lại" — các trang khác giữ
        // như cũ (về Trang chủ). App iOS bản cũ mở trang đó bằng Safari, chưa có phiên đăng nhập (12/12/2026).
        var ru = Request.Query["ReturnUrl"].ToString();
        bool toIosLink = !string.IsNullOrEmpty(ru) && Url.IsLocalUrl(ru) && ru.Contains(AppVersionController.IosLinkPath, StringComparison.OrdinalIgnoreCase);
        if (User.Identity?.IsAuthenticated == true)
            return toIosLink ? LocalRedirect(ru) : RedirectToAction("Index", "Home");
        if (toIosLink) HttpContext.Session.SetString(AfterLoginKey, ru);

        var model = new LoginModel();

        // app-gate.js chuyển về đây khi AJAX nhận 401 (phiên 24h đã hết) — báo rõ thay vì để NV tưởng lỗi mạng
        if (Request.Query["expired"] == "1" && TempData["ErrorMessage"] == null)
            TempData["ErrorMessage"] = "Phiên đăng nhập đã hết hạn, vui lòng đăng nhập lại / Your session has expired, please sign in again";

        if (Request.Cookies.TryGetValue("EMP_CD", out var savedEmpCd))
        {
            model.EMPCD = savedEmpCd;
            model.RememberMe = true;
        }

        return View(LoginViewName(), model);
    }

    // ─────────────────────────────────────────────
    // POST: /Account/Login
    // ─────────────────────────────────────────────
    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(LoginModel model)
    {
        if (!ModelState.IsValid)
            return View(LoginViewName(), model);

        var deviceType = DeviceDetector.Classify(Request.Headers.UserAgent.ToString());
        var (user, apiMessage) = await _service.LoginWithMessageAsync(model.EMPCD, model.Password, deviceType);

        if (user == null)
        {
            var fails = HttpContext.Session.GetInt32("LoginFails") ?? 0;
            fails++;
            HttpContext.Session.SetInt32("LoginFails", fails);
            // API báo cụ thể (sắp bị khoá / đang tạm khoá / đã nghỉ việc — xem HR_api Helpers/LoginThrottle.cs) thì hiện
            // đúng câu đó; câu chung "Sai tài khoản hoặc mật khẩu" thì giữ cách báo cũ.
            bool specific = !string.IsNullOrWhiteSpace(apiMessage) && apiMessage.Trim() != "Sai tài khoản hoặc mật khẩu";
            ModelState.AddModelError(string.Empty, specific ? apiMessage!
                : fails >= 3
                    ? $"Sai tài khoản hoặc mật khẩu (lần {fails}). Nếu quên mật khẩu, vui lòng liên hệ phòng HR để được hỗ trợ."
                    : "Sai tài khoản hoặc mật khẩu.");
            return View(LoginViewName(), model);
        }

        HttpContext.Session.Remove("LoginFails");

        user.RequirePasswordChange = (model.Password == "123456");

        if (model.RememberMe)
        {
            Response.Cookies.Append("EMP_CD", model.EMPCD,
                new CookieOptions { Expires = DateTimeOffset.UtcNow.AddDays(30), HttpOnly = true });
        }
        else
        {
            Response.Cookies.Delete("EMP_CD");
        }

        await AuthHelper.SignInAsync(HttpContext, user);

        var after = HttpContext.Session.GetString(AfterLoginKey);
        if (!string.IsNullOrEmpty(after))
        {
            HttpContext.Session.Remove(AfterLoginKey);
            if (Url.IsLocalUrl(after)) return LocalRedirect(after);   // lấy link cài app iOS — xem Login GET
        }

        if (user.RequirePasswordChange)
        {
            // Expat (Anh/Hàn) phải ra đúng ngôn ngữ — đây là thông báo ĐẦU TIÊN họ thấy sau khi đăng nhập.
            TempData["InfoMessage"] = HR_web.Helpers.ExpatText.Dual(user.UiLang,
                "Bảo mật hệ thống: Vui lòng đổi mật khẩu để bảo vệ tài khoản của bạn!",
                "Security: please change your password to protect your account.");
            return RedirectToAction("ProfileUser", "Profile");
        }
        if (user.SIGNATUREBLOB == "N")
        {
            TempData["InfoMessage"] = HR_web.Helpers.ExpatText.Dual(user.UiLang,
                "Bảo mật hệ thống: Vui lòng cập nhật hình ảnh chữ ký để có thể tiếp tục thao tác!",
                "Security: please upload your signature image to continue.");
            return RedirectToAction("ProfileUser", "Profile");
        }

        return RedirectToAction("Index", "Home");
    }

    // ─────────────────────────────────────────────
    // POST: /Account/Logout
    // ─────────────────────────────────────────────
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        // 1. Xoá cookie auth (SignOutAsync biết đúng path/name từ cấu hình)
        await AuthHelper.SignOutAsync(HttpContext);

        // 2. Clear session (LoginFails, các flag tạm) — không throw nếu session null
        try { HttpContext.Session?.Clear(); } catch { }

        // 3. Xoá cookie EMP_CD (RememberMe) → form Login không pre-fill mã NV cũ
        Response.Cookies.Delete("EMP_CD");

        return RedirectToAction("Login");
    }

    // ─────────────────────────────────────────────
    // POST: /Account/SetLanguage — NV nước ngoài (Expat) tự đổi ngôn ngữ giao diện (en ⇄ ko).
    // Lưu HR_USERS.LANG_PREF qua API rồi ký lại cookie để Lang mới có hiệu lực NGAY, không cần
    // đăng nhập lại (Lang nằm trong claim JSON của UserInfoModel — xem AuthHelper.SignInAsync).
    // ─────────────────────────────────────────────
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetLanguage(string lang, string? returnUrl = null)
    {
        var user = AuthHelper.GetCurrentUser(User);
        // Chỉ Expat mới có khái niệm đổi ngôn ngữ; role thường luôn tiếng Việt.
        if (user == null || !string.Equals(user.RoleName, "Expat", StringComparison.OrdinalIgnoreCase)
            || (lang != "en" && lang != "ko"))
            return RedirectToLocalOrHome(returnUrl);

        bool saved = await _service.SetLangPrefAsync(user.EmpCd, lang);
        if (!saved)
        {
            // Không đổi cookie nếu DB không lưu được: nếu đổi, NV tưởng đã xong nhưng lần đăng nhập
            // sau lại quay về ngôn ngữ cũ — khó hiểu hơn là thấy nút không ăn và báo IT.
            _logger.LogWarning("SetLanguage: không lưu được LANG_PREF cho {EmpCd} -> {Lang}", user.EmpCd, lang);
            return RedirectToLocalOrHome(returnUrl);
        }

        user.Lang = lang;
        await AuthHelper.UpdateUserSessionAsync(HttpContext, user);

        return RedirectToLocalOrHome(returnUrl);
    }

    private IActionResult RedirectToLocalOrHome(string? returnUrl)
        => !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)
            ? Redirect(returnUrl)
            : RedirectToAction("Index", "Home");

    // ─────────────────────────────────────────────
    // GET: /Account/ForgotPassword — form quên mật khẩu
    // POST: /Account/ForgotPassword — đặt lại mật khẩu (1 lần / tuần)
    // ─────────────────────────────────────────────
    [HttpGet]
    [AllowAnonymous]
    public IActionResult ForgotPassword()
    {
        return View(new HR_web.Models.Account.ForgotPasswordModel());
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ForgotPassword(HR_web.Models.Account.ForgotPasswordModel model)
    {
        if (!ModelState.IsValid)
            return View(model);

        if (model.NewPassword != model.ConfirmPassword)
        {
            ModelState.AddModelError(string.Empty, "Mật khẩu mới và xác nhận không khớp");
            return View(model);
        }

        var (ok, msg) = await _service.ForgotPasswordAsync(
            model.EMPCD?.Trim() ?? "",
            model.Juminno?.Trim() ?? "",
            model.JuminnoDate?.Trim() ?? "",
            model.NewPassword?.Trim() ?? "");

        if (!ok)
        {
            ModelState.AddModelError(string.Empty, msg);
            return View(model);
        }

        TempData["InfoMessage"] = msg;   // API đã có câu "Vui lòng đăng nhập với mật khẩu mới" — trước đây nối thêm câu trùng ý
        // Đặt lại trong app: xoá Face ID / vân tay đã lưu (đang giữ mật khẩu CŨ -> lần sau quét mặt sẽ đăng nhập hỏng, còn bị tính sai)
        TempData["ClearBioCredentials"] = true;
        return RedirectToAction("Login");
    }

    // ─────────────────────────────────────────────
    // GET: /Account/AccessDenied
    // ─────────────────────────────────────────────
    [AllowAnonymous]
    public IActionResult AccessDenied()
    {
        return View();
    }
}
