using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace HR_web.Helpers;

// Mascot (28/12/2026, bộ vẽ lại ở design-brief/mascot): 2 nhân vật Chi (nữ, áo hồng) và A (nam, áo xanh đen),
// file wwwroot/assets/img/mascot/{pose}-{chi|a}.webp, mỗi lần chọn ngẫu nhiên 1 người. Cỡ thường cao 240px (~10KB)
// cho chỗ hiện ≤ 150px; lg/ cao 480px chỉ có empty + payday-wait (ô trống phiếu lương, RenderNoData 200px). Avatar 112px.
// Pose: hello peek empty thinking success denied error warning info payday payday-wait locked passed retry
//       expired idea timeclock gift avatar. Riêng ẩn danh: anon.webp, avatar-anon.webp (không có -chi/-a).
// JS dùng window.mascot(pose, lg) khai báo ở _Layout / _LayoutExpat.
public static class MascotHelper
{
    public const string Folder = "/assets/img/mascot/";

    public static string Src(HttpContext ctx, string pose, bool large = false)
        => ctx.Request.PathBase + Folder + (large ? "lg/" : "") + pose + (Random.Shared.Next(2) == 0 ? "-a" : "-chi") + ".webp";

    /// <summary>Đường dẫn ảnh mascot ngẫu nhiên Chi/A.</summary>
    public static string Mascot(this IHtmlHelper html, string pose, bool large = false)
        => Src(html.ViewContext.HttpContext, pose, large);

    /// <summary>Thẻ &lt;img&gt; mascot trang trí (alt rỗng, aria-hidden).</summary>
    public static IHtmlContent MascotImg(this IHtmlHelper html, string pose, string? cls = null, string? style = null, bool large = false)
        => new HtmlString($"<img src=\"{html.Mascot(pose, large)}\"{(cls != null ? $" class=\"{cls}\"" : "")}{(style != null ? $" style=\"{style}\"" : "")} alt=\"\" aria-hidden=\"true\" decoding=\"async\">");
}
