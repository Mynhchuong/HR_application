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
    [HttpGet]
    public async Task<IActionResult> ExportExcel()
    {
        if (!CurrentUser.HasAnyRole("HR", "Admin")) return Forbid();
        var list = JObject.Parse(await _svc.ChartsAsync(Emp));
        if (list["success"]?.Value<bool>() != true) return BadRequest(list["message"]?.ToString());
        var charts = new List<OrgChartExcel.Chart>();
        foreach (var c in (list["data"] as JArray ?? new JArray()).Where(c => c["active"]?.Value<bool>() != false))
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
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"SoDoToChuc_{now:yyyyMMdd_HHmm}.xlsx");
    }

    public class ConfigReq { public bool WorkerView { get; set; } }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SetConfig([FromBody] ConfigReq r) => Content(await _svc.SetConfigAsync(new { r.WorkerView, Actor = Emp }), "application/json");
}
