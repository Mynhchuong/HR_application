using HR_web.API.Service;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HR_web.Controllers;

// Nối 4 trang "ai quản lý ai" (24/12/2026) — chỉ HR/Admin. Xem HR_api/Controllers/ManagerLinkController.cs.
[Authorize(Roles = "Admin,HR")]
public class ManagerLinkController : BaseController
{
    private readonly ManagerLinkService _svc;
    public ManagerLinkController(ManagerLinkService svc) { _svc = svc; }

    // Hồ sơ quản lý: 1 người trên 4 bảng + chuyển giao (?empcd=&handover=1)
    public IActionResult Index(string? empcd) { ViewBag.EmpCd = empcd?.Trim() ?? ""; return View(); }

    public class HandoverReq
    {
        public string? FromEmp { get; set; } public string? ToEmp { get; set; } public bool Commit { get; set; }
        public bool CopyScope { get; set; } = true; public bool RemoveOldScope { get; set; } = true;
        public bool Eval { get; set; } = true; public bool Org { get; set; } = true; public bool PendingEval { get; set; }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Handover([FromBody] HandoverReq r) => Content(await _svc.HandoverAsync(new
    {
        r.FromEmp, r.ToEmp, r.Commit, r.CopyScope, r.RemoveOldScope, r.Eval, r.Org, r.PendingEval, Actor = CurrentUser?.EmpCd
    }), "application/json");

    // Trang Đối chiếu: các chỗ Tài khoản / Phạm vi / Phân công đánh giá / Sơ đồ đang lệch nhau
    public IActionResult Audit() => View();
    [HttpGet] public async Task<IActionResult> AuditData() => Content(await _svc.AuditAsync(), "application/json");

    // Thông tin 1 người trên 4 bảng (hộp đổi vai, Hồ sơ quản lý)
    [HttpGet] public async Task<IActionResult> Person(string empcd) => Content(await _svc.PersonAsync(empcd), "application/json");
}
