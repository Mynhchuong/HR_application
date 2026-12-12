using HR_web.Models.Account;
using HR_web.API.Service;
using HR_web.Models.Bulletin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HR_web.Controllers.Bulletin;

[Authorize(Roles = "Admin,HR,CSR,Lean")]
public class BulletinAdminController : BaseController
{
    private readonly BulletinService     _service;
    private readonly VideoFileService    _videoService;

    private const string VIDEO_FOLDER = "BULLETIN_VIDEO";

    public BulletinAdminController(BulletinService service, VideoFileService videoService)
    {
        _service      = service;
        _videoService = videoService;
    }

    // ─────────────────────────────────────────────
    // GET /BulletinAdmin/Manage
    // ─────────────────────────────────────────────
    public async Task<IActionResult> Manage()
    {
        var list = await _service.GetAdminListAsync(CanViewAll ? null : CurrentUser?.EmpCd);
        return View(list);
    }

    // ─────────────────────────────────────────────
    // GET /BulletinAdmin/Comments — mọi bình luận trên 1 trang, mới nhất trước, trả lời / xoá tại chỗ
    // (yêu cầu 2026-11-23: khỏi phải mở từng bài). Phạm vi bài giống trang Manage.
    // ─────────────────────────────────────────────
    public async Task<IActionResult> Comments(int? bulletinId)
    {
        // Chỉ bài còn hạn (khớp API comment-feed)
        var now = DateTime.Now;
        ViewBag.Bulletins  = (await _service.GetAdminListAsync(CanViewAll ? null : CurrentUser?.EmpCd))
            .Where(b => b.IS_PUBLISHED == 1 && b.PUBLISH_FROM <= now && b.PUBLISH_TO.Date >= now.Date).ToList();
        ViewBag.BulletinId = bulletinId;
        ViewBag.CanDelete  = CurrentUser.HasAnyRole("HR", "Admin");   // khớp quyền xoá ở Bulletin/DeleteComment
        return View();
    }

    [HttpGet]
    public async Task<IActionResult> GetCommentFeed(int? bulletinId, string? filter, string? search, int page = 1, int pageSize = 30)
    {
        var raw = await _service.GetCommentFeedRawAsync(CanViewAll ? null : CurrentUser?.EmpCd, bulletinId, filter, search, page, pageSize);
        return Content(raw, "application/json");
    }

    // XEM: HR/Admin/CSR thấy & xem trước được MỌI bản tin (CSR yêu cầu 2026-11-13 "muốn thấy hết");
    // Lean vẫn chỉ thấy bài role mình. Đây chỉ là quyền NHÌN — sửa/xóa/đăng vẫn theo CanManageAsync bên dưới,
    // nên CSR mở bài của Lean ra đọc được nhưng không đụng vào được (trang Manage cũng ẩn luôn nút sửa).
    private bool CanViewAll => CurrentUser.HasAnyRole("HR", "Admin", "CSR");

    // ROLE TẠO: HR/Admin quản lý được mọi bản tin; Lean/CSR chỉ bản tin do role mình tạo (CREATED_ROLE do API suy ra
    // từ role của người tạo). Bản tin không tồn tại -> cho qua để tầng dưới tự báo "không tìm thấy".
    private async Task<bool> CanManageAsync(int id)
    {
        if (id <= 0 || CurrentUser.HasAnyRole("HR", "Admin")) return true;
        var item = await _service.GetByIdAsync(id);
        if (item == null || string.IsNullOrEmpty(item.CREATED_ROLE)) return true;
        return CurrentUser.HasRole(item.CREATED_ROLE);
    }

    private const string NoScopeMsg = "Bản tin này do role khác tạo, bạn không có quyền.";

    // ─────────────────────────────────────────────
    // GET /BulletinAdmin/Edit/{id?}
    // ─────────────────────────────────────────────
    public async Task<IActionResult> Edit(int? id)
    {
        if (id == null || id == 0)
        {
            return View(new BulletinEditViewModel
            {
                PUBLISH_FROM = DateTime.Now.Date,
                PUBLISH_TO   = DateTime.Now.Date.AddDays(30)
            });
        }

        var item = await _service.GetByIdAsync(id.Value);
        if (item == null)
        {
            TempData["ErrorMessage"] = "Không tìm thấy bản tin";
            return RedirectToAction("Manage");
        }
        if (!await CanManageAsync(id.Value))
        {
            TempData["ErrorMessage"] = NoScopeMsg;
            return RedirectToAction("Manage");
        }

        var vm = new BulletinEditViewModel
        {
            ID           = item.ID,
            TITLE        = item.TITLE,
            CONTENT      = item.CONTENT ?? "",
            // Thiếu 2 dòng này thì mở bài cũ ra tab English trống trơn, HR tưởng mất bản dịch;
            // lưu lại còn bị chặn vì server bắt buộc phải có tiếng Anh (hoặc HR gõ đè lên bản cũ).
            TITLE_EN     = item.TITLE_EN,
            CONTENT_EN   = item.CONTENT_EN ?? "",
            COVER_IMG    = item.COVER_IMG,
            PUBLISH_FROM = item.PUBLISH_FROM,
            PUBLISH_TO   = item.PUBLISH_TO,
            IS_PINNED    = item.IS_PINNED,
            PIN_ORDER    = item.PIN_ORDER
        };
        ViewBag.Media = item.MEDIA;
        return View(vm);
    }

    // Lưu bị chặn (thiếu tiêu đề EN...) -> hiện lại form: phải nạp lại danh sách video, không thì HR tưởng video đã mất
    private async Task<IActionResult> ViewKeepMedia(BulletinEditViewModel model)
    {
        if (model.ID > 0) ViewBag.Media = (await _service.GetByIdAsync(model.ID))?.MEDIA;
        return View("Edit", model);
    }

    // ─────────────────────────────────────────────
    // POST /BulletinAdmin/Edit
    // ─────────────────────────────────────────────
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(BulletinEditViewModel model)
    {
        if (!await CanManageAsync(model.ID))
        {
            TempData["ErrorMessage"] = NoScopeMsg;
            return RedirectToAction("Manage");
        }
        if (string.IsNullOrWhiteSpace(model.TITLE) || IsHtmlEmpty(model.CONTENT))
        {
            TempData["ErrorMessage"] = "Vui lòng điền tiêu đề và nội dung";
            return await ViewKeepMedia(model);
        }

        // Bắt buộc có bản tiếng Anh (yêu cầu 2026-11-12). API cũng chặn lần nữa, nhưng chặn sớm
        // ở đây để HR thấy lỗi mà KHÔNG mất nội dung đang gõ (return View giữ nguyên model).
        if (string.IsNullOrWhiteSpace(model.TITLE_EN) || IsHtmlEmpty(model.CONTENT_EN))
        {
            TempData["ErrorMessage"] = "Bản tin bắt buộc phải có tiêu đề và nội dung tiếng Anh";
            return await ViewKeepMedia(model);
        }

        if (!model.PUBLISH_FROM.HasValue || !model.PUBLISH_TO.HasValue)
        {
            TempData["ErrorMessage"] = "Vui lòng chọn ngày đăng và ngày kết thúc";
            return await ViewKeepMedia(model);
        }

        var req = new SaveBulletinRequest
        {
            ID           = model.ID == 0 ? null : model.ID,
            TITLE        = model.TITLE.Trim(),
            CONTENT      = model.CONTENT,
            TITLE_EN     = model.TITLE_EN?.Trim(),
            CONTENT_EN   = model.CONTENT_EN,
            COVER_IMG    = string.IsNullOrWhiteSpace(model.COVER_IMG) ? null : model.COVER_IMG.Trim(),
            PUBLISH_FROM = model.PUBLISH_FROM.Value,
            PUBLISH_TO   = model.PUBLISH_TO.Value,
            IS_PINNED    = model.IS_PINNED,
            PIN_ORDER    = model.PIN_ORDER,
            LOGIN_USER   = CurrentUser?.EmpCd,
            LOGIN_NAME   = CurrentUser?.FullName
        };

        var (ok, msg, newId) = await _service.SaveAsync(req);
        if (!ok)
        {
            TempData["ErrorMessage"] = msg;
            return await ViewKeepMedia(model);
        }

        TempData["SuccessMessage"] = msg;
        // Sau khi save xong, đi vào Preview để xem trước rồi quyết định đăng
        int targetId = newId > 0 ? newId : model.ID;
        return RedirectToAction("Preview", new { id = targetId });
    }

    // ─────────────────────────────────────────────
    // POST /BulletinAdmin/SaveAjax  — auto-save nháp từ JS (trước khi upload video)
    // Trả JSON {success, id, message} — KHÔNG redirect
    // ─────────────────────────────────────────────
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveAjax(BulletinEditViewModel model)
    {
        if (!await CanManageAsync(model.ID))
            return Json(new { success = false, message = NoScopeMsg });
        if (string.IsNullOrWhiteSpace(model.TITLE) || IsHtmlEmpty(model.CONTENT))
            return Json(new { success = false, message = "Vui lòng điền tiêu đề và nội dung trước khi upload video" });

        // CỐ Ý không ép tiếng Anh ở đây: đây là auto-save nháp do JS gọi để lấy ID trước khi upload
        // video, HR có thể chưa gõ xong bản dịch. Ràng buộc bắt buộc nằm ở nút Lưu (action Edit)
        // và ở BulletinService — bài vẫn chưa đăng được nếu thiếu tiếng Anh.

        if (!model.PUBLISH_FROM.HasValue || !model.PUBLISH_TO.HasValue)
            return Json(new { success = false, message = "Vui lòng chọn ngày đăng và ngày kết thúc" });

        var req = new SaveBulletinRequest
        {
            ID           = model.ID == 0 ? null : model.ID,
            TITLE        = model.TITLE.Trim(),
            CONTENT      = model.CONTENT,
            TITLE_EN     = model.TITLE_EN?.Trim(),
            CONTENT_EN   = model.CONTENT_EN,
            COVER_IMG    = string.IsNullOrWhiteSpace(model.COVER_IMG) ? null : model.COVER_IMG.Trim(),
            PUBLISH_FROM = model.PUBLISH_FROM.Value,
            PUBLISH_TO   = model.PUBLISH_TO.Value,
            IS_PINNED    = model.IS_PINNED,
            PIN_ORDER    = model.PIN_ORDER,
            LOGIN_USER   = CurrentUser?.EmpCd,
            LOGIN_NAME   = CurrentUser?.FullName,
            DRAFT_AUTOSAVE = true   // API bỏ qua kiểm tiếng Anh cho nháp mới; nút Đăng vẫn chặn khi thiếu
        };

        var (ok, msg, newId) = await _service.SaveAsync(req);
        return Json(new { success = ok, message = msg, id = newId > 0 ? newId : model.ID });
    }

    /// <summary>
    /// Editor TipTap khi rỗng vẫn trả "&lt;p&gt;&lt;/p&gt;" nên IsNullOrWhiteSpace không bắt được.
    /// Bỏ thẻ + &amp;nbsp; rồi mới xét. Trùng logic với BulletinService phía API (chặn 2 tầng).
    /// </summary>
    private static bool IsHtmlEmpty(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return true;
        // bài chỉ có ảnh (poster) / bảng / đường kẻ vẫn là có nội dung
        if (System.Text.RegularExpressions.Regex.IsMatch(html, @"<(img|table|hr|video|iframe)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return false;
        var text = System.Text.RegularExpressions.Regex.Replace(html, "<[^>]*>", "");
        text = text.Replace("&nbsp;", " ").Replace("\u00A0", " ");
        return string.IsNullOrWhiteSpace(text);
    }

    // ─────────────────────────────────────────────
    // GET /BulletinAdmin/Preview/{id}
    // ─────────────────────────────────────────────
    public async Task<IActionResult> Preview(int id)
    {
        var item = await _service.GetByIdAsync(id);   // KHÔNG truyền empcd → không tăng VIEW_COUNT
        if (item == null)
        {
            TempData["ErrorMessage"] = "Không tìm thấy bản tin";
            return RedirectToAction("Manage");
        }
        if (!CanViewAll && !string.IsNullOrEmpty(item.CREATED_ROLE) && !CurrentUser.HasRole(item.CREATED_ROLE))
        {
            TempData["ErrorMessage"] = NoScopeMsg;
            return RedirectToAction("Manage");
        }
        item.CONTENT = HR_web.Helpers.BulletinContentHelper.FixClassRegisterLinks(item.CONTENT, Url);
        return View(item);
    }

    // ─────────────────────────────────────────────
    // Actions: Publish / Unpublish / TogglePin / SetPinOrder / Delete
    // ─────────────────────────────────────────────

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Publish(int id, string? returnUrl = null)
    {
        if (!await CanManageAsync(id))
        {
            TempData["ErrorMessage"] = NoScopeMsg;
            return RedirectToAction("Manage");
        }
        var (ok, msg, fcm) = await _service.PublishAsync(id, CurrentUser?.EmpCd ?? "");
        TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
        if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)) return Redirect(returnUrl);
        return RedirectToAction("Manage");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Unpublish(int id)
    {
        if (!await CanManageAsync(id))
        {
            TempData["ErrorMessage"] = NoScopeMsg;
            return RedirectToAction("Manage");
        }
        var (ok, msg) = await _service.UnpublishAsync(id, CurrentUser?.EmpCd ?? "");
        TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
        return RedirectToAction("Manage");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TogglePin(int id)
    {
        if (!await CanManageAsync(id))
        {
            TempData["ErrorMessage"] = NoScopeMsg;
            return RedirectToAction("Manage");
        }
        var (ok, msg, _) = await _service.TogglePinAsync(id, CurrentUser?.EmpCd ?? "");
        TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
        return RedirectToAction("Manage");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetPinOrder(int id, int pinOrder)
    {
        if (!await CanManageAsync(id))
            return Json(new { success = false, message = NoScopeMsg });
        var (ok, msg) = await _service.SetPinOrderAsync(id, pinOrder, CurrentUser?.EmpCd ?? "");
        return Json(new { success = ok, message = msg });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id)
    {
        if (!await CanManageAsync(id))
        {
            TempData["ErrorMessage"] = NoScopeMsg;
            return RedirectToAction("Manage");
        }
        var (ok, msg) = await _service.DeleteAsync(id, CurrentUser?.EmpCd ?? "");
        TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
        return RedirectToAction("Manage");
    }

    // ─────────────────────────────────────────────
    // Media upload — chunked không cần, video thẳng vào share, ảnh đi qua TipTap → UploadBulletinImage
    // POST /BulletinAdmin/UploadVideo  — multipart, trả URL
    // ─────────────────────────────────────────────
    [HttpPost]
    [IgnoreAntiforgeryToken]
    [DisableRequestSizeLimit]
    [RequestFormLimits(MultipartBodyLengthLimit = 500L * 1024 * 1024)]
    public async Task<IActionResult> UploadVideo(int bulletinId, IFormFile? file, int displayOrder = 0)
    {
        if (bulletinId <= 0 || file == null || file.Length == 0)
            return Json(new { success = false, message = "Thiếu file hoặc bulletinId" });
        if (!await CanManageAsync(bulletinId))
            return Json(new { success = false, message = NoScopeMsg });

        // 1. Insert metadata — chỉ gửi ext, API tự build FILE_NAME = {ID}{ext}
        var ext = Path.GetExtension(file.FileName).ToLower();
        var addReq = new AddMediaRequest
        {
            BULLETIN_ID   = bulletinId,
            MEDIA_TYPE    = "VIDEO",
            FILE_NAME     = ext,                  // ".mp4" → API trả về fileName = "{ID}.mp4"
            DISPLAY_ORDER = displayOrder
        };
        var (ok, msg, mediaId, finalFileName) = await _service.AddMediaAsync(addReq);
        if (!ok || mediaId <= 0)
            return Json(new { success = false, message = msg });

        // 2. Lưu file vào share dưới tên {mediaId}{ext}
        var (saveOk, saveMsg, _) = await _videoService.SaveAsync(VIDEO_FOLDER, mediaId, file);
        if (!saveOk)
        {
            await _service.DeleteMediaAsync(mediaId);
            return Json(new { success = false, message = saveMsg });
        }

        var url = Url.Action("Stream", "Video", new { folder = VIDEO_FOLDER, id = mediaId });
        return Json(new { success = true, mediaId, url, fileName = finalFileName });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteVideo(int mediaId, int bulletinId)
    {
        // Lean/CSR chỉ xoá video của bài mình quản (trước đây không kiểm quyền). Xoá dòng DB trước (API chỉ xoá khi video
        // thuộc đúng bài), thành công mới xoá file — API lỗi thì file vẫn còn (12/12/2026).
        if (bulletinId <= 0 || !await CanManageAsync(bulletinId))
            return Json(new { success = false, message = "Bạn không có quyền sửa bản tin này" });
        var (ok, msg) = await _service.DeleteMediaAsync(mediaId, bulletinId);
        if (ok) _videoService.DeleteAll(VIDEO_FOLDER, mediaId);
        else if (string.IsNullOrEmpty(msg) || msg == "Lỗi server") msg = "Không xoá được video (không thuộc bản tin này?)";
        return Json(new { success = ok, message = msg });
    }
}
