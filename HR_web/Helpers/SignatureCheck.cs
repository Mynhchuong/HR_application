using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace HR_web.Helpers;

// Kiểm ảnh chữ ký (22/12/2026). Bản đầu đòi nền sạch → quét 9.342 chữ ký thật bắt nhầm ~53%; thử nhận selfie bằng màu da
// thì giấy kraft/gỗ bị nhầm. User chốt: BẮT BUỘC KÝ TRÊN GIẤY TRẮNG, còn lại dễ dãi ("giấy trắng thì oke"):
//   DARK    : ảnh tối đen
//   FACE    : ảnh có khuôn mặt người (26/12: selfie trước tường trắng lọt luật giấy trắng — Helpers/FaceDetect)
//   NOPAPER : không thấy giấy trắng (selfie, giấy nâu/màu, ký lên tay... → kèm ảnh mẫu cho NV chụp lại)
//   BLANK   : có giấy trắng nhưng không thấy nét chữ ký trên giấy
//   SMALL   : chữ ký quá nhỏ (< 200 px ở ảnh gốc — ảnh được cắt sát chữ ký nên chiếm ít khung hình vẫn được)
// Nét mực = điểm tối hẳn so với vùng xung quanh (chuẩn hoá theo nền cục bộ từng ô 20 px — sàn, bóng giấy, đường kẻ ô li
// nhạt không bị tính), gom vùng liền, bỏ chấm nhiễu + mảng tối lớn, và CHỈ tính nét nằm trên ô giấy trắng.
// Ngưỡng chỉnh bằng ~380 chữ ký thật lấy từ ổ mạng WRK_SIGN.
public static class SignatureCheck
{
    public const int InkLevel = 205;              // chuẩn hoá 0..255 (giấy = 255): <= 205 tức tối hơn nền xung quanh ~20% (ảnh mờ, bút nhạt vẫn bắt)
    public const double MinStrokeRatio = 0.0008;  // tổng diện tích nét tối thiểu
    public const double MinBoxPx = 200;           // đường chéo khung chữ ký tính theo pixel ẢNH GỐC (ảnh sẽ được cắt sát chữ ký)
    public const double MinRawBg = 50;            // độ sáng nền thô
    public const double MinPaperFrac = 0.10;      // diện tích giấy trắng tối thiểu (mẩu giấy nhỏ trên bàn vẫn đạt)
    public const int WhiteLum = 110;              // ô giấy trắng: sáng (phân vị 90%) >= 110 (giấy trắng chụp chỗ thiếu sáng ra xám)...
    public const double WhiteSat = 0.20;          // ...và gần như không màu (giấy nâu/xanh/hồng, da người bị loại)

    // Giữ tên trường cũ cho trang HR: InkRatio = tỉ lệ nét trên giấy, BgMean = nền thô, BgStd = khung chữ ký/ảnh (%),
    // Contrast = độ tối trung bình của nét so với nền, ColorRatio = tỉ lệ giấy trắng, Thickness = độ dày nét.
    public sealed record Result(bool Ok, string? Reason, double InkRatio, double BgMean, double BgStd, double Contrast, double ColorRatio,
                                Rectangle? InkBox, byte Threshold, Rectangle? PaperBox = null, double Thickness = 0);

    public static string Message(string? reason, bool en) => reason switch
    {
        "BLANK" => en ? "No signature found in the photo. Sign with a pen and take the photo again."
                      : "Không thấy chữ ký trong ảnh. Ký bằng bút rồi chụp lại.",
        "DARK"  => en ? "The photo is too dark. Take it in a brighter place."
                      : "Ảnh quá tối. Chụp ở chỗ sáng hơn.",
        "SMALL" => en ? "The signature is too small. Move the phone closer so the signature is bigger in the photo."
                      : "Chữ ký quá nhỏ. Đưa điện thoại lại gần cho chữ ký to rõ trong ảnh.",
        "FACE"  => en ? "This is a photo of a person, not a signature. Sign on WHITE paper and take a photo of the signature only (see the example)."
                      : "Ảnh chụp người, không phải chữ ký. Ký trên GIẤY TRẮNG rồi chụp riêng chữ ký (xem ảnh mẫu).",
        "NOPAPER" => en ? "Please sign on WHITE paper and take the photo again (see the example)."
                        : "Vui lòng ký trên GIẤY TRẮNG rồi chụp lại (xem ảnh mẫu).",
        _       => en ? "This photo cannot be used as a signature." : "Ảnh này không dùng làm chữ ký được.",
    };

    // Ảnh PNG nền trong suốt (app ký điện tử): điểm trong suốt có RGB = 0 → bị tính là mực đen. Trộn lên nền trắng.
    public static void FlattenOnWhite(Image<Rgba32> img)
    {
        img.ProcessPixelRows(acc =>
        {
            for (int y = 0; y < acc.Height; y++)
            {
                var row = acc.GetRowSpan(y);
                for (int x = 0; x < row.Length; x++)
                {
                    ref var p = ref row[x];
                    if (p.A == 255) continue;
                    float a = p.A / 255f;
                    p = new Rgba32((byte)(p.R * a + 255 * (1 - a)), (byte)(p.G * a + 255 * (1 - a)), (byte)(p.B * a + 255 * (1 - a)), 255);
                }
            }
        });
    }

    public static Result Analyze(Image<Rgba32> src)
    {
        using var img = src.Clone(x => { if (Math.Max(src.Width, src.Height) > 500) x.Resize(new ResizeOptions { Size = new Size(500, 500), Mode = ResizeMode.Max }); });
        FlattenOnWhite(img);
        int w = img.Width, h = img.Height, n = w * h;
        var lum = new byte[n];
        var sat = new float[n];
        img.ProcessPixelRows(acc =>
        {
            for (int y = 0; y < h; y++)
            {
                var row = acc.GetRowSpan(y);
                for (int x = 0; x < w; x++)
                {
                    var p = row[x];
                    lum[y * w + x] = (byte)Math.Clamp((int)(0.299 * p.R + 0.587 * p.G + 0.114 * p.B), 0, 255);
                    int mx = Math.Max(p.R, Math.Max(p.G, p.B)), mn = Math.Min(p.R, Math.Min(p.G, p.B));
                    sat[y * w + x] = mx == 0 ? 0 : (mx - mn) / (float)mx;
                }
            }
        });

        const int B = 20;
        var norm = Normalize(lum, w, h, B, out double rawBg);

        // Ô giấy trắng: phân vị 90% độ sáng >= WhiteLum và độ màu trung bình của nửa sáng < WhiteSat
        int gx = (w + B - 1) / B, gy = (h + B - 1) / B;
        var white = new bool[gx * gy];
        int whiteN = 0;
        var tl = new List<byte>(B * B);
        for (int cy = 0; cy < gy; cy++)
            for (int cx = 0; cx < gx; cx++)
            {
                tl.Clear();
                for (int y = cy * B; y < Math.Min(h, cy * B + B); y++)
                    for (int x = cx * B; x < Math.Min(w, cx * B + B); x++) tl.Add(lum[y * w + x]);
                var sorted = tl.OrderBy(v => v).ToList();
                int p50 = sorted[sorted.Count / 2], p90 = sorted[(int)(sorted.Count * 0.9)];
                if (p90 < WhiteLum) continue;
                double ss = 0; int sc = 0;
                for (int y = cy * B; y < Math.Min(h, cy * B + B); y++)
                    for (int x = cx * B; x < Math.Min(w, cx * B + B); x++)
                        if (lum[y * w + x] >= p50) { ss += sat[y * w + x]; sc++; }
                if (sc > 0 && ss / sc < WhiteSat) { white[cy * gx + cx] = true; whiteN++; }
            }
        double paperFrac = whiteN / (double)white.Length;
        bool OnWhite(int i) { int x = i % w, y = i / w; return white[(y / B) * gx + (x / B)]; }

        // Nét mực: tối hẳn so với nền cục bộ, gom vùng liền (8 hướng); bỏ chấm nhiễu và mảng tối lớn
        var cand = new bool[n];
        for (int i = 0; i < n; i++) cand[i] = norm[i] <= InkLevel && OnWhite(i);   // chỉ nét trên giấy trắng
        var keep = new bool[n];
        int minComp = 6, maxComp = (int)(n * 0.06);
        var seen = new bool[n];
        var q = new Queue<int>(); var comp = new List<int>();
        for (int s = 0; s < n; s++)
        {
            if (!cand[s] || seen[s]) continue;
            comp.Clear(); seen[s] = true; q.Enqueue(s);
            while (q.Count > 0)
            {
                int c = q.Dequeue(); comp.Add(c);
                int x = c % w, y = c / w;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        int nx = x + dx, ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                        int nb = ny * w + nx;
                        if (cand[nb] && !seen[nb]) { seen[nb] = true; q.Enqueue(nb); }
                    }
            }
            if (comp.Count < minComp || comp.Count > maxComp) continue;
            foreach (var c in comp) keep[c] = true;
        }

        long inkN = 0, edge = 0; double darkSum = 0;
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int i = 0; i < n; i++)
        {
            if (!keep[i]) continue;
            inkN++; darkSum += 255 - norm[i];
            int x = i % w, y = i / w;
            if (x < minX) minX = x; if (x > maxX) maxX = x; if (y < minY) minY = y; if (y > maxY) maxY = y;
            if ((x > 0 && !keep[i - 1]) || (x < w - 1 && !keep[i + 1]) || (y > 0 && !keep[i - w]) || (y < h - 1 && !keep[i + w])) edge++;
        }
        double inkRatio = inkN / (double)n;
        double thickness = edge > 0 ? 2.0 * inkN / edge : 0;
        double contrast = inkN > 0 ? darkSum / inkN : 0;
        double boxFrac = maxX >= 0 ? Math.Sqrt(Math.Pow(maxX - minX + 1, 2) + Math.Pow(maxY - minY + 1, 2)) / Math.Sqrt((double)w * w + (double)h * h) : 0;

        Rectangle? box = null;
        double boxPx = 0;
        if (maxX >= 0)
        {
            double sx = src.Width / (double)w, sy = src.Height / (double)h;
            boxPx = Math.Sqrt(Math.Pow((maxX - minX + 1) * sx, 2) + Math.Pow((maxY - minY + 1) * sy, 2));
            box = new Rectangle((int)(minX * sx), (int)(minY * sy), (int)Math.Ceiling((maxX - minX + 1) * sx), (int)Math.Ceiling((maxY - minY + 1) * sy));
        }

        string? reason =
              rawBg < MinRawBg          ? "DARK"
            : FaceDetect.BestScore(img) > 0 ? "FACE"
            : paperFrac < MinPaperFrac  ? "NOPAPER"
            : inkRatio < MinStrokeRatio ? "BLANK"
            : boxPx < MinBoxPx          ? "SMALL"
            : null;

        return new Result(reason == null, reason, Math.Round(inkRatio, 4), Math.Round(rawBg, 1), Math.Round(boxFrac * 100, 1),
                          Math.Round(contrast, 1), Math.Round(paperFrac, 4), box, InkLevel, null, Math.Round(thickness, 2));
    }

    // Chuẩn hoá độ sáng theo nền cục bộ: nền ô = phân vị 90% độ sáng ô B×B, lum/nền → giấy/sàn/bóng đều ra ~255
    private static byte[] Normalize(byte[] lum, int w, int h, int B, out double rawBg)
    {
        int gx = (w + B - 1) / B, gy = (h + B - 1) / B;
        var cell = new double[gx * gy];
        var tmp = new List<byte>(B * B);
        double sum = 0;
        for (int cy = 0; cy < gy; cy++)
            for (int cx = 0; cx < gx; cx++)
            {
                tmp.Clear();
                for (int y = cy * B; y < Math.Min(h, cy * B + B); y++)
                    for (int x = cx * B; x < Math.Min(w, cx * B + B); x++) tmp.Add(lum[y * w + x]);
                tmp.Sort();
                double p90 = tmp[(int)(tmp.Count * 0.9)];
                cell[cy * gx + cx] = Math.Max(p90, 30);
                sum += p90;
            }
        rawBg = sum / cell.Length;
        var norm = new byte[lum.Length];
        for (int i = 0; i < lum.Length; i++)
        {
            int x = i % w, y = i / w;
            norm[i] = (byte)Math.Clamp((int)(lum[i] * 255.0 / cell[(y / B) * gx + (x / B)]), 0, 255);
        }
        return norm;
    }

    // Cắt quanh chữ ký (chừa lề) + đẩy nền về trắng theo nền cục bộ, giữ màu nét — chữ ký in trên phiếu gọn và rõ.
    public static void Clean(Image<Rgba32> img, Result r)
    {
        if (r.InkBox is Rectangle b && b.Width > 0 && b.Height > 0)
        {
            int pad = (int)(Math.Max(b.Width, b.Height) * 0.06) + 6;
            var crop = Rectangle.Intersect(new Rectangle(b.X - pad, b.Y - pad, b.Width + pad * 2, b.Height + pad * 2),
                                           new Rectangle(0, 0, img.Width, img.Height));
            if (crop.Width > 10 && crop.Height > 10) img.Mutate(x => x.Crop(crop));
        }
        int W = img.Width, H = img.Height;
        var lum = new byte[W * H];
        img.ProcessPixelRows(acc =>
        {
            for (int y = 0; y < H; y++)
            {
                var row = acc.GetRowSpan(y);
                for (int x = 0; x < W; x++) { var q = row[x]; lum[y * W + x] = (byte)Math.Clamp((int)(0.299 * q.R + 0.587 * q.G + 0.114 * q.B), 0, 255); }
            }
        });
        var norm = Normalize(lum, W, H, Math.Max(16, Math.Max(W, H) / 20), out _);
        const int lo = 150, hi = 215;   // <= lo giữ nguyên màu nét, >= hi trắng, giữa nhạt dần
        img.ProcessPixelRows(acc =>
        {
            for (int y = 0; y < H; y++)
            {
                var row = acc.GetRowSpan(y);
                for (int x = 0; x < W; x++)
                {
                    ref var p = ref row[x];
                    int l = norm[y * W + x];
                    if (l >= hi) { p = new Rgba32(255, 255, 255, 255); }
                    else if (l > lo)
                    {
                        float k = (l - lo) / (float)(hi - lo);
                        p = new Rgba32((byte)(p.R + (255 - p.R) * k), (byte)(p.G + (255 - p.G) * k), (byte)(p.B + (255 - p.B) * k), 255);
                    }
                }
            }
        });
    }
}
