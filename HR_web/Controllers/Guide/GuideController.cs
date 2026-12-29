using HR_web.API.Service;
using HR_web.Models.Account;
using HR_web.Models.Guide;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HR_web.Controllers.Guide;

[Authorize]
public class GuideController : BaseController
{
    private readonly GuideService _service;
    private readonly VideoFileService _videoSvc;
    private readonly AppLinkService _appLinkSvc;

    private const string VideoFolder = "GUIDE_VIDEO";

    public GuideController(GuideService service, VideoFileService videoSvc, AppLinkService appLinkSvc)
    {
        _service    = service;
        _videoSvc   = videoSvc;
        _appLinkSvc = appLinkSvc;
    }

    // 2026-11-16: bỏ [AllowAnonymous] — sếp yêu cầu phải đăng nhập mới xem được hướng dẫn
    // (lối vào ở trang Đăng nhập cũng đã bỏ).
    public async Task<IActionResult> Index(string? @as)
    {
        var list = await _service.GetListAsync();
        // + bài hướng dẫn trong code (wwwroot/guides), chỉ bài đúng vai trò người xem, theo ngôn ngữ tài khoản
        var env = HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>();
        var lang = CurrentUser?.UiLang ?? "vi";
        // HR / CSR / Admin xem trang như vai trò khác (?as=Manager|Clerk|Expat|Worker) để kiểm bài từng vai trò (29/12/2026)
        var viewer = CurrentUser;
        string[] asRoles = { "Manager", "Clerk", "Expat", "Worker" };
        if (CurrentUser.HasAnyRole("HR", "CSR", "Admin") && asRoles.Contains(@as))
            viewer = new UserInfoModel { EmpCd = CurrentUser!.EmpCd, FullName = CurrentUser.FullName, RoleName = @as, Lang = CurrentUser.Lang };
        ViewBag.As = viewer == CurrentUser ? null : @as;
        ViewBag.CanPreview = CurrentUser.HasAnyRole("HR", "CSR", "Admin");
        ViewBag.ViewerRole = viewer?.RoleName;
        foreach (var d in HR_web.Helpers.CodeGuides.ForUser(env, viewer))
        {
            // Đã có bài HR (video) cho chức năng này -> gộp thành 1 thẻ: giữ bài HR, chuyển sang nhóm + icon + tên ngắn của bài
            // trong code; các bài HR gộp chung còn lại ẩn khỏi danh sách (vào được từ bài chính). Bài HR tắt thì hiện bài hình như cũ.
            var merged = d.Merge.Select(id => list.FirstOrDefault(g => g.ID == id && g.DocSlug == null)).Where(g => g != null).ToList();
            if (merged.Count > 0)
            {
                var main = merged[0]!;
                main.CATEGORY = d.Pick(d.Category, lang); main.Icon = d.Icon; main.TITLE = d.Pick(d.Title, lang); main.DISPLAY_ORDER = d.Order; main.Steps = d.Steps;
                list.RemoveAll(g => merged.Skip(1).Contains(g));
                continue;
            }
            list.Add(new GuideModel
            {
                DocSlug = d.Slug, TITLE = d.Pick(d.Title, lang), CATEGORY = d.Pick(d.Category, lang), DISPLAY_ORDER = d.Order, IS_ACTIVE = 1, Icon = d.Icon, Steps = d.Steps,
                ForRole = d.Roles.Count > 0 && !d.Roles.Contains("*") && !d.Roles.Contains("Worker")
            });
        }
        return View(list);
    }

    // GET /Guide/Doc/{slug} — bài hướng dẫn trong code; dùng lại giao diện trang Detail
    [HttpGet("/Guide/Doc/{slug}")]
    public async Task<IActionResult> Doc(string slug)
    {
        var env = HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>();
        var d = HR_web.Helpers.CodeGuides.Find(env, slug ?? "");
        if (d == null || !HR_web.Helpers.CodeGuides.CanSee(d, CurrentUser)) return RedirectToAction("Index");
        // Đã gộp vào bài HR (video) còn bật -> mở bài HR (có video + hình từng bước), nút "?" ở trang chức năng đi qua đây
        foreach (var id in d.Merge)
        {
            var hr = await _service.GetByIdAsync(id);
            if (hr?.IS_ACTIVE == 1) return RedirectToAction("Detail", new { id });
        }
        var lang = CurrentUser?.UiLang ?? "vi";
        var html = HR_web.Helpers.CodeGuides.Html(env, d, lang, Url.Content($"~/guides/{d.Slug}/"));
        if (html == null) return RedirectToAction("Index");
        return View("Detail", new GuideModel { DocSlug = d.Slug, TITLE = d.Pick(d.Title, lang), CATEGORY = d.Pick(d.Category, lang), CONTENT = html, IS_ACTIVE = 1 });
    }

    public async Task<IActionResult> Detail(int id)
    {
        // mã ≥ 2 tỷ = bài hướng dẫn hình trong code (trích dẫn từ Hộp thư) -> mở trang bài đó
        if (id >= HR_web.Helpers.CodeGuides.DocIdBase)
        {
            var codeDoc = HR_web.Helpers.CodeGuides.FindById(HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>(), id);
            return codeDoc == null ? RedirectToAction("Index") : Redirect(Url.Content("~/Guide/Doc/" + Uri.EscapeDataString(codeDoc.Slug)) + (Request.Query["embed"] == "1" ? "?embed=1" : ""));   // khung xem trích dẫn Hộp thư mở embed=1
        }
        var model = await _service.GetByIdAsync(id);
        if (model == null || model.IS_ACTIVE != 1)
            return RedirectToAction("Index");

        // Prev / Next trong cùng category
        var all = await _service.GetListAsync();
        var siblings = all
            .Where(g => g.IS_ACTIVE == 1 && g.CATEGORY == model.CATEGORY)
            .OrderBy(g => g.DISPLAY_ORDER)
            .ThenBy(g => g.ID)
            .ToList();

        // Bài trong code gộp vào bài này (guide.json "merge") -> hình từng bước dưới video, kèm video HR gộp chung
        var env = HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>();
        var doc = HR_web.Helpers.CodeGuides.ByMergedId(env, id);
        if (doc != null && HR_web.Helpers.CodeGuides.CanSee(doc, CurrentUser))
        {
            var lang = CurrentUser?.UiLang ?? "vi";
            ViewBag.StepsHtml = HR_web.Helpers.CodeGuides.Html(env, doc, lang, Url.Content($"~/guides/{doc.Slug}/"));
            ViewBag.MoreVideos = all.Where(g => g.IS_ACTIVE == 1 && g.ID != id && doc.Merge.Contains(g.ID)).ToList();
            model.CATEGORY = doc.Pick(doc.Category, lang);
            siblings = new();   // nhóm cũ của bài HR không còn đúng (đã chuyển sang nhóm chức năng) -> bỏ Trước/Tiếp theo
        }

        var idx = siblings.FindIndex(g => g.ID == id);
        if (idx > 0)
        {
            ViewBag.PrevId    = siblings[idx - 1].ID;
            ViewBag.PrevTitle = siblings[idx - 1].TITLE;
        }
        if (idx >= 0 && idx < siblings.Count - 1)
        {
            ViewBag.NextId    = siblings[idx + 1].ID;
            ViewBag.NextTitle = siblings[idx + 1].TITLE;
        }

        return View(model);
    }

    // POST /Guide/RequestAppLink — nhân viên lấy link cài app iOS cho CHÍNH MÌNH.
    // Bảo mật 2026-11-21: trước đây [AllowAnonymous] + lấy mã thẻ từ form → người ngoài gõ mã thẻ bất kỳ
    // là lấy được link của người khác và đốt hết 3 lượt của họ. Trang Hướng dẫn đã bắt đăng nhập từ
    // 2026-11-16 nên giờ bắt đăng nhập luôn và luôn dùng mã thẻ của phiên, bỏ qua giá trị gửi lên.
    // HR lấy giùm NV khác ở AppLinkAdmin.
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestAppLink(string? empcd)
    {
        var own = CurrentUser?.EmpCd;
        if (string.IsNullOrEmpty(own)) return Unauthorized();
        var result = await _appLinkSvc.RequestLinkAsync(own);
        return Json(result);
    }

    // POST /Guide/ReassignAppLink — "Đổi máy mới": đóng link cũ, phát link mới (cũng chỉ cho chính mình)
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReassignAppLink(string? empcd)
    {
        var own = CurrentUser?.EmpCd;
        if (string.IsNullOrEmpty(own)) return Unauthorized();
        var result = await _appLinkSvc.ReassignAsync(own, own);
        return Json(result);
    }

    [Authorize(Roles = "Admin,HR")]
    public async Task<IActionResult> Manage()
    {
        var list = await _service.GetAdminListAsync();
        return View(list);
    }

    // GET /Guide/Edit?id=
    [Authorize(Roles = "Admin,HR")]
    public async Task<IActionResult> Edit(int? id)
    {
        if (id == null || id == 0)
            return View(new GuideModel { IS_ACTIVE = 1 });

        var model = await _service.GetByIdAsync(id.Value);
        if (model == null)
        {
            TempData["ErrorMessage"] = "Không tìm thấy mục hướng dẫn!";
            return RedirectToAction("Manage");
        }
        return View(model);
    }

    // POST /Guide/Edit
    // Video upload chỉ xử lý ở đây khi tạo mới (ID=0) — cần save trước để có ID.
    // Item đã có ID dùng UploadVideo (AJAX) để upload mà không reload trang.
    [HttpPost]
    [Authorize(Roles = "Admin,HR")]
    [ValidateAntiForgeryToken]
    [DisableRequestSizeLimit]
    public async Task<IActionResult> Edit(GuideModel model, IFormFile? VideoFile)
    {
        if (string.IsNullOrWhiteSpace(model.TITLE))
        {
            TempData["ErrorMessage"] = "Vui lòng nhập tiêu đề!";
            return View(model);
        }

        bool hasNewVideo = false;
        if (VideoFile != null && VideoFile.Length > 0)
        {
            var ext = Path.GetExtension(VideoFile.FileName).ToLower();
            if (!VideoFileService.AllowedExts.Contains(ext))
            {
                TempData["ErrorMessage"] = "Chỉ chấp nhận file MP4, WebM, hoặc MOV!";
                return View(model);
            }
            if (VideoFile.Length > VideoFileService.MaxBytes)
            {
                TempData["ErrorMessage"] = "File video không được vượt quá 500 MB!";
                return View(model);
            }
            hasNewVideo = true;
        }

        var request = new SaveGuideRequest
        {
            ID            = model.ID == 0 ? null : model.ID,
            CATEGORY      = model.CATEGORY?.Trim(),
            TITLE         = model.TITLE.Trim(),
            CONTENT       = model.CONTENT,
            DISPLAY_ORDER = model.DISPLAY_ORDER,
            IS_ACTIVE     = model.IS_ACTIVE,
            LOGIN_USER    = CurrentUser!.EmpCd
        };

        var (success, message, savedId) = await _service.SaveAsync(request);

        if (success && hasNewVideo && savedId > 0)
        {
            var (fileOk, _, _) = await _videoSvc.SaveAsync(VideoFolder, savedId, VideoFile!);
            if (fileOk) await _service.SetVideoAsync(savedId, "Y", CurrentUser!.EmpCd);
        }

        TempData[success ? "SuccessMessage" : "ErrorMessage"] = message;
        return RedirectToAction("Manage");
    }

    // POST /Guide/UploadVideo?id=
    // AJAX upload cho item đã có ID — lưu file rồi update VIDEO_PATH trong DB
    [HttpPost]
    [Authorize(Roles = "Admin,HR")]
    [ValidateAntiForgeryToken]
    [DisableRequestSizeLimit]
    public async Task<IActionResult> UploadVideo(int id, IFormFile file)
    {
        var (ok, message, ext) = await _videoSvc.SaveAsync(VideoFolder, id, file);
        if (!ok) return Json(new { success = false, message });

        await _service.SetVideoAsync(id, "Y", CurrentUser!.EmpCd);
        return Json(new { success = true, message = "Upload thành công", videoUrl = Url.Action("Stream", "Video", new { folder = VideoFolder, id }) });
    }

    // POST /Guide/SaveChunk?id=
    // Chunked upload: client splits file into 4MB chunks, each request is small → bypasses IIS maxAllowedContentLength
    [HttpPost]
    [Authorize(Roles = "Admin,HR")]
    [ValidateAntiForgeryToken]
    [DisableRequestSizeLimit]
    [RequestFormLimits(MultipartBodyLengthLimit = 6_000_000)]
    public async Task<IActionResult> SaveChunk(
        int id, string sessionId, int chunkIndex, int totalChunks, string originalExt,
        IFormFile chunk)
    {
        if (string.IsNullOrEmpty(sessionId) || sessionId.Length > 64 ||
            !sessionId.All(c => char.IsLetterOrDigit(c)))
            return Json(new { success = false, message = "Session không hợp lệ" });

        var ext = originalExt.ToLowerInvariant();
        if (!VideoFileService.AllowedExts.Contains(ext))
            return Json(new { success = false, message = "Định dạng không hỗ trợ" });

        var tempDir = Path.Combine(Path.GetTempPath(), "hr_video_chunks", sessionId);
        Directory.CreateDirectory(tempDir);

        var chunkPath = Path.Combine(tempDir, $"{chunkIndex:D6}");
        await using (var f = new FileStream(chunkPath, FileMode.Create))
            await chunk.CopyToAsync(f);

        if (chunkIndex < totalChunks - 1)
            return Json(new { success = true, done = false });

        // Last chunk — assemble all chunks into final file
        var guide = await _service.GetByIdAsync(id);
        if (guide == null)
        {
            TryCleanTemp(tempDir);
            return Json(new { success = false, message = "Không tìm thấy mục hướng dẫn" });
        }

        _videoSvc.DeleteAll(VideoFolder, id);
        var savePath = _videoSvc.FilePath(VideoFolder, id, ext);
        Directory.CreateDirectory(Path.GetDirectoryName(savePath)!);

        await using (var output = new FileStream(savePath, FileMode.Create))
        {
            for (int i = 0; i <= chunkIndex; i++)
            {
                await using var input = new FileStream(Path.Combine(tempDir, $"{i:D6}"), FileMode.Open, FileAccess.Read);
                await input.CopyToAsync(output);
            }
        }

        TryCleanTemp(tempDir);

        await _service.SetVideoAsync(id, "Y", CurrentUser!.EmpCd);
        return Json(new { success = true, message = "Upload thành công", done = true, videoUrl = Url.Action("Stream", "Video", new { folder = VideoFolder, id }) });
    }

    private static void TryCleanTemp(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* ignore */ }
    }

    // POST /Guide/RemoveVideo?id=
    [HttpPost]
    [Authorize(Roles = "Admin,HR")]
    public async Task<IActionResult> RemoveVideo(int id)
    {
        _videoSvc.DeleteAll(VideoFolder, id);
        await _service.SetVideoAsync(id, null, CurrentUser!.EmpCd);
        return Json(new { success = true, message = "Đã xóa video" });
    }

    // POST /Guide/Toggle?id=
    [HttpPost]
    [Authorize(Roles = "Admin,HR")]
    public async Task<IActionResult> Toggle(int id)
    {
        var (success, message) = await _service.ToggleAsync(id, CurrentUser!.EmpCd);
        TempData[success ? "SuccessMessage" : "ErrorMessage"] = message;
        return RedirectToAction("Manage");
    }

    // POST /Guide/Delete?id=
    [HttpPost]
    [Authorize(Roles = "Admin,HR")]
    public async Task<IActionResult> Delete(int id)
    {
        var (success, message) = await _service.DeleteAsync(id);
        if (success) _videoSvc.DeleteAll(VideoFolder, id);
        TempData[success ? "SuccessMessage" : "ErrorMessage"] = message;
        return RedirectToAction("Manage");
    }
}
