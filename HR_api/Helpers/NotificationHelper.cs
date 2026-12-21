using Oracle.ManagedDataAccess.Client;
using HR_api.Data;
using HR_api.Models.Notification;
using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Google.Apis.Auth.OAuth2;

namespace HR_api.Helpers;

public class NotificationHelper
{
    private readonly OracleService _oracleService;
    private readonly IConfiguration _config;
    private static volatile bool _firebaseInitialized = false;
    private static readonly object _fbLock = new();

    // Template cache — reload sau 10 phút hoặc khi có thay đổi
    private static Dictionary<string, NotiTemplateModel> _templateCache = new();
    private static DateTime _templateCacheTime = DateTime.MinValue;
    private static readonly SemaphoreSlim _cacheLock = new(1, 1);
    private const int CacheMinutes = 10;

    public NotificationHelper(OracleService oracleService, IConfiguration config)
    {
        _oracleService = oracleService;
        _config = config;
        EnsureFirebaseInitialized();
    }

    private void EnsureFirebaseInitialized()
    {
        if (_firebaseInitialized) return;
        lock (_fbLock)
        {
            if (_firebaseInitialized) return;
            try
            {
                var keyPath = _config["Firebase:ServiceAccountKeyPath"];
                if (!string.IsNullOrEmpty(keyPath) && File.Exists(keyPath))
                {
                    if (FirebaseApp.DefaultInstance == null)
                    {
                        FirebaseApp.Create(new AppOptions
                        {
                            Credential = GoogleCredential.FromFile(keyPath)
                        });
                    }
                    _firebaseInitialized = true;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Firebase] Init failed: {ex.Message}");
            }
        }
    }

    // ============================================================
    // TEMPLATE CACHE
    // ============================================================
    public static void InvalidateTemplateCache() => _templateCacheTime = DateTime.MinValue;

    private async Task<Dictionary<string, NotiTemplateModel>> GetTemplateCacheAsync()
    {
        if ((DateTime.UtcNow - _templateCacheTime).TotalMinutes < CacheMinutes)
            return _templateCache;

        await _cacheLock.WaitAsync();
        try
        {
            if ((DateTime.UtcNow - _templateCacheTime).TotalMinutes < CacheMinutes)
                return _templateCache;

            const string sql = @"
                SELECT ID, TEMPLATE_KEY, TITLE_VI, BODY_VI, TITLE_EN, BODY_EN, IS_ACTIVE
                FROM HRMS.HR_NOTI_TEMPLATES WHERE IS_ACTIVE = 1";

            var list = await _oracleService.ExecuteQueryAsync(sql, r => new NotiTemplateModel
            {
                ID           = Convert.ToInt32(r["ID"]),
                TEMPLATE_KEY = r["TEMPLATE_KEY"]?.ToString() ?? "",
                TITLE_VI     = r["TITLE_VI"]?.ToString()     ?? "",
                BODY_VI      = r["BODY_VI"]?.ToString()      ?? "",
                TITLE_EN     = r["TITLE_EN"]?.ToString(),
                BODY_EN      = r["BODY_EN"]?.ToString(),
            });

            _templateCache    = list.ToDictionary(t => t.TEMPLATE_KEY, t => t);
            _templateCacheTime = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[NotificationHelper] Template cache error: {ex.Message}");
        }
        finally { _cacheLock.Release(); }

        return _templateCache;
    }

    // Lấy template theo key, điền placeholder, trả (titleVI, bodyVI, titleEN, bodyEN)
    //
    // placeholdersEn: bộ giá trị RIÊNG cho bản tiếng Anh. Để null thì bản EN dùng chung
    // placeholders như trước (mọi chỗ gọi cũ không phải sửa). Cần cho trường hợp giá trị nhúng
    // vào template vốn là tiếng Việt — vd tên bản tin: bản EN phải nhét TITLE_EN, nếu không
    // NV nước ngoài nhận câu tiếng Anh nhưng tên bài vẫn tiếng Việt (2026-11-12).
    public async Task<(string titleVi, string bodyVi, string? titleEn, string? bodyEn)>
        GetTemplateAsync(string key,
                         Dictionary<string, string>? placeholders = null,
                         Dictionary<string, string>? placeholdersEn = null)
    {
        var cache = await GetTemplateCacheAsync();
        if (!cache.TryGetValue(key, out var tmpl))
            return (key, key, null, null);

        string titleVi = tmpl.TITLE_VI;
        string bodyVi  = tmpl.BODY_VI;
        string? titleEn = tmpl.TITLE_EN;
        string? bodyEn  = tmpl.BODY_EN;

        if (placeholders != null)
        {
            foreach (var (ph, val) in placeholders)
            {
                titleVi = titleVi.Replace($"{{{ph}}}", val);
                bodyVi  = bodyVi.Replace($"{{{ph}}}", val);
            }
        }

        var phEn = placeholdersEn ?? placeholders;
        if (phEn != null)
        {
            foreach (var (ph, val) in phEn)
            {
                titleEn = titleEn?.Replace($"{{{ph}}}", val);
                bodyEn  = bodyEn?.Replace($"{{{ph}}}", val);
            }
        }
        return (titleVi, bodyVi, titleEn, bodyEn);
    }

    // Kiểm tra 1 loại thông báo có đang bật (IS_ACTIVE=1 tại /NotiTemplate/Index) hay không — dùng
    // làm công tắc tắt/mở thông báo khi đang dev/test tính năng mới, khỏi phải sửa code + deploy lại
    // mỗi lần. Gọi TRƯỚC khi build nội dung + gửi, không phải sau GetTemplateAsync (tránh gửi nội
    // dung rỗng/lỗi khi template bị tắt hoặc chưa được tạo).
    public async Task<bool> IsTemplateActiveAsync(string key)
    {
        var cache = await GetTemplateCacheAsync();
        return cache.ContainsKey(key);
    }

    // ============================================================
    // SAVE NOTIFICATION TO DB + FIRE FCM PUSH (fire-and-forget)
    // ============================================================
    public async Task<decimal> SendNotificationAsync(SendNotificationRequest model)
    {
        try
        {
            // Admin không nhận thông báo cá nhân (yêu cầu 2026-09-12; HR/CSR nhận lại từ 2026-11-18) — bỏ qua ngay từ
            // đầu, không insert vào HR_NOTIFICATIONS, để bảng đỡ phình vì họ hầu như không đọc.
            if (model.NOTI_TYPE == "EMPCD" && await IsNoNotiRoleAsync(model.TARGET_VAL))
                return 0;

            string sqlInsert = @"
                INSERT INTO HRMS.HR_NOTIFICATIONS
                    (TITLE, BODY, TITLE_EN, BODY_EN, NOTI_TYPE, TARGET_VAL, LINK_ACTION, CREATED_BY, CREATED_DATE)
                VALUES
                    (:TITLE, :BODY, :TITLE_EN, :BODY_EN, :NOTI_TYPE, :TARGET_VAL, :LINK_ACTION, :CREATED_BY, SYSDATE)
                RETURNING ID INTO :OUT_ID";

            var outIdParam = new OracleParameter("OUT_ID", OracleDbType.Decimal, System.Data.ParameterDirection.Output);

            await _oracleService.ExecuteNonQueryAsync(sqlInsert,
                new OracleParameter("TITLE",      model.TITLE),
                new OracleParameter("BODY",       model.BODY),
                new OracleParameter("TITLE_EN",   (object?)model.TITLE_EN ?? DBNull.Value),
                new OracleParameter("BODY_EN",    (object?)model.BODY_EN  ?? DBNull.Value),
                new OracleParameter("NOTI_TYPE",  model.NOTI_TYPE),
                new OracleParameter("TARGET_VAL", model.TARGET_VAL),
                new OracleParameter("LINK_ACTION",(object?)model.LINK_ACTION ?? DBNull.Value),
                new OracleParameter("CREATED_BY", (object?)model.CREATED_BY  ?? DBNull.Value),
                outIdParam);

            decimal notiId = outIdParam.Value is Oracle.ManagedDataAccess.Types.OracleDecimal od && !od.IsNull
                ? od.Value : 0;

            _ = Task.Run(() => SendFcmAsync(model, notiId));

            return notiId;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[NotificationHelper] SendNotificationAsync error: {ex.Message}");
            return -1;
        }
    }

    // Find all supervisor/deputy/manager/expat who manage requester's dept/line/work
    public async Task<List<string>> GetApproverEmpCdsAsync(string requesterEmpCd)
    {
        string sql = @"
            SELECT DISTINCT D.EMPCD
            FROM HRMS.HR_USERS_DEPT D
            JOIN HRMS.HR_USERS U ON U.EMPCD = D.EMPCD
            JOIN HRMS.HR_ROLES R ON R.ID = U.ROLE_ID
            WHERE R.ROLE_NAME IN ('Supervisor', 'DeputyManager', 'Manager', 'Expat')
              AND U.IS_ACTIVE = 1
              AND (D.DEPTCD, D.LINECD, D.WORKCD) IN (
                  SELECT EC.DEPTCD, EC.LINECD, EC.WORKCD
                  FROM HRMS.ECM100 EC
                  WHERE EC.EMPCD = :EMPCD AND ROWNUM = 1
              )";
        try
        {
            return await _oracleService.ExecuteQueryAsync(sql,
                r => r["EMPCD"]?.ToString() ?? "",
                new OracleParameter("EMPCD", requesterEmpCd));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[NotificationHelper] GetApproverEmpCdsAsync error: {ex.Message}");
            return new();
        }
    }

    public async Task SendFcmPublicAsync(SendNotificationRequest model, decimal? notiId = null) => await SendFcmAsync(model, notiId);

    // ─── FCM cho admin MULTI-target ──────────────────────────────
    public async Task SendFcmForMultiAsync(decimal notiId, SendMultiNotificationRequest model)
    {
        if (!_firebaseInitialized) return;
        try
        {
            // Resolve toàn bộ EMPCD đích từ targets
            HashSet<string> empCds = new();

            if (model.SEND_ALL_COMPANY || model.TARGETS.Count == 0)
            {
                // Toàn công ty — lấy hết EMPCD đang làm việc
                var allEmps = await _oracleService.ExecuteQueryAsync(@"
                    SELECT EMPCD FROM HRMS.ECM100
                    WHERE RETDAT IS NULL OR RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD')",
                    r => r["EMPCD"]?.ToString() ?? "");
                foreach (var e in allEmps) if (!string.IsNullOrEmpty(e)) empCds.Add(e);
            }
            else
            {
                foreach (var t in model.TARGETS)
                {
                    if (string.IsNullOrWhiteSpace(t.VAL)) continue;
                    string col = t.TYPE switch
                    {
                        "DEPT"  => "DEPTCD",
                        "LINE"  => "LINECD",
                        "WORK"  => "WORKCD",
                        "EMPCD" => "EMPCD",
                        _ => ""
                    };
                    if (string.IsNullOrEmpty(col)) continue;
                    var rows = await _oracleService.ExecuteQueryAsync(
                        $@"SELECT EMPCD FROM HRMS.ECM100
                           WHERE {col} = :V
                             AND (RETDAT IS NULL OR RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))",
                        r => r["EMPCD"]?.ToString() ?? "",
                        new OracleParameter("V", t.VAL));
                    foreach (var e in rows) if (!string.IsNullOrEmpty(e)) empCds.Add(e);
                }
            }

            if (empCds.Count == 0) return;

            // Người đã tắt nhận thông báo đẩy thì bỏ qua, TRỪ thông báo ưu tiên CAO (vẫn đẩy).
            var mutedFilter = await MutedFilterAsync(model.PRIORITY, "EMPCD");

            // Lấy tokens cho EMPCDs (batch IN clause Oracle giới hạn 1000 → chia chunk)
            var tokens = new List<string>();
            foreach (var batch in empCds.Chunk(900))
            {
                var inClause = string.Join(",", batch.Select((_, i) => $":E{i}"));
                var parms = batch.Select((e, i) => new OracleParameter($"E{i}", e)).ToArray();
                var ts = await _oracleService.ExecuteQueryAsync(
                    $"SELECT TOKEN FROM HRMS.HR_USER_TOKENS WHERE EMPCD IN ({inClause}){mutedFilter}",
                    r => r["TOKEN"]?.ToString() ?? "",
                    parms);
                tokens.AddRange(ts.Where(t => !string.IsNullOrEmpty(t)));
            }

            if (tokens.Count == 0) return;

            var data = new Dictionary<string, string>();
            if (!string.IsNullOrEmpty(model.LINK_ACTION)) data["link_action"] = model.LINK_ACTION;
            if (!string.IsNullOrEmpty(model.PRIORITY))   data["priority"]    = model.PRIORITY!;
            if (!string.IsNullOrEmpty(model.SOURCE))     data["source"]      = model.SOURCE!;
            // KHÔNG có "target" ở đường gửi nhiều người: lần gửi này ứng với NHIỀU đích
            // (SendMultiNotificationRequest.TARGETS là 1 danh sách, không có 1 TARGET_VAL duy nhất).
            // Các thông báo cần id cụ thể (bản tin, phiếu khảo sát) đều đi đường gửi đơn lẻ bên dưới.
            data["noti_id"] = decimal.Truncate(notiId).ToString("0", System.Globalization.CultureInfo.InvariantCulture);

            foreach (var batch in tokens.Chunk(500))
            {
                var message = new MulticastMessage
                {
                    Notification = new Notification { Title = model.TITLE, Body = model.BODY },
                    Data   = data,
                    Tokens = batch.ToList(),
                    Android = new AndroidConfig
                    {
                        Priority = Priority.High,
                        Notification = new AndroidNotification
                        {
                            ChannelId = "mysamho_noti",
                            Sound     = "default"
                        }
                    },
                    Apns = new ApnsConfig { Aps = new Aps { Sound = "default" } }
                };
                await FirebaseMessaging.DefaultInstance.SendEachForMulticastAsync(message);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[NotificationHelper] SendFcmForMultiAsync error: {ex.Message}");
        }
    }

    private async Task SendFcmAsync(SendNotificationRequest model, decimal? notiId = null)
    {
        if (!_firebaseInitialized) return;
        try
        {
            var tokens = await GetTokensForTargetAsync(model.NOTI_TYPE, model.TARGET_VAL, model.PRIORITY);
            if (tokens.Count == 0) return;

            // Dùng EN nếu người nhận là Expat và EN content có sẵn
            string title = model.TITLE;
            string body  = model.BODY;
            if (model.NOTI_TYPE == "EMPCD"
                && !string.IsNullOrEmpty(model.TITLE_EN)
                && !string.IsNullOrEmpty(model.TARGET_VAL)
                && await IsExpatAsync(model.TARGET_VAL))
            {
                title = model.TITLE_EN;
                body  = model.BODY_EN ?? model.BODY;
            }

            // Badge trên icon app: CHỈ tính được khi thông báo gửi tới đúng 1 người (NOTI_TYPE=EMPCD)
            // — badge là số riêng của từng người. Thông báo tới cả công ty/phòng/tổ dùng chung 1 lần
            // gửi cho hàng nghìn token nên không thể gắn số riêng; app tự chỉnh lại badge khi mở
            // (xem WidgetBridge.refreshBadge bên iOS). Thông báo đã lưu DB TRƯỚC khi gửi nên số này
            // đã bao gồm cả cái vừa tạo.
            int? badge = null;
            if (model.NOTI_TYPE == "EMPCD" && !string.IsNullOrEmpty(model.TARGET_VAL))
                badge = await BadgeCountAsync(model.TARGET_VAL);

            // noti_id để app mở đúng thông báo vừa bấm (/Notification?open={id}) — trước đây thiếu ở đường gửi đơn lẻ.
            Dictionary<string, string>? data = null;
            if (!string.IsNullOrEmpty(model.LINK_ACTION))
            {
                data = new Dictionary<string, string> { { "link_action", model.LINK_ACTION } };
                if (!string.IsNullOrEmpty(model.TARGET_VAL)) data["target"] = model.TARGET_VAL!;
                if (notiId.HasValue && notiId.Value > 0) data["noti_id"] = decimal.Truncate(notiId.Value).ToString("0", System.Globalization.CultureInfo.InvariantCulture);
            }

            foreach (var batch in tokens.Chunk(500))
            {
                var message = new MulticastMessage
                {
                    Notification = new Notification { Title = title, Body = body },
                    Data   = data,
                    Tokens = batch.ToList(),
                    Android = new AndroidConfig
                    {
                        Priority = Priority.High,
                        Notification = new AndroidNotification
                        {
                            ChannelId = "mysamho_noti",
                            Sound     = "default",
                            // Android: launcher hiện số này lên icon (Samsung/Pixel đều đọc).
                            NotificationCount = badge
                        }
                    },
                    Apns = new ApnsConfig
                    {
                        Aps = new Aps { Sound = "default", Badge = badge }
                    }
                };
                await FirebaseMessaging.DefaultInstance.SendEachForMulticastAsync(message);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[NotificationHelper] SendFcmAsync error: {ex.Message}");
        }
    }

    public async Task<string> GetEmpNameAsync(string empCd)
    {
        try
        {
            var rows = await _oracleService.ExecuteQueryAsync(
                "SELECT CNAME FROM HRMS.ECM100 WHERE EMPCD = :EMPCD AND ROWNUM = 1",
                r => r["CNAME"]?.ToString() ?? "",
                new OracleParameter("EMPCD", empCd));
            return rows.FirstOrDefault() ?? empCd;
        }
        catch { return empCd; }
    }

    /// <summary>
    /// SQL đếm thông báo CHƯA ĐỌC của 1 nhân viên. Nguồn DUY NHẤT — dùng cho cả endpoint
    /// unread-count (NotificationController) lẫn số badge đẩy lên icon app ở đây. Bind:
    /// EMPCD, EMPCD2, EMPCD3, EMPCD4, EMPCD5 (cùng 1 mã, đặt tên khác vì Oracle lặp bind trong IN/EXISTS)
    /// + MUTED (1 = NV đang tắt nhận thông báo, lấy bằng PushPrefHelper.IsMutedAsync): khi tắt chỉ đếm thông báo
    /// ưu tiên CAO — thông báo thường vẫn lưu trong danh sách nhưng coi như đã xem (user chốt 19/12/2026).
    /// </summary>
    public const string UnreadCountSql = @"
                WITH ME AS (
                    SELECT DEPTCD, LINECD, WORKCD FROM HRMS.ECM100
                    WHERE EMPCD = :EMPCD3 AND ROWNUM = 1
                )
                SELECT COUNT(*) CNT
                FROM HRMS.HR_NOTIFICATIONS N
                WHERE ( N.NOTI_TYPE = 'COMPANY'
                     OR (N.NOTI_TYPE = 'EMPCD' AND N.TARGET_VAL = :EMPCD)
                     OR (N.NOTI_TYPE = 'DEPT'  AND N.TARGET_VAL = (SELECT DEPTCD FROM ME))
                     OR (N.NOTI_TYPE = 'LINE'  AND N.TARGET_VAL = (SELECT LINECD FROM ME))
                     OR (N.NOTI_TYPE = 'WORK'  AND N.TARGET_VAL = (SELECT WORKCD FROM ME))
                     OR (N.NOTI_TYPE = 'MULTI' AND EXISTS (
                         SELECT 1 FROM HRMS.HR_NOTIFICATION_TARGET T
                         WHERE T.NOTI_ID = N.ID
                           AND ( (T.TARGET_TYPE = 'EMPCD' AND T.TARGET_VAL = :EMPCD4)
                              OR (T.TARGET_TYPE = 'DEPT'  AND T.TARGET_VAL = (SELECT DEPTCD FROM ME))
                              OR (T.TARGET_TYPE = 'LINE'  AND T.TARGET_VAL = (SELECT LINECD FROM ME))
                              OR (T.TARGET_TYPE = 'WORK'  AND T.TARGET_VAL = (SELECT WORKCD FROM ME)) )
                     ))
                     OR (N.NOTI_TYPE = 'SURVEY' AND EXISTS (
                         SELECT 1 FROM HRMS.HR_SURVEY_RECIPIENT R
                          WHERE TO_CHAR(R.SURVEY_ID) = N.TARGET_VAL AND R.EMPCD = :EMPCD5
                     )) )
                  AND (:MUTED = 0 OR NVL(N.PRIORITY, 'NORMAL') = 'HIGH')
                  AND NOT EXISTS (
                      SELECT 1 FROM HRMS.HR_NOTIFICATION_LOG L
                      WHERE L.NOTI_ID = N.ID AND L.EMPCD = :EMPCD2 AND L.IS_READ = 1
                  )";

    /// <summary>
    /// Số chưa đọc để đặt lên badge icon app. Chỉ gọi cho thông báo gửi tới ĐÚNG 1 người —
    /// badge là số riêng của từng người, không thể dùng chung cho 1 lần gửi hàng loạt.
    /// Lỗi thì trả null (bỏ badge) chứ không làm hỏng cả lần gửi thông báo.
    /// </summary>
    private async Task<int?> BadgeCountAsync(string empCd)
    {
        try
        {
            var rows = await _oracleService.ExecuteQueryAsync(UnreadCountSql,
                r => Convert.ToInt32(r["CNT"]),
                new OracleParameter("EMPCD",  empCd),
                new OracleParameter("EMPCD2", empCd),
                new OracleParameter("EMPCD3", empCd),
                new OracleParameter("EMPCD4", empCd),
                new OracleParameter("EMPCD5", empCd),
                new OracleParameter("MUTED",  await PushPrefHelper.IsMutedAsync(_oracleService, empCd) ? 1 : 0));
            return rows.FirstOrDefault();
        }
        catch { return null; }
    }

    private async Task<bool> IsExpatAsync(string empCd)
    {
        try
        {
            var rows = await _oracleService.ExecuteQueryAsync(
                @"SELECT 1 FROM HRMS.HR_USERS U
                  JOIN HRMS.HR_ROLES R ON R.ID = U.ROLE_ID
                  WHERE U.EMPCD = :EMPCD AND R.ROLE_NAME = 'Expat' AND ROWNUM = 1",
                r => 1,
                new OracleParameter("EMPCD", empCd));
            return rows.Count > 0;
        }
        catch { return false; }
    }

    // Admin hầu như không mở màn thông báo (yêu cầu 2026-09-12; HR + CSR được nhận lại từ 2026-11-18
    // theo yêu cầu HR) — chặn toàn bộ thông báo cá nhân gửi tới Admin ngay từ lúc insert để đỡ phình bảng HR_NOTIFICATIONS, thay vì tạo ra
    // rồi không ai đọc. Dùng chung cho SendNotificationAsync (chặn insert) + SendFcmAsync (lọc push
    // broadcast) + NotificationController.GetMyNotifications/GetUnreadCount (ẩn hẳn khi tự mở app).
    public async Task<bool> IsNoNotiRoleAsync(string? empCd)
    {
        if (string.IsNullOrEmpty(empCd)) return false;
        try
        {
            // Role chính HOẶC role dept (HR/CSR) — xem Helpers/DeptRoleHelper.cs.
            return await DeptRoleHelper.HasAnyRoleAsync(_oracleService, empCd, "Admin");
        }
        catch { return false; }
    }

    // Điều kiện loại người đã tắt nhận push, dạng " AND <cột> NOT IN (...)"; rỗng nếu là thông báo ưu tiên CAO
    // hoặc DB chưa có cột PUSH_MUTED. column: tên cột EMPCD (có thể kèm alias, VD "T.EMPCD").
    private async Task<string> MutedFilterAsync(string? priority, string column)
    {
        if (string.Equals(priority, "HIGH", StringComparison.OrdinalIgnoreCase)) return "";
        var muted = await PushPrefHelper.MutedEmpcdSqlAsync(_oracleService);
        return muted == null ? "" : $" AND {column} NOT IN ({muted})";
    }

    private async Task<List<string>> GetTokensForTargetAsync(string? notiType, string? targetVal, string? priority = null)
    {
        if (string.IsNullOrEmpty(notiType)) return new();

        try
        {
            // Admin không nhận push kể cả thông báo broadcast (yêu cầu 2026-09-12; HR/CSR nhận lại từ
            // 2026-11-18) — dòng HR_NOTIFICATIONS vẫn giữ 1 dòng chung, chỉ loại token Admin khỏi push.
            var mf  = await MutedFilterAsync(priority, "EMPCD");     // dùng khi câu SQL không có alias
            var mfT = await MutedFilterAsync(priority, "T.EMPCD");   // dùng khi bảng token có alias T
            string noNotiRoleSql = $"EMPCD NOT IN ({await DeptRoleHelper.EmpcdInRolesSqlAsync(_oracleService, "Admin")})";

            return notiType switch
            {
                "COMPANY" => await _oracleService.ExecuteQueryAsync(
                    $"SELECT TOKEN FROM HRMS.HR_USER_TOKENS WHERE {noNotiRoleSql}{mf}",
                    r => r["TOKEN"]?.ToString() ?? ""),

                "DEPT" when !string.IsNullOrEmpty(targetVal) => await _oracleService.ExecuteQueryAsync($@"
                    SELECT T.TOKEN FROM HRMS.HR_USER_TOKENS T
                    JOIN HRMS.ECM100 EC ON EC.EMPCD = T.EMPCD
                    WHERE EC.DEPTCD = :VAL
                      AND (EC.RETDAT IS NULL OR EC.RETDAT > TO_CHAR(SYSDATE,'YYYYMMDD'))
                      AND T.{noNotiRoleSql}{mfT}",
                    r => r["TOKEN"]?.ToString() ?? "",
                    new OracleParameter("VAL", targetVal)),

                "EMPCD" when !string.IsNullOrEmpty(targetVal) => await _oracleService.ExecuteQueryAsync(
                    $"SELECT TOKEN FROM HRMS.HR_USER_TOKENS WHERE EMPCD = :VAL{mf}",
                    r => r["TOKEN"]?.ToString() ?? "",
                    new OracleParameter("VAL", targetVal)),

                // SURVEY: chỉ push tới người trong HR_SURVEY_RECIPIENT snapshot
                "SURVEY" when !string.IsNullOrEmpty(targetVal) && int.TryParse(targetVal, out var sid)
                    => await _oracleService.ExecuteQueryAsync($@"
                    SELECT T.TOKEN
                      FROM HRMS.HR_USER_TOKENS T
                      JOIN HRMS.HR_SURVEY_RECIPIENT R ON R.EMPCD = T.EMPCD
                     WHERE R.SURVEY_ID = :VAL{mfT}",
                    r => r["TOKEN"]?.ToString() ?? "",
                    new OracleParameter("VAL", sid)),

                _ => new()
            };
        }
        catch { return new(); }
    }
}
