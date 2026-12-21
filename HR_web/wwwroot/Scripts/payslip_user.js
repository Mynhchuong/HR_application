/**
 * Payslip User Logic
 * Handles viewing personal payslip with premium UI
 */

$(document).ready(function () {
    // Escape HTML — TEXT_VALUE/ITEM_NAME có thể do HR nhập tự do (vd cột Dự phòng),
    // không escape thì nội dung độc hại trong ô Excel sẽ chạy thẳng trên trình duyệt nhân viên
    function escapeHtml(str) {
        if (str === null || str === undefined) return '';
        return String(str)
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;')
            .replace(/'/g, '&#39;');
    }

    // Chọn kỳ là hiện phiếu luôn (bỏ nút kính lúp — 12/12/2026)
    $('#selectPeriod').on('change', function () {
        const periodId = $(this).val();
        if (periodId) viewMyPayslip(periodId);
    });

    // Số tiền theo kiểu Việt Nam cố định (1.234.567) — trước đây theo cài đặt máy: máy tiếng Anh ra 1,234,567
    const fmt = n => Number(n).toLocaleString('vi-VN');

    // Ẩn / hiện số tiền (nút con mắt) — nhớ lựa chọn trên máy
    const EYE_KEY = 'payslip-hide-amounts';
    let hideAmounts = false;
    try { hideAmounts = localStorage.getItem(EYE_KEY) === '1'; } catch (e) { }
    function applyEye() {
        $('.ps-amt').each(function () { $(this).text(hideAmounts ? '••••••' : $(this).data('v')); });
        $('#btnPsEye').html(hideAmounts
            ? '<span class="material-symbols-rounded">visibility</span><span>Hiện số tiền</span>'
            : '<span class="material-symbols-rounded">visibility_off</span><span>Ẩn số tiền</span>');
    }
    $('#btnPsEye').on('click', function () { hideAmounts = !hideAmounts; try { localStorage.setItem(EYE_KEY, hideAmounts ? '1' : '0'); } catch (e) { } applyEye(); });

    // Khoản bằng 0 thu gọn, bấm để xem đủ — nút nằm cuối danh sách các khoản
    $('#psDetails').append($('#btnPsZero'));
    $('#btnPsZero').on('click', function () {
        const box = $('#psDetails').toggleClass('show-zero');
        $(this).text(box.hasClass('show-zero') ? 'Ẩn các khoản bằng 0' : $(this).data('label'));
    });

    // Đổi kỳ nhanh: chỉ nhận kết quả của lần chọn cuối (kỳ cũ về muộn không đè kỳ mới)
    let loadSeq = 0;

    function viewMyPayslip(periodId) {
        const seq = ++loadSeq;
        // Reset and hide
        $('#divPayslipDetail').hide();
        $('#divNoData').hide();
        $('#divPsError').hide();
        $('#divPsLoading').show();
        
        const selectedOption = $('#selectPeriod').find(':selected');
        const periodRemark = selectedOption.data('remark') || '';
        
        $('#hPeriodRemark').text(periodRemark);

        $.get('GetMyPayslip', { periodId: periodId }, function (res) {
            if (seq !== loadSeq) return;
            $('#divPsLoading').hide();
            if (res.success && res.data && res.data.length > 0) {
                const hasData = renderPayslip(res.data);
                if (hasData) {
                    $('#divPayslipDetail').fadeIn(400);
                } else {
                    $('#divNoData').fadeIn();
                }
            } else if (!res.success) {
                $('#divPsError').fadeIn();   // success=false là lỗi (hết phiên / máy chủ lỗi), không phải "chưa có phiếu"
            } else {
                $('#divNoData').fadeIn();
            }
        }).fail(function () {
            if (seq !== loadSeq) return;
            // Lỗi mạng/máy chủ ≠ chưa có phiếu — trước đây hiện "Chưa có phiếu lương kỳ này" làm NV hoảng
            $('#divPsLoading').hide();
            $('#divPsError').fadeIn();
        });
    }

    function renderPayslip(items) {
        let incomeHtml = '';
        let deductHtml = '';
        let infoHtml = '';
        let thucLanh = 0;
        let zeroCount = 0;

        items.forEach(item => {
            if (item.IS_VISIBLE == 0) return;

            // Simple value formatting
            let valStr = '-';
            if (item.AMOUNT !== null) {
                valStr = fmt(item.AMOUNT);
            } else if (item.TEXT_VALUE) {
                valStr = item.TEXT_VALUE;
            }

            // Append units (Prioritize database UNIT, fallback to hardcoded logic)
            if (item.UNIT) {
                valStr += ' ' + (/^vn[dđ]$/i.test(item.UNIT.trim()) ? 'VNĐ' : item.UNIT);   // thống nhất "VNĐ" như ô tổng
            } else if (item.AMOUNT !== null && valStr !== '-') {
                const nameLower = (item.ITEM_NAME || '').toLowerCase();
                const code = item.ITEM_CODE || '';

                if (item.ITEM_TYPE === 'INCOME' || item.ITEM_TYPE === 'DEDUCT' || code === 'THUC_LANH' || code === 'TONG_CONG' || code === 'TONG_KHAU_TRU') {
                    valStr += ' VNĐ';
                } else if (nameLower.includes('tăng ca') || nameLower.includes('giờ')) {
                    valStr += ' giờ';
                } else if (nameLower.includes('pn') || nameLower.includes('ngày') || nameLower.includes('phép')) {
                    valStr += ' ngày';
                } else if (nameLower.includes('người phụ thuộc')) {
                    valStr += ' người';
                }
            }

            // Highlighting logic
            let labelClass = '';
            let valueClass = 'fw-bold text-dark'; // Always bold values for better visibility
            
            if (item.ITEM_CODE === 'TONG_CONG') {
                labelClass = 'fw-bold text-dark';
                valueClass = 'text-total-income fw-bold';
            } else if (item.ITEM_CODE === 'TONG_KHAU_TRU') {
                labelClass = 'fw-bold text-dark';
                valueClass = 'text-total-deduct fw-bold';
            }

            // khoản bằng 0 (không phải dòng tổng) thu gọn mặc định — phiếu 50+ dòng phần lớn là 0đ
            const isTotal = ['TONG_CONG', 'TONG_KHAU_TRU', 'THUC_LANH'].includes(item.ITEM_CODE) || item.ITEM_TYPE === 'TOTAL';
            const isZero = !isTotal && item.AMOUNT === 0;
            if (isZero) zeroCount++;
            const html = `
                <div class="payslip-row${isZero ? ' ps-zero' : ''}">
                    <span class="payslip-label ${labelClass}">${escapeHtml(item.ITEM_NAME)}</span>
                    <span class="payslip-value ${valueClass}${item.AMOUNT !== null ? ' ps-amt' : ''}" data-v="${escapeHtml(valStr)}">${escapeHtml(valStr)}</span>
                </div>
            `;

            if (item.ITEM_CODE === 'THUC_LANH') {
                thucLanh = item.AMOUNT || 0;
            }

            // Categorize items
            if (item.ITEM_TYPE === 'INCOME') {
                incomeHtml += html;
            } else if (item.ITEM_TYPE === 'DEDUCT') {
                deductHtml += html;
            } else if (item.ITEM_TYPE === 'INFO') {
                infoHtml += html;
            } else if (item.ITEM_TYPE === 'TOTAL') {
                if (item.ITEM_CODE === 'TONG_CONG') incomeHtml += html;
                else if (item.ITEM_CODE === 'TONG_KHAU_TRU') deductHtml += html;
                else infoHtml += html;
            }
        });

        // Update Summary Section
        $('#hThucLanh').addClass('ps-amt').data('v', fmt(thucLanh)).text(fmt(thucLanh));
        const zl = `Xem thêm ${zeroCount} khoản bằng 0`;
        $('#psDetails').removeClass('show-zero');
        $('#btnPsZero').data('label', zl).text(zl).toggle(zeroCount > 0);
        
        // Inject sections
        $('#divIncome').html(incomeHtml || '<div class="text-center py-3 text-muted small">Không có dữ liệu</div>');
        $('#divDeduct').html(deductHtml || '<div class="text-center py-3 text-muted small">Không có dữ liệu</div>');
        $('#divInfo').html(infoHtml || '<div class="text-center py-3 text-muted small">Không có dữ liệu</div>');

        setTimeout(applyEye, 0);
        return thucLanh > 0 || incomeHtml !== '' || deductHtml !== '';
    }
});
