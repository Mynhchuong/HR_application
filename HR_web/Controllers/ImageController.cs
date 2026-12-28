using HR_web.API.Service;
using HR_web.Helpers;
using HR_web.Models.Account;
using ImageMagick;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Processing;

namespace HR_web.Controllers;


[Authorize]
public class ImageController : BaseController
{
    private readonly AccountService _accountService;
    private readonly Microsoft.Extensions.Caching.Memory.IMemoryCache _cache;

    // ── Network share config (dùng chung toàn app) ──────────────────────────
    internal const string ShareRoot = @"\\192.168.1.5\vserp_picture";
    internal static readonly System.Net.NetworkCredential ShareCred =
        new("localfileserver", "!samh0!!");

    // ── Thư mục từng loại ảnh ───────────────────────────────────────────────
    private const string EmployeeFolder = ShareRoot + @"\VSHRMS";
    internal const string SignatureFolder = ShareRoot + @"\WRK_SIGN"; // ProfileController cần đọc LastWriteTime để cache-bust ảnh chữ ký
    private const string CantinFolder   = ShareRoot + @"\MY_SAMHO_CANTIN";
    private const string PolicyFolder   = ShareRoot + @"\POLICY";
    private const string BulletinFolder = ShareRoot + @"\BULLETIN\IMG";
    private const string HomeBannerFolder = ShareRoot + @"\MY_SAMHO_HOME";
    internal const string WorkCdFolder = ShareRoot + @"\workcd";
    private const string GiftFolder     = ShareRoot + @"\IMGGIFT";

    private static readonly string[] ImageExts    = { ".jpg", ".jpeg", ".png", ".webp", ".gif" };
    private const long               ImageMaxBytes = 10L * 1024 * 1024; // 10 MB

    public ImageController(AccountService accountService, Microsoft.Extensions.Caching.Memory.IMemoryCache cache)
    {
        _accountService = accountService;
        _cache = cache;
    }

    // ── Helper chung: đọc file từ network share và trả về ảnh ───────────────
    // fileName chỉ được là TÊN FILE trần. Chặn "..", "/", "\" và ":" (bảo mật 2026-11-21): trước đây
    // chỉ chặn "..", mà Path.Combine(folder, "C:\x\appsettings.json") trả thẳng đường dẫn tuyệt đối
    // phía sau → GetFoodImage (không cần đăng nhập) đọc được file bất kỳ trên server, còn
    // "\\máy-lạ\share\a" thì server tự kết nối SMB ra ngoài (lộ hash đăng nhập của server).
    private static bool IsPlainFileName(string? fileName) =>
        !string.IsNullOrWhiteSpace(fileName) &&
        fileName.IndexOfAny(new[] { '/', '\\', ':' }) < 0 &&
        !fileName.Contains("..");

    // download = true: trả kèm Content-Disposition: attachment — app iOS (WKDownload -> bảng chia sẻ "Lưu hình ảnh") và
    // Android (DownloadListener -> thư mục Download) chỉ chuyển sang TẢI khi có header này; thiếu thì chỉ mở ảnh ra xem (26/12/2026)
    private IActionResult ServeNetworkImage(string filePath, string fileName, bool download = false)
    {
        if (!IsPlainFileName(fileName))
            return NotFound();
        try
        {
            using (new NetworkShareHelper(ShareRoot, ShareCred))
            {
                if (!System.IO.File.Exists(filePath)) return NotFound();
                var bytes = System.IO.File.ReadAllBytes(filePath);
                var mime  = Path.GetExtension(fileName).ToLower() switch
                {
                    ".png"  => "image/png",
                    ".webp" => "image/webp",
                    _       => "image/jpeg"
                };
                return download ? File(bytes, mime, fileName) : File(bytes, mime);
            }
        }
        catch { return NotFound(); }
    }

    // ── Ảnh nhân viên ───────────────────────────────────────────────────────
    // Bắt buộc đăng nhập (bảo mật 2026-11-21): trước đây AllowAnonymous cho trang Directory, nhưng
    // Directory đã [Authorize] từ 2026-11-16 — để mở thì người ngoài internet dò mã thẻ là tải được
    // ảnh thẻ của cả công ty. Cache chỉ ở trình duyệt (Client), không cho proxy giữ hộ.
    // ResponseCache 1h — trước đây KHÔNG cache, mỗi lần mở trang Hồ sơ đều tải lại ảnh gốc từ
    // network share dù ảnh không đổi, góp phần làm trang chậm/nặng trên máy yếu (yêu cầu 2026-10-02,
    // video báo app "reload liên tục" — ảnh nặng + không cache kéo dài thời gian load mỗi lần).
    [HttpGet]
    [ResponseCache(Duration = 3600, Location = ResponseCacheLocation.Client)]
    public IActionResult GetEmployeeImage(string empCd)
    {
        if (string.IsNullOrWhiteSpace(empCd) || !empCd.All(char.IsLetterOrDigit)) return BadRequest();
        var fileName = empCd + ".jpg";
        return ServeNetworkImage(Path.Combine(EmployeeFolder, fileName), fileName);
    }

    // ── Ảnh NV thu nhỏ — cho các trang duyệt (wwwroot/js/emp-photo.js, yêu cầu 2026-11-21) ───────────
    // Ảnh gốc trên ổ mạng; trang duyệt 50 dòng mà mỗi dòng đọc ổ mạng thì nặng → thu nhỏ còn 2 cỡ:
    // s<=200 → 160px (ảnh trong dòng/thẻ), còn lại → 640px (xem phóng to). Bắt buộc đăng nhập (khác GetEmployeeImage).
    //
    // Ổ mạng 192.168.1.5 SẬP / chậm (người duyệt vẫn phải duyệt được, chỉ là không có ảnh):
    //   - Mỗi lần đọc chờ tối đa 5 giây (kết nối SMB treo có thể 20-30 giây/ảnh → cả trang treo).
    //   - Lỗi 1 lần → 60 giây kế tiếp không đụng ổ mạng nữa (không để 50 ảnh cùng treo), trả 404 ngay.
    //   - Lỗi do ổ mạng chỉ nhớ 1 phút; NV thật sự không có ảnh mới nhớ 20 phút → ổ mạng sống lại là có ảnh lại sớm.
    //   - Trình duyệt nhận 404 → emp-photo.js hiện hình người xám (giống NV chưa có ảnh), trang vẫn dùng bình thường.
    // EmpPhoto:FallbackUrl (chỉ đặt ở appsettings.Development.json): máy dev không vào được ổ mạng → lấy ảnh qua
    // GetEmployeeImage của server thật để test. Production để trống.
    private static DateTime _photoShareDownUntilUtc = DateTime.MinValue;
    private static readonly HttpClient _photoHttp = new() { Timeout = TimeSpan.FromSeconds(5) };

    [HttpGet]
    [ResponseCache(Duration = 86400, Location = ResponseCacheLocation.Client)]
    public async Task<IActionResult> GetEmployeeThumb(string empCd, int s = 160)
    {
        if (string.IsNullOrWhiteSpace(empCd) || empCd.Length > 20 || !empCd.All(char.IsLetterOrDigit))
            return BadRequest();
        int size = s <= 200 ? 160 : 640;
        var bytes = await LoadThumbAsync(empCd, size, _cache, HttpContext.RequestServices.GetService<IConfiguration>());

        if (bytes.Length == 0)
        {
            Response.Headers.CacheControl = "private, max-age=60";   // không có ảnh / ổ mạng lỗi: đừng nhớ lâu
            return NotFound();
        }
        return File(bytes, "image/jpeg");
    }

    /// <summary>Ảnh NV thu nhỏ (byte rỗng = không có ảnh / ổ mạng lỗi) — dùng chung cho GetEmployeeThumb và xuất Excel
    /// Sơ đồ tổ chức (12/12/2026). Cùng cache, cùng chặn ổ mạng 60 giây khi lỗi, cùng FallbackUrl máy dev.</summary>
    internal static async Task<byte[]> LoadThumbAsync(string empCd, int size, IMemoryCache cache, IConfiguration? cfg)
    {
        string key = "empthumb:" + empCd + ":" + size;

        if (!cache.TryGetValue(key, out byte[]? bytes) || bytes == null)
        {
            bool shareFailed = false;
            byte[]? raw = null;
            if (DateTime.UtcNow >= _photoShareDownUntilUtc)
            {
                try
                {
                    raw = await Task.Run(() =>
                    {
                        using (new NetworkShareHelper(ShareRoot, ShareCred))
                        {
                            var path = Path.Combine(EmployeeFolder, empCd + ".jpg");
                            if (System.IO.File.Exists(path)) return System.IO.File.ReadAllBytes(path);
                            // Không thấy file: NV chưa có ảnh, HAY không vào được thư mục (ổ mạng lỗi / máy dev)?
                            if (!Directory.Exists(EmployeeFolder)) throw new IOException("Không truy cập được thư mục ảnh NV");
                            return null;
                        }
                    }).WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch
                {
                    shareFailed = true;
                    _photoShareDownUntilUtc = DateTime.UtcNow.AddSeconds(60);
                }
            }
            else shareFailed = true;

            if (raw == null && shareFailed)
                raw = await FetchFallbackPhotoAsync(empCd, cfg);

            bytes = raw == null ? Array.Empty<byte>() : (ShrinkJpeg(raw, size) ?? Array.Empty<byte>());
            cache.Set(key, bytes,
                bytes.Length > 0 ? TimeSpan.FromHours(12)
                : shareFailed    ? TimeSpan.FromMinutes(1)
                                 : TimeSpan.FromMinutes(20));
        }

        return bytes;
    }

    /// <summary>Thu nhỏ về chiều ngang <paramref name="size"/> (không phóng ảnh nhỏ lên). null nếu file hỏng.</summary>
    private static byte[]? ShrinkJpeg(byte[] raw, int size)
    {
        try
        {
            using var img = SixLabors.ImageSharp.Image.Load(raw);
            img.Mutate(x => x.AutoOrient());
            if (img.Width > size) img.Mutate(x => x.Resize(size, 0));
            using var ms = new MemoryStream();
            img.SaveAsJpeg(ms, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 80 });
            return ms.ToArray();
        }
        catch { return null; }
    }

    private static async Task<byte[]?> FetchFallbackPhotoAsync(string empCd, IConfiguration? cfg)
    {
        var baseUrl = cfg?["EmpPhoto:FallbackUrl"];
        if (string.IsNullOrWhiteSpace(baseUrl)) return null;
        try
        {
            using var res = await _photoHttp.GetAsync(baseUrl + (baseUrl.Contains('?') ? "&" : "?") + "empCd=" + Uri.EscapeDataString(empCd));
            if (!res.IsSuccessStatusCode) return null;
            var b = await res.Content.ReadAsByteArrayAsync();
            return b.Length > 0 ? b : null;
        }
        catch { return null; }
    }

    // ── Chữ ký ──────────────────────────────────────────────────────────────
    // Chữ ký gần như không đổi sau khi tạo — cache dài hơn avatar (86400 = 1 ngày).
    [HttpGet]
    [ResponseCache(Duration = 86400, Location = ResponseCacheLocation.Client)]
    public IActionResult GetSignature(string empCd)
    {
        if (string.IsNullOrWhiteSpace(empCd) || !empCd.All(char.IsLetterOrDigit)) return BadRequest();
        var fileName = empCd + ".jpg";
        // 28/12/2026: gửi bản thu nhỏ (≤ 800px, đủ nét in A4) thay file gốc — chữ ký cũ chụp nguyên khổ ~2,4MB/ảnh,
        // 83k lượt = 193GB và 8,3 giây/lượt (đọc ổ mạng mỗi lần). Xem ServeOptimizedImage.
        return ServeOptimizedImage(Path.Combine(SignatureFolder, fileName), fileName, 800, 85);
    }

    // ── Ảnh tối ưu + giữ trong RAM (28/12/2026) ─────────────────────────────────────────────────────
    // Đọc ổ mạng 1 lần, thu nhỏ về maxSide (giữ tỉ lệ), JPEG quality; PNG/WebP có nền trong suốt giữ PNG; GIF giữ nguyên (có thể động).
    // Ảnh vốn nhỏ (≤ maxSide và ≤ 200KB) gửi nguyên. Bản đã xử lý giữ trong IMemoryCache (trượt 2 giờ, tối đa 12 giờ) —
    // khỏi mở ổ mạng mỗi lượt xem. Có ETag + Last-Modified: trình duyệt hỏi lại mà ảnh chưa đổi -> 304, không gửi lại cả file.
    // File gốc trên ổ mạng KHÔNG bị sửa. Ảnh được ghi đè (đổi chữ ký) -> gọi ForgetOptimized(path) để bỏ bản cũ trong RAM.
    private sealed record OptImg(byte[] Bytes, string Mime, DateTimeOffset LastModified, string ETag);
    private static string OptKey(string path) => "optimg:" + path.ToLowerInvariant();
    // Bộ nhớ đệm RIÊNG cho ảnh / video đã xử lý, giới hạn 400MB (mỗi mục tính theo số byte) — đầy thì tự bỏ mục ít dùng,
    // không để RAM server phình theo số chữ ký / ảnh khác nhau được xem. Tách khỏi IMemoryCache chung của web.
    private static readonly MemoryCache ImgCache = new(new MemoryCacheOptions { SizeLimit = 400L * 1024 * 1024, CompactionPercentage = 0.25 });
    internal void ForgetOptimized(string path) => ImgCache.Remove(OptKey(path));
    // Gọi từ controller khác khi ghi đè ảnh cùng tên (vd MenuController lưu {mã món}.jpg) — tham số cache giữ cho tương thích
    internal static void ForgetOptimized(IMemoryCache cache, string path) => ImgCache.Remove(OptKey(path));

    private IActionResult ServeOptimizedImage(string filePath, string fileName, int maxSide, int quality)
    {
        if (!IsPlainFileName(fileName)) return NotFound();
        string key = OptKey(filePath);
        if (!ImgCache.TryGetValue(key, out OptImg? img) || img == null)
        {
            try
            {
                byte[] raw; DateTime mtime;
                using (new NetworkShareHelper(ShareRoot, ShareCred))
                {
                    if (!System.IO.File.Exists(filePath)) return NotFound();
                    raw = System.IO.File.ReadAllBytes(filePath);
                    mtime = System.IO.File.GetLastWriteTimeUtc(filePath);
                }
                img = Optimize(raw, fileName, maxSide, quality, mtime);
            }
            catch { return NotFound(); }
            ImgCache.Set(key, img, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(12),
                SlidingExpiration = TimeSpan.FromHours(2),
                Size = Math.Max(1, img.Bytes.Length)
            });
        }
        return File(img.Bytes, img.Mime, img.LastModified, new Microsoft.Net.Http.Headers.EntityTagHeaderValue(img.ETag));
    }

    private static OptImg Optimize(byte[] raw, string fileName, int maxSide, int quality, DateTime mtimeUtc)
    {
        string ext = Path.GetExtension(fileName).ToLowerInvariant();
        string mime = ext switch { ".png" => "image/png", ".webp" => "image/webp", ".gif" => "image/gif", _ => "image/jpeg" };
        var lm = new DateTimeOffset(DateTime.SpecifyKind(mtimeUtc, DateTimeKind.Utc));
        string etag = $"\"{mtimeUtc.Ticks:x}-{raw.Length:x}-{maxSide}\"";
        if (ext == ".gif") return new OptImg(raw, mime, lm, etag);
        try
        {
            using var im = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(raw);
            bool big = Math.Max(im.Width, im.Height) > maxSide;
            if (!big && raw.Length <= 200_000) return new OptImg(raw, mime, lm, etag);
            im.Mutate(x =>
            {
                x.AutoOrient();
                if (big) x.Resize(new ResizeOptions { Size = new SixLabors.ImageSharp.Size(maxSide, maxSide), Mode = ResizeMode.Max });
            });
            bool alpha = false;
            if (ext is ".png" or ".webp")
                im.ProcessPixelRows(acc =>
                {
                    for (int y = 0; y < acc.Height && !alpha; y++)
                        foreach (var px in acc.GetRowSpan(y)) if (px.A < 250) { alpha = true; break; }
                });
            using var ms = new MemoryStream();
            string outMime;
            if (alpha) { im.SaveAsPng(ms, new SixLabors.ImageSharp.Formats.Png.PngEncoder { CompressionLevel = SixLabors.ImageSharp.Formats.Png.PngCompressionLevel.BestCompression }); outMime = "image/png"; }
            else { im.SaveAsJpeg(ms, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = quality }); outMime = "image/jpeg"; }
            var outBytes = ms.ToArray();
            return outBytes.Length < raw.Length ? new OptImg(outBytes, outMime, lm, etag) : new OptImg(raw, mime, lm, etag);
        }
        catch { return new OptImg(raw, mime, lm, etag); }   // không đọc được ảnh -> gửi nguyên như trước
    }

    // ── Ảnh món ăn (cantin) ─────────────────────────────────────────────────
    [HttpGet, AllowAnonymous]
    [ResponseCache(Duration = 86400)]
    public IActionResult GetFoodImage(string fileName)
        => ServeOptimizedImage(Path.Combine(CantinFolder, fileName), fileName, 800, 82);   // 28/12: ảnh món upload nguyên khổ -> thu nhỏ khi xem

    // ── Ảnh Policy ──────────────────────────────────────────────────────────
    [HttpPost]
    [Authorize(Roles = "Admin,HR")]
    [IgnoreAntiforgeryToken]
    [DisableRequestSizeLimit]
    public async Task<IActionResult> UploadPolicyImage(IFormFile? file)
    {
        if (file == null || file.Length == 0)
            return Json(new { success = false, message = "Chưa chọn file!" });

        var ext = Path.GetExtension(file.FileName).ToLower();
        if (!ImageExts.Contains(ext))
            return Json(new { success = false, message = "Chỉ chấp nhận JPG, PNG, WebP, GIF!" });

        if (file.Length > ImageMaxBytes)
            return Json(new { success = false, message = "File không được vượt quá 10 MB!" });

        var fileName = Guid.NewGuid().ToString("N") + ext;
        var savePath = Path.Combine(PolicyFolder, fileName);

        try
        {
            using (new NetworkShareHelper(ShareRoot, ShareCred))
            {
                Directory.CreateDirectory(PolicyFolder);
                await ResizeAndSaveImageAsync(file, ext, savePath);
            }
            return Json(new { success = true, url = Url.Action("GetPolicyImage", "Image", new { fileName }) });
        }
        catch (Exception ex)
        {
            return Json(new { success = false, message = $"Lỗi lưu file: {ex.Message}" });
        }
    }

    // Ảnh chụp thẳng từ camera (jpg/jpeg) lưu nguyên khổ trước đây có thể vài MB, phục vụ y nguyên cho
    // mọi NV xem trên mobile data — tốn băng thông/hao pin không cần thiết (yêu cầu tối ưu hiệu suất
    // mobile 2026-10-26). AutoOrient + cap 1600px cạnh dài + nén JPEG q=85, CÙNG pattern đã dùng ở
    // InquiryBaseController (ảnh chat) và UploadSignature. PNG/WebP/GIF giữ nguyên — thường là
    // screenshot/ảnh có trong suốt/animation, không resize để tránh vỡ hình hoặc mất animation.
    private static async Task ResizeAndSaveImageAsync(IFormFile file, string ext, string savePath)
    {
        if (ext == ".jpg" || ext == ".jpeg")
        {
            using var stream = file.OpenReadStream();
            using var img = await SixLabors.ImageSharp.Image.LoadAsync(stream);
            img.Mutate(x => x.AutoOrient());

            int w = img.Width, h = img.Height;
            int maxSide = Math.Max(w, h);
            if (maxSide > 1600)
            {
                double scale = 1600.0 / maxSide;
                img.Mutate(x => x.Resize((int)Math.Round(w * scale), (int)Math.Round(h * scale)));
            }

            await using var fs = new FileStream(savePath, FileMode.Create);
            await img.SaveAsJpegAsync(fs, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 85 });
        }
        else
        {
            await using var fs = new FileStream(savePath, FileMode.Create);
            await file.CopyToAsync(fs);
        }
    }

    [HttpGet, AllowAnonymous]
    [ResponseCache(Duration = 86400)]
    public IActionResult GetPolicyImage(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName.Contains("..") || fileName.Contains('/') || fileName.Contains('\\'))
            return NotFound();
        return ServeOptimizedImage(Path.Combine(PolicyFolder, fileName), fileName, 1600, 82);
    }

    // ── Ảnh câu hỏi / đáp án Survey (HR 23/12/2026) ─────────────────────────
    // Thư mục: appsettings Survey:ImageFolder (mặc định \\192.168.1.5\vserp_picture\SURVEY\IMG). Trình duyệt đã
    // thu nhỏ ~1280px trước khi gửi; ở đây vẫn giới hạn 1600px cho ảnh gửi thẳng. Tên file = guid → API chỉ nhận
    // đúng dạng này (SurveyAdminService.SafeImage). Chỉ lưu vào câu hỏi khi survey DRAFT/SCHEDULED (luật của API).
    private static readonly string[] SurveyImageExts = { ".jpg", ".jpeg", ".png", ".webp" };
    private string SurveyImageFolder() =>
        HttpContext.RequestServices.GetService<IConfiguration>()?["Survey:ImageFolder"] is { Length: > 0 } f ? f : ShareRoot + @"\SURVEY\IMG";

    [HttpPost]
    [Authorize(Roles = "Admin,HR,CSR")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UploadSurveyImage(IFormFile? file)
    {
        if (file == null || file.Length == 0)
            return Json(new { success = false, message = "Chưa chọn ảnh!" });
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!SurveyImageExts.Contains(ext))
            return Json(new { success = false, message = "Chỉ nhận ảnh JPG, PNG, WebP!" });
        if (file.Length > ImageMaxBytes)
            return Json(new { success = false, message = "Ảnh không được vượt quá 10 MB!" });

        var folder   = SurveyImageFolder();
        var fileName = Guid.NewGuid().ToString("N") + (ext == ".jpeg" ? ".jpg" : ext);
        try
        {
            using (new NetworkShareHelper(ShareRoot, ShareCred))
            {
                Directory.CreateDirectory(folder);
                await ResizeAndSaveImageAsync(file, ext, Path.Combine(folder, fileName));
            }
            return Json(new { success = true, fileName });
        }
        catch (Exception ex)
        {
            return Json(new { success = false, message = $"Lỗi lưu ảnh: {ex.Message}" });
        }
    }

    // Ai đăng nhập cũng xem được (công nhân làm survey); file không đổi nội dung (tên guid) → cache lâu
    [HttpGet]
    [ResponseCache(Duration = 604800, Location = ResponseCacheLocation.Client)]
    public IActionResult GetSurveyImage(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || !SurveyImageExts.Contains(Path.GetExtension(fileName).ToLowerInvariant()))
            return NotFound();
        return ServeOptimizedImage(Path.Combine(SurveyImageFolder(), fileName), fileName, 1600, 82);
    }

    // ── Ảnh Bulletin (cover + ảnh trong nội dung TipTap) ────────────────────
    [HttpPost]
    [Authorize(Roles = "Admin,HR,CSR,Lean")]
    [IgnoreAntiforgeryToken]
    [DisableRequestSizeLimit]
    public async Task<IActionResult> UploadBulletinImage(IFormFile? file)
    {
        if (file == null || file.Length == 0)
            return Json(new { success = false, message = "Chưa chọn file!" });

        var ext = Path.GetExtension(file.FileName).ToLower();
        if (!ImageExts.Contains(ext))
            return Json(new { success = false, message = "Chỉ chấp nhận JPG, PNG, WebP, GIF!" });

        if (file.Length > ImageMaxBytes)
            return Json(new { success = false, message = "File không được vượt quá 10 MB!" });

        var fileName = Guid.NewGuid().ToString("N") + ext;
        var savePath = Path.Combine(BulletinFolder, fileName);

        try
        {
            using (new NetworkShareHelper(ShareRoot, ShareCred))
            {
                Directory.CreateDirectory(BulletinFolder);
                await ResizeAndSaveImageAsync(file, ext, savePath);
            }
            return Json(new { success = true, url = Url.Action("GetBulletinImage", "Image", new { fileName }) });
        }
        catch (Exception ex)
        {
            return Json(new { success = false, message = $"Lỗi lưu file: {ex.Message}" });
        }
    }

    [HttpGet, AllowAnonymous]
    [ResponseCache(Duration = 86400)]
    public IActionResult GetBulletinImage(string fileName, bool download = false)
    {
        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName.Contains("..") || fileName.Contains('/') || fileName.Contains('\\'))
            return NotFound();
        // 28/12/2026: xem = bản thu nhỏ ≤ 1600px (PNG chụp màn hình lưu nguyên vài MB; 207k lượt = 240GB); tải về = file gốc
        return download
            ? ServeNetworkImage(Path.Combine(BulletinFolder, fileName), fileName, download)
            : ServeOptimizedImage(Path.Combine(BulletinFolder, fileName), fileName, 1600, 82);
    }

    // ── Ảnh chèn trong nội dung Câu trả lời mẫu (CannedReplies) — lưu chung thư mục
    // BULLETIN\IMG, khỏi tạo thêm thư mục riêng vì số lượng ảnh không nhiều. Đọc lại vẫn dùng
    // GetBulletinImage (AllowAnonymous) ở trên, chỉ khác quyền upload cho đúng 3 role đang dùng
    // trang CannedReplies (Admin/HR/CSR — rộng hơn UploadBulletinImage chỉ Admin/HR).
    [HttpPost]
    [Authorize(Roles = "Admin,HR,CSR")]
    [IgnoreAntiforgeryToken]
    [DisableRequestSizeLimit]
    public async Task<IActionResult> UploadCannedReplyImage(IFormFile? file)
    {
        if (file == null || file.Length == 0)
            return Json(new { success = false, message = "Chưa chọn file!" });

        var ext = Path.GetExtension(file.FileName).ToLower();
        if (!ImageExts.Contains(ext))
            return Json(new { success = false, message = "Chỉ chấp nhận JPG, PNG, WebP, GIF!" });

        if (file.Length > ImageMaxBytes)
            return Json(new { success = false, message = "File không được vượt quá 10 MB!" });

        var fileName = Guid.NewGuid().ToString("N") + ext;
        var savePath = Path.Combine(BulletinFolder, fileName);

        try
        {
            using (new NetworkShareHelper(ShareRoot, ShareCred))
            {
                Directory.CreateDirectory(BulletinFolder);
                await ResizeAndSaveImageAsync(file, ext, savePath);
            }
            return Json(new { success = true, url = Url.Action("GetBulletinImage", "Image", new { fileName }) });
        }
        catch (Exception ex)
        {
            return Json(new { success = false, message = $"Lỗi lưu file: {ex.Message}" });
        }
    }

    // ── Home banner ─────────────────────────────────────────────────────────
    // Stream ảnh/video banner từ \\192.168.1.5\vserp_picture\MY_SAMHO_HOME\
    [HttpGet, AllowAnonymous]
    [ResponseCache(Duration = 300)] // 5 phút — banner đổi thường xuyên hơn bulletin
    public IActionResult GetHomeBanner(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName.Contains("..") || fileName.Contains('/') || fileName.Contains('\\'))
            return NotFound();

        var ext = Path.GetExtension(fileName).ToLower();
        if (ext == ".mp4" || ext == ".webm")
            return ServeNetworkVideo(Path.Combine(HomeBannerFolder, fileName), fileName);
        return ServeOptimizedImage(Path.Combine(HomeBannerFolder, fileName), fileName, 1600, 82);   // 28/12: Trang chủ ai cũng mở
    }

    // 28/12/2026: trình duyệt tải video theo từng đoạn (Range) — trước đây MỖI đoạn đọc lại CẢ file từ ổ mạng.
    // Giữ cả file trong RAM (trượt 30 phút, tối đa 6 giờ); video banner upload luôn đặt tên mới nên không lo bản cũ.
    private sealed record CachedVideo(byte[] Bytes, DateTimeOffset LastModified, string ETag);
    private IActionResult ServeNetworkVideo(string filePath, string fileName)
    {
        if (!IsPlainFileName(fileName)) return NotFound();
        var mime = Path.GetExtension(fileName).ToLower() switch
        {
            ".webm" => "video/webm",
            _       => "video/mp4"
        };
        string key = "optvid:" + filePath.ToLowerInvariant();
        if (!ImgCache.TryGetValue(key, out CachedVideo? v) || v == null)
        {
            try
            {
                byte[] bytes; DateTime mtime;
                using (new NetworkShareHelper(ShareRoot, ShareCred))
                {
                    if (!System.IO.File.Exists(filePath)) return NotFound();
                    bytes = System.IO.File.ReadAllBytes(filePath);
                    mtime = System.IO.File.GetLastWriteTimeUtc(filePath);
                }
                v = new CachedVideo(bytes, new DateTimeOffset(DateTime.SpecifyKind(mtime, DateTimeKind.Utc)), $"\"{mtime.Ticks:x}-{bytes.Length:x}\"");
            }
            catch { return NotFound(); }
            // video lớn hơn 100MB thì không giữ RAM (vẫn phục vụ được, chỉ là mỗi lượt đọc lại ổ mạng như trước)
            if (v.Bytes.Length <= 100L * 1024 * 1024)
                ImgCache.Set(key, v, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(6), SlidingExpiration = TimeSpan.FromMinutes(30), Size = v.Bytes.Length });
        }
        return File(v.Bytes, mime, v.LastModified, new Microsoft.Net.Http.Headers.EntityTagHeaderValue(v.ETag), enableRangeProcessing: true);
    }

    // ── Upload Home banner (chỉ HR/Admin) ──────────────────────────────────
    // Banner popup chủ yếu xem trên mobile → slot hiển thị 4:5 (1080×1350).
    // Validate: ≤5MB, JPG/PNG/WebP. KHÔNG check tỉ lệ / kích thước — nhận mọi ảnh.
    // Auto-resize về 1080×1350 q=85 JPEG
    [HttpPost]
    [ValidateAntiForgeryToken]
    [DisableRequestSizeLimit]
    public async Task<IActionResult> UploadHomeBanner(IFormFile? file)
    {
        // Role gate (role chính hoặc role dept)
        if (!CurrentUser.HasAnyRole("HR", "Admin"))
            return Json(new { success = false, message = "Bạn không có quyền upload banner" });

        if (file == null || file.Length == 0)
            return Json(new { success = false, message = "Chưa chọn file!" });

        // 1. MIME
        var allowedMime = new[] { "image/jpeg", "image/png", "image/webp" };
        if (!allowedMime.Contains(file.ContentType))
            return Json(new { success = false, message = "Chỉ chấp nhận JPG/PNG/WebP" });

        // 2. Size
        if (file.Length > 5L * 1024 * 1024)
            return Json(new { success = false, message = $"Ảnh {(file.Length / 1024 / 1024)}MB quá lớn, tối đa 5MB" });

        try
        {
            using var stream = file.OpenReadStream();
            using var image  = await SixLabors.ImageSharp.Image.LoadAsync(stream);

            int w = image.Width, h = image.Height;

            // 3. Resize về 1080×1350 nếu khác (nhận mọi tỉ lệ / kích thước)
            if (w != 1080 || h != 1350)
            {
                image.Mutate(x => x.Resize(new ResizeOptions
                {
                    Size = new SixLabors.ImageSharp.Size(1080, 1350),
                    Mode = ResizeMode.Crop   // fill slot 4:5, crop phần thừa thay vì bóp méo
                }));
            }

            // 4. Save JPEG q=85 vào share folder
            var fileName = "banner_" + Guid.NewGuid().ToString("N") + ".jpg";
            var savePath = Path.Combine(HomeBannerFolder, fileName);

            using (new NetworkShareHelper(ShareRoot, ShareCred))
            {
                Directory.CreateDirectory(HomeBannerFolder);
                await using var fs = new FileStream(savePath, FileMode.Create);
                await image.SaveAsJpegAsync(fs, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 85 });
            }

            return Json(new { success = true, fileName, url = Url.Action("GetHomeBanner", "Image", new { fileName }) });
        }
        catch (SixLabors.ImageSharp.UnknownImageFormatException)
        {
            return Json(new { success = false, message = "Không đọc được file — có phải ảnh hợp lệ không?" });
        }
        catch (Exception ex)
        {
            return Json(new { success = false, message = $"Lỗi upload: {ex.Message}" });
        }
    }

    // ── Upload Home banner VIDEO (chỉ HR/Admin) ────────────────────────────
    // Validate: MP4/WebM, ≤ 50MB, magic byte đúng định dạng, MP4 duration ≤ 30s (best-effort server-side).
    [HttpPost]
    [ValidateAntiForgeryToken]
    [DisableRequestSizeLimit]
    public async Task<IActionResult> UploadHomeBannerVideo(IFormFile? file)
    {
        if (!CurrentUser.HasAnyRole("HR", "Admin"))
            return Json(new { success = false, message = "Bạn không có quyền upload banner" });

        if (file == null || file.Length == 0)
            return Json(new { success = false, message = "Chưa chọn file!" });

        var allowedMime = new[] { "video/mp4", "video/webm" };
        var allowedExt  = new[] { ".mp4", ".webm" };
        var uploadExt   = Path.GetExtension(file.FileName).ToLower();
        if (!allowedMime.Contains(file.ContentType) || !allowedExt.Contains(uploadExt))
            return Json(new { success = false, message = "Chỉ chấp nhận file MP4 hoặc WebM" });

        if (file.Length > 50L * 1024 * 1024)
            return Json(new { success = false, message = $"Video {(file.Length / 1024 / 1024)}MB quá lớn, tối đa 50MB" });

        try
        {
            await using var upStream = file.OpenReadStream();

            // 1. Magic byte — ContentType do client khai, không tin được
            var magic = new byte[12];
            int mn = await ReadAtLeastAsync(upStream, magic, 12);
            bool looksMp4  = mn >= 12 && magic[4] == (byte)'f' && magic[5] == (byte)'t'
                                      && magic[6] == (byte)'y' && magic[7] == (byte)'p';
            bool looksWebm = mn >= 4  && magic[0] == 0x1A && magic[1] == 0x45
                                      && magic[2] == 0xDF && magic[3] == 0xA3;
            if (uploadExt == ".mp4"  && !looksMp4)
                return Json(new { success = false, message = "File không phải video MP4 hợp lệ" });
            if (uploadExt == ".webm" && !looksWebm)
                return Json(new { success = false, message = "File không phải video WebM hợp lệ" });

            // 2. Duration (MP4): parse moov/mvhd. Không đọc được → bỏ qua (client đã check).
            if (uploadExt == ".mp4" && upStream.CanSeek)
            {
                var dur = TryGetMp4DurationSeconds(upStream);
                if (dur is > 31)
                    return Json(new { success = false, message = $"Video {dur.Value:F1}s quá dài, tối đa 30 giây" });
            }

            var fileName = "banner_" + Guid.NewGuid().ToString("N") + uploadExt;
            var savePath = Path.Combine(HomeBannerFolder, fileName);

            if (upStream.CanSeek) upStream.Position = 0;
            using (new NetworkShareHelper(ShareRoot, ShareCred))
            {
                Directory.CreateDirectory(HomeBannerFolder);
                await using var fs = new FileStream(savePath, FileMode.Create);
                if (upStream.CanSeek) await upStream.CopyToAsync(fs);
                else                  await file.CopyToAsync(fs);
            }

            return Json(new { success = true, fileName, url = Url.Action("GetHomeBanner", "Image", new { fileName }) });
        }
        catch (Exception ex)
        {
            return Json(new { success = false, message = $"Lỗi upload: {ex.Message}" });
        }
    }

    // Xoá 1 file banner khỏi network share (best-effort). Dùng khi thay ảnh banner để không tồn rác.
    internal static void TryDeleteHomeBannerFile(string? fileName)
    {
        if (!IsPlainFileName(fileName))
            return;
        try
        {
            using (new NetworkShareHelper(ShareRoot, ShareCred))
            {
                var p = Path.Combine(HomeBannerFolder, fileName);
                if (System.IO.File.Exists(p)) System.IO.File.Delete(p);
            }
        }
        catch { /* best-effort, không chặn flow chính */ }
    }

    // ── Ảnh quà (Gift catalog) ───────────────────────────────────────────────
    // Tên file cố định {ID}.jpg (convert JPEG khi lưu, giống WorkCdImage) — khỏi cần lưu
    // filename riêng trong DB, upload mới tự động ghi đè ảnh cũ.
    // Route "image" đã whitelist trong GiftGateFilter -> NV đang bị gate vẫn xem được ảnh ở MyGifts.
    [HttpPost]
    [Authorize(Roles = "Admin,HR")]
    [IgnoreAntiforgeryToken]
    [DisableRequestSizeLimit]
    public async Task<IActionResult> UploadGiftImage(int itemId, IFormFile? file)
    {
        if (itemId <= 0) return Json(new { success = false, message = "Thiếu mã quà" });
        if (file == null || file.Length == 0) return Json(new { success = false, message = "Chưa chọn file!" });

        var ext = Path.GetExtension(file.FileName).ToLower();
        if (!ImageExts.Contains(ext))
            return Json(new { success = false, message = "Chỉ chấp nhận JPG, PNG, WebP, GIF!" });
        if (file.Length > ImageMaxBytes)
            return Json(new { success = false, message = "File không được vượt quá 10 MB!" });

        try
        {
            using var stream = file.OpenReadStream();
            using var image  = await SixLabors.ImageSharp.Image.LoadAsync(stream);
            var savePath = Path.Combine(GiftFolder, itemId + ".jpg");

            // Ảnh catalog quà — đã convert JPEG sẵn nhưng chưa từng cap kích thước, ảnh chụp camera
            // thật (nhiều MB) vẫn bị phục vụ nguyên khổ cho mọi NV xem (tối ưu hiệu suất mobile
            // 2026-10-26, cùng pattern UploadSignature/ResizeAndSaveImageAsync).
            image.Mutate(x => x.AutoOrient());
            int w = image.Width, h = image.Height;
            int maxSide = Math.Max(w, h);
            if (maxSide > 1000)
            {
                double scale = 1000.0 / maxSide;
                image.Mutate(x => x.Resize((int)Math.Round(w * scale), (int)Math.Round(h * scale)));
            }

            using (new NetworkShareHelper(ShareRoot, ShareCred))
            {
                Directory.CreateDirectory(GiftFolder);
                await using var fs = new FileStream(savePath, FileMode.Create);
                await image.SaveAsJpegAsync(fs, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 90 });
            }
            ForgetOptimized(savePath);   // ghi đè {mã quà}.jpg -> bỏ bản cũ trong RAM
            return Json(new { success = true, url = Url.Action("GetGiftImage", "Image", new { itemId }) });
        }
        catch (SixLabors.ImageSharp.UnknownImageFormatException)
        {
            return Json(new { success = false, message = "Không đọc được file — có phải ảnh hợp lệ không?" });
        }
        catch (Exception ex)
        {
            return Json(new { success = false, message = $"Lỗi lưu file: {ex.Message}" });
        }
    }

    // Nhân bản quà (Catalog, 26/12/2026): chép ảnh quà gốc sang quà mới. Không có ảnh gốc thì thôi.
    [HttpPost]
    [Authorize(Roles = "Admin,HR")]
    [ValidateAntiForgeryToken]
    public IActionResult CopyGiftImage(int fromId, int toId)
    {
        if (fromId <= 0 || toId <= 0 || fromId == toId) return Json(new { success = false });
        try
        {
            using (new NetworkShareHelper(ShareRoot, ShareCred))
            {
                var src = Path.Combine(GiftFolder, fromId + ".jpg");
                if (!System.IO.File.Exists(src)) return Json(new { success = true, copied = false });
                System.IO.File.Copy(src, Path.Combine(GiftFolder, toId + ".jpg"), true);
            }
            ForgetOptimized(Path.Combine(GiftFolder, toId + ".jpg"));
            return Json(new { success = true, copied = true });
        }
        catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
    }

    [HttpGet, AllowAnonymous]
    [ResponseCache(Duration = 3600)]
    public IActionResult GetGiftImage(int itemId)
    {
        if (itemId <= 0) return NotFound();
        var fileName = itemId + ".jpg";
        return ServeOptimizedImage(Path.Combine(GiftFolder, fileName), fileName, 1000, 85);
    }

    // Đọc tối thiểu `count` byte (hoặc tới EOF) — stream có thể trả từng phần.
    private static async Task<int> ReadAtLeastAsync(Stream s, byte[] buf, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = await s.ReadAsync(buf.AsMemory(total, count - total));
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    private static int ReadExact(Stream s, byte[] buf, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = s.Read(buf, total, count - total);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    // Best-effort MP4 duration: đi qua các box top-level tìm 'moov' → 'mvhd'.
    // Trả null nếu không parse được (file lạ, moov thiếu, box 64-bit bất thường…).
    private static double? TryGetMp4DurationSeconds(Stream s)
    {
        try
        {
            long len = s.Length;
            long pos = 0;
            var hdr = new byte[16];
            while (pos + 8 <= len)
            {
                s.Position = pos;
                if (ReadExact(s, hdr, 8) < 8) break;
                long size = ((long)hdr[0] << 24) | ((long)hdr[1] << 16) | ((long)hdr[2] << 8) | hdr[3];
                string type = System.Text.Encoding.ASCII.GetString(hdr, 4, 4);
                int headerLen = 8;
                if (size == 1) // 64-bit largesize
                {
                    if (ReadExact(s, hdr, 8) < 8) break;
                    size = 0;
                    for (int i = 0; i < 8; i++) size = (size << 8) | hdr[i];
                    headerLen = 16;
                }
                if (size < headerLen) break;

                if (type == "moov")
                {
                    long moovEnd = pos + size;
                    long p = pos + headerLen;
                    var b = new byte[8];
                    while (p + 8 <= moovEnd && p + 8 <= len)
                    {
                        s.Position = p;
                        if (ReadExact(s, b, 8) < 8) break;
                        long bsize = ((long)b[0] << 24) | ((long)b[1] << 16) | ((long)b[2] << 8) | b[3];
                        string btype = System.Text.Encoding.ASCII.GetString(b, 4, 4);
                        if (bsize < 8) break;
                        if (btype == "mvhd")
                        {
                            int take = (int)Math.Min(bsize, 120);
                            var mv = new byte[take];
                            s.Position = p;
                            if (ReadExact(s, mv, take) < 32) return null;
                            byte version = mv[8];
                            if (version == 1)
                            {
                                if (take < 40) return null;
                                uint ts = (uint)((mv[28] << 24) | (mv[29] << 16) | (mv[30] << 8) | mv[31]);
                                ulong dur = 0;
                                for (int i = 32; i < 40; i++) dur = (dur << 8) | mv[i];
                                return ts == 0 ? (double?)null : (double)dur / ts;
                            }
                            else
                            {
                                if (take < 28) return null;
                                uint ts  = (uint)((mv[20] << 24) | (mv[21] << 16) | (mv[22] << 8) | mv[23]);
                                uint dur = (uint)((mv[24] << 24) | (mv[25] << 16) | (mv[26] << 8) | mv[27]);
                                return ts == 0 ? (double?)null : (double)dur / ts;
                            }
                        }
                        p += bsize;
                    }
                    return null;
                }
                pos += size;
            }
        }
        catch { /* parse lỗi → coi như không xác định */ }
        return null;
    }

    // ── Hình minh hoạ theo mã công việc (ECM100.INTEREST, VD Y80) ───────────
    // Tên file chuẩn: {INTEREST_CD}.jpg — xem GetWorkCdKey().
    private static readonly System.Text.RegularExpressions.Regex InterestCdPattern =
        new(@"^[A-Za-z0-9]{1,10}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    internal static string GetWorkCdKey(string interestCd) => $"{interestCd}.jpg";

    // Check hàng loạt xem file đã tồn tại chưa - mở 1 phiên network share dùng chung cho cả danh sách.
    internal static HashSet<string> CheckWorkCdImagesExist(IEnumerable<string> fileNames)
    {
        var found = new HashSet<string>();
        try
        {
            using (new NetworkShareHelper(ShareRoot, ShareCred))
            {
                foreach (var fileName in fileNames)
                {
                    if (System.IO.File.Exists(Path.Combine(WorkCdFolder, fileName)))
                        found.Add(fileName);
                }
            }
        }
        catch { /* network share tạm thời không truy cập được -> coi như chưa có ảnh */ }
        return found;
    }

    // HR cập nhật ảnh minh hoạ WorkCd không thường xuyên — cache 1 ngày như GetSignature.
    [HttpGet, AllowAnonymous]
    [ResponseCache(Duration = 86400)]
    public async Task<IActionResult> GetWorkCdImage(string interestCd)
    {
        if (string.IsNullOrWhiteSpace(interestCd) || !InterestCdPattern.IsMatch(interestCd))
            return BadRequest();
        var fileName = GetWorkCdKey(interestCd);
        var res = ServeOptimizedImage(Path.Combine(WorkCdFolder, fileName), fileName, 1200, 85);
        // Máy dev không vào được ổ mạng: EmpPhoto:WorkCdFallbackUrl (chỉ appsettings.Development.json) lấy ảnh
        // từ server thật (action này AllowAnonymous nên gọi thẳng được). Production để trống -> giữ 404 như cũ.
        if (res is NotFoundResult)
        {
            var baseUrl = HttpContext.RequestServices.GetService<IConfiguration>()?["EmpPhoto:WorkCdFallbackUrl"];
            if (!string.IsNullOrWhiteSpace(baseUrl))
            {
                try
                {
                    using var r = await _photoHttp.GetAsync(baseUrl + (baseUrl.Contains('?') ? "&" : "?") + "interestCd=" + Uri.EscapeDataString(interestCd));
                    if (r.IsSuccessStatusCode && r.Content.Headers.ContentType?.MediaType?.StartsWith("image/") == true)
                        return File(await r.Content.ReadAsByteArrayAsync(), r.Content.Headers.ContentType.MediaType);
                }
                catch { }
            }
        }
        return res;
    }

    // Lưu nhiều ảnh cùng lúc. Mỗi file phải đặt tên đúng {INTEREST_CD}.<ext>
    // (phần mở rộng không quan trọng, sẽ được convert về JPEG khi lưu).
    // Helper thuần (không phải action) - dùng chung cho WorkCdImageController.
    internal static async Task<(int savedCount, List<string> matched, List<object> skipped)> SaveWorkCdImagesAsync(List<IFormFile> files, IMemoryCache? cache = null)
    {
        var matched = new List<string>();
        var skipped = new List<object>();

        if (files == null || files.Count == 0)
            return (0, matched, skipped);

        using (new NetworkShareHelper(ShareRoot, ShareCred))
        {
            Directory.CreateDirectory(WorkCdFolder);

            foreach (var file in files)
            {
                var baseName = Path.GetFileNameWithoutExtension(file.FileName);
                var ext = Path.GetExtension(file.FileName).ToLower();

                if (!ImageExts.Contains(ext))
                {
                    skipped.Add(new { file = file.FileName, reason = "Định dạng không hỗ trợ" });
                    continue;
                }
                if (file.Length > ImageMaxBytes)
                {
                    skipped.Add(new { file = file.FileName, reason = "File vượt quá 10 MB" });
                    continue;
                }

                if (!InterestCdPattern.IsMatch(baseName))
                {
                    skipped.Add(new { file = file.FileName, reason = "Tên file không đúng mẫu {mã công việc}.jpg, VD: Y80.jpg" });
                    continue;
                }

                try
                {
                    var savePath = Path.Combine(WorkCdFolder, GetWorkCdKey(baseName));
                    using var stream = file.OpenReadStream();
                    using var image = await SixLabors.ImageSharp.Image.LoadAsync(stream);
                    await using var fs = new FileStream(savePath, FileMode.Create);
                    await image.SaveAsJpegAsync(fs, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 90 });
                    if (cache != null) ForgetOptimized(cache, savePath);   // ghi đè {mã công việc}.jpg -> bỏ bản cũ trong RAM
                    matched.Add(file.FileName);
                }
                catch (Exception ex)
                {
                    skipped.Add(new { file = file.FileName, reason = $"Lỗi lưu: {ex.Message}" });
                }
            }
        }

        return (matched.Count, matched, skipped);
    }

    // Ảnh chụp bằng camera (hay gặp ở Samsung) có thể là HEIC dù đuôi file .jpg — do máy bật sẵn
    // "Ảnh hiệu suất cao (HEIF)" trong Cài đặt Camera, NV không biết để tự tắt. ImageSharp không
    // decode được HEIC nên fallback qua Magick.NET (có libheif built-in) convert sang JPEG trước,
    // rồi load lại bằng ImageSharp để các bước sau (AutoOrient/Resize/SaveAsJpeg) dùng chung 1 API.
    private static async Task<SixLabors.ImageSharp.Image> LoadImageWithHeicFallbackAsync(Stream stream)
    {
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms);
        ms.Position = 0;

        try
        {
            return await SixLabors.ImageSharp.Image.LoadAsync(ms);
        }
        catch (SixLabors.ImageSharp.UnknownImageFormatException unknownFormatEx)
        {
            try
            {
                ms.Position = 0;
                using var magickImage = new MagickImage(ms);
                magickImage.Format = MagickFormat.Jpeg;
                using var jpegStream = new MemoryStream();
                await magickImage.WriteAsync(jpegStream);
                jpegStream.Position = 0;
                return await SixLabors.ImageSharp.Image.LoadAsync(jpegStream);
            }
            catch
            {
                // Magick.NET cũng bó tay (file hỏng thật/định dạng lạ khác) — ném lại lỗi gốc để NV
                // vẫn thấy đúng thông báo hướng dẫn tắt HEIF (nguyên nhân khả dĩ nhất trong thực tế).
                throw unknownFormatEx;
            }
        }
    }

    // ── Chữ ký ──────────────────────────────────────────────────────────────
    // BẢO MẬT (2026-11-21): CHỈ được đổi chữ ký của CHÍNH MÌNH. Trước đây lấy empCd từ ô ẩn trong form → sửa
    // ô đó là ghi đè chữ ký của người khác (chữ ký in trên đơn duyệt), còn gõ "..\" thì ghi file ra ngoài thư
    // mục chữ ký. Giờ bỏ qua empCd gửi lên, luôn dùng mã của người đang đăng nhập (+ chỉ chữ/số).
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UploadSignature(string? empCd, IFormFile? file)
    {
        bool isExpat = CurrentUser?.RoleName == "Expat";

        empCd = CurrentUser?.EmpCd;
        if (string.IsNullOrWhiteSpace(empCd) || !empCd.All(char.IsLetterOrDigit))
        {
            TempData["ErrorMessage"] = isExpat ? "Your session has expired. Please sign in again." : "Phiên đăng nhập không hợp lệ, vui lòng đăng nhập lại.";
            return RedirectToAction("ProfileUser", "Profile");
        }

        if (file == null || file.Length == 0)
        {
            TempData["ErrorMessage"] = isExpat ? "Please select a file!" : "Chưa chọn file hoặc mã nhân viên trống!";
            return RedirectToAction("ProfileUser", "Profile");
        }

        // Cho chọn ảnh từ thư viện (user 22/12/2026): nhận JPG/PNG/HEIC — luôn lưu lại thành JPG
        string ext = Path.GetExtension(file.FileName).ToLower();
        if (ext is not (".jpg" or ".jpeg" or ".png" or ".heic" or ".heif"))
        {
            TempData["ErrorMessage"] = isExpat ? ExpatText.T(CurrentUser?.UiLang, "Only photos (JPG, PNG, HEIC) are accepted.") : "Chỉ nhận ảnh (JPG, PNG, HEIC).";
            return RedirectToAction("ProfileUser", "Profile");
        }

        try
        {
            string savePath = Path.Combine(SignatureFolder, empCd + ".jpg");

            // Chụp bằng camera điện thoại (input capture="camera") lưu nguyên file thô — ảnh thường bị
            // NGHIÊNG/NGƯỢC vì EXIF Orientation chỉ là metadata, pixel không tự xoay (ImageSharp không
            // tự AutoOrient() khi Load — khác <img> trên trình duyệt vốn tự đọc EXIF để hiển thị đúng
            // chiều, nên bug chỉ lộ ra khi xem ảnh ở nơi không đọc EXIF, vd in trực tiếp). Đồng thời
            // ảnh chụp camera thật có thể vài MB, không cần giữ nguyên cho 1 tấm chữ ký — resize còn
            // tối đa 1200px cạnh dài + nén JPEG q=85, theo đúng pattern UploadHomeBanner đã dùng.
            using (var stream = file.OpenReadStream())
            using (var loaded = await LoadImageWithHeicFallbackAsync(stream))
            using (var image = loaded.CloneAs<SixLabors.ImageSharp.PixelFormats.Rgba32>())
            {
                image.Mutate(x => x.AutoOrient());
                if (Math.Max(image.Width, image.Height) > 1600)
                    image.Mutate(x => x.Resize(new ResizeOptions { Size = new SixLabors.ImageSharp.Size(1600, 1600), Mode = ResizeMode.Max }));

                // Kiểm ảnh có giống chữ ký không (Helpers/SignatureCheck) — không đạt thì CHẶN, báo lý do + cách chụp lại
                SignatureCheck.FlattenOnWhite(image);
                var check = SignatureCheck.Analyze(image);
                if (!check.Ok)
                {
                    var sigMsg = SignatureCheck.Message(check.Reason, isExpat);
                    TempData["ErrorMessage"] = isExpat ? ExpatText.T(CurrentUser?.UiLang, sigMsg) : sigMsg;   // Expat Hàn: câu Hàn ở ExpatText.Ko
                    TempData["SigRejected"] = TempData["ErrorMessage"];   // trang Hồ sơ hiện khung lỗi + ảnh mẫu chụp đúng
                    return RedirectToAction("ProfileUser", "Profile");
                }
                // Cắt sát chữ ký (bỏ mặt bàn quanh mẩu giấy) + nền trắng — chữ ký in trên phiếu gọn, rõ
                SignatureCheck.Clean(image, check);
                if (Math.Max(image.Width, image.Height) > 1200)
                    image.Mutate(x => x.Resize(new ResizeOptions { Size = new SixLabors.ImageSharp.Size(1200, 1200), Mode = ResizeMode.Max }));

                using (new NetworkShareHelper(ShareRoot, ShareCred))
                {
                    await using var fs = new FileStream(savePath, FileMode.Create);
                    await image.SaveAsJpegAsync(fs, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 90 });
                }
            }
            ForgetOptimized(savePath);   // bỏ bản chữ ký cũ đang giữ trong RAM (GetSignature) — ảnh mới hiện ngay

            if (CurrentUser != null)
            {
                var updatedUser = CurrentUser;
                updatedUser.SIGNATUREBLOB = "Y";

                await AuthHelper.UpdateUserSessionAsync(HttpContext, updatedUser);

                await _accountService.UpdateSignatureFlagAsync(empCd, true, CurrentUser.EmpCd);
            }

            TempData["SuccessMessage"] = isExpat ? "Signature updated successfully!" : "Cập nhật chữ ký thành công!";
        }
        catch (SixLabors.ImageSharp.UnknownImageFormatException)
        {
            // Thường gặp khi máy (hay gặp ở Samsung) đang bật "Ảnh hiệu suất cao/HEIF" trong Cài đặt
            // Camera — file vẫn được đặt tên .jpg nhưng nội dung thật là HEIC, ImageSharp không đọc
            // được. Thông báo rõ nguyên nhân thay vì ném thẳng message kỹ thuật tiếng Anh ra cho NV.
            TempData["ErrorMessage"] = isExpat
                ? "Cannot read this photo. On Samsung phones, turn off \"High efficiency pictures (HEIF)\" in Camera settings, then try taking the photo again."
                : "Không đọc được ảnh vừa chụp. Nếu máy Samsung, vào Cài đặt Camera tắt \"Ảnh hiệu suất cao (HEIF)\" rồi chụp lại.";
        }
        catch (Exception ex)
        {
            TempData["ErrorMessage"] = isExpat ? $"File save error: {ex.Message}" : $"Lỗi lưu file: {ex.Message}";
        }

        return RedirectToAction("ProfileUser", "Profile");
    }
}
