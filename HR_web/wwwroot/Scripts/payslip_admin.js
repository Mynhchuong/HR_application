/**
 * Payslip Admin Logic
 * Handles Import, Visibility and Period management
 */

const PAYSLIP_ITEMS = [
    'L_CB', 'L_BH_TC', 'NGAY_CONG', 'GIO_CONG', 'TONG_NGAY_LV', 'TIEN_NGAY_LV', 'TONG_CA_DEM', 'PC_CA_DEM',
    'GIO_TC_NGAY', 'L_TC_NGAY', 'GIO_TC_DEM', 'L_TC_DEM', 'GIO_TC_CN', 'L_TC_CN', 'GIO_TC_LE_NGAY', 'L_TC_LE_NGAY',
    'GIO_TC_LE_DEM', 'L_TC_LE_DEM', 'PC_DAC_BIET', 'PC_TRACH_NHIEM', 'PC_HUAN_LUYEN', 'PC_KY_NANG', 'PC_THAM_NIEN',
    'THUONG_CHUYEN_CAN', 'PC_DI_LAI', 'PC_CONG_VIEC', 'PC_CON_NHO', 'PC_PHU_NU', 'PC_THU_HUT', 'PC_NHA_TRO',
    'THUONG_ABC', 'THUONG_MOLD', 'PC_WD', 'THUONG_CNM', 'TRUY_LANH', 'KSK_HS_VEXE', 'THUONG_GT_CNM',
    'MUNG_CUOI_PD', 'KHAC_TIEN_BH', 'KHAC', 'HOAN_THUE_2025', 'TONG_CONG', 'KT_BHXH', 'KT_BHYT', 'KT_BHTN',
    'KT_TNCN', 'KT_DOAN_PHI', 'KT_THUE_2025', 'TONG_KHAU_TRU', 'SO_NGUOI_PT', 'INFO_NGUOI_PT', 'THUC_LANH',
    'TONG_PN_2026', 'PN_2026_THANG', 'PN_DA_DUNG', 'PN_2026_CON_LAI', 'PN_2025_DA_DUNG', 'PN_2025_CON_LAI',
    'RESERVE_1', 'RESERVE_2', 'RESERVE_3', 'RESERVE_4', 'RESERVE_5'
];

$(document).ready(function () {
    let currentPeriodId = null;
    let excelData = [];

    // Mọi action đổi dữ liệu (tạo/xóa/sửa/upload/công bố kỳ lương) đã thêm [ValidateAntiForgeryToken]
    // phía server nhưng JS trước đây KHÔNG gửi token gì cả — mọi request sẽ bị 400 (audit 2026-10-09,
    // đây là trang admin DUY NHẤT trong code thiếu CSRF token, lỡ bị khai thác là xóa/sửa được dữ
    // liệu lương qua trang giả mạo trong lúc HR đang đăng nhập). Set 1 lần cho mọi $.post/$.ajax sau
    // đây trong trang, đúng tên header server đã quen đọc (xem inquiry-chat.js).
    const csrfToken = $('input[name="__RequestVerificationToken"]').val() || '';
    $.ajaxSetup({ headers: { 'RequestVerificationToken': csrfToken } });

    // Escape HTML — ITEM_NAME/TEXT_VALUE/tên nhân viên có thể chứa ký tự đặc biệt,
    // không escape thì render thẳng vào HTML sẽ mở đường cho XSS
    function escapeHtml(str) {
        if (str === null || str === undefined) return '';
        return String(str)
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;')
            .replace(/'/g, '&#39;');
    }

    function parseExcelNumber(val) {
        if (val === undefined || val === null || val === "" || val === "-" || val === " - ") return null;
        if (typeof val === 'number') return val;
        if (typeof val === 'string') {
            // Remove commas and spaces
            let cleaned = val.replace(/,/g, '').replace(/\s/g, '');
            let n = parseFloat(cleaned);
            return isNaN(n) ? null : n;
        }
        return null;
    }

    // 1. Thay đổi kỳ lương
    $('#selectPeriod').on('change', function () {
        currentPeriodId = parseExcelNumber($(this).val());
        const isPublished = $(this).find(':selected').data('published') == 1;

        if (currentPeriodId) {
            $('#btnExportExcel').show();
            $('#divDataPreview').show();
            loadAdminData(1);

            showAutoInfo();
            if (isPublished) {
                $('#btnRelease, #btnConfigColumns, #btnUploadExcel').hide();
                $('#divPeriodDraftActions').hide();
            } else {
                $('#btnRelease').show().html('<i class="fas fa-paper-plane me-1"></i> Công bố');
                $('#btnConfigColumns, #btnUploadExcel').show();
                $('#divPeriodDraftActions').show();
            }
        } else {
            $('#btnConfigColumns, #btnUploadExcel, #btnExportExcel, #btnRelease').hide();
            $('#divDataPreview').hide();
            $('#divPeriodDraftActions').hide();
        }
    });

    // Mặc định ngày cho Modal Kỳ mới
    const now = new Date();
    const firstDay = new Date(now.getFullYear(), now.getMonth(), 1);
    const lastDay = new Date(now.getFullYear(), now.getMonth() + 1, 0);

    $('#txtDateFrom').val(firstDay.toISOString().substring(0, 10));
    $('#txtDateTo').val(lastDay.toISOString().substring(0, 10));

    // Toggle hẹn giờ
    $('#chkAutoPublish').on('change', function() {
        if ($(this).is(':checked')) {
            $('#divPublishTime').slideDown();
        } else {
            $('#divPublishTime').slideUp();
        }
    });

    // 2. Tạo kỳ lương mới
    $('#btnCreatePeriodSave').on('click', function () {
        const name = $('#txtPeriodName').val();
        const start = $('#txtDateFrom').val();
        const end = $('#txtDateTo').val();
        const isAutoPublish = $('#chkAutoPublish').is(':checked') ? 1 : 0;
        // Bỏ tick thì KHÔNG gửi ngày dù ô input còn giữ giá trị cũ (chỉ bị ẩn, không bị xóa) — tránh
        // lưu PUBLISH_DATE rác vào DB trong khi IS_AUTO_PUBLISH=0 (audit 2026-10-09).
        const publishDate = isAutoPublish ? $('#txtPublishDate').val() : null;
        const remark = $('#txtRemark').val();

        if (!name) { AlertHelper.warn('Vui lòng nhập tên kỳ lương'); return; }
        if (isAutoPublish && !publishDate) { AlertHelper.warn('Vui lòng chọn ngày giờ tự động công bố'); return; }

        const payload = {
            periodName: name,
            start: start,
            end: end,
            isAutoPublish: isAutoPublish,
            publishDate: publishDate,
            remark: remark
        };

        // Chặn bấm 2 lần (double-click/mạng chậm) tạo ra 2 kỳ lương gần giống nhau (audit 2026-10-09).
        const $btn = $(this).prop('disabled', true);
        $.post('CreatePeriod', payload, function (res) {
            if (res.success) {
                AlertHelper.success('Tạo kỳ lương mới thành công');
                setTimeout(() => location.reload(), 1500);
            } else {
                AlertHelper.error(res.message);
            }
        }).always(() => $btn.prop('disabled', false));
    });

    // 3. Cấu hình hiển thị
    $('#btnConfigColumns').on('click', function () {
        $.get('GetItemsVisibility', { periodId: currentPeriodId }, function (res) {
            if (res.success) {
                let html = '';
                res.data.forEach(item => {
                    const unitHtml = item.UNIT ? `<span class="badge bg-light text-secondary ms-1">${escapeHtml(item.UNIT)}</span>` : '';
                    html += `
                        <tr>
                            <td class="ps-4">${item.DISPLAY_ORDER}</td>
                            <td>
                                <div class="d-flex flex-column gap-1">
                                    <div class="d-flex align-items-center">
                                        <input type="text" class="form-control form-control-sm border ps-2 w-75 item-name-input" data-id="${item.ID}" value="${escapeHtml(item.ITEM_NAME)}">
                                        ${unitHtml}
                                    </div>
                                    <p class="text-xs text-secondary mb-0">${escapeHtml(item.ITEM_CODE)}</p>
                                </div>
                            </td>
                            <td><span class="badge badge-sm bg-light text-dark border">${item.ITEM_TYPE}</span></td>
                            <td class="text-center">
                                <div class="form-check form-switch d-inline-block">
                                    <input class="form-check-input item-visibility-toggle" type="checkbox" 
                                           data-id="${item.ID}" ${item.IS_VISIBLE == 1 ? 'checked' : ''}>
                                </div>
                            </td>
                        </tr>
                    `;
                });
                $('#tbodyConfigItems').html(html);
                $('#modalConfigColumns').modal('show');
            }
        });
    });

    $('#btnSaveConfig').on('click', function () {
        const items = [];
        $('#tbodyConfigItems tr').each(function () {
            const $row = $(this);
            const id = $row.find('.item-visibility-toggle').data('id');
            const isVisible = $row.find('.item-visibility-toggle').is(':checked') ? 1 : 0;
            const itemName = $row.find('.item-name-input').val().trim();

            items.push({
                ID: id,
                IS_VISIBLE: isVisible,
                ITEM_NAME: itemName
            });
        });

        const $btn = $(this).prop('disabled', true);
        $.ajax({
            url: 'UpdateItemsVisibility',
            type: 'POST',
            contentType: 'application/json',
            data: JSON.stringify({
                periodId: currentPeriodId,
                items: items
            }),
            success: function (res) {
                if (res.success) {
                    AlertHelper.success('Đã lưu cấu hình hiển thị');
                    $('#modalConfigColumns').modal('hide');
                } else {
                    AlertHelper.error(res.message);
                }
            }
        }).always(() => $btn.prop('disabled', false));
    });

    // Sửa tên kỳ lương
    $('#btnEditPeriodName').on('click', function () {
        const currentName = $('#selectPeriod').find(':selected').data('name') || '';
        $('#txtEditPeriodName').val(currentName);
        $('#modalEditPeriodName').modal('show');
    });

    $('#btnSavePeriodName').on('click', function () {
        const newName = $('#txtEditPeriodName').val().trim();
        if (!newName) { AlertHelper.warn('Vui lòng nhập tên kỳ lương'); return; }

        const $btn = $(this).prop('disabled', true);
        $.post('UpdatePeriodName', { id: currentPeriodId, periodName: newName }, function (res) {
            if (res.success) {
                AlertHelper.success('Đã cập nhật tên kỳ lương');
                const $opt = $('#selectPeriod').find(':selected');
                $opt.text(newName + ' (Nháp)').data('name', newName);
                $('#modalEditPeriodName').modal('hide');
            } else {
                AlertHelper.error(res.message);
            }
        }).always(() => $btn.prop('disabled', false));
    });

    // Sửa giờ hẹn tự động công bố
    $('#btnEditAutoPublish').on('click', function () {
        const $opt = $('#selectPeriod').find(':selected');
        const isAuto = $opt.data('autopublish') == 1;
        const publishDate = $opt.data('publishdate') || '';

        $('#chkEditAutoPublish').prop('checked', isAuto);
        $('#txtEditPublishDate').val(publishDate);
        $('#divEditPublishTime').toggle(isAuto);
        $('#divEditPublishOff').toggle(!isAuto);
        $('#modalEditAutoPublish').modal('show');
    });

    $('#chkEditAutoPublish').on('change', function () {
        const checked = $(this).is(':checked');
        $('#divEditPublishTime').toggle(checked);
        $('#divEditPublishOff').toggle(!checked);
    });

    $('#btnSaveAutoPublish').on('click', function () {
        const isAutoPublish = $('#chkEditAutoPublish').is(':checked') ? 1 : 0;
        // Bỏ tick thì KHÔNG gửi ngày dù ô input còn giữ giá trị cũ (chỉ bị ẩn, không bị xóa) — tránh
        // để lại PUBLISH_DATE cũ trong DB trong khi IS_AUTO_PUBLISH=0 (audit 2026-10-09).
        const publishDate = isAutoPublish ? $('#txtEditPublishDate').val() : null;

        if (isAutoPublish && !publishDate) { AlertHelper.warn('Vui lòng chọn ngày giờ tự động công bố'); return; }

        const $btn = $(this).prop('disabled', true);
        $.post('UpdateAutoPublish', { id: currentPeriodId, isAutoPublish: isAutoPublish, publishDate: publishDate }, function (res) {
            if (res.success) {
                AlertHelper.success('Đã cập nhật giờ hẹn công bố');
                const $opt = $('#selectPeriod').find(':selected');
                $opt.data('autopublish', isAutoPublish).data('publishdate', publishDate);
                const sTxt = autoInfoText();
                $opt.text($opt.data('name') + (sTxt ? ` (Hẹn công bố ${sTxt.replace(' ngày ', ' ')})` : ' (Nháp)'));
                showAutoInfo();
                $('#modalEditAutoPublish').modal('hide');
            } else {
                AlertHelper.error(res.message);
            }
        }).always(() => $btn.prop('disabled', false));
    });

    // Xóa kỳ lương
    $('#btnDeletePeriod').on('click', function () {
        const name = $('#selectPeriod').find(':selected').data('name') || 'kỳ này';
        const $btn = $(this);
        showConfirm(`Xóa kỳ lương "${name}"? Toàn bộ dữ liệu phiếu lương sẽ bị xóa vĩnh viễn!`, () => {
            $btn.prop('disabled', true);
            $.post('DeletePeriod', { id: currentPeriodId }, function (res) {
                if (res.success) {
                    AlertHelper.success('Đã xóa kỳ lương');
                    setTimeout(() => location.reload(), 1500);
                } else {
                    AlertHelper.error(res.message);
                }
            }).always(() => $btn.prop('disabled', false));
        });
    });

    // 4. Excel Import Logic
    $('#btnUploadExcel').on('click', function () {
        $('#fileInputExcel').val('');
        $('#fileInputLabel').text('Chọn file Excel (.xlsx, .xls)');
        $('#theadExcelPreview, #tbodyExcelPreview').empty();
        $('#excelStatus').text('');
        $('#btnStartUpload').prop('disabled', true);
        $('#modalUploadExcel').modal('show');
    });

    $('#fileInputExcel').on('change', function (e) {
        const file = e.target.files[0];
        if (!file) return;
        $('#fileInputLabel').text(file.name);
        $('#btnStartUpload').prop('disabled', true);
        $('#excelStatus').text('Đang tải danh sách items...');

        $.get('GetItemsVisibility', { periodId: currentPeriodId }, function (res) {
            if (!res.success) {
                AlertHelper.error('Không thể tải danh sách items: ' + (res.message || ''));
                $('#excelStatus').text('');
                return;
            }

            // Build ITEM_NAME (trimmed, lowercase) → ITEM_CODE lookup
            // Nếu 2 cột trùng tên (không phân biệt hoa/thường) thì cột sau sẽ đè cột trước khi khớp
            // Excel — cảnh báo rõ cho admin biết để đổi tên 1 trong 2 trước khi upload nhầm dữ liệu.
            const nameToCode = {};
            const dupNames = [];
            res.data.forEach(item => {
                const key = item.ITEM_NAME.trim().toLowerCase();
                if (nameToCode[key]) dupNames.push(item.ITEM_NAME);
                nameToCode[key] = item.ITEM_CODE;
            });
            if (dupNames.length > 0) {
                AlertHelper.warn('⚠ Có cột trùng tên trong cấu hình: ' + dupNames.join(', ') + ' — dữ liệu Excel có thể bị khớp nhầm cột. Nên đổi tên cho khác nhau trong "Cấu hình cột" trước khi upload.');
            }

            const reader = new FileReader();
            reader.onerror = function () {
                AlertHelper.error('Không thể đọc file, vui lòng thử lại');
            };
            reader.onload = function (evt) {
                const data = new Uint8Array(evt.target.result);
                const workbook = XLSX.read(data, { type: 'array' });
                const firstSheet = workbook.Sheets[workbook.SheetNames[0]];
                const json = XLSX.utils.sheet_to_json(firstSheet, { header: 1 });

                if (json.length < 2) {
                    AlertHelper.error('File Excel không đúng định dạng hoặc trống');
                    return;
                }

                // Col 0 = EMPCD, rest = item names matched to ITEM_CODE
                const headers = json[0];
                const colCodes = [null]; // index 0 is EmpCd
                const unmatchedHeaders = [];
                for (let i = 1; i < headers.length; i++) {
                    const headerName = headers[i] ? String(headers[i]).trim() : '';
                    const code = nameToCode[headerName.toLowerCase()] || null;
                    colCodes.push(code);
                    if (headerName && !code) unmatchedHeaders.push(headerName);
                }

                let headHtml = '<tr><th class="ps-2">EMPCD</th>';
                for (let i = 1; i < headers.length; i++) {
                    const cls = colCodes[i] ? '' : ' class="text-danger"';
                    headHtml += `<th${cls}>${escapeHtml(headers[i]) || 'N/A'}</th>`;
                }
                headHtml += '</tr>';
                $('#theadExcelPreview').html(headHtml);

                excelData = [];
                let bodyHtml = '';
                for (let i = 1; i < json.length; i++) {
                    const row = json[i];
                    if (!row[0]) continue;

                    const empCd = String(row[0]).trim();
                    const items = [];

                    bodyHtml += `<tr><td class="ps-2 fw-bold text-primary">${escapeHtml(empCd)}</td>`;

                    for (let j = 1; j < colCodes.length; j++) {
                        const code = colCodes[j];
                        const cellVal = row[j];
                        const numVal = parseExcelNumber(cellVal);
                        const displayVal = numVal !== null
                            ? numVal.toLocaleString()
                            : (cellVal !== undefined && cellVal !== null ? String(cellVal).trim() : '-');

                        if (i <= 50) bodyHtml += `<td>${escapeHtml(displayVal)}</td>`;

                        if (!code) continue;
                        if (numVal !== null) {
                            items.push({ Code: code, NumValue: numVal, TextValue: null });
                        } else {
                            const textVal = cellVal !== undefined && cellVal !== null ? String(cellVal).trim() : null;
                            if (textVal) items.push({ Code: code, NumValue: null, TextValue: textVal });
                        }
                    }
                    bodyHtml += '</tr>';

                    excelData.push({ EmpCd: empCd, Items: items });

                    if (i === 50) {
                        bodyHtml += '<tr><td colspan="100" class="text-center text-muted">... chỉ hiển thị 50 dòng nháp ...</td></tr>';
                    }
                }
                $('#tbodyExcelPreview').html(bodyHtml);

                let statusMsg = `Đã đọc ${excelData.length} nhân viên. Sẵn sàng Import.`;
                if (unmatchedHeaders.length > 0) {
                    const shown = unmatchedHeaders.slice(0, 3).join(', ');
                    statusMsg += ` ⚠ ${unmatchedHeaders.length} cột không khớp: ${shown}${unmatchedHeaders.length > 3 ? '...' : ''}`;
                }
                $('#excelStatus').text(statusMsg);
                $('#btnStartUpload').prop('disabled', false);
            };
            reader.readAsArrayBuffer(file);
        });
    });

    $('#btnStartUpload').on('click', async function () {
        const btn = $(this);
        // Import = THAY TOÀN BỘ kỳ: NV có trong kỳ mà không có trong file sẽ bị XOÁ phiếu lương (bước FinalizeUpload).
        // Trước đây hộp này ghi ngược "giữ nguyên NV không có trong file" (rà lỗi 12/12/2026) -> đếm và báo rõ số người bị xoá.
        let existing = [];
        try { const r = await $.get('GetPeriodEmpCds', { periodId: currentPeriodId }); if (r && r.success) existing = r.data || []; } catch (e) { }
        const inFile = new Set(excelData.map(r => String(r.EmpCd || '').trim().toUpperCase()).filter(Boolean));
        const removed = existing.filter(e => !inFile.has(String(e).trim().toUpperCase()));
        const escH = v => String(v).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
        const sample = removed.slice(0, 8).map(escH).join(', ') + (removed.length > 8 ? '…' : '');
        const msg = `File có <b>${inFile.size}</b> nhân viên — dữ liệu của họ sẽ được ghi mới.`
            + (removed.length
                ? `<div class="mt-2 text-danger fw-bold">⚠ ${removed.length} nhân viên đang có trong kỳ này nhưng KHÔNG có trong file sẽ bị XOÁ phiếu lương kỳ này.</div><div class="text-muted small mt-1">${sample}</div>`
                : `<div class="mt-2 text-success">Không có nhân viên nào bị xoá.</div>`)
            + '<div class="mt-2">Tiếp tục Import?</div>';
        showConfirm(msg, () => {
        btn.prop('disabled', true).html('<span class="spinner-border spinner-border-sm me-1"></span> Đang xử lý...');

        const batchSize = 50;
        let processedCount = 0;

        async function uploadNextBatch() {
            const batch = excelData.slice(processedCount, processedCount + batchSize);
            if (batch.length === 0) {
                // Toàn bộ batch đã upload thành công — giờ mới dọn nhân viên vắng mặt trong file mới
                // (chỉ chạy sau khi chắc chắn không còn batch nào lỗi, tránh mất data giữa chừng)
                try {
                    const allEmpCds = excelData.map(r => r.EmpCd);
                    const finRes = await $.ajax({
                        url: 'FinalizeUpload',
                        type: 'POST',
                        contentType: 'application/json',
                        data: JSON.stringify({ periodId: currentPeriodId, empCds: allEmpCds })
                    });
                    if (!finRes.success) {
                        AlertHelper.warn('Import xong nhưng dọn dữ liệu cũ thất bại: ' + finRes.message);
                    }
                } catch (e) {
                    AlertHelper.warn('Import xong nhưng không dọn được dữ liệu cũ, không ảnh hưởng dữ liệu vừa upload.');
                }
                AlertHelper.success('Hoàn tất Import dữ liệu cho ' + processedCount + ' nhân viên!');
                setTimeout(() => location.reload(), 2000);
                return;
            }

            try {
                const res = await $.ajax({
                    url: 'UploadData',
                    type: 'POST',
                    contentType: 'application/json',
                    data: JSON.stringify({
                        periodId: currentPeriodId,
                        data: batch,
                        isFirstBatch: processedCount === 0
                    })
                });

                if (res.success) {
                    processedCount += batch.length;
                    $('#excelStatus').text(`Đang Import: ${processedCount}/${excelData.length}...`);
                    uploadNextBatch();
                } else {
                    AlertHelper.error('Lỗi: ' + res.message + ' — Dữ liệu đã import trước đó vẫn còn nguyên, có thể bấm Import Lại an toàn.');
                    btn.prop('disabled', false).html('<i class="fas fa-check me-1"></i> Import Lại');
                }
            } catch (err) {
                AlertHelper.error('Lỗi kết nối server: ' + err.statusText);
                btn.prop('disabled', false).html('<i class="fas fa-check me-1"></i> Import Lại');
            }
        }

        uploadNextBatch();
        }, { html: true, okText: removed.length ? 'Import và xoá ' + removed.length + ' NV' : 'Import', okClass: removed.length ? 'btn-danger' : 'btn-success' }); // end showConfirm
    });

    // 5. Load data hien tai (Server side paging + search)
    let curPage = 1;
    let maxPage = 1;
    const pageSize = 100;
    let adminDataByEmpCd = {}; // EMPCD -> Details (đủ mọi cột, không lọc theo visibility) từ GetAdminList

    function loadAdminData(page) {
        curPage = page;
        const search = $('#txtSearchEmp').val().trim();

        $('#tbodyAdminData').html('<tr><td colspan="3" class="text-center py-4"><div class="spinner-border text-primary spinner-border-sm"></div> Đang tải...</td></tr>');

        $.get('GetAdminList', {
            periodId: currentPeriodId,
            search: search,
            page: page,
            pageSize: pageSize
        }, function (res) {
            if (res.success) {
                $('#spanTotalRecords').text(res.total);
                maxPage = Math.max(1, Math.ceil(res.total / pageSize));

                adminDataByEmpCd = {};
                res.data.forEach(row => { adminDataByEmpCd[row.EMPCD] = row.Details; });

                let html = '';
                if (res.data.length === 0) {
                    html = '<tr><td colspan="3" class="text-center text-muted py-4">Không tìm thấy dữ liệu</td></tr>';
                } else {
                    res.data.forEach(row => {
                        html += `
                            <tr>
                                <td class="ps-4">
                                    <div class="d-flex flex-column">
                                        <h6 class="mb-0 text-sm user-name vni-font" style="text-transform: uppercase;">${escapeHtml(row.EMP_NAME) || 'Unknown'}</h6>
                                        <p class="text-xs text-secondary mb-0">${escapeHtml(row.EMPCD)}</p>
                                    </div>
                                </td>
                                <td class="text-center">
                                    <button class="btn btn-link text-info text-gradient px-3 mb-0 btn-view-detail"
                                            data-empcd="${escapeHtml(row.EMPCD)}" data-name="${escapeHtml(row.EMP_NAME)}">
                                        <i class="fas fa-eye me-2"></i> Chi tiết
                                    </button>
                                </td>
                            </tr>
                        `;
                    });
                }
                $('#tbodyAdminData').html(html);
                renderPagination();
            }
        });
    }

    function renderPagination() {
        const $ul = $('#ulPagination').empty();
        const start = (curPage - 1) * pageSize + 1;
        const total = parseInt($('#spanTotalRecords').text());
        const end = Math.min(curPage * pageSize, total);

        $('#divPnlInfo').html(`Hiển thị <b>${start}-${end}</b> trong số <b>${total}</b> nhân viên`);

        const mkBtn = (label, p, disabled, active) => {
            const li = $('<li class="page-item">').toggleClass('disabled',!!disabled).toggleClass('active',!!active);
            $('<a class="page-link" href="javascript:;">').text(label).on('click', () => { if(!disabled && !active) loadAdminData(p); }).appendTo(li);
            return li;
        };

        $ul.append(mkBtn('«', 1, curPage <= 1));
        $ul.append(mkBtn('‹', curPage - 1, curPage <= 1));

        let from = Math.max(1, curPage - 2), to = Math.min(maxPage, curPage + 2);
        for(let p = from; p <= to; p++) $ul.append(mkBtn(p, p, false, p === curPage));

        $ul.append(mkBtn('›', curPage + 1, curPage >= maxPage));
        $ul.append(mkBtn('»', maxPage, curPage >= maxPage));
    }

    $('#txtSearchEmp').on('input', debounce(() => loadAdminData(1), 500));

    // 6. Xuất Excel Full
    $('#btnExportExcel').on('click', function () {
        const btn = $(this);
        const originalHtml = btn.html();
        btn.prop('disabled', true).html('<span class="spinner-border spinner-border-sm me-1"></span> Đang tải...');

        $.get('GetExportData', { periodId: currentPeriodId }, function (res) {
            if (res.success && res.data.length > 0) {
                const data = [];
                const headers = ['STT', 'Mã NV', 'Họ Tên'];
                const itemKeys = res.data[0].Details.map(d => d.ITEM_CODE);
                const itemNames = res.data[0].Details.map(d => d.ITEM_NAME);
                
                headers.push(...itemNames);
                data.push(headers);

                res.data.forEach((emp, index) => {
                    const row = [index + 1, emp.EMPCD, emp.EMP_NAME];
                    itemKeys.forEach(key => {
                        const d = emp.Details.find(x => x.ITEM_CODE === key);
                        row.push(d?.AMOUNT ?? d?.TEXT_VALUE ?? '');
                    });
                    data.push(row);
                });

                const ws = XLSX.utils.aoa_to_sheet(data);
                const wb = XLSX.utils.book_new();
                XLSX.utils.book_append_sheet(wb, ws, "Payslip_Data");
                XLSX.writeFile(wb, `Payslip_Export_${currentPeriodId}.xlsx`);
            } else {
                AlertHelper.warn('Không có dữ liệu để xuất');
            }
        }).always(() => {
            btn.prop('disabled', false).html(originalHtml);
        });
    });

    // Kỳ chưa công bố có hẹn giờ: hiện rõ "Sẽ tự công bố lúc..." để HR khỏi bấm tay (trước đây chỉ ghi "Nháp" — 12/12/2026)
    function autoInfoText() {
        const $o = $('#selectPeriod').find(':selected');
        const pd = String($o.data('publishdate') || '');
        if ($o.data('published') == 1 || $o.data('autopublish') != 1 || !pd) return '';
        const [d, t] = pd.split('T'); const [y, m, dd] = d.split('-');
        return `${t} ngày ${dd}/${m}/${y}`;
    }
    function showAutoInfo() {
        const t = autoInfoText();
        $('#divAutoPublishInfo').toggle(!!t).html(t ? `<i class="fas fa-clock me-1"></i> Sẽ TỰ ĐỘNG công bố lúc ${t} — không cần bấm "Công bố"` : '');
    }
    window.payslipShowAutoInfo = showAutoInfo;   // gọi lại sau khi Sửa giờ hẹn

    // 7. Công bố
    $('#btnRelease').on('click', function () {
        const $btn = $(this);
        const sched = autoInfoText();
        showConfirm(sched
            ? `Kỳ này đã hẹn <b>tự động công bố lúc ${sched}</b>. Công bố NGAY bây giờ (sớm hơn giờ hẹn)? Tất cả nhân viên sẽ thấy phiếu lương này.`
            : 'Sau khi công bố, tất cả nhân viên sẽ thấy phiếu lương này. Bạn chắc chứ?', () => {
            $btn.prop('disabled', true);
            $.post('ReleasePeriod', { id: currentPeriodId }, function (res) {
                if (res.success) {
                    AlertHelper.success(res.message);
                    setTimeout(() => location.reload(), 1500);
                } else {
                    AlertHelper.error(res.message || 'Lỗi công bố kỳ lương');
                }
            }).always(() => $btn.prop('disabled', false));
        }, { html: true, title: 'Xác nhận công bố', okText: sched ? 'Công bố ngay' : 'Công bố', okClass: 'btn-success', icon: 'publish', iconColor: '#16a34a', iconBg: '#dcfce7' });
    });

    // 8. Xem chi tiết — dùng Details đã có sẵn từ GetAdminList (KHÔNG lọc theo visibility),
    // để HR thấy đủ mọi cột đã upload kể cả cột đang ẩn với nhân viên (vd cột Dự phòng) khi QA dữ liệu.
    // Trước đây gọi lại API GetMyPayslip (API dành cho nhân viên xem) nên chỉ thấy cột đang hiển thị,
    // dễ tưởng nhầm upload lỗi khi thật ra cột đó chỉ đang bị ẩn.
    $(document).on('click', '.btn-view-detail', function() {
        const empcd = $(this).data('empcd');
        const name = $(this).data('name');

        $('#modalDetailName').text(name).addClass('user-name vni-font').css('text-transform', 'uppercase');
        $('#modalDetailEmpCd').text('Mã thẻ: ' + empcd);
        $('#modalViewDetail').modal('show');

        const details = (adminDataByEmpCd[empcd] || []).filter(item => item.AMOUNT !== null || (item.TEXT_VALUE && item.TEXT_VALUE !== ''));

        let html = '';
        details.forEach(item => {
            let valStr = item.AMOUNT !== null ? item.AMOUNT.toLocaleString() : (item.TEXT_VALUE || '-');
            if (item.UNIT && valStr !== '-') valStr += ' ' + item.UNIT;

            html += `
                <tr>
                    <td class="ps-4">
                        <span class="text-xs font-weight-bold">${escapeHtml(item.ITEM_NAME)}</span>
                    </td>
                    <td class="text-end pe-4">
                        <span class="text-xs font-weight-bold text-dark">${escapeHtml(valStr)}</span>
                    </td>
                </tr>
            `;
        });
        $('#tbodyDetailItems').html(html || '<tr><td colspan="2" class="text-center text-muted py-4">Không có dữ liệu chi tiết</td></tr>');
    });

    function debounce(fn, d) { let t; return function(){ clearTimeout(t); t=setTimeout(fn,d); }; }
});
