using HR_api.Services;
using Microsoft.AspNetCore.Mvc;

namespace HR_api.Controllers;

// Giao diện theo mùa — phân quyền (HR / CSR / Admin mới được sửa) ở HR_web như HomeAdmin.
[ApiController]
[Route("apiHR/Home/theme")]
public class UiThemeController : ControllerBase
{
    private readonly UiThemeService _svc;
    public UiThemeController(UiThemeService svc) => _svc = svc;

    private static string Msg(Exception ex) => ex is Oracle.ManagedDataAccess.Client.OracleException { Number: 942 } ? UiThemeService.NoTable : ex.Message;

    // GET /apiHR/Home/theme/current — theme hôm nay (data null = giao diện thường). HR_web cache 5 phút.
    [HttpGet("current")]
    public async Task<IActionResult> Current(string? date = null)
    {
        try
        {
            var day = DateTime.TryParse(date, out var d) ? d : DateTime.Today;
            var (c, fx) = await _svc.CurrentAsync(day);
            // fxSeconds trả cả khi không có theme — HR "xem thử" (?theme=) vẫn rơi đúng thời gian đã đặt
            if (c == null) return Ok(new { success = true, fxSeconds = fx, data = (object?)null });
            var (r, st, en) = c.Value;
            return Ok(new { success = true, fxSeconds = fx, data = new { r.ID, r.THEME_CD, r.EFFECT, r.GREET_VI, r.GREET_EN, r.GREET_KO,
                                                          START = st.ToString("yyyy-MM-dd"), END = en.ToString("yyyy-MM-dd"), FX_SECONDS = fx } });
        }
        catch (Exception ex) { return Ok(new { success = false, message = Msg(ex) }); }
    }

    [HttpGet("list")]
    public async Task<IActionResult> List()
    {
        try
        {
            var rows = await _svc.ListAsync();
            return Ok(new { success = true, codes = UiThemeService.Codes, fxSeconds = UiThemeService.FxSeconds(rows), data = rows });
        }
        catch (Exception ex) { return Ok(new { success = false, message = Msg(ex) }); }
    }

    [HttpPost("save")]
    public async Task<IActionResult> Save([FromBody] UiThemeService.SaveReq b)
    {
        try { var (ok, msg) = await _svc.SaveAsync(b); return Ok(new { success = ok, message = msg }); }
        catch (Exception ex) { return Ok(new { success = false, message = Msg(ex) }); }
    }

    public class FxBody { public int SECONDS { get; set; } public string? ACTOR_EMPCD { get; set; } }

    // POST /apiHR/Home/theme/fx-seconds — thời gian hạt rơi chung cho mọi theme
    [HttpPost("fx-seconds")]
    public async Task<IActionResult> FxSeconds([FromBody] FxBody b)
    {
        try { var (ok, msg) = await _svc.SaveFxSecondsAsync(b.SECONDS, b.ACTOR_EMPCD); return Ok(new { success = ok, message = msg }); }
        catch (Exception ex) { return Ok(new { success = false, message = Msg(ex) }); }
    }

    public class IdBody { public int ID { get; set; } }

    [HttpPost("delete")]
    public async Task<IActionResult> Delete([FromBody] IdBody b)
    {
        try { var (ok, msg) = await _svc.DeleteAsync(b.ID); return Ok(new { success = ok, message = msg }); }
        catch (Exception ex) { return Ok(new { success = false, message = Msg(ex) }); }
    }
}
