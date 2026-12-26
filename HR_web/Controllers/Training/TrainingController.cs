using HR_web.API.Service;
using HR_web.Helpers;
using HR_web.Models.Training;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Newtonsoft.Json.Linq;

namespace HR_web.Controllers.Training;

[Authorize]
public class TrainingController : BaseController
{
    private readonly TrainingService _training;
    private readonly IConfiguration _config;

    public TrainingController(TrainingService training, IConfiguration config)
    {
        _training = training;
        _config   = config;
    }

    // Ký token cho mọi FILE_URL trỏ tới GetTrainingMaterial trong 1 JSON response (duyệt đệ quy —
    // FILE_URL có thể nằm sâu trong object lồng nhau như classData.materials[]). Token hết hạn 24h,
    // khớp thời hạn cookie session (Program.cs AddCookie ExpireTimeSpan=24h) để không gây trải nghiệm
    // lệch nhau giữa 2 cơ chế auth. Xem MaterialUrlTokenHelper.cs để biết lý do cần token thay cookie.
    private void SignMaterialUrls(JToken? node)
    {
        if (node == null) return;
        if (node.Type == JTokenType.Object)
        {
            foreach (var prop in ((JObject)node).Properties().ToList())
            {
                if (prop.Name == "FILE_URL" && prop.Value.Type == JTokenType.String)
                {
                    var url = prop.Value.Value<string>();
                    if (!string.IsNullOrEmpty(url))
                        prop.Value = SignFileUrl(url);
                }
                else
                {
                    SignMaterialUrls(prop.Value);
                }
            }
        }
        else if (node.Type == JTokenType.Array)
        {
            foreach (var child in node) SignMaterialUrls(child);
        }
    }

    private string SignFileUrl(string url)
    {
        if (!url.Contains("GetTrainingMaterial", StringComparison.OrdinalIgnoreCase)) return url;
        var qIdx = url.IndexOf('?');
        if (qIdx < 0) return url;

        var query = QueryHelpers.ParseQuery(url[(qIdx + 1)..]);
        var subFolder = query.TryGetValue("subFolder", out var sf) ? sf.ToString() : null;
        var fileName  = query.TryGetValue("fileName", out var fn) ? fn.ToString() : null;
        if (string.IsNullOrEmpty(subFolder) || string.IsNullOrEmpty(fileName)) return url;

        var secret = _config["MaterialTokenSecret"];
        if (string.IsNullOrEmpty(secret)) return url;

        long exp = DateTimeOffset.UtcNow.AddHours(24).ToUnixTimeSeconds();
        var sig  = MaterialUrlTokenHelper.Sign(subFolder, fileName, exp, secret);
        return QueryHelpers.AddQueryString(url, new Dictionary<string, string?> { ["exp"] = exp.ToString(), ["sig"] = sig });
    }

    // GET /Training/MyClasses (or general entry index redirecting to MyClasses)
    public IActionResult Index()
    {
        return RedirectToAction("MyClasses");
    }

    // GET /Training/MyClasses
    public IActionResult MyClasses()
    {
        var empcd = CurrentUser?.EmpCd;
        if (string.IsNullOrEmpty(empcd)) return RedirectToAction("Login", "Account");
        ViewBag.EmpCd = empcd;
        return View();
    }

    // GET /Training/CertificateView/{classId}?empcd= — xem/in chứng chỉ; empcd chỉ dùng khi
    // HR/Admin xem giùm chứng chỉ nhân viên khác (từ trang Quản lý Chứng chỉ), mặc định là chính mình.
    public async Task<IActionResult> CertificateView(int classId, string? empcd)
    {
        var loginEmpcd = CurrentUser?.EmpCd;
        if (string.IsNullOrEmpty(loginEmpcd)) return RedirectToAction("Login", "Account");
        var target = string.IsNullOrEmpty(empcd) ? loginEmpcd : empcd;
        ViewBag.EmpCd = target;
        ViewBag.ClassId = classId;
        // Vẽ chứng chỉ phía server bằng mẫu chung _CertificateSheet (giống hệt trang in nhiều) — API vẫn ép NV thường về chính mình / phạm vi
        var list = await LoadCertificatesAsync(new[] { (classId, target) });
        return View(list.FirstOrDefault());
    }

    // GET /Training/CertificatePrint?items=150:00063008,150:00063009 — HR in nhiều chứng chỉ (mỗi người 1 trang A4 ngang), xem trước rồi bấm In
    public async Task<IActionResult> CertificatePrint(string items)
    {
        if (string.IsNullOrEmpty(CurrentUser?.EmpCd)) return RedirectToAction("Login", "Account");
        var pairs = (items ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.Split(':')).Where(a => a.Length == 2 && int.TryParse(a[0], out _) && a[1].All(char.IsLetterOrDigit))
            .Select(a => (int.Parse(a[0]), a[1])).Distinct().Take(500).ToList();
        return View(await LoadCertificatesAsync(pairs));
    }

    // Lấy chứng chỉ theo (lớp, NV) — gom theo lớp (1 lần gọi API / lớp), giữ đúng thứ tự HR chọn; tên / bộ phận ERP (VNI) -> Unicode.
    // Phạm vi xem (HR / Lean / CSR / NV) do API certificate/list kiểm theo loginUser.
    private async Task<List<Newtonsoft.Json.Linq.JObject>> LoadCertificatesAsync(IEnumerable<(int ClassId, string Empcd)> pairs)
    {
        var want = pairs.ToList();
        var loginUser = CurrentUser?.EmpCd ?? "";
        var found = new Dictionary<string, Newtonsoft.Json.Linq.JObject>();
        foreach (var g in want.GroupBy(p => p.ClassId))
        {
            var one = g.Count() == 1 ? $"&empcd={Uri.EscapeDataString(g.First().Empcd)}" : "";
            var res = await _training.GetFromApiAsync<Newtonsoft.Json.Linq.JObject>("TrainingAdmin/certificate/list", $"classId={g.Key}{one}&loginUser={loginUser}&page_size=1000");
            foreach (var r in (res?["data"] as Newtonsoft.Json.Linq.JArray ?? new()).OfType<Newtonsoft.Json.Linq.JObject>())
            {
                foreach (var k in new[] { "EMP_NAME", "DEPT_NAME", "LINE_NAME", "WORK_NAME" })
                    if (r[k]?.Type == Newtonsoft.Json.Linq.JTokenType.String) r[k] = HR_web.Helpers.VniConverter.ToUnicode(r[k]!.ToString())?.Trim();
                found[$"{g.Key}:{r["EMPCD"]}"] = r;
            }
        }
        return want.Select(p => found.GetValueOrDefault($"{p.ClassId}:{p.Empcd}")).Where(r => r != null).Select(r => r!).ToList();
    }

    [HttpGet]
    public async Task<IActionResult> GetCertificateDetail(int classId, string? empcd)
    {
        var loginUser = CurrentUser?.EmpCd ?? "";
        if (string.IsNullOrEmpty(loginUser)) return Json(new { success = false, message = "Chưa đăng nhập" });
        var targetEmpcd = string.IsNullOrEmpty(empcd) ? loginUser : empcd;
        var res = await _training.GetFromApiAsync<object>("TrainingAdmin/certificate/list", $"classId={classId}&empcd={targetEmpcd}&loginUser={loginUser}");
        // Chứng chỉ in bằng font có chân (không phải VNI) -> tên NV / bộ phận đổi sang Unicode (26/12/2026)
        if (res != null)
        {
            var o = Newtonsoft.Json.Linq.JToken.FromObject(res);
            foreach (var r in (o["data"] as Newtonsoft.Json.Linq.JArray ?? new()).OfType<Newtonsoft.Json.Linq.JObject>())
                foreach (var k in new[] { "EMP_NAME", "DEPT_NAME", "LINE_NAME", "WORK_NAME" })
                    if (r[k]?.Type == Newtonsoft.Json.Linq.JTokenType.String) r[k] = HR_web.Helpers.VniConverter.ToUnicode(r[k]!.ToString())?.Trim();
            return Content(o.ToString(Newtonsoft.Json.Formatting.None), "application/json");
        }
        return Json(res);
    }

    // GET /Training/ClassDetail/{id}
    public IActionResult ClassDetail(int id)
    {
        var empcd = CurrentUser?.EmpCd;
        if (string.IsNullOrEmpty(empcd)) return RedirectToAction("Login", "Account");
        ViewBag.EmpCd = empcd;
        ViewBag.ClassId = id;
        return View();
    }

    // GET /Training/ClassRegister/{id} — trang đăng ký lớp OPEN, link từ Bulletin quảng cáo lớp
    public IActionResult ClassRegister(int id)
    {
        var empcd = CurrentUser?.EmpCd;
        if (string.IsNullOrEmpty(empcd)) return RedirectToAction("Login", "Account");
        ViewBag.EmpCd = empcd;
        ViewBag.ClassId = id;
        return View();
    }

    [HttpPost]
    public async Task<IActionResult> SubmitClassRegister(int classId)
    {
        var empcd = CurrentUser?.EmpCd ?? "";
        var response = await _training.PostToApiAsync($"Training/class/{classId}/register", new { CLASS_ID = classId, EMPCD = empcd });
        if (response == null) return Json(new { success = false, message = "Lỗi kết nối API" });
        var json = await response.Content.ReadAsStringAsync();
        return Content(json, "application/json");
    }

    // GET /Training/SessionDetail/{id}
    public IActionResult SessionDetail(int id)
    {
        var empcd = CurrentUser?.EmpCd;
        if (string.IsNullOrEmpty(empcd)) return RedirectToAction("Login", "Account");
        ViewBag.EmpCd = empcd;
        ViewBag.SessionId = id;
        return View();
    }

    // GET /Training/MaterialPreview/{id} — trang xem trước tài liệu có header + nút "Quay lại"
    // trong app, thay vì window.open() thẳng ra file thô (không có UI quay lại, và trên iOS
    // WKWebView việc mở "cửa sổ mới" qua window.open còn khiến session cookie rớt → bị đá về
    // trang đăng nhập). Track lượt xem luôn ở server cho chắc (JS fetch tracking trước đây bị
    // sai route nên chưa từng ghi nhận được).
    public async Task<IActionResult> MaterialPreview(int id, int classId, string? title, string? fileType, string? fileUrl)
    {
        var empcd = CurrentUser?.EmpCd;
        if (string.IsNullOrEmpty(empcd)) return RedirectToAction("Login", "Account");

        await _training.PostToApiAsync("Training/material/view", new MaterialViewRequest { MATERIAL_ID = id, EMPCD = empcd });

        ViewBag.ClassId = classId;
        ViewBag.MaterialTitle = string.IsNullOrEmpty(title) ? "Tài liệu học tập" : title;

        var (effectiveType, effectiveUrl) = ResolvePreviewFile(fileType ?? "", fileUrl);
        // Chỉ nhận đường dẫn nội bộ của chính web (bảo mật 2026-11-21): fileUrl đi thẳng từ query string vào
        // <iframe src>/<a href> → link "...&fileUrl=javascript:..." gửi cho NV là chạy mã trong phiên của họ.
        // Tài liệu thật luôn là /HR_Web/File/GetTrainingMaterial?... (đường dẫn nội bộ).
        if (!Url.IsLocalUrl(effectiveUrl)) effectiveUrl = "";
        ViewBag.FileType = effectiveType;
        ViewBag.FileUrl = effectiveUrl;
        return View();
    }

    // Word/Excel/PowerPoint (FILE_TYPE="DOCX") đã được convert PDF song song lúc upload nếu server có
    // LibreOffice (xem FileController.UploadTrainingMaterial + OfficeToPdfConverter). Nếu file PDF đó
    // tồn tại, mở nó thay vì fallback "không xem trước được" — tái dùng NGUYÊN khung iframe PDF đã có,
    // không phải sửa gì ở MaterialPreview.cshtml (yêu cầu 2026-10-26).
    private (string fileType, string fileUrl) ResolvePreviewFile(string fileType, string? fileUrl)
    {
        var normalizedUrl = NormalizeMaterialFileUrl(fileUrl);
        if (fileType != "DOCX" || string.IsNullOrWhiteSpace(fileUrl)) return (fileType, normalizedUrl);

        try
        {
            var qIdx = fileUrl.IndexOf('?');
            if (qIdx < 0) return (fileType, normalizedUrl);
            var query = QueryHelpers.ParseQuery(fileUrl[(qIdx + 1)..]);
            var subFolder = query.TryGetValue("subFolder", out var sf) ? sf.ToString() : null;
            var fileName  = query.TryGetValue("fileName", out var fn) ? fn.ToString() : null;
            if (string.IsNullOrEmpty(subFolder) || string.IsNullOrEmpty(fileName)) return (fileType, normalizedUrl);

            var pdfFileName = Path.GetFileNameWithoutExtension(fileName) + ".pdf";
            var shareRoot = HR_web.Controllers.FileController.ShareRoot;
            var folder = Path.Combine(shareRoot, "TRAINING", subFolder);
            var pdfPath = Path.Combine(folder, pdfFileName);

            using (new HR_web.Helpers.NetworkShareHelper(shareRoot, HR_web.Controllers.FileController.ShareCred))
            {
                if (!System.IO.File.Exists(pdfPath)) return (fileType, normalizedUrl);
            }

            var pdfUrl = Url.Action("GetTrainingMaterial", "File", new { subFolder, fileName = pdfFileName }) ?? normalizedUrl;
            return ("PDF", SignFileUrl(pdfUrl));
        }
        catch { return (fileType, normalizedUrl); }
    }

    // FILE_URL được lưu lại nguyên 1 URL tuyệt đối tính SẴN tại lúc HR upload (Url.Action lúc đó),
    // bao gồm cả PathBase (vd "/HR_Web") của site HR đang đứng upload. Nếu HR lỡ upload từ 1 site
    // khác (vd site test "/HR_test" dùng chung code/DB) thì URL lưu DB mãi mãi mang PathBase sai đó
    // — NV xem ở site chính "/HR_Web" sẽ load nhằm sang "/HR_test" và KHÔNG xem được video (bug thật
    // 2026-10-07, material ID=7 lớp 91). Tự chữa tại đây: chỉ lấy lại đúng subFolder/fileName từ
    // query string gốc rồi build lại URL bằng Url.Action với PathBase của CHÍNH request hiện tại —
    // luôn đúng site đang xem, bất kể URL gốc lưu trong DB mang PathBase nào.
    private string NormalizeMaterialFileUrl(string? fileUrl)
    {
        if (string.IsNullOrWhiteSpace(fileUrl)) return "";
        try
        {
            var qIdx = fileUrl.IndexOf('?');
            if (qIdx < 0 || !fileUrl.Contains("GetTrainingMaterial", StringComparison.OrdinalIgnoreCase))
                return fileUrl;

            var query = QueryHelpers.ParseQuery(fileUrl[(qIdx + 1)..]);
            var subFolder = query.TryGetValue("subFolder", out var sf) ? sf.ToString() : null;
            var fileName  = query.TryGetValue("fileName", out var fn) ? fn.ToString() : null;
            if (string.IsNullOrEmpty(subFolder) || string.IsNullOrEmpty(fileName)) return fileUrl;

            var rebuilt = Url.Action("GetTrainingMaterial", "File", new { subFolder, fileName }) ?? fileUrl;
            return SignFileUrl(rebuilt);
        }
        catch { return fileUrl; }
    }

    // GET /Training/TestDo/{id}
    public IActionResult TestDo(int id)
    {
        var empcd = CurrentUser?.EmpCd;
        if (string.IsNullOrEmpty(empcd)) return RedirectToAction("Login", "Account");
        ViewBag.EmpCd = empcd;
        ViewBag.TestId = id;
        return View();
    }

    // GET /Training/TestResult/{id}
    public IActionResult TestResult(int id)
    {
        var empcd = CurrentUser?.EmpCd;
        if (string.IsNullOrEmpty(empcd)) return RedirectToAction("Login", "Account");
        ViewBag.EmpCd = empcd;
        ViewBag.TestId = id;
        return View();
    }

    // ═══════════════════════════════════════════════════════════════
    //  STUDENT AJAX PROXIES
    // ═══════════════════════════════════════════════════════════════

    [HttpGet]
    public async Task<IActionResult> GetMyClasses()
    {
        var empcd = CurrentUser?.EmpCd ?? "";
        var res = await _training.GetFromApiAsync<object>("Training/my-classes", $"empcd={empcd}");
        return Json(res);
    }

    [HttpGet]
    public async Task<IActionResult> GetMyCertificates(string empcd)
    {
        var loginUser = CurrentUser?.EmpCd ?? "";
        if (string.IsNullOrEmpty(loginUser)) return Json(new { success = false, message = "Chưa đăng nhập" });
        var res = await _training.GetFromApiAsync<object>("TrainingAdmin/certificate/list", $"loginUser={loginUser}&empcd={loginUser}");
        return Json(res);
    }

    [HttpGet]
    // Trang Đăng ký lớp — thông tin tối thiểu, mở cho NV chưa là học viên (rà soát 09/12/2026)
    [HttpGet]
    public async Task<IActionResult> GetClassRegisterInfo(int classId)
    {
        var empcd = CurrentUser?.EmpCd ?? "";
        var res = await _training.GetFromApiAsync<JObject>($"Training/class/{classId}/register-info", $"empcd={Uri.EscapeDataString(empcd)}");
        return res == null ? Json(new { success = false, message = "Không tải được thông tin lớp học, vui lòng thử lại" }) : Json(res);
    }

    [HttpGet]
    public async Task<IActionResult> GetClassDetail(int classId)
    {
        var empcd = CurrentUser?.EmpCd ?? "";
        var res = await _training.GetFromApiAsync<JObject>($"Training/class/{classId}/detail", $"empcd={empcd}");
        SignMaterialUrls(res);
        return Json(res);
    }

    [HttpGet]
    public async Task<IActionResult> GetClassTests(int classId)
    {
        var empcd = CurrentUser?.EmpCd ?? "";
        var res = await _training.GetFromApiAsync<object>($"Training/class/{classId}/tests", $"empcd={empcd}");
        return Json(res);
    }

    [HttpGet]
    public async Task<IActionResult> GetSessionDetail(int sessionId)
    {
        var empcd = CurrentUser?.EmpCd ?? "";
        var res = await _training.GetFromApiAsync<object>($"Training/session/{sessionId}/detail", $"empcd={empcd}");
        return Json(res);
    }

    // GET /Training/GetSessionVideoMaterials?sessionId= — video buổi học + tiến độ xem (đào tạo online)
    [HttpGet]
    public async Task<IActionResult> GetSessionVideoMaterials(int sessionId)
    {
        var empcd = CurrentUser?.EmpCd ?? "";
        var res = await _training.GetFromApiAsync<JObject>($"Training/session/{sessionId}/materials", $"empcd={empcd}");
        SignMaterialUrls(res);
        return Json(res);
    }

    // POST /Training/UpdateVideoProgress — học viên báo tiến độ xem video (đào tạo online)
    [HttpPost]
    public async Task<IActionResult> UpdateVideoProgress([FromBody] UpdateVideoProgressRequest req)
    {
        req.EMPCD = CurrentUser?.EmpCd ?? "";
        var response = await _training.PostToApiAsync("Training/videoprogress/update", req);
        if (response == null) return Json(new { success = false, message = "Lỗi kết nối API" });
        var json = await response.Content.ReadAsStringAsync();
        return Content(json, "application/json");
    }

    [HttpPost]
    public async Task<IActionResult> SessionCheckIn([FromBody] CheckInRequest req)
    {
        req.EMPCD = CurrentUser?.EmpCd ?? "";
        var response = await _training.PostToApiAsync("Training/session/checkin", req);
        if (response == null) return Json(new { success = false, message = "Lỗi kết nối API" });
        var json = await response.Content.ReadAsStringAsync();
        return Content(json, "application/json");
    }

    [HttpPost]
    public async Task<IActionResult> TrackMaterialView([FromBody] MaterialViewRequest req)
    {
        req.EMPCD = CurrentUser?.EmpCd ?? "";
        var response = await _training.PostToApiAsync("Training/material/view", req);
        if (response == null) return Json(new { success = false, message = "Lỗi kết nối API" });
        var json = await response.Content.ReadAsStringAsync();
        return Content(json, "application/json");
    }

    [HttpGet]
    public async Task<IActionResult> GetQAList(int classId)
    {
        var empcd = CurrentUser?.EmpCd ?? "";
        var res = await _training.GetFromApiAsync<object>($"Training/class/{classId}/qa", $"empcd={empcd}");
        return Json(res);
    }

    [HttpPost]
    public async Task<IActionResult> AskQuestion([FromBody] AskQuestionRequest req)
    {
        req.EMPCD = CurrentUser?.EmpCd ?? "";
        var response = await _training.PostToApiAsync("Training/qa/ask", req);
        if (response == null) return Json(new { success = false, message = "Lỗi kết nối API" });
        var json = await response.Content.ReadAsStringAsync();
        return Content(json, "application/json");
    }

    [HttpGet]
    public async Task<IActionResult> GetTestForStudent(int id)
    {
        var empcd = CurrentUser?.EmpCd ?? "";
        var res = await _training.GetFromApiAsync<object>($"Training/test/{id}", $"empcd={empcd}");
        return Json(res);
    }

    [HttpPost]
    public async Task<IActionResult> StartTest([FromBody] StartAttemptRequest req)
    {
        req.EMPCD = CurrentUser?.EmpCd ?? "";
        var response = await _training.PostToApiAsync("Training/test/start", req);
        if (response == null) return Json(new { success = false, message = "Lỗi kết nối API" });
        var json = await response.Content.ReadAsStringAsync();
        return Content(json, "application/json");
    }

    [HttpPost]
    public async Task<IActionResult> SaveTestAnswer([FromBody] SaveAnswerRequest req)
    {
        req.EMPCD = CurrentUser?.EmpCd ?? "";
        var response = await _training.PostToApiAsync("Training/test/save-answer", req);
        if (response == null) return Json(new { success = false, message = "Lỗi kết nối API" });
        var json = await response.Content.ReadAsStringAsync();
        return Content(json, "application/json");
    }

    [HttpPost]
    public async Task<IActionResult> SubmitTest([FromBody] SubmitAttemptRequest req)
    {
        req.EMPCD = CurrentUser?.EmpCd ?? "";
        var response = await _training.PostToApiAsync("Training/test/submit", req);
        if (response == null) return Json(new { success = false, message = "Lỗi kết nối API" });
        var json = await response.Content.ReadAsStringAsync();
        return Content(json, "application/json");
    }

    [HttpGet]
    public async Task<IActionResult> GetTestResult(int id, string? empcd)
    {
        // Luôn là kết quả của CHÍNH MÌNH (bảo mật 2026-11-21): trước đây lấy empcd từ query → đổi mã là xem
        // được bài làm/điểm của người khác. Trang TestResult vốn chỉ gửi mã của phiên.
        empcd = CurrentUser?.EmpCd;
        if (string.IsNullOrEmpty(empcd)) return Json(new { success = false, message = "Chưa đăng nhập" });
        var res = await _training.GetFromApiAsync<object>($"Training/test/{id}/my-result", $"empcd={empcd}");
        return Json(res);
    }

    [HttpPost]
    public async Task<IActionResult> SubmitReview([FromBody] SubmitReviewRequest req)
    {
        req.EMPCD = CurrentUser?.EmpCd ?? "";
        
        // Fetch class detail to get the teachers of the class
        var detailRes = await _training.GetFromApiAsync<ClassDetailApiResponse>($"Training/class/{req.CLASS_ID}/detail", $"empcd={req.EMPCD}");
        // 1 GV có thể có nhiều row (1 row/nhóm phụ trách) — gộp theo EMPCD, nếu không PK
        // (CLASS_ID, EMPCD, TEACHER_EMPCD) của HR_TRAINING_REVIEW_TEACHER sẽ bị vi phạm khi insert trùng.
        var teachers = (detailRes?.data?.teachers ?? new List<ClassTeacherApiItem>())
            .GroupBy(t => t.EMPCD)
            .Select(g => g.First())
            .ToList();

        // Map web model properties to backend API expected properties
        var apiReq = new
        {
            CLASS_ID = req.CLASS_ID,
            EMPCD = req.EMPCD,
            CONTENT_RATING = (int)req.RATING_CONTENT,
            ORGANIZATION_RATING = (int)req.RATING_TEACHER,
            FEEDBACK_TEXT = req.COMMENT_TEXT,
            TEACHER_RATINGS = teachers.Select(t => new {
                TEACHER_EMPCD = t.EMPCD,
                RATING = (int)req.RATING_TEACHER,
                FEEDBACK_TEXT = (string?)null
            }).ToList()
        };

        var response = await _training.PostToApiAsync("Training/review/submit", apiReq);
        if (response == null) return Json(new { success = false, message = "Lỗi kết nối API" });
        var json = await response.Content.ReadAsStringAsync();
        return Content(json, "application/json");
    }

    [HttpGet]
    public async Task<IActionResult> GetMyReview(int id, string? empcd)
    {
        // Chỉ đánh giá của chính mình (bảo mật 2026-11-21) — trước đây đổi empcd là đọc được góp ý của người khác.
        empcd = CurrentUser?.EmpCd;
        if (string.IsNullOrEmpty(empcd)) return Json(new { success = false, message = "Chưa đăng nhập" });
        var apiRes = await _training.GetFromApiAsync<GetMyReviewApiResponse>($"Training/class/{id}/my-review", $"empcd={empcd}");
        if (apiRes?.success == true && apiRes.data != null)
        {
            var webReview = new
            {
                RATING_CONTENT = apiRes.data.CONTENT_RATING,
                RATING_TEACHER = apiRes.data.ORGANIZATION_RATING,
                COMMENT_TEXT = apiRes.data.FEEDBACK_TEXT
            };
            return Json(new { success = true, data = webReview });
        }
        return Json(new { success = true, data = (object?)null });
    }
}
