using System.Text.Encodings.Web;
using HR_web.Models.Inquiry;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace HR_web.Helpers;

// Avatar từng tin trong chat Hộp thư (user chốt 28/12/2026):
//   - HR/CSR trả lời  -> mascot Chi/A (1 ảnh cố định cho cả trang)
//   - công nhân       -> ảnh NV thu nhỏ (/Image/GetEmployeeThumb), lỗi / không có ảnh thì về chữ cái đầu tên như cũ
//   - hội thoại ẩn danh (ChatType ANON) -> mascot ẩn danh, ở CẢ phía HR để không lộ ảnh người gửi
// Bản JS cùng luật: avatarHtml() trong wwwroot/js/inquiry-chat.js (cấu hình cfg.avatars do Avatars() bên dưới sinh ra).
public sealed class InquiryAvatars
{
    public string  HrSrc    { get; init; } = "";
    public string? EmpPhoto { get; init; }
    public string  AnonSrc  { get; init; } = "";
    public bool    IsAnon   { get; init; }

    public IHtmlContent For(InquiryMsgDto msg, string avCls)
    {
        var initial = !string.IsNullOrEmpty(msg.SenderName) ? msg.SenderName[0].ToString().ToUpper() : (msg.SenderType == "EMP" ? "E" : "H");
        var enc = HtmlEncoder.Default;
        if (msg.SenderType != "EMP")
            return new HtmlString($"<div class=\"msg-avatar msg-avatar-img {avCls}\"><img src=\"{HrSrc}\" alt=\"\"></div>");
        if (IsAnon)
            return new HtmlString($"<div class=\"msg-avatar msg-avatar-img {avCls}\"><img src=\"{AnonSrc}\" alt=\"\"></div>");
        if (!string.IsNullOrEmpty(EmpPhoto))
            return new HtmlString($"<div class=\"msg-avatar msg-avatar-img {avCls}\" data-initial=\"{enc.Encode(initial)}\"><img src=\"{EmpPhoto}\" alt=\"\" onerror=\"var p=this.parentNode;p.classList.remove('msg-avatar-img');p.textContent=p.dataset.initial;\"></div>");
        return new HtmlString($"<div class=\"msg-avatar {avCls}\">{enc.Encode(initial)}</div>");
    }

    /// <summary>Cấu hình cho InquiryChat.init({ avatars: ... }) — JSON nhúng thẳng vào script.</summary>
    public IHtmlContent Json()
        => new HtmlString(System.Text.Json.JsonSerializer.Serialize(new { hr = HrSrc, emp = EmpPhoto, anon = AnonSrc, isAnon = IsAnon }));
}

public static class InquiryAvatarHelper
{
    /// <param name="empCd">mã NV của người gửi câu hỏi (phía NV: chính mình; phía HR: inq.EmpCd)</param>
    public static InquiryAvatars InquiryAvatars(this IHtmlHelper html, InquiryListItemDto inq, string? empCd)
    {
        var ctx  = html.ViewContext.HttpContext;
        var anon = inq.ChatType == "ANON";
        var cd   = string.IsNullOrWhiteSpace(empCd) ? inq.EmpCd : empCd;
        return new InquiryAvatars
        {
            HrSrc    = MascotHelper.Src(ctx, "avatar"),
            AnonSrc  = ctx.Request.PathBase + MascotHelper.Folder + "avatar-anon.webp",
            IsAnon   = anon,
            EmpPhoto = anon || string.IsNullOrWhiteSpace(cd) ? null
                     : ctx.Request.PathBase + "/Image/GetEmployeeThumb?empCd=" + Uri.EscapeDataString(cd) + "&s=160",
        };
    }
}
