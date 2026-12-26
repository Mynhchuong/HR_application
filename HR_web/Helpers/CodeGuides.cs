using System.Collections.Concurrent;
using HR_web.Models.Account;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.Rendering;
using Newtonsoft.Json;

namespace HR_web.Helpers;

// Hướng dẫn sử dụng nằm TRONG CODE (26/12/2026): mỗi chức năng mới có 1 thư mục wwwroot/guides/<slug>/ do skill
// .claude/skills/feature-guide tạo cùng lúc với code, đi theo deploy — không chờ HR viết/quay, ở nhà vẫn xem được ảnh.
//   guide.json : { "category": {"vi","en","ko"}, "title": {"vi","en","ko"}, "roles": ["Worker","Manager",...], "order": 10 }
//   vi.html / en.html / ko.html : nội dung (ảnh ghi src="./1.webp"); thiếu en/ko thì Expat đọc en → vi.
// Trang /Guide gộp với bài HR tự viết (HR_GUIDE) và CHỈ hiện bài đúng vai trò người xem. Nút "?" ở trang chức năng:
// @Html.GuideHelp("slug").
public static class CodeGuides
{
    public sealed class Doc
    {
        public string Slug { get; set; } = "";
        public Dictionary<string, string> Category { get; set; } = new();
        public Dictionary<string, string> Title { get; set; } = new();
        public List<string> Roles { get; set; } = new();
        /// <summary>Trang mà bài hướng dẫn (vd "/GatePass/GpRequestForm") — thanh trên cùng tự hiện nút "?" ở các trang này.</summary>
        public List<string> Pages { get; set; } = new();
        public int Order { get; set; }
        /// <summary>Icon 3D (key ở wwwroot/assets/icons/3d) hiện ở danh sách /Guide.</summary>
        public string? Icon { get; set; }
        /// <summary>Gộp vào bài HR đã có (HR_GUIDE.ID, thường là video) — id đầu là bài chính. Danh sách /Guide chỉ còn 1 thẻ
        /// (bài HR, nằm ở nhóm + icon của bài này), trang Detail của bài HR hiện thêm hình từng bước bên dưới video.</summary>
        public List<int> Merge { get; set; } = new();

        public string Pick(Dictionary<string, string> d, string lang) =>
            d.TryGetValue(lang, out var v) && !string.IsNullOrWhiteSpace(v) ? v
            : d.TryGetValue("en", out v) && lang != "vi" && !string.IsNullOrWhiteSpace(v) ? v
            : d.TryGetValue("vi", out v) ? v : Slug;
    }

    private static readonly ConcurrentDictionary<string, (DateTime Stamp, List<Doc> Docs)> _cache = new();

    private static string Root(IWebHostEnvironment env) => Path.Combine(env.WebRootPath, "guides");

    public static List<Doc> All(IWebHostEnvironment env)
    {
        var root = Root(env);
        if (!Directory.Exists(root)) return new();
        // Đọc lại khi có thư mục / guide.json mới hơn (deploy mới) — không cần restart
        var stamp = Directory.GetFiles(root, "guide.json", SearchOption.AllDirectories)
            .Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(DateTime.MinValue).Max();
        if (_cache.TryGetValue(root, out var c) && c.Stamp == stamp) return c.Docs;
        var docs = new List<Doc>();
        foreach (var dir in Directory.GetDirectories(root))
        {
            var f = Path.Combine(dir, "guide.json");
            if (!File.Exists(f)) continue;
            try
            {
                var d = JsonConvert.DeserializeObject<Doc>(File.ReadAllText(f));
                if (d == null) continue;
                d.Slug = Path.GetFileName(dir);
                docs.Add(d);
            }
            catch { /* guide.json hỏng thì bỏ qua bài đó, không làm hỏng trang */ }
        }
        _cache[root] = (stamp, docs);
        return docs;
    }

    // Vai trò của người xem theo cách gọi trong guide.json: HR, CSR, Lean, Clerk, Manager (Supervisor/DeputyManager/
    // Manager), Expat, Worker; Admin thấy hết. "*" = mọi người.
    public static bool CanSee(Doc d, UserInfoModel? u)
    {
        if (d.Roles.Count == 0 || d.Roles.Contains("*")) return true;
        if (u == null) return false;
        if (u.HasAnyRole("Admin")) return true;
        var mine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(u.RoleName)) mine.Add(u.RoleName);
        if (!string.IsNullOrEmpty(u.DeptRoleName)) mine.Add(u.DeptRoleName);
        if (mine.Overlaps(new[] { "Supervisor", "DeputyManager", "Manager" })) mine.Add("Manager");
        return d.Roles.Any(mine.Contains);
    }

    public static List<Doc> ForUser(IWebHostEnvironment env, UserInfoModel? u) => All(env).Where(d => CanSee(d, u)).ToList();

    /// <summary>Bài trong code đã gộp vào bài HR có id này (guide.json "merge").</summary>
    public static Doc? ByMergedId(IWebHostEnvironment env, int id) => All(env).FirstOrDefault(d => d.Merge.Contains(id));

    public static Doc? Find(IWebHostEnvironment env, string slug) =>
        All(env).FirstOrDefault(d => string.Equals(d.Slug, slug, StringComparison.OrdinalIgnoreCase));

    // Nội dung theo ngôn ngữ (thiếu thì en → vi); ảnh "./x.webp" đổi thành đường dẫn thật dưới PathBase
    public static string? Html(IWebHostEnvironment env, Doc d, string lang, string baseUrl)
    {
        var dir = Path.Combine(Root(env), d.Slug);
        foreach (var l in new[] { lang, lang == "vi" ? "" : "en", "vi" }.Where(x => x != "").Distinct())
        {
            var f = Path.Combine(dir, l + ".html");
            if (File.Exists(f))
                return File.ReadAllText(f).Replace("src=\"./", $"src=\"{baseUrl.TrimEnd('/')}/");
        }
        return null;
    }

    // Nút "?" ở thanh trên cùng (_Layout): bài nào khai báo "pages" chứa trang đang mở + đúng vai trò người xem
    public static IHtmlContent GuideHelpForPage(this IHtmlHelper html)
    {
        var http = html.ViewContext.HttpContext;
        var env = http.RequestServices.GetRequiredService<IWebHostEnvironment>();
        var path = http.Request.Path.Value?.TrimEnd('/') ?? "";
        var user = html.ViewContext.ViewData["CurrentUser"] as UserInfoModel;
        var d = All(env).Where(x => x.Pages.Any(p => string.Equals(p.TrimEnd('/'), path, StringComparison.OrdinalIgnoreCase)) && CanSee(x, user))
                        .OrderBy(x => x.Order).FirstOrDefault();
        return d == null ? HtmlString.Empty : Button(http, d, user);
    }

    // Nút "?" nhỏ cạnh tiêu đề trang chức năng — chỉ hiện khi có bài cho vai trò người xem
    public static IHtmlContent GuideHelp(this IHtmlHelper html, string slug)
    {
        var http = html.ViewContext.HttpContext;
        var env = http.RequestServices.GetRequiredService<IWebHostEnvironment>();
        var d = Find(env, slug);
        var user = html.ViewContext.ViewData["CurrentUser"] as UserInfoModel;
        if (d == null || !CanSee(d, user)) return HtmlString.Empty;
        return Button(http, d, user);
    }

    private static IHtmlContent Button(HttpContext http, Doc d, UserInfoModel? user)
    {
        var url = $"{http.Request.PathBase}/Guide/Doc/{Uri.EscapeDataString(d.Slug)}";
        var title = d.Pick(d.Title, user?.UiLang ?? "vi");
        return new HtmlString($"<a href=\"{url}\" class=\"guide-help-btn\" title=\"{System.Net.WebUtility.HtmlEncode(title)}\"><i class=\"bi bi-question-circle\"></i></a>");
    }
}
