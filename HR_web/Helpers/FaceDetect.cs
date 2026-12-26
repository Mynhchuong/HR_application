using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace HR_web.Helpers;

// Nhận khuôn mặt người trong ảnh chữ ký (26/12/2026): selfie chụp trước tường trắng lọt luật giấy trắng của SignatureCheck
// (số đo nét/độ dày của selfie nằm giữa vùng chữ ký thật nên không siết ngưỡng được). Model Ultra-Light-Fast face detector
// (version-RFB-320, ONNX model zoo, ~1.2 MB) chạy OFFLINE trên máy chủ, không gọi dịch vụ ngoài.
// Thiếu file model / lỗi chạy → coi như không thấy mặt (không chặn nhầm chữ ký vì lỗi kỹ thuật).
public static class FaceDetect
{
    public const float MinScore = 0.90f;      // độ tin cậy tối thiểu để tính là mặt người
    public const double MinFaceFrac = 0.01;   // mặt chiếm >= 1% diện tích ảnh (bỏ mặt rất nhỏ in trên giấy/thẻ)

    private const int InW = 320, InH = 240;
    private static readonly Lazy<InferenceSession?> _session = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly object _runLock = new();

    private static InferenceSession? Load()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Resources", "ultraface-320.onnx");
            if (!File.Exists(path)) return null;
            var opt = new Microsoft.ML.OnnxRuntime.SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
            return new InferenceSession(path, opt);
        }
        catch { return null; }
    }

    // Trả độ tin cậy cao nhất của khuôn mặt đủ lớn (0 nếu không có / không chạy được model)
    public static float BestScore(Image<Rgba32> src)
    {
        var session = _session.Value;
        if (session == null) return 0;
        try
        {
            var input = new DenseTensor<float>(new[] { 1, 3, InH, InW });
            using (var img = src.Clone(x => x.Resize(InW, InH)))
            {
                img.ProcessPixelRows(acc =>
                {
                    for (int y = 0; y < InH; y++)
                    {
                        var row = acc.GetRowSpan(y);
                        for (int x = 0; x < InW; x++)
                        {
                            var p = row[x];
                            input[0, 0, y, x] = (p.R - 127f) / 128f;
                            input[0, 1, y, x] = (p.G - 127f) / 128f;
                            input[0, 2, y, x] = (p.B - 127f) / 128f;
                        }
                    }
                });
            }
            var inputs = new[] { NamedOnnxValue.CreateFromTensor(session.InputMetadata.Keys.First(), input) };
            float best = 0;
            lock (_runLock)
            {
                using var res = session.Run(inputs);
                var scores = res.First(r => r.Name == "scores").AsTensor<float>();   // [1, N, 2]: nền / mặt
                var boxes = res.First(r => r.Name == "boxes").AsTensor<float>();     // [1, N, 4]: x1 y1 x2 y2 (0..1)
                int n = scores.Dimensions[1];
                for (int i = 0; i < n; i++)
                {
                    float s = scores[0, i, 1];
                    if (s < MinScore || s <= best) continue;
                    double area = Math.Max(0, boxes[0, i, 2] - boxes[0, i, 0]) * Math.Max(0, boxes[0, i, 3] - boxes[0, i, 1]);
                    if (area >= MinFaceFrac) best = s;
                }
            }
            return best;
        }
        catch { return 0; }
    }
}
