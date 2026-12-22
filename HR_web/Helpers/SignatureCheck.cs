using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace HR_web.Helpers;

// Kiểm ảnh "có giống chữ ký không" bằng quy tắc ảnh (không AI, chạy trên máy chủ, < 1 giây) — user chốt 22/12/2026:
// chặn ảnh không đạt khi tải lên + HR quét danh sách chữ ký đang có.
//
// Chữ ký = nét mực đậm, chiếm ít diện tích, trên nền giấy sáng gần như đồng màu. Đo trên bản thu nhỏ:
//   - InkRatio   : tỉ lệ điểm mực (tách mực/nền bằng ngưỡng Otsu). Quá ít = giấy trắng; quá nhiều = ảnh chụp.
//   - BgMean     : độ sáng nền THÔ (trước khử bóng). Tối quá = chụp thiếu sáng / không phải giấy.
//   - BgStd      : độ lệch sáng phần nền. Cao = nền có cảnh vật/người (ảnh chụp thường), không phải giấy trơn.
//   - Contrast   : nền - mực. Thấp = mờ nhoè, không thấy nét.
//   - ColorRatio : tỉ lệ điểm NỀN có màu sặc sỡ (da người, đồ vật...). Giấy trắng gần như không có.
// Bắt được: selfie, ảnh đồ vật/màn hình, giấy trắng, ảnh tối/mờ. KHÔNG bắt được chữ viết bừa trên giấy trắng.
// Ngưỡng để rộng (thà lọt hơn chặn nhầm chữ ký thật) — trang HR "Quản lý chữ ký" hiện số đo để chỉnh lại khi cần.
public static class SignatureCheck
{
    public const double MinInkRatio = 0.002;   // 0,2%
    public const double MaxInkRatio = 0.28;
    public const double MinBgMean = 95;        // 0..255
    public const double MaxBgStd = 42;
    public const double MinContrast = 45;
    public const double MaxColorRatio = 0.12;
    public const double MaxThickness = 6.0;    // px ở bản 500 px — mảng tối dày = ảnh chụp, không phải nét bút

    public sealed record Result(bool Ok, string? Reason, double InkRatio, double BgMean, double BgStd, double Contrast, double ColorRatio,
                                Rectangle? InkBox, byte Threshold, Rectangle? PaperBox = null, double Thickness = 0);

    // Câu báo lỗi theo lý do — công nhân đọc được, có cách khắc phục
    public static string Message(string? reason, bool en) => reason switch
    {
        "BLANK"     => en ? "No signature found in the photo. Sign clearly with a dark pen on white paper, then take the photo again."
                          : "Không thấy chữ ký trong ảnh. Ký rõ bằng bút mực đậm trên giấy trắng rồi chụp lại.",
        "DARK"      => en ? "The photo is too dark. Take it in a bright place, on white paper."
                          : "Ảnh quá tối. Chụp ở chỗ đủ sáng, trên giấy trắng.",
        "BUSY"      => en ? "This photo does not look like a signature. Take a photo of only your signature on white paper (no faces or objects)."
                          : "Ảnh không giống chữ ký. Chỉ chụp chữ ký trên giấy trắng (không chụp người, đồ vật hay màn hình).",
        "FAINT"     => en ? "The signature is too faint. Sign with a dark pen and keep the phone steady."
                          : "Chữ ký quá mờ. Ký bằng bút mực đậm và giữ máy chắc tay khi chụp.",
        "TOO_MUCH"  => en ? "Too much ink or the photo is not of a signature. Sign once on a clean white sheet and take the photo close up."
                          : "Ảnh có quá nhiều nét hoặc không phải chữ ký. Ký 1 lần trên giấy trắng sạch rồi chụp gần.",
        _           => en ? "This photo cannot be used as a signature." : "Ảnh này không dùng làm chữ ký được.",
    };

    // Ảnh PNG nền trong suốt (app ký điện tử): điểm trong suốt có RGB = 0 → bị tính là mực đen / ảnh tối.
    // Trộn lên nền trắng trước khi đo và trước khi lưu (lưu JPG vốn không có trong suốt).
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
        // Thu nhỏ để đo nhanh + bớt nhiễu hạt camera
        using var img = src.Clone(x => { if (Math.Max(src.Width, src.Height) > 500) x.Resize(new ResizeOptions { Size = new Size(500, 500), Mode = ResizeMode.Max }); });
        FlattenOnWhite(img);
        int w0 = img.Width, h0 = img.Height;
        // Công nhân hay ký trên MẨU GIẤY NHỎ rồi chụp (user 22/12/2026) → ảnh dính cả mặt bàn xung quanh. Tìm mẩu giấy
        // (vùng sáng, ít màu, liền khối lớn nhất) và chỉ đo bên trong — không thì nền bàn gỗ/tối bị chặn nhầm DARK/BUSY.
        var paper = FindPaper(img);
        int ox = 0, oy = 0;
        if (paper is Rectangle pr) { img.Mutate(x => x.Crop(pr)); ox = pr.X; oy = pr.Y; }
        int w = img.Width, h = img.Height, n = w * h;
        var lum = new byte[n];
        var sat = new float[n];
        var hist = new int[256];
        img.ProcessPixelRows(acc =>
        {
            for (int y = 0; y < h; y++)
            {
                var row = acc.GetRowSpan(y);
                for (int x = 0; x < w; x++)
                {
                    var p = row[x];
                    byte l = (byte)Math.Clamp((int)(0.299 * p.R + 0.587 * p.G + 0.114 * p.B), 0, 255);
                    lum[y * w + x] = l; hist[l]++;
                    int max = Math.Max(p.R, Math.Max(p.G, p.B)), min = Math.Min(p.R, Math.Min(p.G, p.B));
                    sat[y * w + x] = max == 0 ? 0 : (max - min) / (float)max;
                }
            }
        });

        // Khử bóng giấy (bóng tay/điện thoại, đèn lệch): nền cục bộ = phân vị 90% độ sáng của từng ô 25px,
        // chuẩn hoá lum/nền → giấy có bóng vẫn ra "trắng", không bị tính là mực/nền lổn nhổn. Độ tối thật (DARK)
        // vẫn đo bằng nền thô (rawBg).
        const int B = 25;
        int gx = (w + B - 1) / B, gy = (h + B - 1) / B;
        var cell = new double[gx * gy];
        double rawBgSum = 0;
        var tmp = new List<byte>(B * B);
        for (int cy = 0; cy < gy; cy++)
            for (int cx = 0; cx < gx; cx++)
            {
                tmp.Clear();
                for (int y = cy * B; y < Math.Min(h, cy * B + B); y++)
                    for (int x = cx * B; x < Math.Min(w, cx * B + B); x++) tmp.Add(lum[y * w + x]);
                tmp.Sort();
                double p90 = tmp[(int)(tmp.Count * 0.9)];
                cell[cy * gx + cx] = Math.Max(p90, 30);
                rawBgSum += p90;
            }
        double rawBg = rawBgSum / cell.Length;
        Array.Clear(hist);
        for (int i = 0; i < n; i++)
        {
            int x = i % w, y = i / w;
            double bgLocal = cell[(y / B) * gx + (x / B)];
            byte v = (byte)Math.Clamp((int)(lum[i] * 255.0 / bgLocal), 0, 255);
            lum[i] = v; hist[v]++;
        }

        byte t = Otsu(hist, n);
        // Mặt nạ mực. Nếu đã cắt theo mẩu giấy: bỏ các vùng tối CHẠM VIỀN khung cắt — đó là góc mặt bàn (giấy đặt
        // nghiêng) hay mép giấy, chữ ký thì nằm gọn bên trong. Ảnh không thấy mẩu giấy thì giữ hết (ảnh chụp có mảng
        // tối chạm viền phải được tính để bị chặn).
        var ink = new bool[n];
        for (int i = 0; i < n; i++) ink[i] = lum[i] <= t;
        if (paper != null)
        {
            var q = new Queue<int>();
            for (int x = 0; x < w; x++) { if (ink[x]) { ink[x] = false; q.Enqueue(x); } int b = (h - 1) * w + x; if (ink[b]) { ink[b] = false; q.Enqueue(b); } }
            for (int y = 0; y < h; y++) { int a = y * w; if (ink[a]) { ink[a] = false; q.Enqueue(a); } int b = a + w - 1; if (ink[b]) { ink[b] = false; q.Enqueue(b); } }
            while (q.Count > 0)
            {
                int c = q.Dequeue(); int cx = c % w, cy = c / w;
                if (cx > 0 && ink[c - 1]) { ink[c - 1] = false; q.Enqueue(c - 1); }
                if (cx < w - 1 && ink[c + 1]) { ink[c + 1] = false; q.Enqueue(c + 1); }
                if (cy > 0 && ink[c - w]) { ink[c - w] = false; q.Enqueue(c - w); }
                if (cy < h - 1 && ink[c + w]) { ink[c + w] = false; q.Enqueue(c + w); }
            }
        }

        long inkN = 0, bgN = 0; double inkSum = 0, bgSum = 0, bgSq = 0; long colorN = 0;
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int i = 0; i < n; i++)
        {
            if (ink[i])
            {
                inkN++; inkSum += lum[i];
                int x = i % w, y = i / w;
                if (x < minX) minX = x; if (x > maxX) maxX = x; if (y < minY) minY = y; if (y > maxY) maxY = y;
            }
            else if (lum[i] > t)   // vùng tối chạm viền (đã bỏ) không tính vào nền
            {
                bgN++; bgSum += lum[i]; bgSq += (double)lum[i] * lum[i];
                if (sat[i] > 0.35f && lum[i] > 60) colorN++;
            }
        }
        // Độ dày nét ≈ 2 × số điểm mực / số điểm mực nằm ở mép. Chữ ký = nét mảnh (≈ 1–4 px ở bản 500 px);
        // vùng tối trong ảnh chụp (tóc, áo, bóng đồ vật) là MẢNG to → dày hơn hẳn.
        long edge = 0;
        for (int i = 0; i < n; i++)
        {
            if (!ink[i]) continue;
            int x = i % w, y = i / w;
            if ((x > 0 && !ink[i - 1]) || (x < w - 1 && !ink[i + 1]) || (y > 0 && !ink[i - w]) || (y < h - 1 && !ink[i + w])) edge++;
        }
        double thickness = edge > 0 ? 2.0 * inkN / edge : 0;
        double inkRatio = inkN / (double)n;
        double bgMean = bgN > 0 ? bgSum / bgN : 0;
        double bgStd = bgN > 0 ? Math.Sqrt(Math.Max(0, bgSq / bgN - bgMean * bgMean)) : 0;
        double inkMean = inkN > 0 ? inkSum / inkN : bgMean;
        double contrast = bgMean - inkMean;
        double colorRatio = bgN > 0 ? colorN / (double)bgN : 0;

        Rectangle? box = null;
        if (maxX >= 0)
        {
            // Quy về toạ độ ảnh gốc
            double sx = src.Width / (double)w0, sy = src.Height / (double)h0;
            box = new Rectangle((int)((minX + ox) * sx), (int)((minY + oy) * sy), (int)Math.Ceiling((maxX - minX + 1) * sx), (int)Math.Ceiling((maxY - minY + 1) * sy));
        }
        Rectangle? paperBox = null;
        if (paper is Rectangle pp)
        {
            double sx = src.Width / (double)w0, sy = src.Height / (double)h0;
            paperBox = new Rectangle((int)(pp.X * sx), (int)(pp.Y * sy), (int)(pp.Width * sx), (int)(pp.Height * sy));
        }

        string? reason =
              rawBg < MinBgMean                        ? "DARK"
            : colorRatio > MaxColorRatio || bgStd > MaxBgStd || thickness > MaxThickness ? "BUSY"
            : inkRatio < MinInkRatio || contrast < 25  ? "BLANK"
            : contrast < MinContrast                   ? "FAINT"
            : inkRatio > MaxInkRatio                   ? "TOO_MUCH"
            : null;

        return new Result(reason == null, reason, Math.Round(inkRatio, 4), Math.Round(rawBg, 1), Math.Round(bgStd, 1),
                          Math.Round(contrast, 1), Math.Round(colorRatio, 4), box, t, paperBox, Math.Round(thickness, 2));
    }

    // Cắt sát vùng chữ ký (chừa lề) + đẩy nền về trắng tinh, giữ màu nét mực — chữ ký in trên phiếu duyệt gọn và rõ.
    public static void Clean(Image<Rgba32> img, Result r)
    {
        if (r.InkBox is Rectangle b && b.Width > 0 && b.Height > 0)
        {
            int pad = (int)(Math.Max(b.Width, b.Height) * 0.05) + 4;
            var crop = Rectangle.Intersect(new Rectangle(b.X - pad, b.Y - pad, b.Width + pad * 2, b.Height + pad * 2),
                                           r.PaperBox ?? new Rectangle(0, 0, img.Width, img.Height));   // không lấn ra mặt bàn
            if (crop.Width > 10 && crop.Height > 10) img.Mutate(x => x.Crop(crop));
        }
        // Đẩy nền về trắng theo NỀN CỤC BỘ (giống Analyze — khử bóng giấy), giữ màu nét mực; vùng chuyển tiếp nhạt dần
        // cho nét mượt. Ngưỡng ở thang đã chuẩn hoá (giấy = 255).
        int W = img.Width, H = img.Height;
        int B = Math.Max(16, Math.Max(W, H) / 20);
        int gx = (W + B - 1) / B, gy = (H + B - 1) / B;
        var cell = new double[gx * gy];
        var lumAt = new byte[W * H];
        img.ProcessPixelRows(acc =>
        {
            for (int y = 0; y < H; y++)
            {
                var row = acc.GetRowSpan(y);
                for (int x = 0; x < W; x++) { var q = row[x]; lumAt[y * W + x] = (byte)Math.Clamp((int)(0.299 * q.R + 0.587 * q.G + 0.114 * q.B), 0, 255); }
            }
        });
        var tmp = new List<byte>(B * B);
        for (int cy = 0; cy < gy; cy++)
            for (int cx = 0; cx < gx; cx++)
            {
                tmp.Clear();
                for (int y = cy * B; y < Math.Min(H, cy * B + B); y++)
                    for (int x = cx * B; x < Math.Min(W, cx * B + B); x++) tmp.Add(lumAt[y * W + x]);
                tmp.Sort();
                cell[cy * gx + cx] = Math.Max(30, (double)tmp[(int)(tmp.Count * 0.9)]);
            }
        int lo = r.Threshold, hi = Math.Min(250, r.Threshold + 45);
        var norm = new byte[W * H];
        for (int i = 0; i < norm.Length; i++)
            norm[i] = (byte)Math.Clamp(lumAt[i] * 255.0 / cell[(i / W / B) * gx + ((i % W) / B)], 0, 255);
        // Vùng không trắng chạm viền = góc mặt bàn (mẩu giấy đặt nghiêng) / mép giấy → tô trắng. Nét chữ ký luôn cách
        // viền 1 khoảng lề (pad ở trên) nên không bị đụng.
        var wipe = new bool[W * H];
        {
            var q = new Queue<int>();
            void Seed(int i) { if (!wipe[i] && norm[i] < hi) { wipe[i] = true; q.Enqueue(i); } }
            for (int x = 0; x < W; x++) { Seed(x); Seed((H - 1) * W + x); }
            for (int y = 0; y < H; y++) { Seed(y * W); Seed(y * W + W - 1); }
            while (q.Count > 0)
            {
                int c = q.Dequeue(); int cx = c % W, cy = c / W;
                if (cx > 0) Seed(c - 1); if (cx < W - 1) Seed(c + 1); if (cy > 0) Seed(c - W); if (cy < H - 1) Seed(c + W);
            }
        }
        img.ProcessPixelRows(acc =>
        {
            for (int y = 0; y < H; y++)
            {
                var row = acc.GetRowSpan(y);
                for (int x = 0; x < W; x++)
                {
                    ref var p = ref row[x];
                    int l = norm[y * W + x];
                    if (l >= hi || wipe[y * W + x]) { p = new Rgba32(255, 255, 255, 255); }
                    else if (l > lo)
                    {
                        float k = (l - lo) / (float)(hi - lo);   // 0 = mực, 1 = nền
                        p = new Rgba32((byte)(p.R + (255 - p.R) * k), (byte)(p.G + (255 - p.G) * k), (byte)(p.B + (255 - p.B) * k), 255);
                    }
                }
            }
        });
    }

    // Mẩu giấy trong ảnh (toạ độ ảnh đã thu nhỏ). null = không thấy rõ mẩu giấy, hoặc giấy đã chiếm gần hết khung → đo cả ảnh.
    private static Rectangle? FindPaper(Image<Rgba32> img)
    {
        int w = img.Width, h = img.Height, n = w * h;
        var lum = new byte[n]; var sat = new float[n]; var hist = new int[256];
        img.ProcessPixelRows(acc =>
        {
            for (int y = 0; y < h; y++)
            {
                var row = acc.GetRowSpan(y);
                for (int x = 0; x < w; x++)
                {
                    var p = row[x];
                    byte l = (byte)Math.Clamp((int)(0.299 * p.R + 0.587 * p.G + 0.114 * p.B), 0, 255);
                    lum[y * w + x] = l; hist[l]++;
                    int max = Math.Max(p.R, Math.Max(p.G, p.B)), min = Math.Min(p.R, Math.Min(p.G, p.B));
                    sat[y * w + x] = max == 0 ? 0 : (max - min) / (float)max;
                }
            }
        });
        int paperT = Math.Max(120, (int)Otsu(hist, n));
        const int C = 5;
        int gx = w / C, gy = h / C;
        if (gx < 4 || gy < 4) return null;
        var isPaper = new bool[gx * gy];
        for (int cy = 0; cy < gy; cy++)
            for (int cx = 0; cx < gx; cx++)
            {
                int ok = 0;
                for (int y = cy * C; y < cy * C + C; y++)
                    for (int x = cx * C; x < cx * C + C; x++)
                    { int i = y * w + x; if (lum[i] >= paperT && sat[i] < 0.22f) ok++; }
                isPaper[cy * gx + cx] = ok >= C * C * 0.55;
            }
        // Khối liền lớn nhất (4 hướng)
        var seen = new bool[gx * gy];
        int bestCount = 0, bx0 = 0, by0 = 0, bx1 = 0, by1 = 0;
        var q = new Queue<int>();
        for (int s0 = 0; s0 < isPaper.Length; s0++)
        {
            if (!isPaper[s0] || seen[s0]) continue;
            int cnt = 0, x0 = gx, y0 = gy, x1 = -1, y1 = -1;
            seen[s0] = true; q.Enqueue(s0);
            while (q.Count > 0)
            {
                int c = q.Dequeue(); cnt++;
                int cx = c % gx, cy = c / gx;
                if (cx < x0) x0 = cx; if (cx > x1) x1 = cx; if (cy < y0) y0 = cy; if (cy > y1) y1 = cy;
                foreach (int nb in new[] { cx > 0 ? c - 1 : -1, cx < gx - 1 ? c + 1 : -1, cy > 0 ? c - gx : -1, cy < gy - 1 ? c + gx : -1 })
                    if (nb >= 0 && isPaper[nb] && !seen[nb]) { seen[nb] = true; q.Enqueue(nb); }
            }
            if (cnt > bestCount) { bestCount = cnt; bx0 = x0; by0 = y0; bx1 = x1; by1 = y1; }
        }
        if (bestCount < isPaper.Length * 0.06) return null;                       // không thấy mẩu giấy rõ
        int bw = bx1 - bx0 + 1, bh = by1 - by0 + 1;
        if (bw * bh >= isPaper.Length * 0.90) return null;                       // giấy chiếm gần hết khung
        // Mẩu giấy nhỏ đặt trên bàn nằm lọt trong ảnh; khối sáng chạm >= 2 cạnh ảnh thường là tờ giấy to bị bóng
        // che một phần (nửa sáng bị nhận là "giấy") → không cắt, đo cả ảnh như bình thường
        int touches = (bx0 <= 0 ? 1 : 0) + (by0 <= 0 ? 1 : 0) + (bx1 >= gx - 1 ? 1 : 0) + (by1 >= gy - 1 ? 1 : 0);
        if (touches >= 2) return null;
        // Thu vào 1 ô mỗi bên — bỏ mép giấy lẫn mặt bàn
        int px = (bx0 + 1) * C, py = (by0 + 1) * C, pw = (bw - 2) * C, ph = (bh - 2) * C;
        if (pw < 20 || ph < 20) return null;
        return new Rectangle(px, py, pw, ph);
    }

    private static byte Otsu(int[] hist, int total)
    {
        double sum = 0; for (int i = 0; i < 256; i++) sum += i * (double)hist[i];
        double sumB = 0, best = -1; int wB = 0; byte th = 127;
        for (int i = 0; i < 256; i++)
        {
            wB += hist[i]; if (wB == 0) continue;
            int wF = total - wB; if (wF == 0) break;
            sumB += i * (double)hist[i];
            double mB = sumB / wB, mF = (sum - sumB) / wF;
            double between = (double)wB * wF * (mB - mF) * (mB - mF);
            if (between > best) { best = between; th = (byte)i; }
        }
        return th;
    }
}
