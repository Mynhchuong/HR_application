using HR_web.API.Service;
using Newtonsoft.Json.Linq;

namespace HR_web.Helpers;

/// <summary>
/// Hộp thư (HR/Admin trả lời) — tìm trích dẫn chung 3 loại (29/12/2026):
/// • suggest = nội dung câu hỏi của NV -> 3 bài khớp từ khoá nhất ("💡 Gợi ý cho câu hỏi này" đầu hộp chọn).
/// • q = chữ gõ sau dấu "/" trong ô soạn -> tối đa 8 bài, bài riêng vai trò người hỏi lên đầu.
/// Bài hình trong code theo vai trò người hỏi lấy qua CodeGuides.MergeInquiryRefs (như tab Hướng dẫn).
/// </summary>
public static class InquiryRefSearch
{
    // từ nối / xưng hô hay gặp trong tin công nhân — không dùng để chấm điểm
    private static readonly HashSet<string> Stop = new(StringComparer.Ordinal)
    {
        "cho","cua","toi","minh","em","anh","chi","ban","duoc","khong","nhu","nao","the","lam","sao","voi","hay","roi","con","thi",
        "nay","gi","vay","nhe","nha","oi","dang","can","muon","hoi","xin","giup","cam","on","biet","bao","ngay","cai","nhung","mot",
        "cac","ve","tai","vao","ra","trong","neu","khi","hon","rat","lai","nua","da","se","bi","chua","di","den","tu","co","la","va",
        "o","de","ma","thoi","day","kia","ay","ha","ah","uh","ok","oke","hr","nhan","su","phong","cong","ty","samho",
        // từ chung chung trong tiêu đề thông báo — khớp lung tung ("năm 2027", "toàn thể người lao động")
        "nam","thang","tuan","toan","the","nguoi","lao","dong","thong","moi","tat","ca","viec","nhieu","bao","qua","hom","nay","mai"
    };

    public static string Fold(string? t) => new string((t ?? "").ToLowerInvariant().Replace('đ', 'd')
        .Normalize(System.Text.NormalizationForm.FormD)
        .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray());

    // mọi từ (kể cả từ bỏ qua) — để ghép cặp liền nhau: "cơ bản", "nghỉ phép" ("cơ", "bản" riêng lẻ trùng "có", "bạn")
    private static List<string> Words(string? t) =>
        System.Text.RegularExpressions.Regex.Split(Fold(t), @"[^a-z0-9]+").Where(w => w.Length >= 2 && !w.All(char.IsDigit)).ToList();
    private static List<string> Tokens(string? t) =>
        System.Text.RegularExpressions.Regex.Split(Fold(t), @"[^a-z0-9]+").Where(w => w.Length >= 2 && !Stop.Contains(w) && !w.All(char.IsDigit)).Distinct().ToList();

    public static async Task<string> AllAsync(InquiryService svc, IWebHostEnvironment env, string pathBase, long inquiryId, string? q, string? suggest)
    {
        bool isSuggest = !string.IsNullOrWhiteSpace(suggest);
        string apiQ = isSuggest ? "" : (q ?? "").Trim();
        var guideJson = CodeGuides.MergeInquiryRefs(env, await svc.SearchRefsRawAsync("GUIDE", apiQ, inquiryId), "GUIDE", apiQ);
        var g = JObject.Parse(guideJson);
        if (g["success"]?.ToObject<bool>() != true) return guideJson;
        var items = new List<JObject>();
        void Add(JToken? arr) { foreach (var it in (arr as JArray ?? new())) if (it is JObject o) items.Add(o); }
        Add(g["data"]);
        foreach (var t in new[] { "POLICY", "BULLETIN" })
        {
            var o = JObject.Parse(await svc.SearchRefsRawAsync(t, apiQ));
            if (o["success"]?.ToObject<bool>() == true) Add(o["data"]);
        }
        // ảnh bước 1 + số bước cho bài hình
        foreach (var it in items)
        {
            long id = it["id"]?.ToObject<long>() ?? 0;
            if (it["refType"]?.ToString() == "GUIDE" && id >= CodeGuides.DocIdBase && CodeGuides.FindById(env, id) is { } d)
            { it["thumb"] = CodeGuides.Thumb(env, d, pathBase); it["steps"] = d.Steps; }
        }
        IEnumerable<JObject> result;
        if (isSuggest)
        {
            var toks = Tokens(suggest);
            // cặp từ liền nhau ("nghi phep", "tang ca") khớp được cộng thêm — 1 từ đơn dễ trùng lung tung
            var words = Words(suggest);
            var pairs = words.Zip(words.Skip(1), (a, b) => a + " " + b).Where(p => p.Split(' ').Any(w => !Stop.Contains(w)) || p == "co ban").Distinct().ToList();
            result = items.Select(it =>
            {
                var title = " " + string.Join(' ', Tokens(it["title"]?.ToString())) + " ";
                var cat = " " + string.Join(' ', Tokens(it["category"]?.ToString())) + " ";
                var titleAll = " " + string.Join(' ', Words(it["title"]?.ToString())) + " ";
                int score = toks.Sum(w => (title.Contains(" " + w + " ") ? 2 : 0) + (cat.Contains(" " + w + " ") ? 1 : 0))
                          + pairs.Sum(p => titleAll.Contains(" " + p + " ") ? 3 : 0)
                          + (it["forRole"]?.ToObject<bool>() == true ? 1 : 0);
                it["score"] = score;
                return it;
            }).Where(it => it["score"]!.ToObject<int>() >= 2).OrderByDescending(it => it["score"]!.ToObject<int>()).ToList();
            // chỉ giữ bài đạt ít nhất nửa điểm bài đứng đầu — bài khớp yếu (1 từ chung) không chen vào gợi ý
            int top = result.FirstOrDefault()?["score"]?.ToObject<int>() ?? 0;
            result = result.Where(it => it["score"]!.ToObject<int>() * 2 >= top).Take(3);
        }
        else
            result = items.OrderBy(it => it["forRole"]?.ToObject<bool>() == true ? 0 : 1).Take(8);
        return new JObject { ["success"] = true, ["askerRole"] = g["askerRole"], ["data"] = new JArray(result) }.ToString(Newtonsoft.Json.Formatting.None);
    }
}
