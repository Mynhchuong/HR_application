using HR_web.API.Service;
using HR_web.Helpers;
using HR_web.Models.Account;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Newtonsoft.Json.Linq;

namespace HR_web.Controllers;

// Sơ đồ tổ chức (12/12/2026) — 1 trang cho mọi người (quản lý / thư ký / HR / Expat / công nhân khi HR bật).
// HR thấy thêm: công tắc công nhân xem, hàng chờ đề xuất, sửa trực tiếp hộp. Quyền thật do HR_api kiểm.
[Authorize]
public class OrgChartController : BaseController
{
    private readonly OrgChartService _svc;
    private readonly IMemoryCache _cache;
    private readonly IConfiguration _cfg;
    public OrgChartController(OrgChartService svc, IMemoryCache cache, IConfiguration cfg) { _svc = svc; _cache = cache; _cfg = cfg; }

    private string Emp => CurrentUser?.EmpCd ?? "";

    public async Task<IActionResult> Index()
    {
        await _svc.RefreshWorkerFlagAsync(force: false);
        ViewBag.IsHr = CurrentUser.HasAnyRole("HR", "Admin");
        ViewBag.CanExport = CanExport;
        ViewBag.Lang = CurrentUser?.UiLang ?? "vi";
        return View();
    }

    [HttpGet] public async Task<IActionResult> Config() => Content(await _svc.ConfigAsync(), "application/json");
    [HttpGet] public async Task<IActionResult> Charts() => Content(await _svc.ChartsAsync(Emp), "application/json");
    [HttpGet] public async Task<IActionResult> Chart(int id) => Content(await _svc.ChartAsync(id, Emp), "application/json");
    [HttpGet] public async Task<IActionResult> Changes(string? status, int? chartId) => Content(await _svc.ChangesAsync(Emp, status, chartId), "application/json");

    public class ProposeReq { public int ChartId { get; set; } public int? NodeId { get; set; } public string? Action { get; set; }
        public string? NewEmpcd { get; set; } public string? NewLevel { get; set; } public string? NewTitle { get; set; } public string? Note { get; set; } }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Propose([FromBody] ProposeReq r) => Content(await _svc.ProposeAsync(new
        { r.ChartId, r.NodeId, r.Action, r.NewEmpcd, r.NewLevel, r.NewTitle, r.Note, ReqBy = Emp }), "application/json");

    public class DecideReq { public int Id { get; set; } public bool Approve { get; set; } public string? HrNote { get; set; } }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Decide([FromBody] DecideReq r) => Content(await _svc.DecideAsync(new { r.Id, r.Approve, r.HrNote, Actor = Emp }), "application/json");

    public class NodeReq { public int ChartId { get; set; } public int? Id { get; set; } public int? ParentId { get; set; } public string? Type { get; set; }
        public string? Level { get; set; } public string? Title { get; set; } public string? Empcd { get; set; } public int? Sort { get; set; } public bool Delete { get; set; } }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveNode([FromBody] NodeReq r) => Content(await _svc.SaveNodeAsync(new
        { r.ChartId, r.Id, r.ParentId, r.Type, r.Level, r.Title, r.Empcd, r.Sort, r.Delete, Actor = Emp }), "application/json");

    public class DeleteNodesReq { public int ChartId { get; set; } public List<int>? Ids { get; set; } }

    // HR xoá nhiều hộp 1 lần (API tự kiểm tra quyền HR theo người đăng nhập)
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteNodes([FromBody] DeleteNodesReq r) => Content(await _svc.DeleteNodesAsync(new { r.ChartId, r.Ids, Actor = Emp }), "application/json");

    public class AddRowReq { public string? Empcd { get; set; } public string? Level { get; set; } public string? Title { get; set; } }
    public class AddNodesReq { public int ChartId { get; set; } public int? ParentId { get; set; } public List<AddRowReq>? Rows { get; set; } public bool Commit { get; set; } }

    // HR thêm nhanh 1 người / dán danh sách cả tổ (Commit=false = xem trước tên + lỗi từng dòng)
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AddNodes([FromBody] AddNodesReq r) => Content(await _svc.AddNodesAsync(new { r.ChartId, r.ParentId, r.Rows, r.Commit, Actor = Emp }), "application/json");

    public class PlaceReq { public int ChartId { get; set; } public int Id { get; set; } public int? ParentId { get; set; } public int? BeforeId { get; set; } }

    // HR kéo thả: đổi cấp trên + vị trí trong 1 lần
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> PlaceNode([FromBody] PlaceReq r) => Content(await _svc.PlaceNodeAsync(new { r.ChartId, r.Id, r.ParentId, r.BeforeId, Actor = Emp }), "application/json");

    public class MoveReq { public int ChartId { get; set; } public int Id { get; set; } public int Dir { get; set; } }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> MoveNode([FromBody] MoveReq r) => Content(await _svc.MoveNodeAsync(new { r.ChartId, r.Id, r.Dir, Actor = Emp }), "application/json");

    [HttpGet] public async Task<IActionResult> ChartSettings() => Content(await _svc.ChartSettingsAsync(Emp), "application/json");

    public class ScopeReq { public string? Dept { get; set; } public string? Line { get; set; } public string? Work { get; set; } }
    public class ChartReq { public int? Id { get; set; } public string? Name { get; set; } public string? Kind { get; set; } public bool Active { get; set; }
        public int Sort { get; set; } public List<ScopeReq>? Scopes { get; set; } }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveChart([FromBody] ChartReq r) => Content(await _svc.SaveChartAsync(new
        { r.Id, r.Name, r.Kind, r.Active, r.Sort, r.Scopes, Actor = Emp }), "application/json");

    public class ChartMoveReq { public int Id { get; set; } public int Dir { get; set; } }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> MoveChart([FromBody] ChartMoveReq r) => Content(await _svc.MoveChartAsync(new { r.Id, r.Dir, Actor = Emp }), "application/json");

    // HR xuất 1 file Excel cho TẤT CẢ sơ đồ đang hiện (user 12/12/2026: "xuất cho tất cả, kèm ảnh") — xem Helpers/OrgChartExcel.cs.
    // Ảnh lấy cùng hàm với ảnh thẻ trên web (ImageController.LoadThumbAsync: cache 12h, ổ mạng lỗi thì bỏ ảnh chứ không treo).
    // Thư ký / quản lý xuất SƠ ĐỒ ĐANG MỞ (26/12/2026) — chỉ sơ đồ họ được xem (API charts đã lọc theo người xem). HR không truyền id = tất cả.
    private bool CanExport => CurrentUser.HasAnyRole("HR", "Admin") || CurrentUser?.RoleName is "Clerk" or "Supervisor" or "DeputyManager" or "Manager";

    [HttpGet]
    public async Task<IActionResult> ExportExcel(int? id)
    {
        bool isHr = CurrentUser.HasAnyRole("HR", "Admin");
        if (!CanExport || (!isHr && id == null)) return Forbid();
        var list = JObject.Parse(await _svc.ChartsAsync(Emp));
        if (list["success"]?.Value<bool>() != true) return BadRequest(list["message"]?.ToString());
        var charts = new List<OrgChartExcel.Chart>();
        var visible = (list["data"] as JArray ?? new JArray()).Where(c => c["active"]?.Value<bool>() != false && (id == null || (int?)c["id"] == id)).ToList();
        if (id != null && visible.Count == 0) return Forbid();
        foreach (var c in visible)
        {
            var d = JObject.Parse(await _svc.ChartAsync((int)c["id"]!, Emp));
            if (d["success"]?.Value<bool>() != true) continue;
            charts.Add(new OrgChartExcel.Chart((int)c["id"]!, (string?)c["name"] ?? "", (int?)d["chart"]?["revision"] ?? 0,
                (DateTime?)d["chart"]?["revisedDt"], OrgChartExcel.ParseNodes(d["nodes"] as JArray)));
        }
        var emps = charts.SelectMany(c => c.Nodes).Where(n => n.Type == "PERSON" && !string.IsNullOrEmpty(n.Empcd) && n.Empcd.All(char.IsLetterOrDigit))
                         .Select(n => n.Empcd!).Distinct().ToList();
        var photos = new System.Collections.Concurrent.ConcurrentDictionary<string, byte[]>();
        await Parallel.ForEachAsync(emps, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (e, _) =>
        {
            var b = await ImageController.LoadThumbAsync(e, 160, _cache, _cfg);
            if (b.Length > 0) photos[e] = b;
        });
        var now = DateTime.Now;
        var bytes = OrgChartExcel.Build(charts, photos, now);
        var fname = charts.Count == 1 ? $"SoDoToChuc_{System.Text.RegularExpressions.Regex.Replace(charts[0].Name, @"[^\p{L}\p{N}]+", "_").Trim('_')}_{now:yyyyMMdd_HHmm}.xlsx" : $"SoDoToChuc_{now:yyyyMMdd_HHmm}.xlsx";
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fname);
    }

    // Nhập Excel cả sơ đồ (24/12/2026) — xem Helpers/OrgChartImport.cs + HR_api node-import.
    // Tải mẫu = sơ đồ đang mở, mỗi hộp 1 dòng; HR sửa rồi nhập lại -> xem trước -> lưu.
    [HttpGet]
    public async Task<IActionResult> ImportTemplate(int id)
    {
        if (!CurrentUser.HasAnyRole("HR", "Admin")) return Forbid();
        var d = JObject.Parse(await _svc.ChartAsync(id, Emp));
        if (d["success"]?.Value<bool>() != true) return BadRequest(d["message"]?.ToString());
        string name = (string?)d["chart"]?["name"] ?? "";
        var bytes = OrgChartImport.BuildTemplate(id, name, (int?)d["chart"]?["revision"] ?? 0, OrgChartExcel.ParseNodes(d["nodes"] as JArray), DateTime.Now);
        var safe = string.Concat(name.Where(c => char.IsLetterOrDigit(c) || c is '_' or '-')).Trim();
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"NhapSoDo_{(safe == "" ? id.ToString() : safe)}_{DateTime.Now:yyyyMMdd}.xlsx");
    }

    // Bước 1: đọc file + xem trước (không ghi). Trả lại các dòng đã đọc để bước 2 gửi lên lưu, khỏi upload lại.
    [HttpPost, ValidateAntiForgeryToken, RequestSizeLimit(10_000_000)]
    public async Task<IActionResult> ImportPreview(int chartId, IFormFile? file)
    {
        if (!CurrentUser.HasAnyRole("HR", "Admin")) return Json(new { success = false, message = "Chỉ HR được nhập sơ đồ" });
        if (file == null || file.Length == 0) return Json(new { success = false, message = "Chưa chọn file" });
        await using var st = file.OpenReadStream();
        var (rows, fileChartId, err) = OrgChartImport.Parse(st);
        if (err != null) return Json(new { success = false, message = err });
        var res = JObject.Parse(await _svc.ImportNodesAsync(new { ChartId = chartId, FileChartId = fileChartId, Rows = rows, Commit = false, Actor = Emp }));
        res["rows"] = JArray.FromObject(rows);
        res["fileChartId"] = fileChartId;
        return Content(res.ToString(Newtonsoft.Json.Formatting.None), "application/json");
    }

    public class ImportReq { public int ChartId { get; set; } public int? FileChartId { get; set; } public int? Revision { get; set; } public List<OrgChartImport.Row>? Rows { get; set; } }

    // Bước 2: lưu (API kiểm lại toàn bộ + chặn nếu sơ đồ bị sửa sau lúc xem trước)
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ImportCommit([FromBody] ImportReq r) => Content(await _svc.ImportNodesAsync(new
        { r.ChartId, r.FileChartId, r.Rows, r.Revision, Commit = true, Actor = Emp }), "application/json");

    public class ConfigReq { public bool WorkerView { get; set; } }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SetConfig([FromBody] ConfigReq r) => Content(await _svc.SetConfigAsync(new { r.WorkerView, Actor = Emp }), "application/json");
}
