using Microsoft.AspNetCore.Mvc;
using Oracle.ManagedDataAccess.Client;
using HR_api.Data;
using HR_api.Models.Payslip;

namespace HR_api.Controllers;

[ApiController]
[Route("apiHR/[controller]")]
public class PayslipController : ControllerBase
{
    private readonly OracleService _oracleService;
    private readonly Helpers.NotificationHelper _notiHelper;
    private readonly Services.PayslipService _payslipService;

    public PayslipController(OracleService oracleService, Helpers.NotificationHelper notiHelper, Services.PayslipService payslipService)
    {
        _oracleService = oracleService;
        _notiHelper = notiHelper;
        _payslipService = payslipService;
    }

    [HttpGet("periods")]
    public async Task<IActionResult> GetPeriods(string? empcd = null)
    {
        try
        {
            string sql = "SELECT * FROM HRMS.HR_PAYROLL_PERIOD P WHERE 1=1 ";
            var parameters = new List<OracleParameter>();

            if (!string.IsNullOrEmpty(empcd))
            {
                sql += " AND EXISTS (SELECT 1 FROM HRMS.HR_PAYROLL_DATA D WHERE D.PERIOD_ID = P.ID AND D.EMPCD = :EMPCD)";
                parameters.Add(new OracleParameter("EMPCD", empcd));
            }

            sql += " ORDER BY INST_DT DESC";

            var result = await _oracleService.ExecuteQueryAsync(sql, r => new PayrollPeriodModel
            {
                ID = Convert.ToDecimal(r["ID"]),
                PERIOD_NAME = r["PERIOD_NAME"]?.ToString() ?? string.Empty,
                START_DATE = r["START_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["START_DATE"]),
                END_DATE = r["END_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["END_DATE"]),
                IS_PUBLISHED = Convert.ToInt32(r["IS_PUBLISHED"]),
                INST_ID = r["INST_ID"]?.ToString() ?? string.Empty,
                INST_DT = r["INST_DT"] == DBNull.Value ? null : Convert.ToDateTime(r["INST_DT"]),
                UPDT_ID = r["UPDT_ID"]?.ToString() ?? string.Empty,
                UPDT_DT = r["UPDT_DT"] == DBNull.Value ? null : Convert.ToDateTime(r["UPDT_DT"]),
                PUBLISH_DATE = r["PUBLISH_DATE"] == DBNull.Value ? null : Convert.ToDateTime(r["PUBLISH_DATE"]),
                IS_AUTO_PUBLISH = r["IS_AUTO_PUBLISH"] == DBNull.Value ? 0 : Convert.ToInt32(r["IS_AUTO_PUBLISH"]),
                REMARK = r["REMARK"]?.ToString() ?? string.Empty
            }, parameters.ToArray());

            return Ok(new { success = true, data = result });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    [HttpPost("period")]
    public async Task<IActionResult> CreatePeriod([FromBody] PayrollPeriodModel model)
    {
        try
        {
            if (model == null || string.IsNullOrEmpty(model.PERIOD_NAME))
                return Ok(new { success = false, message = "Thiếu tên kỳ lương" });

            var idResults = await _oracleService.ExecuteQueryAsync("SELECT HRMS.SEQ_PAYROLL_PERIOD.NEXTVAL FROM DUAL", r => Convert.ToDecimal(r[0]));
            if (idResults.Count == 0)
                return Ok(new { success = false, message = "Không thể tạo ID kỳ lương" });
            var id = idResults[0];

            string sqlInsert = @"
                INSERT INTO HRMS.HR_PAYROLL_PERIOD (ID, PERIOD_NAME, START_DATE, END_DATE, INST_ID, INST_DT, PUBLISH_DATE, IS_AUTO_PUBLISH, REMARK)
                VALUES (:ID, :PERIOD_NAME, :START_DATE, :END_DATE, :INST_ID, SYSDATE, :PUBLISH_DATE, :IS_AUTO_PUBLISH, :REMARK)";

            await _oracleService.ExecuteNonQueryAsync(sqlInsert,
                new OracleParameter("ID", id),
                new OracleParameter("PERIOD_NAME", model.PERIOD_NAME),
                new OracleParameter("START_DATE", (object?)model.START_DATE ?? DBNull.Value),
                new OracleParameter("END_DATE", (object?)model.END_DATE ?? DBNull.Value),
                new OracleParameter("INST_ID", (object?)model.INST_ID ?? DBNull.Value),
                new OracleParameter("PUBLISH_DATE", (object?)model.PUBLISH_DATE ?? DBNull.Value),
                new OracleParameter("IS_AUTO_PUBLISH", model.IS_AUTO_PUBLISH),
                new OracleParameter("REMARK", string.IsNullOrEmpty(model.REMARK) ? DBNull.Value : (object)model.REMARK));

            string sqlInitVisibility = @"
                INSERT INTO HRMS.HR_PAYROLL_PERIOD_ITEMS (PERIOD_ID, ITEM_ID, IS_VISIBLE, DISPLAY_ORDER)
                SELECT :PERIOD_ID, ID, IS_VISIBLE_DEFAULT, DISPLAY_ORDER FROM HRMS.HR_PAYROLL_ITEMS";

            await _oracleService.ExecuteNonQueryAsync(sqlInitVisibility, new OracleParameter("PERIOD_ID", id));

            return Ok(new { success = true, message = "Tạo kỳ lương thành công", id = id });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    [HttpPost("delete-period")]
    public async Task<IActionResult> DeletePeriod([FromBody] dynamic model)
    {
        try
        {
            decimal id = model.ID;

            var check = await _oracleService.ExecuteQueryAsync(
                "SELECT IS_PUBLISHED FROM HRMS.HR_PAYROLL_PERIOD WHERE ID = :ID",
                r => Convert.ToInt32(r["IS_PUBLISHED"]),
                new OracleParameter("ID", id));

            if (check.Count == 0) return Ok(new { success = false, message = "Không tìm thấy kỳ lương" });
            if (check[0] == 1) return Ok(new { success = false, message = "Không thể xóa kỳ đã công bố" });

            await _oracleService.ExecuteNonQueryAsync("DELETE FROM HRMS.HR_PAYROLL_DATA WHERE PERIOD_ID = :ID", new OracleParameter("ID", id));
            await _oracleService.ExecuteNonQueryAsync("DELETE FROM HRMS.HR_PAYROLL_PERIOD_ITEMS WHERE PERIOD_ID = :ID", new OracleParameter("ID", id));
            await _oracleService.ExecuteNonQueryAsync("DELETE FROM HRMS.HR_PAYROLL_PERIOD WHERE ID = :ID", new OracleParameter("ID", id));

            return Ok(new { success = true, message = "Đã xóa kỳ lương" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    [HttpPost("update-period-name")]
    public async Task<IActionResult> UpdatePeriodName([FromBody] dynamic model)
    {
        try
        {
            decimal id = model.ID;
            string newName = model.PERIOD_NAME;
            string updtId = model.UPDT_ID;

            if (string.IsNullOrEmpty(newName))
                return Ok(new { success = false, message = "Tên kỳ lương không được để trống" });

            var check = await _oracleService.ExecuteQueryAsync(
                "SELECT IS_PUBLISHED FROM HRMS.HR_PAYROLL_PERIOD WHERE ID = :ID",
                r => Convert.ToInt32(r["IS_PUBLISHED"]),
                new OracleParameter("ID", id));

            if (check.Count == 0) return Ok(new { success = false, message = "Không tìm thấy kỳ lương" });
            if (check[0] == 1) return Ok(new { success = false, message = "Không thể sửa tên kỳ đã công bố" });

            await _oracleService.ExecuteNonQueryAsync(
                "UPDATE HRMS.HR_PAYROLL_PERIOD SET PERIOD_NAME = :PERIOD_NAME, UPDT_ID = :UPDT_ID, UPDT_DT = SYSDATE WHERE ID = :ID",
                new OracleParameter("PERIOD_NAME", newName),
                new OracleParameter("UPDT_ID", (object?)updtId ?? DBNull.Value),
                new OracleParameter("ID", id));

            return Ok(new { success = true, message = "Đã cập nhật tên kỳ lương" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // Sửa lại giờ/ngày hẹn tự động công bố (hoặc tắt hẳn hẹn giờ) cho kỳ CHƯA công bố — yêu cầu HR
    // 2026-10-09: tạo kỳ xong mới phát hiện chọn sai giờ/ngày, trước đây không có cách sửa lại, phải
    // xóa kỳ tạo lại từ đầu (mất luôn dữ liệu Excel đã upload).
    [HttpPost("update-auto-publish")]
    public async Task<IActionResult> UpdateAutoPublish([FromBody] dynamic model)
    {
        try
        {
            decimal id = model.ID;
            int isAutoPublish = model.IS_AUTO_PUBLISH;
            DateTime? publishDate = model.PUBLISH_DATE;
            string updtId = model.UPDT_ID;

            if (isAutoPublish == 1 && !publishDate.HasValue)
                return Ok(new { success = false, message = "Vui lòng chọn ngày giờ tự động công bố" });

            var check = await _oracleService.ExecuteQueryAsync(
                "SELECT IS_PUBLISHED FROM HRMS.HR_PAYROLL_PERIOD WHERE ID = :ID",
                r => Convert.ToInt32(r["IS_PUBLISHED"]),
                new OracleParameter("ID", id));

            if (check.Count == 0) return Ok(new { success = false, message = "Không tìm thấy kỳ lương" });
            if (check[0] == 1) return Ok(new { success = false, message = "Kỳ đã công bố rồi, không thể sửa giờ hẹn" });

            await _oracleService.ExecuteNonQueryAsync(
                "UPDATE HRMS.HR_PAYROLL_PERIOD SET IS_AUTO_PUBLISH = :IS_AUTO_PUBLISH, PUBLISH_DATE = :PUBLISH_DATE, UPDT_ID = :UPDT_ID, UPDT_DT = SYSDATE WHERE ID = :ID",
                new OracleParameter("IS_AUTO_PUBLISH", isAutoPublish),
                new OracleParameter("PUBLISH_DATE", (object?)publishDate ?? DBNull.Value),
                new OracleParameter("UPDT_ID", (object?)updtId ?? DBNull.Value),
                new OracleParameter("ID", id));

            return Ok(new { success = true, message = "Đã cập nhật giờ hẹn công bố" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    [HttpPost("release")]
    public async Task<IActionResult> ReleasePeriod([FromBody] dynamic model)
    {
        try
        {
            decimal id = model.ID;
            string updtId = model.UPDT_ID;
            bool released = await _payslipService.ReleasePeriodAsync(id, updtId);
            return Ok(released
                ? new { success = true, message = "Đã công bố phiếu lương" }
                : new { success = false, message = "Kỳ lương này đã được công bố rồi" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    [HttpGet("items")]
    public async Task<IActionResult> GetItemsVisibility(decimal periodId)
    {
        try
        {
            // ITEM_NAME lấy theo NVL(tên riêng của KỲ NÀY, tên chung) — trước đây sửa tên ở đây là
            // UPDATE thẳng vào HR_PAYROLL_ITEMS (danh mục DÙNG CHUNG mọi kỳ), nên sửa tên ở 1 kỳ lại
            // đổi theo cả các kỳ khác kể cả kỳ cũ đã công bố NV đang xem (bug thật, audit 2026-10-09).
            // Giờ tên riêng theo kỳ lưu ở HR_PAYROLL_PERIOD_ITEMS.ITEM_NAME_OVERRIDE, không đụng danh
            // mục chung nữa.
            string sql = @"
                SELECT I.ID, I.ITEM_CODE, NVL(V.ITEM_NAME_OVERRIDE, I.ITEM_NAME) ITEM_NAME, I.ITEM_TYPE, I.UNIT,
                       NVL(V.IS_VISIBLE, I.IS_VISIBLE_DEFAULT) IS_VISIBLE,
                       NVL(V.DISPLAY_ORDER, I.DISPLAY_ORDER) DISPLAY_ORDER
                FROM HRMS.HR_PAYROLL_ITEMS I
                LEFT JOIN HRMS.HR_PAYROLL_PERIOD_ITEMS V ON V.ITEM_ID = I.ID AND V.PERIOD_ID = :PERIOD_ID
                ORDER BY DISPLAY_ORDER";

            var result = await _oracleService.ExecuteQueryAsync(sql, r => new PayrollItemModel
            {
                ID = Convert.ToDecimal(r["ID"]),
                ITEM_CODE = r["ITEM_CODE"]?.ToString() ?? string.Empty,
                ITEM_NAME = r["ITEM_NAME"]?.ToString() ?? string.Empty,
                ITEM_TYPE = r["ITEM_TYPE"]?.ToString() ?? string.Empty,
                IS_VISIBLE = Convert.ToInt32(r["IS_VISIBLE"]),
                DISPLAY_ORDER = Convert.ToDecimal(r["DISPLAY_ORDER"]),
                UNIT = r["UNIT"]?.ToString()
            }, new OracleParameter("PERIOD_ID", periodId));

            return Ok(new { success = true, data = result });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    [HttpPost("items/update")]
    public async Task<IActionResult> UpdateVisibility([FromBody] dynamic model)
    {
        try
        {
            decimal periodId = model.PERIOD_ID;
            var items = ((Newtonsoft.Json.Linq.JArray)model.Items).ToObject<List<PayrollItemModel>>();

            await using var scope = await _oracleService.BeginTransactionAsync();
            try
            {
                foreach (var item in items!)
                {
                    // ITEM_NAME_OVERRIDE lưu RIÊNG cho từng kỳ (PERIOD_ID, ITEM_ID) — trước đây
                    // UPDATE thẳng HR_PAYROLL_ITEMS (danh mục dùng chung mọi kỳ), sửa tên ở 1 kỳ làm
                    // đổi luôn tên ở các kỳ khác kể cả kỳ cũ đã công bố (bug thật, audit 2026-10-09).
                    string sql = @"
                        MERGE INTO HRMS.HR_PAYROLL_PERIOD_ITEMS T
                        USING (SELECT :PERIOD_ID PI, :ITEM_ID II FROM DUAL) S
                        ON (T.PERIOD_ID = S.PI AND T.ITEM_ID = S.II)
                        WHEN MATCHED THEN UPDATE SET IS_VISIBLE = :IS_VISIBLE, ITEM_NAME_OVERRIDE = :ITEM_NAME
                        WHEN NOT MATCHED THEN INSERT (PERIOD_ID, ITEM_ID, IS_VISIBLE, ITEM_NAME_OVERRIDE)
                                              VALUES (:PERIOD_ID, :ITEM_ID, :IS_VISIBLE, :ITEM_NAME)";

                    await _oracleService.ExecuteNonQueryAsync(scope, sql,
                        new OracleParameter("PERIOD_ID", periodId),
                        new OracleParameter("ITEM_ID", item.ID),
                        new OracleParameter("IS_VISIBLE", item.IS_VISIBLE),
                        new OracleParameter("ITEM_NAME", string.IsNullOrEmpty(item.ITEM_NAME) ? (object)DBNull.Value : item.ITEM_NAME));
                }
                await scope.CommitAsync();
            }
            catch
            {
                await scope.RollbackAsync();
                throw;
            }
            return Ok(new { success = true, message = "Cập nhật hiển thị thành công" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // Trước đây: batch đầu tiên xoá sạch HR_PAYROLL_DATA của cả kỳ lương rồi ghi đè dần từng batch
    // (không transaction, không rollback) — nếu batch giữa chừng lỗi (mất mạng, timeout...) thì dữ
    // liệu cũ đã mất mà dữ liệu mới chưa upload đủ, không cách nào khôi phục.
    // Giờ đổi sang MERGE (upsert) cho từng batch, dọn dữ liệu cũ CHỈ trong phạm vi từng nhân viên có
    // trong batch đó (cột nào bị bỏ khỏi file mới thì bị xoá cho đúng nhân viên đó), gói trong 1
    // transaction cho mỗi request — batch nào lỗi thì tự rollback, không đụng gì tới nhân viên đã
    // xử lý ở batch trước hoặc chưa tới lượt ở batch sau.
    // Kỳ đã công bố: KHÔNG cho tải lên / dọn dữ liệu nữa (trang Admin chỉ ẩn nút, gọi thẳng API trước đây vẫn ghi đè
    // hoặc xoá được lương NV đang xem — rà lỗi 12/12/2026). Muốn sửa kỳ đã công bố phải có quy trình riêng.
    private async Task<bool> IsPublishedAsync(decimal periodId) => (await _oracleService.ExecuteQueryAsync(
        "SELECT IS_PUBLISHED FROM HRMS.HR_PAYROLL_PERIOD WHERE ID = :ID", r => Convert.ToInt32(r["IS_PUBLISHED"]),
        new OracleParameter("ID", periodId))).FirstOrDefault() == 1;

    // GET apiHR/payslip/period-empcds?periodId= — mã NV đang có dữ liệu trong kỳ: trang Admin đếm "X NV không có trong file
    // sẽ bị XOÁ" trước khi Import (Import = thay toàn bộ kỳ, user chốt 12/12/2026)
    [HttpGet("period-empcds")]
    public async Task<IActionResult> GetPeriodEmpCds(decimal periodId)
    {
        try
        {
            var list = await _oracleService.ExecuteQueryAsync(
                "SELECT DISTINCT EMPCD FROM HRMS.HR_PAYROLL_DATA WHERE PERIOD_ID = :ID",
                r => r["EMPCD"].ToString()!, new OracleParameter("ID", periodId));
            return Ok(new { success = true, data = list });
        }
        catch (Exception ex) { return Ok(new { success = false, message = ex.Message }); }
    }

    [HttpPost("upload")]
    public async Task<IActionResult> UploadPayslip([FromBody] dynamic model)
    {
        try
        {
            decimal periodId = model.PERIOD_ID;
            if (await IsPublishedAsync(periodId))
                return Ok(new { success = false, message = "Kỳ lương đã công bố — không tải lên được nữa" });
            var data = ((Newtonsoft.Json.Linq.JArray)model.Data).ToObject<List<PayslipUploadRow>>();

            if (data == null || data.Count == 0)
                return Ok(new { success = false, message = "Không có dữ liệu upload" });

            string sqlItems = "SELECT ID, ITEM_CODE FROM HRMS.HR_PAYROLL_ITEMS";
            var items = await _oracleService.ExecuteQueryAsync(sqlItems, r => new { ID = Convert.ToDecimal(r["ID"]), CODE = r["ITEM_CODE"]?.ToString() ?? "" });
            var codeToId = items.ToDictionary(x => x.CODE, x => x.ID, StringComparer.OrdinalIgnoreCase);

            int successCount = 0;

            var pIds = new List<decimal>();
            var eCodes = new List<string>();
            var iIds = new List<decimal>();
            var amts = new List<object>();
            var tVals = new List<object>();
            var empItemIds = new Dictionary<string, List<decimal>>(StringComparer.OrdinalIgnoreCase);

            foreach (var row in data)
            {
                if (string.IsNullOrEmpty(row.EmpCd)) continue;

                bool hasDataForRow = false;
                var thisEmpItemIds = new List<decimal>();
                foreach (var uploadItem in row.Items)
                {
                    if (string.IsNullOrEmpty(uploadItem.Code)) continue;
                    if (!codeToId.TryGetValue(uploadItem.Code, out decimal itemId)) continue;

                    var val = uploadItem.NumValue;
                    var textVal = uploadItem.TextValue;
                    if (val == null && string.IsNullOrEmpty(textVal)) continue;

                    pIds.Add(periodId);
                    eCodes.Add(row.EmpCd);
                    iIds.Add(itemId);
                    amts.Add((object?)val ?? DBNull.Value);
                    tVals.Add((object?)textVal ?? DBNull.Value);
                    thisEmpItemIds.Add(itemId);
                    hasDataForRow = true;
                }
                if (hasDataForRow)
                {
                    successCount++;
                    empItemIds[row.EmpCd] = thisEmpItemIds;
                }
            }

            if (pIds.Count > 0)
            {
                await using var scope = await _oracleService.BeginTransactionAsync();
                try
                {
                    string sqlMerge = @"
                        MERGE INTO HRMS.HR_PAYROLL_DATA T
                        USING (SELECT :PERIOD_ID PID, :EMPCD ECD, :ITEM_ID IID FROM DUAL) S
                        ON (T.PERIOD_ID = S.PID AND T.EMPCD = S.ECD AND T.ITEM_ID = S.IID)
                        WHEN MATCHED THEN UPDATE SET T.AMOUNT = :AMOUNT, T.TEXT_VALUE = :TEXT_VAL
                        WHEN NOT MATCHED THEN INSERT (PERIOD_ID, EMPCD, ITEM_ID, AMOUNT, TEXT_VALUE)
                                              VALUES (:PERIOD_ID, :EMPCD, :ITEM_ID, :AMOUNT, :TEXT_VAL)";

                    await _oracleService.ExecuteBulkInsertAsync(scope, sqlMerge, pIds.Count,
                        new OracleParameter("PERIOD_ID", OracleDbType.Decimal) { Value = pIds.ToArray() },
                        new OracleParameter("EMPCD", OracleDbType.Varchar2) { Value = eCodes.ToArray() },
                        new OracleParameter("ITEM_ID", OracleDbType.Decimal) { Value = iIds.ToArray() },
                        new OracleParameter("AMOUNT", OracleDbType.Decimal) { Value = amts.ToArray() },
                        new OracleParameter("TEXT_VAL", OracleDbType.Varchar2) { Value = tVals.ToArray() }
                    );

                    var allItemIds = items.Select(x => x.ID).ToList();
                    var delPids = new List<decimal>();
                    var delECodes = new List<string>();
                    var delIIds = new List<decimal>();
                    foreach (var kv in empItemIds)
                    {
                        var uploadedSet = new HashSet<decimal>(kv.Value);
                        foreach (var itemId in allItemIds)
                        {
                            if (uploadedSet.Contains(itemId)) continue;
                            delPids.Add(periodId);
                            delECodes.Add(kv.Key);
                            delIIds.Add(itemId);
                        }
                    }

                    if (delPids.Count > 0)
                    {
                        string sqlCleanup = @"
                            DELETE FROM HRMS.HR_PAYROLL_DATA
                            WHERE PERIOD_ID = :PERIOD_ID AND EMPCD = :EMPCD AND ITEM_ID = :ITEM_ID";
                        await _oracleService.ExecuteBulkInsertAsync(scope, sqlCleanup, delPids.Count,
                            new OracleParameter("PERIOD_ID", OracleDbType.Decimal) { Value = delPids.ToArray() },
                            new OracleParameter("EMPCD", OracleDbType.Varchar2) { Value = delECodes.ToArray() },
                            new OracleParameter("ITEM_ID", OracleDbType.Decimal) { Value = delIIds.ToArray() }
                        );
                    }

                    await scope.CommitAsync();
                }
                catch
                {
                    await scope.RollbackAsync();
                    throw;
                }
            }

            return Ok(new { success = true, message = $"Đã upload thành công {successCount}/{data.Count} nhân viên" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    // Gọi sau khi CLIENT đã upload xong TOÀN BỘ batch thành công — dọn nhân viên hoàn toàn vắng mặt
    // trong lần upload mới (vd nghỉ việc, hoặc vô tình bị bỏ sót khỏi file) khỏi kỳ lương này.
    // Chỉ xoá sau khi chắc chắn upload thành công toàn bộ, không chạy giữa chừng — tránh mất data
    // nếu upload bị lỗi/đứt giữa chừng.
    [HttpPost("finalize-upload")]
    public async Task<IActionResult> FinalizeUpload([FromBody] dynamic model)
    {
        try
        {
            decimal periodId = model.PERIOD_ID;
            if (await IsPublishedAsync(periodId))
                return Ok(new { success = false, message = "Kỳ lương đã công bố — không dọn dữ liệu được nữa" });
            var empCds = ((Newtonsoft.Json.Linq.JArray)model.EmpCds).ToObject<List<string>>() ?? new List<string>();
            empCds = empCds.Where(e => !string.IsNullOrEmpty(e)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            if (empCds.Count == 0)
                return Ok(new { success = false, message = "Danh sách nhân viên trống, không dọn dữ liệu để tránh xoá nhầm" });

            const int chunkSize = 900; // Oracle giới hạn ~1000 phần tử literal trong 1 IN-list
            var notInClauses = new List<string>();
            var parameters = new List<OracleParameter>{ new OracleParameter("PERIOD_ID", periodId) };
            int chunkIdx = 0;
            foreach (var chunk in empCds.Select((e, i) => new { e, i })
                                         .GroupBy(x => x.i / chunkSize)
                                         .Select(g => g.Select(x => x.e).ToList()))
            {
                var pNames = chunk.Select((_, j) => $"E{chunkIdx}_{j}").ToList();
                notInClauses.Add($"EMPCD NOT IN ({string.Join(",", pNames.Select(p => ":" + p))})");
                for (int j = 0; j < chunk.Count; j++)
                    parameters.Add(new OracleParameter(pNames[j], chunk[j]));
                chunkIdx++;
            }

            string sql = $"DELETE FROM HRMS.HR_PAYROLL_DATA WHERE PERIOD_ID = :PERIOD_ID AND {string.Join(" AND ", notInClauses)}";
            int deleted = await _oracleService.ExecuteNonQueryAsync(sql, parameters.ToArray());

            return Ok(new { success = true, message = $"Đã dọn {deleted} dòng dữ liệu cũ của nhân viên không còn trong file upload" });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    [HttpGet("my-payslip")]
    public async Task<IActionResult> GetMyPayslip(string empcd, decimal periodId)
    {
        try
        {
            // Endpoint tự xem phiếu lương của CHÍNH mình — PHẢI tự chặn lại bằng IS_PUBLISHED, không
            // được tin tưởng màn hình danh sách đã lọc sẵn phía trên. PERIOD_ID là số tăng dần, NV
            // đoán/gọi thẳng URL với periodId của kỳ CHƯA công bố vẫn xem được dữ liệu lương thật của
            // chính mình — lỗ hổng thật, phát hiện lúc audit tính năng hẹn giờ công bố (2026-10-09).
            var pub = await _oracleService.ExecuteQueryAsync(
                "SELECT IS_PUBLISHED FROM HRMS.HR_PAYROLL_PERIOD WHERE ID = :ID",
                r => Convert.ToInt32(r["IS_PUBLISHED"]),
                new OracleParameter("ID", periodId));
            if (pub.Count == 0 || pub[0] != 1)
                return Ok(new { success = false, message = "Kỳ lương này chưa được công bố" });

            // Tên cột lấy theo NVL(tên riêng của KỲ NÀY, tên chung) — xem ghi chú ở GetItemsVisibility.
            string sql = @"
                SELECT I.ITEM_CODE, NVL(V.ITEM_NAME_OVERRIDE, I.ITEM_NAME) ITEM_NAME, I.ITEM_TYPE, I.UNIT, D.AMOUNT, D.TEXT_VALUE,
                       NVL(V.IS_VISIBLE, I.IS_VISIBLE_DEFAULT) IS_VISIBLE
                FROM HRMS.HR_PAYROLL_ITEMS I
                LEFT JOIN HRMS.HR_PAYROLL_DATA D ON D.ITEM_ID = I.ID AND D.PERIOD_ID = :PERIOD_ID AND D.EMPCD = :EMPCD
                LEFT JOIN HRMS.HR_PAYROLL_PERIOD_ITEMS V ON V.ITEM_ID = I.ID AND V.PERIOD_ID = :PERIOD_ID2
                WHERE NVL(V.IS_VISIBLE, I.IS_VISIBLE_DEFAULT) = 1
                ORDER BY I.DISPLAY_ORDER";

            var result = await _oracleService.ExecuteQueryAsync(sql, r => new PayrollDataModel
            {
                ITEM_CODE = r["ITEM_CODE"]?.ToString() ?? string.Empty,
                ITEM_NAME = r["ITEM_NAME"]?.ToString() ?? string.Empty,
                ITEM_TYPE = r["ITEM_TYPE"]?.ToString() ?? string.Empty,
                AMOUNT = r["AMOUNT"] == DBNull.Value ? null : Convert.ToDecimal(r["AMOUNT"]),
                TEXT_VALUE = r["TEXT_VALUE"]?.ToString() ?? string.Empty,
                IS_VISIBLE = Convert.ToInt32(r["IS_VISIBLE"]),
                UNIT = r["UNIT"]?.ToString()
            },
            new OracleParameter("PERIOD_ID", periodId),
            new OracleParameter("EMPCD", empcd),
            new OracleParameter("PERIOD_ID2", periodId));

            return Ok(new { success = true, data = result });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    [HttpGet("admin/list")]
    public async Task<IActionResult> GetAdminList(decimal periodId, string? search = null, int page = 1, int page_size = 100)
    {
        try
        {
            if (page < 1) page = 1;
            if (page_size < 1) page_size = 100;
            int offset = (page - 1) * page_size;
            string searchPattern = string.IsNullOrEmpty(search) ? "%" : "%" + search.ToUpper() + "%";

            string sqlTotal = @"
                SELECT COUNT(DISTINCT D.EMPCD) FROM HRMS.HR_PAYROLL_DATA D
                JOIN HRMS.ECM100 E ON E.EMPCD = D.EMPCD
                WHERE D.PERIOD_ID = :PERIOD_ID AND (D.EMPCD LIKE :SEARCH OR UPPER(E.CNAME) LIKE :SEARCH2)";

            var totalRows = await _oracleService.ExecuteQueryAsync(sqlTotal, r => r[0],
                new OracleParameter("PERIOD_ID", periodId),
                new OracleParameter("SEARCH", searchPattern),
                new OracleParameter("SEARCH2", searchPattern));
            
            int total = totalRows.Count > 0 ? Convert.ToInt32(totalRows[0]) : 0;
            int totalPages = (int)Math.Ceiling((double)total / page_size);

            string sqlEmp = @"
                SELECT * FROM (
                    SELECT T.EMPCD, T.CNAME, ROW_NUMBER() OVER (ORDER BY T.EMPCD) RN
                    FROM (
                        SELECT DISTINCT D.EMPCD, E.CNAME FROM HRMS.HR_PAYROLL_DATA D
                        JOIN HRMS.ECM100 E ON E.EMPCD = D.EMPCD
                        WHERE D.PERIOD_ID = :PERIOD_ID AND (D.EMPCD LIKE :SEARCH OR UPPER(E.CNAME) LIKE :SEARCH2)
                    ) T
                ) WHERE RN > :OFFSET AND RN <= :OFFSET + :PAGE_SIZE";

            var emps = await _oracleService.ExecuteQueryAsync(sqlEmp, r => new {
                EMPCD = r["EMPCD"]?.ToString() ?? string.Empty,
                CNAME = r["CNAME"]?.ToString() ?? string.Empty
            },
            new OracleParameter("PERIOD_ID", periodId),
            new OracleParameter("SEARCH", searchPattern),
            new OracleParameter("SEARCH2", searchPattern),
            new OracleParameter("OFFSET", offset),
            new OracleParameter("PAGE_SIZE", page_size));

            if (emps.Count == 0) return Ok(new { success = true, total = total, data = new List<object>() });

            var empParams = emps.Select((e, i) => new OracleParameter($"EMP{i}", e.EMPCD)).ToList();
            var inClause  = string.Join(",", empParams.Select(p => ":" + p.ParameterName));
            string sqlAllDetails = $@"
                SELECT D.EMPCD, I.ITEM_CODE, NVL(V.ITEM_NAME_OVERRIDE, I.ITEM_NAME) ITEM_NAME, I.ITEM_TYPE, I.UNIT, D.AMOUNT, D.TEXT_VALUE
                FROM HRMS.HR_PAYROLL_ITEMS I
                LEFT JOIN HRMS.HR_PAYROLL_DATA D ON D.ITEM_ID = I.ID AND D.PERIOD_ID = :PERIOD_ID
                LEFT JOIN HRMS.HR_PAYROLL_PERIOD_ITEMS V ON V.ITEM_ID = I.ID AND V.PERIOD_ID = :PERIOD_ID2
                WHERE D.EMPCD IN ({inClause})
                ORDER BY D.EMPCD, I.DISPLAY_ORDER";

            var allParams = new List<OracleParameter> { new OracleParameter("PERIOD_ID", periodId), new OracleParameter("PERIOD_ID2", periodId) };
            allParams.AddRange(empParams);

            var allDetails = await _oracleService.ExecuteQueryAsync(sqlAllDetails, r => new {
                EMPCD = r["EMPCD"]?.ToString() ?? string.Empty,
                Detail = new PayrollDataModel {
                    ITEM_CODE = r["ITEM_CODE"]?.ToString() ?? string.Empty,
                    ITEM_NAME = r["ITEM_NAME"]?.ToString() ?? string.Empty,
                    ITEM_TYPE = r["ITEM_TYPE"]?.ToString() ?? string.Empty,
                    AMOUNT = r["AMOUNT"] == DBNull.Value ? null : Convert.ToDecimal(r["AMOUNT"]),
                    TEXT_VALUE = r["TEXT_VALUE"]?.ToString() ?? string.Empty,
                    IS_VISIBLE = 1,
                    UNIT = r["UNIT"]?.ToString()
                }
            }, allParams.ToArray());

            var list = emps.Select(e => new PayslipAdminDetailModel {
                EMPCD = e.EMPCD,
                EMP_NAME = e.CNAME,
                Details = allDetails.Where(d => d.EMPCD == e.EMPCD).Select(d => d.Detail).ToList()
            }).ToList();

            return Ok(new { success = true, total, page, page_size, total_pages = totalPages, data = list });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }

    [HttpGet("admin/export")]
    public async Task<IActionResult> ExportAdminList(decimal periodId)
    {
        try
        {
            string sqlEmp = @"
                SELECT DISTINCT D.EMPCD, E.CNAME FROM HRMS.HR_PAYROLL_DATA D
                JOIN HRMS.ECM100 E ON E.EMPCD = D.EMPCD
                WHERE D.PERIOD_ID = :PERIOD_ID ORDER BY D.EMPCD";

            var emps = await _oracleService.ExecuteQueryAsync(sqlEmp, r => new {
                EMPCD = r["EMPCD"]?.ToString() ?? string.Empty,
                CNAME = r["CNAME"]?.ToString() ?? string.Empty
            }, new OracleParameter("PERIOD_ID", periodId));

            if (emps.Count == 0) return Ok(new { success = true, data = new List<object>() });

            string sqlAllDetails = @"
                SELECT D.EMPCD, I.ITEM_CODE, NVL(V.ITEM_NAME_OVERRIDE, I.ITEM_NAME) ITEM_NAME, I.ITEM_TYPE, I.UNIT, D.AMOUNT, D.TEXT_VALUE
                FROM HRMS.HR_PAYROLL_ITEMS I
                LEFT JOIN HRMS.HR_PAYROLL_DATA D ON D.ITEM_ID = I.ID AND D.PERIOD_ID = :PERIOD_ID
                LEFT JOIN HRMS.HR_PAYROLL_PERIOD_ITEMS V ON V.ITEM_ID = I.ID AND V.PERIOD_ID = :PERIOD_ID2
                ORDER BY D.EMPCD, I.DISPLAY_ORDER";

            var allDetails = await _oracleService.ExecuteQueryAsync(sqlAllDetails, r => new {
                EMPCD = r["EMPCD"]?.ToString() ?? string.Empty,
                Detail = new PayrollDataModel {
                    ITEM_CODE = r["ITEM_CODE"]?.ToString() ?? string.Empty,
                    ITEM_NAME = r["ITEM_NAME"]?.ToString() ?? string.Empty,
                    ITEM_TYPE = r["ITEM_TYPE"]?.ToString() ?? string.Empty,
                    AMOUNT = r["AMOUNT"] == DBNull.Value ? null : Convert.ToDecimal(r["AMOUNT"]),
                    TEXT_VALUE = r["TEXT_VALUE"]?.ToString() ?? string.Empty,
                    IS_VISIBLE = 1,
                    UNIT = r["UNIT"]?.ToString()
                }
            }, new OracleParameter("PERIOD_ID", periodId), new OracleParameter("PERIOD_ID2", periodId));

            var list = emps.Select(e => new PayslipAdminDetailModel {
                EMPCD = e.EMPCD,
                EMP_NAME = e.CNAME,
                Details = allDetails.Where(d => d.EMPCD == e.EMPCD).Select(d => d.Detail).ToList()
            }).ToList();

            return Ok(new { success = true, data = list });
        }
        catch (Exception ex)
        {
            return Ok(new { success = false, message = ex.Message });
        }
    }
}
