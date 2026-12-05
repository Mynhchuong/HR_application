/**
 * AppGate — bắt phản hồi 409 (app gate: survey chưa làm, quà chưa xác nhận, ...) từ BẤT KỲ lời gọi
 * lấy dữ liệu nào trong app (AppGateFilterBase trả 409 JSON {success:false, gate, redirect_url}
 * cho request AJAX/fetch thay vì redirect, vì hầu hết trang trong app load dữ liệu qua $.ajax HOẶC
 * fetch()) và tự điều hướng sang đúng trang xử lý gate đó.
 *
 * Payload chuẩn hoá {gate, redirect_url} cho MỌI gate (Survey/Gift/Banner sau này...) — file này
 * KHÔNG cần biết tên/URL riêng của từng gate, thêm gate mới ở backend là tự động ăn theo, không
 * phải sửa JS.
 *
 * 2 cơ chế riêng biệt vì $.ajax và fetch() là 2 API độc lập, không dùng chung 1 event:
 *  - $(document).ajaxError  → bắt các lời gọi qua jQuery $.ajax/$.get/$.post/$.getJSON.
 *  - window.fetch override  → bắt các lời gọi qua fetch() thẳng (home.js, TrainingTeach,
 *    inquiry-chat.js...). Dùng response.clone() để không "ăn" mất body gốc — code gọi fetch() ở
 *    nơi khác vẫn đọc response bình thường như chưa có gì can thiệp.
 */
(function (window) {
    'use strict';

    function checkGateBlocked(json) {
        if (!json || !json.gate || !json.redirect_url) return;
        // Đang ở ĐÚNG trang đích rồi thì KHÔNG redirect nữa — nếu không, 1 request nền bị gate chặn
        // ngay trên chính trang đích (vd fetch đăng ký FCM token ở _Layout chạy trên mọi trang kể cả
        // trang đích) sẽ khiến window.location.href gán lại chính URL hiện tại → trang tự reload →
        // load lại là lại bắn request đó → lại bị chặn → lặp vô hạn, không thao tác được gì (bug thật
        // 2026-10-05, thiếu whitelist 1 controller ở backend gây ra, vá tận gốc rồi nhưng chặn thêm
        // ở đây để các gate sau này lỡ thiếu whitelist cũng không bị lặp vô hạn như vậy nữa).
        if (window.location.pathname.toLowerCase().indexOf(json.redirect_url.toLowerCase()) !== -1) return;
        window.location.href = json.redirect_url;
    }

    // Phiên đăng nhập hết hạn (cookie tuyệt đối 24h) -> server trả 401 cho $.ajax (fetch thì bị chuyển
    // sang trang Login). Trước đây từng trang tự bắt lỗi và hiện "Lỗi kết nối" mơ hồ: NV để app mở qua
    // đêm, sáng ra tạo đơn nghỉ bấm Gửi mãi không được (báo lỗi 05/12/2026). Nay chuyển thẳng về trang
    // đăng nhập kèm lời nhắc. URL Login do layout đặt (đúng PathBase /HR_Web).
    var sessionExpiredHandled = false;
    function onSessionExpired() {
        var loginUrl = window.APP_LOGIN_URL;
        if (sessionExpiredHandled || !loginUrl) return;
        if (window.location.pathname.toLowerCase().indexOf('/account/') !== -1) return;   // đang ở Login / Quên MK
        sessionExpiredHandled = true;
        window.location.href = loginUrl + (loginUrl.indexOf('?') === -1 ? '?' : '&') + 'expired=1';
    }

    var $ = window.jQuery;
    if ($ && $(document).ajaxError) {
        $(document).ajaxError(function (event, xhr) {
            if (xhr && xhr.status === 401) { onSessionExpired(); return; }
            if (xhr && xhr.status === 409) {
                try { checkGateBlocked(JSON.parse(xhr.responseText)); }
                catch (e) { /* không phải JSON, bỏ qua */ }
            }
        });
    }

    if (window.fetch) {
        var originalFetch = window.fetch;
        window.fetch = function () {
            return originalFetch.apply(this, arguments).then(function (response) {
                if (response && (response.status === 401
                    || (response.redirected && /\/account\/login/i.test(response.url || '')))) {
                    onSessionExpired();
                }
                if (response && response.status === 409) {
                    response.clone().json().then(checkGateBlocked).catch(function () { /* không phải JSON, bỏ qua */ });
                }
                return response;
            });
        };
    }
})(window);
