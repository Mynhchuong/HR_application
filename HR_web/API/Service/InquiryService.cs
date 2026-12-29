using HR_web.Helpers;
using HR_web.Models.Inquiry;
using Newtonsoft.Json;

namespace HR_web.API.Service;

public class InquiryService
{
    private readonly ApiService _api;
    private readonly IConfiguration _config;

    public InquiryService(ApiService api, IConfiguration config)
    {
        _api = api;
        _config = config;
    }

    // GET /apiHR/Inquiry/topics
    public async Task<InquiryTopicsResponse> GetTopicsAsync()
    {
        try
        {
            var res = await _api.GetAsync_Raw("Inquiry/topics");
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<InquiryTopicsResponse>(await res.Content.ReadAsStringAsync())
                       ?? new InquiryTopicsResponse { success = false };
            return new InquiryTopicsResponse { success = false, message = "Lỗi kết nối API" };
        }
        catch (Exception ex) { return new InquiryTopicsResponse { success = false, message = ex.Message }; }
    }

    // POST /apiHR/Inquiry/create
    public async Task<InquiryCreateResponse> CreateAsync(
        string  chatType,  string  topicCd,  string? subject,
        string? empCd,     string? anonToken, string  content, string? reportType = null)
    {
        try
        {
            var payload = new { chatType, topicCd, subject, empCd, anonToken, content, reportType };
            var res = await _api.PostAsync("Inquiry/create", payload);
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<InquiryCreateResponse>(await res.Content.ReadAsStringAsync())
                       ?? new InquiryCreateResponse { success = false, message = "Lỗi parse response" };
            return new InquiryCreateResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new InquiryCreateResponse { success = false, message = ex.Message }; }
    }

    // POST /apiHR/Inquiry/lookup-by-code — tra cứu hội thoại ẩn danh bằng mã, không cần đúng
    // thiết bị/trình duyệt đã gửi, không dùng EMPCD đăng nhập để xác định (yêu cầu khách hàng 2026-11-04).
    public async Task<InquiryLookupByCodeResponse> LookupByCodeAsync(string code)
    {
        try
        {
            var res = await _api.PostAsync("Inquiry/lookup-by-code", new { code });
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<InquiryLookupByCodeResponse>(await res.Content.ReadAsStringAsync())
                       ?? new InquiryLookupByCodeResponse { success = false, message = "Lỗi parse response" };
            return new InquiryLookupByCodeResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new InquiryLookupByCodeResponse { success = false, message = ex.Message }; }
    }

    // GET /apiHR/Inquiry/my?empCd=
    public async Task<InquiryListResponse> GetMyListAsync(string empCd)
    {
        try
        {
            var res = await _api.GetAsync_Raw("Inquiry/my", $"empCd={Uri.EscapeDataString(empCd)}");
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<InquiryListResponse>(await res.Content.ReadAsStringAsync())
                       ?? new InquiryListResponse { success = false };
            return new InquiryListResponse { success = false, message = "Lỗi kết nối API" };
        }
        catch (Exception ex) { return new InquiryListResponse { success = false, message = ex.Message }; }
    }

    // GET /apiHR/Inquiry/anon?token=
    public async Task<InquiryListResponse> GetAnonListAsync(string token)
    {
        try
        {
            var res = await _api.GetAsync_Raw("Inquiry/anon", $"token={Uri.EscapeDataString(token)}");
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<InquiryListResponse>(await res.Content.ReadAsStringAsync())
                       ?? new InquiryListResponse { success = false };
            return new InquiryListResponse { success = false, message = "Lỗi kết nối API" };
        }
        catch (Exception ex) { return new InquiryListResponse { success = false, message = ex.Message }; }
    }

    // GET /apiHR/Inquiry/messages?id=&afterMsgId=
    public async Task<InquiryMessagesResponse> GetMessagesAsync(long id, long afterMsgId = 0)
    {
        try
        {
            var res = await _api.GetAsync_Raw("Inquiry/messages", $"id={id}&afterMsgId={afterMsgId}");
            if (res?.IsSuccessStatusCode == true)
            {
                var result = JsonConvert.DeserializeObject<InquiryMessagesResponse>(await res.Content.ReadAsStringAsync())
                             ?? new InquiryMessagesResponse { success = false };
                SignVideoAttachments(result);
                return result;
            }
            return new InquiryMessagesResponse { success = false, message = "Lỗi kết nối API" };
        }
        catch (Exception ex) { return new InquiryMessagesResponse { success = false, message = ex.Message }; }
    }

    // Ký token cho FilePath của mọi attachment VIDEO (24h, trùng pattern MaterialUrlTokenHelper đã
    // dùng cho training video) — GetFile vẫn chạy qua cookie bình thường cho ảnh/file khác.
    private void SignVideoAttachments(InquiryMessagesResponse result)
    {
        var secret = _config["MaterialTokenSecret"];
        if (string.IsNullOrEmpty(secret)) return;

        long exp = DateTimeOffset.UtcNow.AddHours(24).ToUnixTimeSeconds();
        foreach (var msg in result.messages)
        {
            foreach (var att in msg.Attachments)
            {
                if (att.FileType != "VIDEO" || string.IsNullOrEmpty(att.FilePath)) continue;
                att.Exp = exp;
                att.Sig = MaterialUrlTokenHelper.Sign(att.FilePath, "", exp, secret);
            }
        }
    }

    // POST /apiHR/Inquiry/send
    public async Task<InquirySendResponse> SendAsync(
        long    inquiryId,  string? empCd,      string? anonToken,
        string  senderType, string? senderName,  string? content,
        List<InquiryFileInfo>? files = null,
        List<InquiryRefInfo>?  refs  = null,
        string? assignedName = null,
        bool    skipLockCheck = false,
        string? senderDept = null,
        bool    noLock = false)
    {
        try
        {
            var payload = new
            {
                inquiryId, empCd, anonToken,
                senderType, senderName, assignedName, content, skipLockCheck, senderDept, noLock,
                files = files ?? new List<InquiryFileInfo>(),
                refs  = refs  ?? new List<InquiryRefInfo>()
            };
            var res = await _api.PostAsync("Inquiry/send", payload);
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<InquirySendResponse>(await res.Content.ReadAsStringAsync())
                       ?? new InquirySendResponse { success = false, message = "Lỗi parse response" };
            return new InquirySendResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new InquirySendResponse { success = false, message = ex.Message }; }
    }

    // GET /apiHR/Inquiry/search-refs
    public async Task<string> SearchRefsRawAsync(string type, string? q, long inquiryId = 0)
    {
        try
        {
            var qs  = $"Inquiry/search-refs?type={Uri.EscapeDataString(type)}&q={Uri.EscapeDataString(q ?? "")}&inquiryId={inquiryId}";
            var res = await _api.GetRawAsync(qs);
            if (res?.IsSuccessStatusCode == true)
                return await res.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối server\"}";
        }
        catch (Exception ex) { return "{\"success\":false,\"message\":\"" + ex.Message.Replace("\"","'") + "\"}"; }
    }

    // Câu trả lời mẫu (yêu cầu HR 2026-09-12) — passthrough raw JSON, giống SearchRefsRawAsync.
    // role: RoleName người đang chat (yêu cầu 2026-09-21) — lọc mẫu đúng HR/Admin/CSR, tránh lẫn nhau.
    public Task<string> CannedRepliesRawAsync(string? q, string? role = null)
        => GetInquiryRawAsync($"Inquiry/canned-replies?q={Uri.EscapeDataString(q ?? "")}&role={Uri.EscapeDataString(role ?? "")}");

    public Task<string> CannedRepliesAdminRawAsync(string? actorEmpcd)
        => GetInquiryRawAsync($"Inquiry/admin/canned-replies?actor_empcd={Uri.EscapeDataString(actorEmpcd ?? "")}");

    public Task<string> CannedReplySaveRawAsync(object payload) => PostInquiryRawAsync("Inquiry/admin/canned-replies/save", payload);
    public Task<string> CannedReplyDeleteRawAsync(object payload) => PostInquiryRawAsync("Inquiry/admin/canned-replies/delete", payload);

    private async Task<string> GetInquiryRawAsync(string qs)
    {
        try
        {
            var res = await _api.GetRawAsync(qs);
            if (res?.IsSuccessStatusCode == true)
                return await res.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối server\"}";
        }
        catch (Exception ex) { return "{\"success\":false,\"message\":\"" + ex.Message.Replace("\"", "'") + "\"}"; }
    }

    private async Task<string> PostInquiryRawAsync(string endpoint, object payload)
    {
        try
        {
            var res = await _api.PostAsync(endpoint, payload);
            if (res?.IsSuccessStatusCode == true)
                return await res.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối server\"}";
        }
        catch (Exception ex) { return "{\"success\":false,\"message\":\"" + ex.Message.Replace("\"", "'") + "\"}"; }
    }

    // POST /apiHR/Inquiry/mark-read
    // viewerEmpcd: mã NV người đang xem (khi readerType=HR) — CSR/HR/Admin xem chung 1 hội thoại
    // nhưng "đã đọc" phải tính riêng cho từng người (bug 2026-09-10).
    public async Task<InquiryActionResponse> MarkReadAsync(long inquiryId, string readerType, string? anonToken = null, string? viewerEmpcd = null)
    {
        try
        {
            var payload = new { inquiryId, readerType, anonToken, viewerEmpcd };
            var res = await _api.PostAsync("Inquiry/mark-read", payload);
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<InquiryActionResponse>(await res.Content.ReadAsStringAsync())
                       ?? new InquiryActionResponse { success = false };
            return new InquiryActionResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new InquiryActionResponse { success = false, message = ex.Message }; }
    }

    // POST /apiHR/Inquiry/ref-viewed — người hỏi mở trích dẫn (API tự kiểm đúng chủ hội thoại)
    public async Task<string> RefViewedRawAsync(long refRowId, long inquiryId, string? empCd, string? anonToken)
    {
        try
        {
            var res = await _api.PostAsync("Inquiry/ref-viewed", new { refRowId, inquiryId, empCd, anonToken });
            return res?.IsSuccessStatusCode == true ? await res.Content.ReadAsStringAsync() : "{\"success\":false}";
        }
        catch { return "{\"success\":false}"; }
    }

    // POST /apiHR/Inquiry/recall
    public async Task<InquiryActionResponse> RecallAsync(long msgId, string senderType, string? empCd, string? anonToken)
    {
        try
        {
            var payload = new { msgId, senderType, empCd, anonToken };
            var res = await _api.PostAsync("Inquiry/recall", payload);
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<InquiryActionResponse>(await res.Content.ReadAsStringAsync())
                       ?? new InquiryActionResponse { success = false };
            return new InquiryActionResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new InquiryActionResponse { success = false, message = ex.Message }; }
    }

    // POST /apiHR/Inquiry/close
    public async Task<InquiryActionResponse> CloseAsync(
        long    inquiryId,  string? empCd,      string? anonToken,
        string  closerType, string? closerName,  string? closeNote)
    {
        try
        {
            var payload = new { inquiryId, empCd, anonToken, closerType, closerName, closeNote };
            var res = await _api.PostAsync("Inquiry/close", payload);
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<InquiryActionResponse>(await res.Content.ReadAsStringAsync())
                       ?? new InquiryActionResponse { success = false };
            return new InquiryActionResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new InquiryActionResponse { success = false, message = ex.Message }; }
    }

    // POST /apiHR/Inquiry/bulk-close — HR/CSR tự đóng hàng loạt (upload Excel danh sách ID chat)
    public Task<string> BulkCloseRawAsync(object payload) => PostInquiryRawAsync("Inquiry/bulk-close", payload);

    // POST /apiHR/Inquiry/unlock  — chỉ Admin
    public async Task<InquiryActionResponse> UnlockAsync(long inquiryId, string adminEmpCd, string adminName)
    {
        try
        {
            var payload = new { inquiryId, adminEmpCd, adminName };
            var res = await _api.PostAsync("Inquiry/unlock", payload);
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<InquiryActionResponse>(await res.Content.ReadAsStringAsync())
                       ?? new InquiryActionResponse { success = false };
            return new InquiryActionResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new InquiryActionResponse { success = false, message = ex.Message }; }
    }

    // GET /apiHR/Inquiry/hr-list
    // viewerEmpcd: mã NV người đang xem — tính badge "chưa đọc" riêng cho người này (bug 2026-09-10:
    // trước đây dùng chung 1 cờ, 1 người mở hội thoại là tắt badge cho mọi CSR/HR/Admin khác).
    public async Task<InquiryHrListResponse> GetHrListAsync(
        string? status     = null,
        string? topicCd    = null,
        string? chatType   = null,
        string? assignedTo = null,
        string? search     = null,
        string? sort       = null,
        string? viewerEmpcd = null,
        int     page       = 1,
        int     pageSize   = 30,
        string? picRoles   = null,
        string? draftPending = null)
    {
        try
        {
            var q = new List<string>();
            if (draftPending == "1")                q.Add("draftPending=1");
            if (picRoles != null)                   q.Add($"picRoles={Uri.EscapeDataString(picRoles.Length == 0 ? "-" : picRoles)}");   // rỗng → "-" (không phòng nào) để API không hiểu nhầm là "không giới hạn"
            if (!string.IsNullOrEmpty(status))      q.Add($"status={Uri.EscapeDataString(status)}");
            if (!string.IsNullOrEmpty(topicCd))     q.Add($"topicCd={Uri.EscapeDataString(topicCd)}");
            if (!string.IsNullOrEmpty(chatType))    q.Add($"chatType={Uri.EscapeDataString(chatType)}");
            if (!string.IsNullOrEmpty(assignedTo))  q.Add($"assignedTo={Uri.EscapeDataString(assignedTo)}");
            if (!string.IsNullOrEmpty(search))      q.Add($"search={Uri.EscapeDataString(search)}");
            if (!string.IsNullOrEmpty(sort))        q.Add($"sort={Uri.EscapeDataString(sort)}");
            if (!string.IsNullOrEmpty(viewerEmpcd)) q.Add($"viewerEmpcd={Uri.EscapeDataString(viewerEmpcd)}");
            q.Add($"page={page}");
            q.Add($"pageSize={pageSize}");
            var res = await _api.GetAsync_Raw("Inquiry/hr-list", string.Join("&", q));
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<InquiryHrListResponse>(await res.Content.ReadAsStringAsync())
                       ?? new InquiryHrListResponse { success = false };
            return new InquiryHrListResponse { success = false, message = "Lỗi kết nối API" };
        }
        catch (Exception ex) { return new InquiryHrListResponse { success = false, message = ex.Message }; }
    }

    // GET /apiHR/Inquiry/report?from=YYYY-MM-DD&to=YYYY-MM-DD
    public async Task<InquiryReportResponse> GetReportAsync(string? from, string? to)
    {
        try
        {
            var q = new List<string>();
            if (!string.IsNullOrEmpty(from)) q.Add($"from={Uri.EscapeDataString(from)}");
            if (!string.IsNullOrEmpty(to))   q.Add($"to={Uri.EscapeDataString(to)}");
            var res = await _api.GetAsync_Raw("Inquiry/report", string.Join("&", q));
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<InquiryReportResponse>(await res.Content.ReadAsStringAsync())
                       ?? new InquiryReportResponse { success = false };
            return new InquiryReportResponse { success = false, message = "Lỗi kết nối API" };
        }
        catch (Exception ex) { return new InquiryReportResponse { success = false, message = ex.Message }; }
    }

    // GET /apiHR/Inquiry/report-raw?from=YYYY-MM-DD&to=YYYY-MM-DD
    public async Task<InquiryReportRawResponse> GetReportRawAsync(string? from, string? to)
    {
        try
        {
            var q = new List<string>();
            if (!string.IsNullOrEmpty(from)) q.Add($"from={Uri.EscapeDataString(from)}");
            if (!string.IsNullOrEmpty(to))   q.Add($"to={Uri.EscapeDataString(to)}");
            var res = await _api.GetAsync_Raw("Inquiry/report-raw", string.Join("&", q));
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<InquiryReportRawResponse>(await res.Content.ReadAsStringAsync())
                       ?? new InquiryReportRawResponse { success = false };
            return new InquiryReportRawResponse { success = false, message = "Lỗi kết nối API" };
        }
        catch (Exception ex) { return new InquiryReportRawResponse { success = false, message = ex.Message }; }
    }

    // GET /apiHR/Inquiry/report-messages?from=YYYY-MM-DD&to=YYYY-MM-DD — toàn bộ tin nhắn trong
    // khoảng ngày, dùng cho sheet "Nội dung chat" khi xuất Excel báo cáo (yêu cầu 2026-09-21).
    public async Task<InquiryReportMessagesResponse> GetReportMessagesAsync(string? from, string? to)
    {
        try
        {
            var q = new List<string>();
            if (!string.IsNullOrEmpty(from)) q.Add($"from={Uri.EscapeDataString(from)}");
            if (!string.IsNullOrEmpty(to))   q.Add($"to={Uri.EscapeDataString(to)}");
            var res = await _api.GetAsync_Raw("Inquiry/report-messages", string.Join("&", q));
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<InquiryReportMessagesResponse>(await res.Content.ReadAsStringAsync())
                       ?? new InquiryReportMessagesResponse { success = false };
            return new InquiryReportMessagesResponse { success = false, message = "Lỗi kết nối API" };
        }
        catch (Exception ex) { return new InquiryReportMessagesResponse { success = false, message = ex.Message }; }
    }

    // POST /apiHR/Inquiry/rate
    public async Task<InquiryActionResponse> RateAsync(
        long    inquiryId, string? empCd, string? anonToken,
        int     rating,    string? ratingNote)
    {
        try
        {
            var payload = new { inquiryId, empCd, anonToken, rating, ratingNote };
            var res = await _api.PostAsync("Inquiry/rate", payload);
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<InquiryActionResponse>(await res.Content.ReadAsStringAsync())
                       ?? new InquiryActionResponse { success = false };
            return new InquiryActionResponse { success = false, message = "Lỗi kết nối server" };
        }
        catch (Exception ex) { return new InquiryActionResponse { success = false, message = ex.Message }; }
    }

    // ─── Admin: Topic management ────────────────────────────────────────────────

    public async Task<InquiryTopicsResponse> GetAdminTopicsAsync()
    {
        try
        {
            var res = await _api.GetAsync_Raw("Inquiry/admin/topics");
            if (res?.IsSuccessStatusCode == true)
                return JsonConvert.DeserializeObject<InquiryTopicsResponse>(await res.Content.ReadAsStringAsync())
                       ?? new InquiryTopicsResponse { success = false };
            return new InquiryTopicsResponse { success = false, message = "Lỗi kết nối API" };
        }
        catch (Exception ex) { return new InquiryTopicsResponse { success = false, message = ex.Message }; }
    }

    public async Task<string> SaveTopicRawAsync(object payload, string? topicCd = null)
    {
        try
        {
            HttpResponseMessage? res = string.IsNullOrEmpty(topicCd)
                ? await _api.PostAsync("Inquiry/admin/topics", payload)
                : await _api.PutAsync_Raw($"Inquiry/admin/topics/{Uri.EscapeDataString(topicCd)}", payload);
            if (res?.IsSuccessStatusCode == true)
                return await res.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối server\"}";
        }
        catch (Exception ex) { return "{\"success\":false,\"message\":\"" + ex.Message.Replace("\"","'") + "\"}"; }
    }

    public async Task<string> ToggleTopicRawAsync(string topicCd, bool isActive, string? updtId)
    {
        try
        {
            var payload = new { isActive, updtId };
            var res = await _api.PostAsync($"Inquiry/admin/topics/{Uri.EscapeDataString(topicCd)}/toggle", payload);
            if (res?.IsSuccessStatusCode == true)
                return await res.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối server\"}";
        }
        catch (Exception ex) { return "{\"success\":false,\"message\":\"" + ex.Message.Replace("\"","'") + "\"}"; }
    }

    // ── Catalog Grievance: danh sách mức độ, phòng ban PIC, chi tiết/phân loại case (CSR) ──
    private async Task<string> GetRawOrFailAsync(string path, string? query = null)
    {
        try
        {
            var res = await _api.GetAsync_Raw(path, query ?? "");
            if (res?.IsSuccessStatusCode == true) return await res.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối server\"}";
        }
        catch (Exception ex) { return "{\"success\":false,\"message\":\"" + ex.Message.Replace("\"","'") + "\"}"; }
    }

    public Task<string> GetSeveritiesRawAsync()          => GetRawOrFailAsync("Inquiry/admin/severities");
    public Task<string> GetPicDeptRolesRawAsync()        => GetRawOrFailAsync("Inquiry/admin/dept-roles");
    public Task<string> GetCaseInfoRawAsync(long id)     => GetRawOrFailAsync($"Inquiry/{id}/case-info");
    public Task<string> GetRemindToRawAsync()            => GetRawOrFailAsync("Inquiry/admin/remind-to");
    public Task<string> GetReminderPreviewRawAsync()     => GetRawOrFailAsync("Inquiry/admin/reminder/preview");
    public Task<string> GetTriageQueueRawAsync(string query) => GetRawOrFailAsync("Inquiry/triage/queue", query);
    public Task<string> TriageConfirmRawAsync(object payload) => DraftPostRawAsync("Inquiry/triage/confirm", payload);
    public Task<string> GetRepeatDetailRawAsync(string? from, string? to, int min = 2, bool sameTopic = true)
        => GetRawOrFailAsync("Inquiry/dashboard/repeat",
            $"from={Uri.EscapeDataString(from ?? "")}&to={Uri.EscapeDataString(to ?? "")}&min={min}&same_topic={(sameTopic ? "true" : "false")}");
    public Task<string> GetDashboardRawAsync(string? from, string? to)
        => GetRawOrFailAsync("Inquiry/dashboard", $"from={Uri.EscapeDataString(from ?? "")}&to={Uri.EscapeDataString(to ?? "")}");

    public async Task<string> SaveRemindToRawAsync(object payload)
    {
        try
        {
            var res = await _api.PutAsync_Raw("Inquiry/admin/remind-to", payload);
            if (res?.IsSuccessStatusCode == true) return await res.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối server\"}";
        }
        catch (Exception ex) { return "{\"success\":false,\"message\":\"" + ex.Message.Replace("\"","'") + "\"}"; }
    }

    public async Task<string> UpdateCaseInfoRawAsync(long id, object payload)
    {
        try
        {
            var res = await _api.PutAsync_Raw($"Inquiry/{id}/case-info", payload);
            if (res?.IsSuccessStatusCode == true) return await res.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối server\"}";
        }
        catch (Exception ex) { return "{\"success\":false,\"message\":\"" + ex.Message.Replace("\"","'") + "\"}"; }
    }

    // ── Nhiều phòng cùng trả lời + cài đặt duyệt theo phòng (API: InquiryCoopController, 2026-11-25) ──
    public Task<string> GetReplyCfgRawAsync()               => GetRawOrFailAsync("Inquiry/reply-cfg");
    // Bản có hạn chờ ngắn — dùng trên đường render MỌI trang (_Layout / menu qua InquiryReplyDepts): API treo thì không kéo cả web chờ 300 giây
    public async Task<string> GetReplyCfgRawAsync(TimeSpan timeout)
    {
        try
        {
            var res = await _api.GetAsync_Raw("Inquiry/reply-cfg", "", timeout);
            if (res?.IsSuccessStatusCode == true) return await res.Content.ReadAsStringAsync();
        }
        catch { }
        return "{\"success\":false,\"message\":\"Lỗi kết nối server\"}";
    }
    public Task<string> GetCoopRawAsync(long inquiryId)     => GetRawOrFailAsync($"Inquiry/{inquiryId}/coop");
    public Task<string> GetPendingCoopRawAsync()            => GetRawOrFailAsync("Inquiry/coop/pending");
    public Task<string> AddCoopRawAsync(long inquiryId, object payload) => DraftPostRawAsync($"Inquiry/{inquiryId}/coop", payload);
    public Task<string> DecideCoopRawAsync(long coopId, object payload) => DraftPostRawAsync($"Inquiry/coop/{coopId}/decide", payload);
    public Task<string> RemoveCoopRawAsync(long coopId, object payload) => DraftPostRawAsync($"Inquiry/coop/{coopId}/remove", payload);

    public async Task<string> SaveReplyCfgRawAsync(object payload)
    {
        try
        {
            var res = await _api.PutAsync_Raw("Inquiry/reply-cfg", payload);
            if (res?.IsSuccessStatusCode == true) return await res.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối server\"}";
        }
        catch (Exception ex) { return "{\"success\":false,\"message\":\"" + ex.Message.Replace("\"","'") + "\"}"; }
    }

    // ── Bản nháp trả lời HR/GA chờ CSR duyệt (API: Inquiry/draft/*) ──────────────────────────
    public Task<string> GetDraftsRawAsync(long inquiryId) => GetRawOrFailAsync($"Inquiry/{inquiryId}/drafts");

    public async Task<string> DraftPostRawAsync(string path, object payload)
    {
        try
        {
            var res = await _api.PostAsync(path, payload);
            if (res?.IsSuccessStatusCode == true) return await res.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối server\"}";
        }
        catch (Exception ex) { return "{\"success\":false,\"message\":\"" + ex.Message.Replace("\"","'") + "\"}"; }
    }

    public async Task<string> DeleteTopicRawAsync(string topicCd)
    {
        try
        {
            var res = await _api.DeleteAsync_Raw($"Inquiry/admin/topics/{Uri.EscapeDataString(topicCd)}");
            if (res?.IsSuccessStatusCode == true)
                return await res.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối server\"}";
        }
        catch (Exception ex) { return "{\"success\":false,\"message\":\"" + ex.Message.Replace("\"","'") + "\"}"; }
    }

    public async Task<string> DeleteConversationRawAsync(long id)
    {
        try
        {
            var res = await _api.DeleteAsync_Raw($"Inquiry/admin/{id}");
            if (res?.IsSuccessStatusCode == true)
                return await res.Content.ReadAsStringAsync();
            return "{\"success\":false,\"message\":\"Lỗi kết nối server\"}";
        }
        catch (Exception ex) { return "{\"success\":false,\"message\":\"" + ex.Message.Replace("\"","'") + "\"}"; }
    }
}
