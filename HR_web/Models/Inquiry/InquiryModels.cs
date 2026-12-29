using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace HR_web.Models.Inquiry;

// ─── DTOs (mirror HR_api output — deserialized from JSON) ────────────────────

[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public class InquiryTopicDto
{
    public string  TopicCd     { get; set; } = "";
    public string  TopicName   { get; set; } = "";
    public string? TopicNameEn { get; set; }
    public string? Icon        { get; set; }
    public string? Color       { get; set; }
    public int     SortOrder   { get; set; }
    public bool    IsActive    { get; set; } = true;
    public int     UsageCount  { get; set; }
    // Catalog Grievance: mức độ + số ngày phản hồi (công nhân thấy); PIC chỉ có ở trang quản lý topic (HR_api không trả cho công nhân)
    public string  SeverityCd    { get; set; } = "LOW";
    public string? SeverityName  { get; set; }
    public string? SeverityColor { get; set; }
    public int?    ResponseDays  { get; set; }
    public int?    PicDeptRoleId { get; set; }
    public string? PicDeptName   { get; set; }
}

[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public class InquiryListItemDto
{
    public long      Id           { get; set; }
    public string    InquiryNo    { get; set; } = "";
    public string    ChatType     { get; set; } = "";
    public string    TopicCd      { get; set; } = "";
    public string?   TopicName    { get; set; }
    public string?   TopicColor   { get; set; }
    public string?   TopicIcon    { get; set; }
    public string?   Subject      { get; set; }
    public string?   EmpCd        { get; set; }
    public string?   EmpName      { get; set; }
    public string?   DeptName     { get; set; }
    public string?   LineName     { get; set; }
    public string?   WorkName     { get; set; }
    public string?   AnonDisplay  { get; set; }
    public string?   AnonToken    { get; set; }
    public string    Status       { get; set; } = "";
    public string?   AssignedTo   { get; set; }
    public string?   AssignedName { get; set; }
    public int       UnreadHr     { get; set; }
    public int       UnreadEmp    { get; set; }
    public int       MsgCount     { get; set; }
    public DateTime? LastMsgDt    { get; set; }
    public DateTime? InstDt       { get; set; }
    public DateTime? ClosedDt     { get; set; }
    public string?   ClosedByName { get; set; }
    public string?   ClosedByType { get; set; }
    public string?   CloseNote    { get; set; }
    public DateTime? LockedDt     { get; set; }
    public int?      Rating       { get; set; }
    public string?   RatingNote   { get; set; }
    public int       DraftPending { get; set; }
    public bool      HasReply     { get; set; }
}

[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public class InquiryMsgDto
{
    public long      Id          { get; set; }
    public long      InquiryId   { get; set; }
    public string    SenderType  { get; set; } = "";
    public string?   SenderCd    { get; set; }
    public string?   SenderName  { get; set; }
    public string?   SenderRole  { get; set; }
    public string?   SenderColor { get; set; }   // màu nhãn phòng (Cài đặt trả lời)
    public string    MsgType     { get; set; } = "TEXT";
    public string?   Content     { get; set; }
    public bool      IsReadHr    { get; set; }
    public bool      IsReadEmp   { get; set; }
    public bool      IsDeleted   { get; set; }
    public DateTime  SentDt      { get; set; }
    public List<InquiryAttachDto> Attachments { get; set; } = new();
    public List<InquiryRefDto>    Refs        { get; set; } = new();
}

[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public class InquiryRefDto
{
    public long    Id       { get; set; }
    public string  RefType  { get; set; } = "";   // POLICY | GUIDE
    public long    RefId    { get; set; }
    public string? RefTitle { get; set; }
    public DateTime? ViewedDt { get; set; }   // người hỏi mở trích dẫn lần đầu (29/12/2026) — HR thấy "✓ Đã xem"
}

public class InquiryRefInfo
{
    public string RefType { get; set; } = "POLICY";
    public long   RefId   { get; set; }
    public string? RefTitle { get; set; }   // bài hướng dẫn hình trong code (GUIDE ≥ 2 tỷ) — HR_api không có bảng để tra tiêu đề
}

[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public class InquiryAttachDto
{
    public long    Id        { get; set; }
    public string  FileName  { get; set; } = "";
    public string  FilePath  { get; set; } = "";
    public string  FileType  { get; set; } = "";
    public string? MimeType  { get; set; }
    public long?   FileSize  { get; set; }
    public string? ThumbPath { get; set; }
    // Token ký sẵn cho GetFile (chỉ VIDEO cần — xem InquiryService.GetMessagesAsync) — video <video> tag
    // trong WKWebView có thể bị trình phát native (AVPlayer) gọi mạng riêng không mang cookie, cùng lớp
    // lỗi đã gặp ở training video (xem MaterialUrlTokenHelper.cs). Null với ảnh/file khác — vẫn chạy
    // qua cookie bình thường, không cần token.
    public long?   Exp { get; set; }
    public string? Sig { get; set; }
}

public class InquiryFileInfo
{
    public string  FileName  { get; set; } = "";
    public string  FilePath  { get; set; } = "";
    public string  FileType  { get; set; } = "IMAGE";
    public string? MimeType  { get; set; }
    public long?   FileSize  { get; set; }
    public string? ThumbPath { get; set; }
}

// ─── Response wrappers ───────────────────────────────────────────────────────

public class InquiryTopicsResponse
{
    public bool   success { get; set; }
    public string? message { get; set; }
    public List<InquiryTopicDto> data { get; set; } = new();
}

public class InquiryListResponse
{
    public bool   success  { get; set; }
    public string? message { get; set; }
    public List<InquiryListItemDto> data { get; set; } = new();
}

public class InquiryHrListResponse
{
    public bool   success     { get; set; }
    public string? message    { get; set; }
    public List<InquiryListItemDto> data { get; set; } = new();
    public int page           { get; set; }
    public int pageSize       { get; set; }
    public int total          { get; set; }
    public int totalPages     { get; set; }
    public int cntOpen           { get; set; }
    public int cntClosed         { get; set; }
    public int cntOpenUnassigned { get; set; }
    public int totalUnread       { get; set; }
}

public class InquiryMessagesResponse
{
    public bool   success  { get; set; }
    public string? message { get; set; }
    public InquiryListItemDto? inquiry  { get; set; }
    public List<InquiryMsgDto> messages { get; set; } = new();
}

public class InquiryCreateResponse
{
    public bool    success    { get; set; }
    public string? message    { get; set; }
    public long    inquiryId  { get; set; }
    public string? inquiryNo  { get; set; }
    // Chỉ có giá trị khi ChatType=ANON — mã tra cứu ngắn (KHÔNG phải INQUIRY_NO, vì INQUIRY_NO
    // dạng INQ-20260626-0038 đoán được) để NV xem lại hội thoại từ MÁY/TÀI KHOẢN BẤT KỲ, không cần
    // đúng thiết bị đã gửi (yêu cầu khách hàng 2026-11-04 — không liên kết thiết bị/tài khoản đăng
    // nhập với hồ sơ ẩn danh). Xem [[InquiryLookupByCodeResponse]].
    public string? accessCode { get; set; }
}

// Tra cứu hội thoại ẩn danh bằng mã (KHÔNG cần đúng thiết bị/trình duyệt đã gửi, KHÔNG dùng
// EMPCD/tài khoản đăng nhập để xác định — đúng yêu cầu khách hàng). Trả lại đúng AnonToken gốc để
// FE tự lưu vào localStorage máy đang tra cứu, từ đó toàn bộ luồng Chat/GetMessages/Rate/Close
// hiện có chạy y hệt như trên máy gốc, không cần sửa gì thêm ở các chỗ đó.
public class InquiryLookupByCodeResponse
{
    public bool    success    { get; set; }
    public string? message    { get; set; }
    public long    inquiryId  { get; set; }
    public string? anonToken  { get; set; }
}

public class InquirySendResponse
{
    public bool    success    { get; set; }
    public string? message    { get; set; }
    public long    msgId      { get; set; }
    public string? lockedBy   { get; set; }
    public bool    justLocked { get; set; }
}

public class InquiryActionResponse
{
    public bool    success  { get; set; }
    public string? message  { get; set; }
}

// ─── REPORT models ───────────────────────────────────────────────────────────

[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public class InquiryReportSummary
{
    public int     total         { get; set; }
    public int     cntOpen       { get; set; }
    public int     cntClosed     { get; set; }
    public int     cntDirect     { get; set; }
    public int     cntAnon       { get; set; }
    public int     cntSatisfied    { get; set; }
    public int     cntNormal       { get; set; }
    public int     cntNotSatisfied { get; set; }
    public int     cntUnrated      { get; set; }
    public double? avgRating     { get; set; }
    public double? avgMsg        { get; set; }
    public int     closedByHr    { get; set; }
    public int     closedByCsr   { get; set; }
    public int     closedByEmp   { get; set; }
    public int     closedByAdmin { get; set; }
    public double? avgHandleMin  { get; set; }
}

[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public class InquiryReportTopicRow
{
    public string  topicCd   { get; set; } = "";
    public string? topicName { get; set; }
    public string? color     { get; set; }
    public string? icon      { get; set; }
    public int     total     { get; set; }
    public int     cntOpen   { get; set; }
    public int     cntClosed { get; set; }
    public int     cntSatisfied    { get; set; }
    public int     cntNormal       { get; set; }
    public int     cntNotSatisfied { get; set; }
    public int     cntUnrated      { get; set; }
    public double? avgRating { get; set; }
}

[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public class InquiryReportHrRow
{
    public string? hrCd         { get; set; }
    public string? hrName       { get; set; }
    public int     handled      { get; set; }
    public int     cntClosed    { get; set; }
    public int     cntSatisfied    { get; set; }
    public int     cntNormal       { get; set; }
    public int     cntNotSatisfied { get; set; }
    public int     cntUnrated      { get; set; }
    public double? avgRating    { get; set; }
    public double? avgHandleMin { get; set; }
}

public class InquiryReportResponse
{
    public bool                        success  { get; set; }
    public string?                     message  { get; set; }
    public string?                     from     { get; set; }
    public string?                     to       { get; set; }
    public InquiryReportSummary?       summary  { get; set; }
    public List<InquiryReportTopicRow> byTopic  { get; set; } = new();
    public List<InquiryReportHrRow>    byHr     { get; set; } = new();
}

[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public class InquiryReportRawRow
{
    public long      id             { get; set; }
    public string    inquiryNo      { get; set; } = "";
    public string?   subject        { get; set; }
    public string?   topicName      { get; set; }
    public string    chatType       { get; set; } = "";
    public string    status         { get; set; } = "";
    public DateTime? instDt         { get; set; }
    public DateTime? closedDt       { get; set; }
    public string?   closedByName   { get; set; }
    public string?   closedByType   { get; set; }
    public string?   closeNote      { get; set; }
    public string?   empCd          { get; set; }
    public string?   empDisplay     { get; set; }
    public string?   deptName       { get; set; }
    public string?   lineName       { get; set; }
    public string?   workName       { get; set; }
    public string?   firstMsg       { get; set; }
    public int       msgCount       { get; set; }
    public string?   assignedName   { get; set; }
    public string?   assignedTo     { get; set; }
    public string?   lastHandlerMsg { get; set; }
    public double?   responseMin    { get; set; }
    public int?      rating         { get; set; }
    public string?   ratingNote     { get; set; }
    public int       hrMsgCount     { get; set; }
    public DateTime? deadlineDt     { get; set; }
    public string?   picName        { get; set; }
    public string?   reportType     { get; set; }
    public string?   severityName   { get; set; }
    public int       draftPending   { get; set; }
    public string?   sex            { get; set; }
}

public class InquiryReportRawResponse
{
    public bool                       success { get; set; }
    public string?                    message { get; set; }
    public string?                    from    { get; set; }
    public string?                    to      { get; set; }
    public List<InquiryReportRawRow>  data    { get; set; } = new();
}

// Tin nhắn cho sheet "Nội dung chat" khi xuất báo cáo (yêu cầu 2026-09-21)
[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public class InquiryReportMsgRow
{
    public long      inquiryId  { get; set; }
    public string    senderType { get; set; } = "";   // EMP | HR | SYS
    public string?   senderName { get; set; }
    public string    msgType    { get; set; } = "TEXT";
    public string?   content    { get; set; }
    public DateTime? sentDt     { get; set; }
    public string?   senderDept { get; set; }   // phòng người trả lời (HR/CSR/GA/Canteen…)
}

public class InquiryReportMessagesResponse
{
    public bool                        success { get; set; }
    public string?                     message { get; set; }
    public List<InquiryReportMsgRow>   data    { get; set; } = new();
}
