using HR_web.Models.Account;
using HR_web.API.Service;
using HR_web.Models.Payslip;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HR_web.Controllers;

[Authorize]
public class PayslipController : BaseController
{
    private readonly PayslipService _payslipService;

    public PayslipController(PayslipService payslipService)
    {
        _payslipService = payslipService;
    }

    
    public async Task<IActionResult> Index()
    {
        var empCd = CurrentUser?.EmpCd;
        var periods = await _payslipService.GetPeriodsAsync(empCd);

        // CHỈ dựa vào IS_PUBLISHED — trước đây còn tự cho hiện sớm khi "PUBLISH_DATE <= DateTime.Now"
        // (giờ máy web server), chạy SONG SONG và KHÔNG đồng bộ với PayslipLifecycleService (job tự
        // động công bố thật, so theo SYSDATE của DB). Lệch giờ giữa 2 server là NV có thể xem được
        // phiếu lương TRƯỚC khi admin thấy đã công bố và TRƯỚC khi thông báo thật được gửi — rủi ro
        // thật với dữ liệu lương (audit 2026-10-09, "feature phát lương" là tính năng quan trọng,
        // phải có DUY NHẤT 1 nguồn sự thật cho câu hỏi "đã công bố hay chưa").
        var filteredPeriods = periods
            .Where(x => x.IS_PUBLISHED == 1)
            .OrderByDescending(x => x.INST_DT)
            .ToList();

        var today = DateTime.Now.Date;
        var activePeriod = filteredPeriods
            .FirstOrDefault(x => x.START_DATE.HasValue && x.END_DATE.HasValue &&
                                 x.START_DATE.Value.Date <= today &&
                                 x.END_DATE.Value.Date >= today);

        ViewBag.Periods = filteredPeriods;
        // Không có kỳ nào đang trong khoảng hiển thị (vd khoảng trống giữa 2 kỳ) -> chọn kỳ MỚI NHẤT, không để NV mở ra
        // thấy trống rồi tưởng mất lương (rà lỗi 12/12/2026)
        ViewBag.DefaultPeriodId = (activePeriod ?? filteredPeriods.FirstOrDefault())?.ID;

        return View();
    }

    
    [HttpGet]
    public async Task<IActionResult> GetMyPayslip(decimal periodId, string? empcd = null)
    {
        if (CurrentUser == null)
            return Json(new { success = false, message = "Phiên đăng nhập hết hạn" });

        try
        {
            string targetEmpCd = CurrentUser.EmpCd;
            if (!string.IsNullOrEmpty(empcd) &&
                (CurrentUser.HasAnyRole("HR", "Admin")))
            {
                targetEmpCd = empcd;
            }

            var data = await _payslipService.GetMyPayslipAsync(targetEmpCd, periodId);
            return Json(new { success = true, data });
        }
        catch (Exception ex)
        {
            return Json(new { success = false, message = ex.Message });
        }
    }

    // ─────────────────────────────────────────────
    // GET: /Payslip/Admin (HR quản lý kỳ lương)
    // ─────────────────────────────────────────────
    public async Task<IActionResult> Admin()
    {
        // Kiểm tra quyền HR hoặc Admin
        if (CurrentUser == null ||
            (!CurrentUser.HasAnyRole("HR", "Admin")))
            return RedirectToAction("Index", "Home");

        var periods = await _payslipService.GetPeriodsAsync();
        ViewBag.Periods = periods.OrderByDescending(x => x.INST_DT).ToList(); // Mới nhất lên đầu
        return View();
    }

    // GET: /Payslip/GetPeriodEmpCds?periodId= — trang Admin đếm "X NV không có trong file sẽ bị XOÁ" trước khi Import
    [HttpGet]
    public async Task<IActionResult> GetPeriodEmpCds(decimal periodId)
    {
        if (!CurrentUser.HasAnyRole("HR", "Admin"))
            return Json(new { success = false, message = "Từ chối truy cập" });
        return Json(new { success = true, data = await _payslipService.GetPeriodEmpCdsAsync(periodId) });
    }

    // ─────────────────────────────────────────────
    // GET: /Payslip/GetItemsVisibility?periodId=xxx (AJAX)
    // ─────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> GetItemsVisibility(decimal periodId)
    {
        // Chỉ cấu hình cột (tên/ẩn-hiện), không phải số liệu lương — nhưng vẫn là thao tác quản trị
        // chỉ HR/Admin được dùng (đồng bộ guard với mọi action admin khác trong file này).
        if (!CurrentUser.HasAnyRole("HR", "Admin"))
            return Json(new { success = false, message = "Từ chối truy cập" });

        var items = await _payslipService.GetItemsVisibilityAsync(periodId);
        return Json(new { success = true, data = items });
    }

    
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateItemsVisibility([FromBody] VisibilityUpdateRequest model)
    {
        if (!CurrentUser.HasAnyRole("HR", "Admin"))
            return Json(new { success = false, message = "Từ chối truy cập" });

        if (model == null) return Json(new { success = false, message = "Invalid request" });

        var result = await _payslipService.UpdateItemsVisibilityAsync(model.PeriodId, model.Items);
        return Json(result);
    }


    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> UploadData([FromBody] UploadDataRequest model)
    {
        try
        {
            if (CurrentUser == null ||
                (!CurrentUser.HasAnyRole("HR", "Admin")))
                return Json(new { success = false, message = "Từ chối truy cập" });

            if (model == null || model.Data == null || model.Data.Count == 0)
                return Json(new { success = false, message = "Dữ liệu trống" });

            var result = await _payslipService.UploadPayslipAsync(model.PeriodId, model.Data, model.IsFirstBatch);
            return Json(result);
        }
        catch (Exception ex)
        {
            return Json(new { success = false, message = "Lỗi xử lý tại Controller: " + ex.Message });
        }
    }

    // Gọi sau khi toàn bộ batch upload đã thành công — dọn nhân viên vắng mặt trong file mới
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> FinalizeUpload([FromBody] FinalizeUploadRequest model)
    {
        if (CurrentUser == null ||
            (!CurrentUser.HasAnyRole("HR", "Admin")))
            return Json(new { success = false, message = "Từ chối truy cập" });

        if (model == null || model.EmpCds == null)
            return Json(new { success = false, message = "Dữ liệu trống" });

        var result = await _payslipService.FinalizeUploadAsync(model.PeriodId, model.EmpCds);
        return Json(result);
    }

    // ─────────────────────────────────────────────
    // POST: /Payslip/CreatePeriod (AJAX)
    // ─────────────────────────────────────────────
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CreatePeriod(string periodName, DateTime? start, DateTime? end,
        DateTime? publishDate, int isAutoPublish, string remark)
    {
        if (!CurrentUser.HasAnyRole("HR", "Admin"))
            return Json(new { success = false, message = "Từ chối truy cập" });

        var result = await _payslipService.CreatePeriodAsync(
            periodName, start, end, publishDate, isAutoPublish, remark, CurrentUser!.EmpCd);
        return Json(result);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeletePeriod(decimal id)
    {
        if (!CurrentUser.HasAnyRole("HR", "Admin"))
            return Json(new { success = false, message = "Từ chối truy cập" });
        var result = await _payslipService.DeletePeriodAsync(id, CurrentUser!.EmpCd);
        return Json(result);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdatePeriodName(decimal id, string periodName)
    {
        if (!CurrentUser.HasAnyRole("HR", "Admin"))
            return Json(new { success = false, message = "Từ chối truy cập" });
        var result = await _payslipService.UpdatePeriodNameAsync(id, periodName, CurrentUser!.EmpCd);
        return Json(result);
    }

    // POST: /Payslip/UpdateAutoPublish — sửa lại/tắt giờ hẹn tự động công bố cho kỳ CHƯA công bố.
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateAutoPublish(decimal id, int isAutoPublish, DateTime? publishDate)
    {
        if (!CurrentUser.HasAnyRole("HR", "Admin"))
            return Json(new { success = false, message = "Từ chối truy cập" });
        var result = await _payslipService.UpdateAutoPublishAsync(id, isAutoPublish, publishDate, CurrentUser!.EmpCd);
        return Json(result);
    }

    // ─────────────────────────────────────────────
    // POST: /Payslip/ReleasePeriod (AJAX)
    // ─────────────────────────────────────────────
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ReleasePeriod(decimal id)
    {
        if (!CurrentUser.HasAnyRole("HR", "Admin"))
            return Json(new { success = false, message = "Từ chối truy cập" });

        var result = await _payslipService.ReleasePeriodAsync(id, CurrentUser!.EmpCd);
        return Json(result);
    }

    // ─────────────────────────────────────────────
    // GET: /Payslip/GetAdminList?periodId=xxx (AJAX)
    // ─────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> GetAdminList(decimal periodId, string? search = null, int page = 1, int pageSize = 100)
    {
        // Thiếu hẳn check quyền (lỗ hổng thật phát hiện lúc audit 2026-10-09) — endpoint này trả
        // CHI TIẾT lương (từng dòng, số tiền) của MỌI nhân viên trong kỳ, kể cả kỳ CHƯA công bố. NV
        // thường gọi thẳng URL vẫn lấy được lương của TOÀN CÔNG TY, không chỉ của riêng mình như
        // GetMyPayslip — nghiêm trọng hơn hẳn, phải chặn giống mọi action admin khác trong file này.
        if (!CurrentUser.HasAnyRole("HR", "Admin"))
            return Json(new { success = false, message = "Từ chối truy cập" });

        var result = await _payslipService.GetAdminListAsync(periodId, search, page, pageSize);
        return Json(result);  // Không cần MaxJsonLength trong .NET 8
    }

    // ─────────────────────────────────────────────
    // GET: /Payslip/GetExportData?periodId=xxx (AJAX)
    // ─────────────────────────────────────────────
    [HttpGet]
    public async Task<IActionResult> GetExportData(decimal periodId)
    {
        // Cùng lỗ hổng với GetAdminList — export trả TOÀN BỘ chi tiết lương mọi nhân viên, không có
        // check quyền gì cả.
        if (!CurrentUser.HasAnyRole("HR", "Admin"))
            return Json(new { success = false, message = "Từ chối truy cập" });

        var result = await _payslipService.GetExportDataAsync(periodId);
        return Json(result);
    }
}
