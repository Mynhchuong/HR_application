namespace HR_web.Helpers;

/// <summary>
/// Nhãn phòng trả lời trong khung chat Hộp thư (nhiều phòng cùng trả lời 1 hội thoại, 2026-11-25).
/// Tên phòng lưu trong DB là tên role (HR, CSR, GA, Canteen…) → tên hiển thị cho công nhân + màu (Cài đặt trả lời).
/// </summary>
public static class InquiryDeptLabel
{
    public static string Label(string? dept) => dept switch
    {
        "Canteen" => "Căn tin",
        null or "" => "HR",
        _ => dept
    };

    /// <summary>Màu hợp lệ (#rrggbb) hoặc màu xám mặc định — giá trị đi thẳng vào style nên phải kiểm.</summary>
    public static string Color(string? c) =>
        !string.IsNullOrEmpty(c) && System.Text.RegularExpressions.Regex.IsMatch(c, "^#[0-9a-fA-F]{6}$") ? c : "#64748b";
}
