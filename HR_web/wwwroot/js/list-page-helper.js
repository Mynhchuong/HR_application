/**
 * ListPageHelper — shared mobile behavior for "list pages" (stats-summary
 * row + filter bar + gradient card-header) used across Leave/GatePass/OT.
 *
 * Fully defensive / no-op on pages that don't have these elements — safe
 * to load globally, same spirit as MobileTableHelper (mobile-table.js).
 *
 * 1. Injects a "Bộ lọc" toggle button before every .filter-bar / .filter-wrap,
 *    collapsed by default on mobile (CSS in list-page-helper.css).
 * 2. Injects a "Xóa lọc" (clear filter) button as the last child of every
 *    .filter-bar / .filter-wrap that doesn't already ship its own reset
 *    control. Clicking it resets every input/select in the bar (and the
 *    date/month range pickers in the enclosing card-header) back to the
 *    value the server rendered — i.e. the page's default — keeps the
 *    page-size dropdown (#pageSizeSelect) untouched, then reloads page 1.
 * 3. Makes every .stats-card[data-filter-status] clickable: sets #filterStatus
 *    and dispatches a native 'change' event — every list page already binds
 *    $('#filterStatus').on('change', () => loadData(1)), so no per-page JS
 *    is required for the auto-filter behavior.
 */
(function (window, document) {
    'use strict';

    function debounce(fn, ms) {
        var t;
        return function () {
            clearTimeout(t);
            var args = arguments;
            t = setTimeout(function () { fn.apply(null, args); }, ms);
        };
    }

    function countActiveFilters(bar) {
        var count = 0;
        var controls = bar.querySelectorAll('input, select');
        controls.forEach(function (el) {
            if (el.id === 'pageSizeSelect') return;
            if (el.type === 'date' || el.type === 'month' || el.type === 'hidden') return;
            // ô tick / radio: chỉ tính khi đang chọn (trước luôn tính vì value mặc định "on")
            if (el.type === 'checkbox' || el.type === 'radio') { if (el.checked) count++; return; }
            if ((el.value || '').trim() !== '') count++;
        });
        return count;
    }

    /* Nhãn hiển thị — mặc định tiếng Việt. Layout của NV nước ngoài (_LayoutExpat.cshtml) đặt
       sẵn window.CLEAR_FILTER_LABEL + window.UI_LANG trước khi file này chạy, nên các trang
       Expat tự có nhãn Anh/Hàn mà không phải sửa từng trang (yêu cầu 2026-11-11). */
    var LBL = (function () {
        var ko = window.UI_LANG === 'ko';
        var en = window.UI_LANG === 'en';
        return {
            filter: ko ? '필터' : en ? 'Filters' : 'Bộ lọc',
            clear : window.CLEAR_FILTER_LABEL || (ko ? '필터 지우기' : en ? 'Clear filters' : 'Xóa bộ lọc')
        };
    })();

    function initFilterToggle(bar) {
        if (bar.dataset.lpInit) return;
        bar.dataset.lpInit = '1';

        var btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'lp-filter-toggle';
        btn.setAttribute('aria-expanded', 'false');
        btn.innerHTML = '<i class="bi bi-funnel"></i> <span class="lp-label">' + LBL.filter + '</span> <span class="lp-badge" style="display:none;"></span>';
        bar.parentNode.insertBefore(btn, bar);

        var updateBadge = debounce(function () {
            var n = countActiveFilters(bar);
            var badge = btn.querySelector('.lp-badge');
            if (n > 0) {
                badge.textContent = n;
                badge.style.display = '';
            } else {
                badge.style.display = 'none';
            }
        }, 150);

        btn.addEventListener('click', function () {
            var isOpen = bar.classList.toggle('lp-open');
            btn.classList.toggle('active', isOpen);
            btn.setAttribute('aria-expanded', isOpen ? 'true' : 'false');
            var icon = btn.querySelector('i');
            if (icon) icon.className = isOpen ? 'bi bi-funnel-fill' : 'bi bi-funnel';
        });

        bar.addEventListener('change', updateBadge);
        bar.addEventListener('input', updateBadge);
        updateBadge();
    }

    /* ── "Xóa lọc" (clear filter) button ─────────────────────────── */

    var KEEP_IDS = ['pageSizeSelect'];

    function resetControl(el) {
        if (!el || KEEP_IDS.indexOf(el.id) !== -1) return;
        var tag = el.tagName;
        if (tag === 'INPUT') {
            var t = (el.getAttribute('type') || 'text').toLowerCase();
            if (t === 'hidden' || t === 'button' || t === 'submit' || t === 'file') return;
            if (t === 'checkbox' || t === 'radio') {
                if (el.checked !== el.defaultChecked) el.checked = el.defaultChecked;
            } else if (el.value !== el.defaultValue) {
                el.value = el.defaultValue;
            }
        } else if (tag === 'TEXTAREA') {
            if (el.value !== el.defaultValue) el.value = el.defaultValue;
        } else if (tag === 'SELECT') {
            var jq = window.jQuery;
            if (jq && jq(el).hasClass('select2-hidden-accessible')) {
                // select2 (dept / line / work …) — clear to placeholder without
                // firing the page's own 'change' cascade (that would re-trigger
                // loadData for every level); we reload once at the end.
                jq(el).val(null).trigger('change.select2');
            } else {
                var hasDefault = false;
                for (var i = 0; i < el.options.length; i++) {
                    el.options[i].selected = el.options[i].defaultSelected;
                    if (el.options[i].defaultSelected) hasDefault = true;
                }
                if (!hasDefault && el.options.length) el.selectedIndex = 0;
            }
        }
    }

    function safeReset(el) {
        try { resetControl(el); } catch (e) { /* one odd control shouldn't abort the clear */ }
    }

    function clearFilterBar(bar) {
        bar.querySelectorAll('input, select, textarea').forEach(safeReset);

        // Date / month range pickers usually live in the gradient card-header,
        // outside the .filter-bar — reset those too ("ngày về mặc định").
        var card = bar.closest('.card');
        if (card) {
            card.querySelectorAll('input[type="date"], input[type="month"]').forEach(function (el) {
                if (el.closest('.filter-bar') || el.closest('.filter-wrap')) return;
                safeReset(el);
            });
        }

        // Refresh the "Bộ lọc" toggle badge (it listens for 'change' on the bar).
        bar.dispatchEvent(new Event('change', { bubbles: true }));
        document.querySelectorAll('.stats-card.lp-active').forEach(function (c) { c.classList.remove('lp-active'); c.setAttribute('aria-pressed', 'false'); });   // xoá lọc = chưa chọn thẻ nào

        // Reload. Every Leave/GatePass/OT list page exposes a global loadData().
        if (typeof window.loadData === 'function') {
            window.loadData(1);
            return;
        }
        // Fallback for pages with a differently-named loader: nudge the handlers
        // the page bound to its own controls.
        var trigger = bar.querySelector('#filterStatus') ||
                      bar.querySelector('select, input:not([type="date"]):not([type="month"]):not([type="hidden"])');
        if (trigger) trigger.dispatchEvent(new Event('change', { bubbles: true }));
        var search = bar.querySelector('#searchInput, input[type="search"]');
        if (search) search.dispatchEvent(new Event('input', { bubbles: true }));
    }

    function initClearBtn(bar) {
        if (bar.dataset.lpClearInit) return;
        bar.dataset.lpClearInit = '1';

        // Skip bars that already ship their own reset control — nhưng nút riêng chỉ có icon thì khoác cùng
        // kiểu nút "Xóa bộ lọc" (điện thoại hiện chữ, cả hàng) cho đồng bộ (25/12/2026).
        var own = bar.querySelector('[data-clear-filter], [onclick*="resetFilter"], [onclick*="clearFilter"]');
        if (own) {
            if (own.tagName === 'BUTTON' && !own.textContent.trim()) {
                own.classList.add('lp-clear-filter');
                own.insertAdjacentHTML('beforeend', '<span class="lp-clear-text">' + LBL.clear + '</span>');
                if (!own.getAttribute('aria-label')) own.setAttribute('aria-label', LBL.clear);
            }
            return;
        }

        var btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'btn btn-sm btn-outline-secondary mb-0 lp-clear-filter';
        btn.setAttribute('data-clear-filter', '');
        btn.title = LBL.clear;
        // Chữ chỉ hiện trên điện thoại (máy tính giữ nút icon gọn) — 25/12/2026
        btn.innerHTML = '<i class="bi bi-x-circle"></i><span class="lp-clear-text">' + LBL.clear + '</span>';
        btn.setAttribute('aria-label', LBL.clear);
        btn.addEventListener('click', function () { clearFilterBar(bar); });

        // When the bar is itself a Bootstrap .row, wrap the button in a column
        // so it lines up with the other grid cells instead of overflowing.
        var node = btn;
        if (bar.classList.contains('row')) {
            var col = document.createElement('div');
            col.className = 'col-auto d-flex align-items-end ms-auto';
            col.appendChild(btn);
            node = col;
        }

        var anchor = bar.querySelector('.ms-auto');
        if (anchor && node === btn) bar.insertBefore(node, anchor);
        else bar.appendChild(node);
    }

    // Thẻ thống kê sáng đúng theo ô Tình trạng (đổi tay ở ô chọn / bấm Xóa bộ lọc cũng cập nhật)
    function syncStatCards() {
        var fs = document.getElementById('filterStatus');
        if (!fs) return;
        var v = fs.value || '';
        document.querySelectorAll('.stats-card[data-filter-status]').forEach(function (c) {
            var cs = c.dataset.filterStatus || '';
            // Giữ đúng cách cũ: thẻ trạng thái sáng khi ô Tình trạng = trạng thái đó; thẻ "Tổng" chỉ sáng khi
            // người dùng bấm nó (giữ nguyên ở đây), tắt khi đang lọc 1 trạng thái
            if (cs === '') { if (v !== '') c.classList.remove('lp-active'); }
            else c.classList.toggle('lp-active', cs === v);
            c.setAttribute('aria-pressed', c.classList.contains('lp-active') ? 'true' : 'false');
        });
    }

    function initStatCards() {
        var cards = document.querySelectorAll('.stats-card[data-filter-status]');
        if (!cards.length) return;
        var filterStatus = document.getElementById('filterStatus');
        if (!filterStatus) return;
        filterStatus.addEventListener('change', syncStatCards);

        cards.forEach(function (card) {
            // bấm được bằng bàn phím (Enter/Space: bộ bắt phím chung cho [role=button] ở hr-nav.js)
            card.setAttribute('role', 'button');
            card.setAttribute('tabindex', '0');
            card.setAttribute('aria-pressed', 'false');
            card.addEventListener('click', function () {
                var value = card.dataset.filterStatus;
                var isActive = card.classList.contains('lp-active');

                // Bấm lại thẻ đang active (trừ thẻ "Tổng" value rỗng) -> bỏ chọn, hiện lại tất cả
                if (isActive && value !== '') value = '';

                filterStatus.value = value;
                cards.forEach(function (c) { c.classList.remove('lp-active'); });
                if (value !== '' || card.dataset.filterStatus === '') card.classList.add('lp-active');

                filterStatus.dispatchEvent(new Event('change', { bubbles: true }));
            });
        });
    }

    document.addEventListener('DOMContentLoaded', function () {
        document.querySelectorAll('.filter-bar, .filter-wrap').forEach(function (bar) {
            initFilterToggle(bar);
            initClearBtn(bar);
        });
        initStatCards();
    });

}(window, document));

// ── "Không có dữ liệu" dùng chung (26/12/2026) ───────────────────────────────────────────────────────────
// Trước: 29 view tự chép ảnh mascot, >55 chỗ chỉ in chữ trơn, chỉ tiếng Việt (Expat không hiểu). Giờ TỰ nâng cấp mọi
// ô trống: ô bảng gộp cột (td[colspan]) / khối .empty-msg, .tc-empty, [class*=empty] chỉ có 1 dòng chữ kiểu
// "Không có… / Chưa có… / Không tìm thấy… / No …" -> thêm mascot (ngẫu nhiên 2 nhân vật). Câu CHUNG ("Không có dữ liệu",
// "No data"…) đổi theo ngôn ngữ người xem: vi / en / ko (window.UI_LANG + trExpat từ ExpatText). Câu riêng của trang
// (vd "Chưa có đợt quà nào") giữ nguyên chữ, chỉ thêm mascot. Trang tự dựng: EmptyState.html(msg) / EmptyState.row(colspan, msg).
(function (window, document) {
    'use strict';
    var base = window.MASCOT_BASE || (window.IC3D_BASE || '/assets/icons/3d/').replace(/assets\/icons\/3d\/?$/, 'assets/img/mascot/');
    var lang = window.UI_LANG || document.documentElement.lang || 'vi';
    var tr = function (s) { return (window.trExpat ? window.trExpat(s) : s); };
    var DEF = lang === 'vi' ? 'Không có dữ liệu' : tr('No data');
    var GENERIC = ['không có dữ liệu', 'chưa có dữ liệu', 'không tìm thấy dữ liệu', 'không có kết quả', 'không có bản ghi',
                   'no data', 'no data found', 'no records found', 'no results', 'no result'];
    var START = /^(✓\s*)?(không có|chưa có|không tìm thấy|no |there (is|are) no)/i;
    // Chưa gán phạm vi (HR_USERS_DEPT) KHÔNG phải lỗi (26/12/2026): trang hay in "Lỗi: …" màu đỏ -> hiện như thông báo + mascot
    var NOSCOPE = /chưa được phân quyền bộ phận|department permission has not been set up/i;
    var NOSCOPE_MSG = lang === 'vi' ? 'Bạn chưa được phân quyền bộ phận, vui lòng liên hệ phòng Nhân sự.'
                                    : tr('Your department permission has not been set up. Please contact HR.');
    var esc = function (s) { return String(s == null ? '' : s).replace(/[&<>"]/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]; }); };
    var img = function () { return '<img class="es-img" src="' + base + 'empty-' + (Math.random() < .5 ? 'a' : 'chi') + '.webp" alt="" aria-hidden="true">'; };
    function label(text) {
        var t = (text || '').trim();
        if (NOSCOPE.test(t)) return NOSCOPE_MSG;
        return !t || GENERIC.indexOf(t.replace(/[.…!]+$/, '').toLowerCase()) >= 0 ? DEF : t;
    }
    window.EmptyState = {
        html: function (msg) { return '<div class="es-box">' + img() + '<div class="es-text">' + esc(label(msg)) + '</div></div>'; },
        row: function (colspan, msg) { return '<tr><td colspan="' + (colspan || 1) + '" class="es-cell">' + window.EmptyState.html(msg) + '</td></tr>'; }
    };

    function eligible(el) {
        if (el.dataset.es || el.querySelector('img, button, a, input, select, table, .spinner-border')) return false;
        if (el.closest('.mobile-bottom-nav, #hr-sidebar, .dropdown-menu, select, .modal-header')) return false;
        // Ngoài ô bảng gộp cột: chỉ khối ĐỦ RỘNG, không nằm trong ô bảng thường — nhãn nhỏ kiểu "Không có ghi chú"
        // (.rpt-note-empty trong 1 ô báo cáo) mà nhét mascot vào là vỡ bảng.
        if (!el.matches('td[colspan]')) {
            if (el.closest('td:not([colspan]), th')) return false;
            if (getComputedStyle(el).display === 'inline' || el.offsetWidth < 200) return false;
        }
        // chỉ chữ (+ icon <i>/<span> trang trí), không có khối con khác
        for (var i = 0; i < el.children.length; i++) {
            var c = el.children[i];
            if (!/^(I|SPAN|BR|B|STRONG|SMALL|EM)$/.test(c.tagName) || c.children.length > 1) return false;
        }
        var t = (el.textContent || '').replace(/\s+/g, ' ').trim();
        return t.length > 0 && t.length <= 160 && (START.test(t) || NOSCOPE.test(t));
    }
    function upgrade(el) {
        el.dataset.es = '1';
        var t = (el.textContent || '').replace(/\s+/g, ' ').trim().replace(/^✓\s*/, '');
        el.classList.add('es-cell');
        el.classList.remove('text-danger');
        el.innerHTML = '<div class="es-box">' + img() + '<div class="es-text">' + esc(label(t)) + '</div></div>';
    }
    var pending = false;
    function scan() {
        pending = false;
        document.querySelectorAll('td[colspan]:not([data-es]), .empty-msg:not([data-es]), .tc-empty:not([data-es]), [class*="empty"]:not([data-es]):not(td):not(tr):not(table):not(body)')
            .forEach(function (el) { if (eligible(el)) upgrade(el); });
    }
    function queue() { if (!pending) { pending = true; (window.requestAnimationFrame || setTimeout)(scan); } }
    document.addEventListener('DOMContentLoaded', function () {
        scan();
        new MutationObserver(queue).observe(document.body, { childList: true, subtree: true });
    });
}(window, document));
