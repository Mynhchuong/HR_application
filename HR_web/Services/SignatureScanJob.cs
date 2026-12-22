using HR_web.Controllers;
using HR_web.Helpers;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace HR_web.Services;

// Quét toàn bộ ảnh chữ ký trong ổ mạng (WRK_SIGN), lọc ảnh "không giống chữ ký" theo SignatureCheck — HR bấm ở trang
// Quản lý chữ ký (22/12/2026). Chạy nền 1 lượt tại 1 thời điểm (vài nghìn file đọc qua ổ mạng mất 1–3 phút), trang hỏi
// tiến độ mỗi 2 giây. Kết quả giữ trong bộ nhớ tới lượt quét sau (app khởi động lại thì mất — quét lại là có).
public static class SignatureScanJob
{
    public sealed record Item(string EmpCd, string Reason, double InkRatio, double BgMean, double BgStd, double Contrast,
                              double ColorRatio, double Thickness, DateTime Updated);

    private static readonly object Gate = new();
    private static bool _running;
    private static int _total, _done, _errors;
    private static DateTime? _startedAt, _finishedAt;
    private static string? _error;
    private static List<Item> _items = new();

    public static bool TryStart(ILogger logger)
    {
        lock (Gate)
        {
            if (_running) return false;
            _running = true; _total = _done = _errors = 0; _error = null;
            _items = new List<Item>(); _startedAt = DateTime.Now; _finishedAt = null;
        }
        _ = Task.Run(() => Run(logger));
        return true;
    }

    public static object Snapshot()
    {
        lock (Gate)
            return new
            {
                running = _running, total = _total, done = _done, errors = _errors, error = _error,
                startedAt = _startedAt, finishedAt = _finishedAt,
                // tên camel cho JS (app dùng DefaultContractResolver giữ nguyên hoa thường)
                items = _items.OrderBy(i => i.EmpCd).Select(i => new { empCd = i.EmpCd, reason = i.Reason, inkRatio = i.InkRatio, bgMean = i.BgMean, bgStd = i.BgStd,
                                                                    contrast = i.Contrast, colorRatio = i.ColorRatio, thickness = i.Thickness, updated = i.Updated }).ToList()
            };
    }

    // HR xoá chữ ký từ danh sách → bỏ dòng đó khỏi kết quả đang hiện
    public static void Remove(string empCd)
    {
        lock (Gate) _items.RemoveAll(i => i.EmpCd == empCd);
    }

    private static void Run(ILogger logger)
    {
        try
        {
            using (new NetworkShareHelper(ImageController.ShareRoot, ImageController.ShareCred))
            {
                var files = Directory.GetFiles(ImageController.SignatureFolder, "*.jpg");
                lock (Gate) _total = files.Length;
                foreach (var f in files)
                {
                    try
                    {
                        using var img = Image.Load<Rgba32>(f);
                        img.Mutate(x => x.AutoOrient());
                        SignatureCheck.FlattenOnWhite(img);
                        var r = SignatureCheck.Analyze(img);
                        if (!r.Ok)
                        {
                            var item = new Item(Path.GetFileNameWithoutExtension(f), r.Reason ?? "", r.InkRatio, r.BgMean, r.BgStd,
                                                r.Contrast, r.ColorRatio, r.Thickness, File.GetLastWriteTime(f));
                            lock (Gate) _items.Add(item);
                        }
                    }
                    catch (Exception ex)
                    {
                        lock (Gate) _errors++;
                        logger.LogWarning(ex, "[SignatureScan] Không đọc được {File}", f);
                    }
                    lock (Gate) _done++;
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[SignatureScan] Lỗi quét chữ ký");
            lock (Gate) _error = ex.Message;
        }
        finally
        {
            lock (Gate) { _running = false; _finishedAt = DateTime.Now; }
        }
    }
}
