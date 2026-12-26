// =============================================================
// Home page — Employee/Manager/Expat/Admin
// - Load summary AJAX + polling 60s (Manager/Expat/Admin)
// - Banner X toggle (localStorage)
// - Birthday confetti seen flag (localStorage per day)
// - Payday dismiss (per month)
// - Team birthday modal
// =============================================================

(function () {
    'use strict';

    const $  = (sel, root) => (root || document).querySelector(sel);
    const $$ = (sel, root) => Array.from((root || document).querySelectorAll(sel));

    // Root URL injected từ view (Razor @Url.Content("~/")) — hỗ trợ deploy dưới virtual dir
    const ROOT = ((window.__HR_HOME__ && window.__HR_HOME__.rootUrl) || '/').replace(/\/+$/, '') + '/';

    // ─── 1. BIRTHDAY BANNER ────────────────────────────────────
    (function initBirthday() {
        const el = $('#homeBirthdayBanner');
        if (!el) return;

        const today = el.dataset.today;
        const seenKey     = 'home_birthday_seen_' + today;
        const dismissKey  = 'home_birthday_dismissed_' + today;

        if (localStorage.getItem(dismissKey) === '1') {
            el.classList.add('home-birthday-dismissed');
            return;
        }
        if (localStorage.getItem(seenKey) === '1') {
            el.classList.add('home-birthday-seen'); // tắt confetti animation
        } else {
            localStorage.setItem(seenKey, '1'); // đánh dấu đã xem lần đầu
        }

        const btn = $('.home-birthday-close', el);
        if (btn) {
            btn.addEventListener('click', () => {
                localStorage.setItem(dismissKey, '1');
                el.classList.add('home-birthday-dismissed');
            });
        }
    })();

    // ─── 2. PAYDAY BANNER ──────────────────────────────────────
    (function initPayday() {
        const el = $('#homePaydayBanner');
        if (!el) return;

        const month = el.dataset.month;
        const dismissKey = 'home_payday_dismissed_' + month;
        if (localStorage.getItem(dismissKey) === '1') {
            el.classList.add('home-payday-dismissed');
            return;
        }
        const btn = $('.home-payday-close', el);
        if (btn) {
            btn.addEventListener('click', () => {
                localStorage.setItem(dismissKey, '1');
                el.classList.add('home-payday-dismissed');
            });
        }
    })();

    // ─── 3. HERO BANNER POPUP (mỗi phiên login hiện 1 lần) ─────
    (function initHeroPopup() {
        const el = $('#homeHeroPopup');
        if (!el) return;

        // sessionStorage: đóng browser/tab hoặc logout → clear → login vô lại thấy popup
        const key = 'home_hero_popup_dismissed';

        // Đã đóng trong phiên login này → không show
        if (sessionStorage.getItem(key) === '1') return;

        // Show sau 300ms cho page settle
        setTimeout(() => {
            el.hidden = false;
            document.body.classList.add('home-hero-popup-open');
            // iOS Safari đôi khi không autoplay khi element trước đó hidden → gọi play explicit
            const v = el.querySelector('#homeHeroVideo');
            if (v) { const p = v.play(); if (p && p.catch) p.catch(() => {}); }
        }, 300);

        function dismiss() {
            const v = el.querySelector('#homeHeroVideo');
            if (v) { try { v.pause(); } catch (_) {} }
            el.hidden = true;
            document.body.classList.remove('home-hero-popup-open');
            sessionStorage.setItem(key, '1');
        }

        el.querySelectorAll('[data-close="hero-popup"]').forEach(x =>
            x.addEventListener('click', (ev) => { ev.preventDefault(); dismiss(); }));

        // Click ảnh có link → đóng luôn (giống Shopee: navigate rồi đóng)
        const link = el.querySelector('.home-hero-popup-link');
        if (link) link.addEventListener('click', () => sessionStorage.setItem(key, '1'));

        // Video banner: khi kết thúc → show overlay "Xem lại" / "Đóng"
        const video = el.querySelector('#homeHeroVideo');
        const endedOverlay = el.querySelector('#homeHeroVideoEnded');
        if (video && endedOverlay) {
            video.addEventListener('ended', () => { endedOverlay.hidden = false; });
            video.addEventListener('play',  () => { endedOverlay.hidden = true;  });
            const replayBtn = el.querySelector('[data-hero-replay]');
            if (replayBtn) replayBtn.addEventListener('click', () => {
                endedOverlay.hidden = true;
                try { video.currentTime = 0; video.play(); } catch (_) {}
            });
        }

        // ESC key
        document.addEventListener('keydown', (ev) => {
            if (ev.key === 'Escape' && !el.hidden) dismiss();
        });
    })();

    // ─── 4. SUMMARY CARD (polling 60s, visibility API) ─────────
    (function initSummary() {
        const card = $('#homeSummaryCard');
        if (!card) return;

        const body    = $('[data-summary-body]', card);
        const tpl     = $('#homeSummaryTemplate');
        const asofEl  = () => $('[data-summary-asof]', card);

        let timer = null;

        async function fetchSummary(force) {
            try {
                const res = await fetch(ROOT + 'Home/Summary' + (force ? '?force=1' : ''), {
                    headers: { 'X-Requested-With': 'XMLHttpRequest' },
                    credentials: 'same-origin'
                });
                if (!res.ok) throw new Error('HTTP ' + res.status);
                const json = await res.json();
                if (json.success && json.data) {
                    renderSummary(json.data);
                    fetchExtras();
                } else {
                    renderError(json.message);
                }
            } catch (e) {
                console.warn('[home] summary fetch error:', e);
                renderError(e && e.message);
            }
        }

        // Số ngoài API tổng hợp (22/12/2026): chấm công chờ quản lý xác nhận + đánh giá NV chờ chấm — gọi song song,
        // chỉ khi trang có ô đó (quản lý / Expat). Khoảng ngày chấm công khớp mặc định trang Xác nhận chấm công (30 ngày tới hôm qua).
        const extras = {};
        async function fetchExtras() {
            const has = k => !!tpl.content.querySelector(`[data-extra="${k}"]`);
            if (!has('att') && !has('eval') && !has('inq')) return;
            const ymd = d => d.getFullYear() + '-' + ('0' + (d.getMonth() + 1)).slice(-2) + '-' + ('0' + d.getDate()).slice(-2);
            const t = new Date(), from = new Date(t), to = new Date(t);
            from.setDate(t.getDate() - 30); to.setDate(t.getDate() - 1);
            const get = async u => { try { const r = await fetch(ROOT + u, { headers: { 'X-Requested-With': 'XMLHttpRequest' }, credentials: 'same-origin' }); return r.ok ? r.json() : null; } catch { return null; } };
            const jobs = [];
            if (has('att'))
                jobs.push(get(`AttendanceConfirm/GetList?status=PENDING_MANAGER&date_from=${ymd(from)}&date_to=${ymd(to)}&page=1&page_size=1`)
                    .then(d => { if (d && d.success !== false) extras['att-mgr'] = d.total || 0; }));
            // HR/CSR: "Tin nhắn mới" + "Tin nhắn chưa xử lý" theo ĐÚNG phạm vi phòng của danh sách HrInquiry (CSR thấy hết,
            // HR/GA… chỉ hội thoại đã phân cho phòng mình) — số trên ô luôn khớp với những gì bấm vào thấy được
            if (has('inq')) {
                jobs.push(get('HrInquiry/GetList?status=OPEN&assignedTo=UNASSIGNED&page=1&pageSize=1').then(d => { if (d && d.success) extras['hr-inq'] = d.total || 0; }));
                jobs.push(get('HrInquiry/GetList?status=OPEN&page=1&pageSize=1').then(d => { if (d && d.success) extras['hr-msg'] = d.totalUnread || 0; }));
            }
            if (has('eval'))
                jobs.push(get('EvalReview/GetCount').then(d => { if (d) extras['eval'] = d.count || 0; }));
            await Promise.all(jobs);
            Object.keys(extras).forEach(k => setNum(k, extras[k]));
            arrangeTiles();
        }

        // Ô có việc: hiện, viền nổi bật. Ô = 0: ẩn khỏi lưới, tên dồn vào dòng "✓ Đã xong" (việc cần làm luôn ở trên)
        function arrangeTiles() {
            const grid = body.querySelector('.hk-grid'); if (!grid) return;
            const done = [];
            let any = false;
            grid.querySelectorAll('.hk-tile').forEach(t => {
                const n = parseInt((t.querySelector('.hk-num') || {}).textContent, 10) || 0;
                const isTraining = t.dataset.kpiCard === 'training-today';
                t.classList.toggle('has-work', n > 0);
                t.hidden = n === 0;
                if (n > 0) any = true;
                else if (!isTraining && t.dataset.label) done.push(t.dataset.label);
            });
            grid.classList.toggle('all-zero', !any);
            const dRow = body.querySelector('[data-done]');
            if (dRow) { dRow.hidden = !done.length || !any; dRow.querySelector('[data-done-list]').textContent = done.join(' · '); }
        }

        function renderError(msg) {
            // Chỉ show error khi chưa render lần nào (giữ data cũ khi polling lỗi tạm thời)
            if (body.querySelector('.home-summary-grid')) return;
            const errLbl = card.dataset.labelError || 'Không tải được dữ liệu';
            const wrap = document.createElement('div');
            wrap.className = 'home-summary-loading';
            wrap.textContent = '⚠️ ' + errLbl + (msg ? ' (' + msg + ')' : '');
            body.innerHTML = '';
            body.appendChild(wrap);
        }

        function renderSummary(data) {
            // Nếu chưa render lần nào, clone template vào body
            if (!body.querySelector('.home-summary-grid')) {
                body.innerHTML = '';
                body.appendChild(tpl.content.cloneNode(true));
            }
            setNum('leave',        data.LEAVE_PENDING);
            setNum('gp',           data.GP_PENDING);
            setNum('leave-today',  data.LEAVE_TODAY_TOTAL);
            setNum('gp-today',     data.GP_TODAY_TOTAL);
            setNum('ot-need',      data.OT_NEED_SIGN);
            setNum('ot-signed',    data.OT_SIGNED);
            setNum('ot-total',     data.OT_TOTAL);
            setNum('leave-doc-missing', data.LEAVE_DOC_MISSING_COUNT);
            setNum('hr-msg',       data.HR_UNREAD_MSG);
            setNum('hr-inq',       data.HR_OPEN_INQ);
            setNum('hr-bull',      data.HR_NEW_BULLETIN_CMT);
            // Có bình luận mới → mở thẳng bài viết và cuộn tới đúng bình luận mới nhất
            const bullTile = body.querySelector('.home-kpi-hrbull');
            if (bullTile && data.HR_LAST_CMT_BULLETIN_ID && data.HR_LAST_CMT_ID) {
                bullTile.href = bullTile.dataset.detailBase + '/' + data.HR_LAST_CMT_BULLETIN_ID + '#cmt-' + data.HR_LAST_CMT_ID;
            }
            // Training today — chỉ show card khi > 0 (tránh clutter khi không có session)
            setNum('training-today', data.TRAINING_TODAY_TOTAL);
            const trainingCard = body.querySelector('[data-kpi-card="training-today"]');
            if (trainingCard) trainingCard.hidden = !(data.TRAINING_TODAY_TOTAL > 0);

            Object.keys(extras).forEach(k => setNum(k, extras[k]));   // giữ số chấm công / đánh giá lần trước khi đang tải lại
            arrangeTiles();

            const a = asofEl();
            if (a && data.AS_OF) {
                a.textContent = formatAsOf(data.AS_OF);
            }
        }

        function setNum(key, val) {
            const el = body.querySelector('[data-kpi="' + key + '"]');
            if (el) el.textContent = (val || 0).toString();
        }

        function formatAsOf(iso) {
            try {
                const d = new Date(iso);
                const lang = card.dataset.lang || 'vi';
                // lang có thể là 'ko' (NV Hàn) — coi mọi giá trị khác 'vi' là ngoại ngữ rồi tra
                // window.trExpat() (từ điển do _LayoutExpat đổ xuống từ ExpatText.cs).
                const isEn = lang !== 'vi';
                const tr = window.trExpat || (x => x);
                const locale = lang === 'ko' ? 'ko-KR' : isEn ? 'en-US' : 'vi-VN';
                const prefix = isEn ? tr('Updated ') : 'Cập nhật ';
                return prefix + d.toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit', second: '2-digit' });
            } catch { return ''; }
        }

        function startPolling() {
            stopPolling();
            timer = setInterval(() => fetchSummary(false), 60000);
        }
        function stopPolling() { if (timer) { clearInterval(timer); timer = null; } }

        // Manual refresh button
        const refreshBtn = $('.home-summary-refresh', card);
        if (refreshBtn) {
            refreshBtn.addEventListener('click', async () => {
                refreshBtn.classList.add('refreshing');
                await fetchSummary(true);
                setTimeout(() => refreshBtn.classList.remove('refreshing'), 600);
            });
        }

        // Pause polling khi tab ẩn
        document.addEventListener('visibilitychange', () => {
            if (document.hidden) stopPolling();
            else { fetchSummary(false); startPolling(); }
        });

        // Init
        fetchSummary(false);
        startPolling();
    })();


    // ─── 6. LEAVE DOC MISSING MODAL ─────────────────────────────
    (function initLeaveDocMissingModal() {
        const modal = $('#homeLeaveDocMissingModal');
        if (!modal) return;

        const modalBody = $('[data-modal-body]', modal);
        const card      = $('#homeSummaryCard');
        const lang      = card ? (card.dataset.lang || 'vi') : 'vi';
        const isEn      = lang !== 'vi';   // 'ko' cũng là ngoại ngữ — xem ghi chú ở formatAsOf
        const tr        = window.trExpat || (x => x);
        const emptyLbl  = isEn ? tr('No pending documents') : 'Không có đơn nào chưa nộp giấy tờ';
        const errorLbl  = card ? (card.dataset.labelError || 'Không tải được danh sách') : 'Không tải được danh sách';
        // Danh sách này phải khớp LEAVE_TYPE IN (...) trong HomeSummaryService.CountLeaveDocMissingAsync/
        // GetLeaveDocMissingListAsync (6 loại: DT,DC,VS,KT,SI,DS) — thiếu SI/DS ở đây khiến 2 loại đó
        // hiện thẳng mã "SI"/"DS" thay vì tên đầy đủ (phát hiện khi rà lại toàn bộ các file liên quan
        // tính năng nộp giấy tờ, 2026-09-10).
        const leaveTypeNames = isEn
            ? { DT: tr('Funeral'), DC: tr('Wedding'), VS: tr('Childbirth'), KT: tr('Prenatal checkup'), SI: tr('Sick leave (with certificate)'), DS: tr('Postnatal recovery') }
            : { DT: 'Đám tang', DC: 'Đám cưới', VS: 'Vợ sanh', KT: 'Khám thai', SI: 'Bệnh có giấy', DS: 'Dưỡng sức' };
        // PARTIALLY_SUBMITTED (thêm 2026-09-10, xem LeaveListForHR/LeaveListForClerk) trước đây rớt vào
        // nhánh mặc định "Chưa nộp" — sai vì đơn đã nộp một phần rồi, không phải chưa nộp gì cả.
        const docStatusLabel = isEn
            ? { RESUBMIT_REQUESTED: tr('Resubmit requested'), PARTIALLY_SUBMITTED: tr('Partially submitted') }
            : { RESUBMIT_REQUESTED: 'Yêu cầu nộp lại', PARTIALLY_SUBMITTED: 'Nộp 1 phần' };
        const docStatusDefault = isEn ? tr('Not submitted') : 'Chưa nộp';

        function openModal() {
            modal.hidden = false;
            loadList();
        }
        function closeModal() { modal.hidden = true; }

        async function loadList() {
            try {
                const res = await fetch(ROOT + 'Home/LeaveDocMissing', {
                    headers: { 'X-Requested-With': 'XMLHttpRequest' },
                    credentials: 'same-origin'
                });
                if (!res.ok) throw new Error('HTTP ' + res.status);
                const json = await res.json();
                if (json.success && Array.isArray(json.data) && json.data.length > 0) {
                    modalBody.innerHTML = json.data.map(renderItem).join('');
                } else {
                    modalBody.innerHTML = '<div class="home-modal-loading">' + escapeHtml(emptyLbl) + '</div>';
                }
            } catch (e) {
                modalBody.innerHTML = '<div class="home-modal-loading">' + escapeHtml(errorLbl) + '</div>';
                console.warn('[home] leave doc missing fetch error:', e);
            }
        }

        function formatDate(s) {
            if (!s) return '-';
            const d = new Date(s);
            if (isNaN(d)) return '-';
            return ('0' + d.getDate()).slice(-2) + '/' + ('0' + (d.getMonth() + 1)).slice(-2) + '/' + d.getFullYear();
        }

        function renderItem(item) {
            const initial = (item.CNAME || '?').charAt(0).toUpperCase();
            const orgParts = [item.DEPT_NAME, item.LINE_NAME, item.WORK_NAME].filter(x => x).join(' · ');
            const ltName = leaveTypeNames[item.LEAVE_TYPE] || item.LEAVE_TYPE || '';
            const isResubmit = item.DOC_STATUS === 'RESUBMIT_REQUESTED';
            const statusText = docStatusLabel[item.DOC_STATUS] || docStatusDefault;
            const statusBadge = `<span class="home-bd-docstatus${isResubmit ? ' is-resubmit' : ''}">${escapeHtml(statusText)}</span>`;
            return `<div class="home-bd-item">
                <div class="home-bd-avatar">${initial}</div>
                <div>
                    <div class="home-bd-name vni-font">${escapeHtml(item.CNAME || '')} ${statusBadge}</div>
                    <div class="home-bd-meta"><strong>${escapeHtml(item.EMPCD || '')}</strong>${orgParts ? ' · ' + escapeHtml(orgParts) : ''}</div>
                    <div class="home-bd-meta">${escapeHtml(ltName)} · ${formatDate(item.FROM_DATE)} – ${formatDate(item.TO_DATE)}</div>
                </div>
            </div>`;
        }

        function escapeHtml(s) {
            return String(s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);
        }

        document.addEventListener('click', (e) => {
            const opener = e.target.closest('[data-open="leave-doc-missing"]');
            if (opener) { e.preventDefault(); openModal(); return; }
            const closer = e.target.closest('[data-close="leave-doc-missing"]');
            if (closer) { e.preventDefault(); closeModal(); return; }
        });

        document.addEventListener('keydown', (e) => {
            if (e.key === 'Escape' && !modal.hidden) closeModal();
        });
    })();

    // ─────────────────────────────────────────────────────────
    // My Calendar — mini lịch cá nhân, click ngày show chi tiết
    // ─────────────────────────────────────────────────────────
    (function initMyCalendar() {
        const root = document.getElementById('homeMyCalendar');
        if (!root) return;

        const grid    = root.querySelector('#mycalGrid');
        const titleEl = root.querySelector('#mycalTitle');
        const rootUrl = (window.__HR_HOME__ && window.__HR_HOME__.rootUrl) || '/';
        const modalEl = document.getElementById('mycalDetailModal');
        const detTitle = document.getElementById('mycalDetailTitle');
        const detBody  = document.getElementById('mycalDetailBody');

        // Bootstrap gắn aria-hidden="true" lên modal khi đóng nhưng không tự bỏ focus khỏi nút bên
        // trong (vd nút đóng) trước đó — trình duyệt cảnh báo "Blocked aria-hidden..." trong console.
        // Chủ động bỏ focus (blur) ngay khi modal bắt đầu đóng để tránh cảnh báo này.
        if (modalEl) {
            modalEl.addEventListener('hide.bs.modal', () => {
                if (modalEl.contains(document.activeElement)) {
                    document.activeElement.blur();
                }
            });
        }

        const [initY, initM] = (root.dataset.initMonth || '').split('-').map(n => parseInt(n, 10));
        let curY = initY || new Date().getFullYear();
        let curM = initM || (new Date().getMonth() + 1);
        let eventsByDate = {}; // { 'YYYY-MM-DD': [ {TYPE, LABEL, DETAIL}, ... ] }

        // Đăng ký từng loại sự kiện lịch — thêm loại MỚI trong tương lai chỉ cần thêm 1 dòng ở
        // đây (icon hiện + priority sắp xếp), KHÔNG phải sửa gì trong renderGrid/showDetail bên
        // dưới. priority nhỏ hơn = quan trọng hơn, ưu tiên hiện trước khi 1 ngày có nhiều loại
        // (ô ngày trên điện thoại rất nhỏ, không thể hiện hết 5-6 icon cùng lúc).
        const EVENT_TYPES = {
            ATT_MISSING: { icon: 'att-missing', priority: 1 },  // cần hành động ngay -> ưu tiên cao nhất
            PAYDAY:      { icon: 'payday', priority: 2 },  // ngày 10 mỗi tháng, tin vui nên ưu tiên cao
            TRAINING:    { icon: 'training', priority: 3 },  // buổi học phải tham gia
            GIFT:        { icon: 'gift', priority: 4 },
            LEAVE:       { icon: 'leave-today', priority: 5 },
            ASSIGN:      { icon: 'assigned-leave', priority: 6 },
            GP:          { icon: 'gatepass', priority: 7 },
            OT:          { icon: 'overtime', priority: 8 },
        };
        // Ô lịch điện thoại chỉ rộng ~46px -> 2 icon + "+N"; máy tính 3 icon
        const MAX_ICONS_PER_CELL = window.matchMedia('(max-width: 639.98px)').matches ? 2 : 3;

        function iconFor(type) { return window.ic3d(EVENT_TYPES[type]?.icon || 'pin'); }
        // Nhãn trạng thái nộp giấy tờ trong popup chi tiết ngày — DOC_STATUS giờ tính RIÊNG CHO
        // TỪNG NGÀY (không phải trạng thái chung cả đơn nữa), nên nhãn cũng nói rõ "ngày này".
        const DOC_STATUS_LABEL = {
            SUBMITTED: 'Đã nộp giấy tờ ngày này',
            RESUBMIT_REQUESTED: 'HR yêu cầu nộp lại giấy tờ'
        };
        const DOC_STATUS_DEFAULT = 'Chưa nộp giấy tờ ngày này';

        function pad(n) { return n < 10 ? '0' + n : '' + n; }
        function todayKey() {
            const t = new Date();
            return `${t.getFullYear()}-${pad(t.getMonth()+1)}-${pad(t.getDate())}`;
        }

        function renderGrid() {
            // Clear cells (keep DoW headers = first 7 children)
            while (grid.children.length > 7) grid.removeChild(grid.lastChild);

            titleEl.textContent = `Tháng ${curM}/${curY}`;

            const firstDow = new Date(curY, curM - 1, 1).getDay(); // 0=CN
            const daysInMonth = new Date(curY, curM, 0).getDate();
            const tKey = todayKey();

            for (let i = 0; i < firstDow; i++) {
                const empty = document.createElement('div');
                empty.className = 'mycal-cell mycal-empty';
                grid.appendChild(empty);
            }

            for (let d = 1; d <= daysInMonth; d++) {
                const key = `${curY}-${pad(curM)}-${pad(d)}`;
                const dow = new Date(curY, curM - 1, d).getDay();
                const evs = eventsByDate[key] || [];

                const cell = document.createElement('div');
                cell.className = 'mycal-cell';
                if (dow === 0) cell.classList.add('mycal-sunday');
                if (key === tKey) cell.classList.add('mycal-today');
                if (evs.length) cell.classList.add('mycal-has-event');
                cell.dataset.date = key;

                const numEl = document.createElement('div');
                numEl.className = 'mycal-daynum';
                numEl.textContent = d;
                cell.appendChild(numEl);

                if (!evs.length) {
                    // Hàng icon rỗng vẫn chiếm chỗ -> số ngày mọi ô cùng 1 độ cao, các hàng lịch thẳng nhau
                    const ph = document.createElement('div');
                    ph.className = 'mycal-dots';
                    cell.appendChild(ph);
                } else {
                    // Công nhân phản hồi chấm màu nhỏ khó thấy trên điện thoại -> đổi qua emoji.
                    // Sắp theo priority (EVENT_TYPES) rồi cắt còn MAX_ICONS_PER_CELL — 1 ngày có
                    // 4-5 loại sự kiện vẫn không tràn ô, phần dư gộp thành chip "+N" (bấm vào ô
                    // vẫn mở popup xem đủ mọi loại, chỉ ô lịch là rút gọn).
                    const dots = document.createElement('div');
                    dots.className = 'mycal-dots';
                    const types = Array.from(new Set(evs.map(x => x.TYPE)))
                        .sort((a, b) => (EVENT_TYPES[a]?.priority ?? 99) - (EVENT_TYPES[b]?.priority ?? 99));

                    types.slice(0, MAX_ICONS_PER_CELL).forEach(t => {
                        const span = document.createElement('span');
                        span.className = `mc-emoji mc-emoji-${t}`;
                        span.innerHTML = iconFor(t);
                        dots.appendChild(span);
                    });
                    const hidden = types.length - MAX_ICONS_PER_CELL;
                    if (hidden > 0) {
                        const more = document.createElement('span');
                        more.className = 'mc-more';
                        more.textContent = `+${hidden}`;
                        dots.appendChild(more);
                    }
                    cell.appendChild(dots);
                    // Ô có sự kiện bấm được -> cho cả bàn phím (Enter/Space: bộ bắt phím chung trong hr-nav.js)
                    cell.setAttribute('role', 'button');
                    cell.tabIndex = 0;
                    cell.setAttribute('aria-label', `Ngày ${d}/${curM}: xem chi tiết`);

                    // Chấm góc: ngày có nghỉ phải nộp giấy tờ (SI/DT/DC/VS/DS/KT) — xanh nếu tất cả
                    // đã nộp đủ, đỏ nếu còn thiếu ít nhất 1 loại. Giúp NV lướt mắt biết ngay chưa nộp.
                    const docEvs = evs.filter(x => x.DOC_REQUIRED);
                    if (docEvs.length) {
                        const allDone = docEvs.every(x => x.DOC_STATUS === 'SUBMITTED');
                        const badge = document.createElement('span');
                        badge.className = `mc-doc-badge ${allDone ? 'mc-doc-ok' : 'mc-doc-warn'}`;
                        cell.appendChild(badge);
                    }
                }
                grid.appendChild(cell);
            }
            const todayBtn = document.getElementById('mycalTodayBtn');
            if (todayBtn) { const t = new Date(); todayBtn.hidden = (curY === t.getFullYear() && curM === t.getMonth() + 1); }
        }

        function esc(s) { return String(s ?? '').replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c])); }

        function showDetail(dateKey) {
            const evs = eventsByDate[dateKey] || [];
            if (!evs.length) return;

            const p = dateKey.split('-');
            const dateLabel = `${p[2]}/${p[1]}/${p[0]}`;
            detTitle.innerHTML = `<i class="bi bi-calendar-event me-1"></i> Chi tiết ngày ${esc(dateLabel)}`;

            detBody.innerHTML = evs.map(ev => {
                const docChip = ev.DOC_REQUIRED
                    ? `<span class="mc-doc-chip ${ev.DOC_STATUS === 'SUBMITTED' ? 'ok' : 'warn'}">
                           ${ev.DOC_STATUS === 'SUBMITTED' ? '✓' : '❗'} ${esc(DOC_STATUS_LABEL[ev.DOC_STATUS] || DOC_STATUS_DEFAULT)}
                       </span>`
                    : '';
                // Tên người duyệt/người sắp lịch đọc theo font VNI-Windows (CNAME) — phải bọc riêng
                // bằng class vni-font, không lẫn chung với chữ Unicode thường của dòng Lý do.
                const signerLine = ev.SIGNER_NAME
                    ? `<div class="mc-det">${esc(ev.SIGNER_LABEL || '')}: <span class="vni-font">${esc(ev.SIGNER_NAME)}</span></div>`
                    : '';
                const attMissingAttr = ev.TYPE === 'ATT_MISSING' ? ` data-att-date="${esc(dateKey)}"` : '';
                return `
                <div class="mc-event mc-${esc(ev.TYPE)}"${attMissingAttr}>
                    <div class="mc-icon">${iconFor(ev.TYPE)}</div>
                    <div class="mc-body">
                        <div class="mc-lbl">${esc(ev.LABEL)}</div>
                        ${signerLine}
                        ${ev.DETAIL ? `<div class="mc-det">${esc(ev.DETAIL)}</div>` : ''}
                        ${docChip}
                    </div>
                </div>`;
            }).join('') + `
                <div class="mc-footer-note">
                    <i class="bi bi-info-circle"></i>
                    Chỉ hiện đơn đã làm trên app — đơn viết giấy không hiện ở đây
                </div>`;

            if (window.bootstrap && modalEl) {
                new bootstrap.Modal(modalEl).show();
            }
        }

        // Click vào dòng "thiếu chấm công" trong popup chi tiết -> mở form khai giờ vào/ra.
        if (detBody) {
            detBody.addEventListener('click', (e) => {
                const item = e.target.closest('[data-att-date]');
                if (!item) return;
                window.location.href = `${rootUrl}AttendanceConfirm/WorkerForm?date=${item.dataset.attDate}`;
            });
        }

        // Ngày 10 mỗi tháng = ngày lãnh lương — quy tắc lịch cố định, không phải dữ liệu cá nhân
        // nên trang trí thẳng ở client, không cần chờ/phụ thuộc API (vẫn hiện dù API lỗi).
        function addPaydayDecoration() {
            const key = `${curY}-${pad(curM)}-10`;
            if (!eventsByDate[key]) eventsByDate[key] = [];
            eventsByDate[key].push({ TYPE: 'PAYDAY', LABEL: 'Ngày lãnh lương', DETAIL: 'Chúc mừng ngày lương! 💰' });
        }

        // Mỗi lần đổi tháng tăng số này; kết quả về muộn của lần bấm cũ thì bỏ (rà UI 21/12/2026: bấm nhanh
        // 2 lần, 2 lần tải cùng đổ vào eventsByDate -> icon trong ô bị nhân đôi).
        let loadSeq = 0;
        async function loadMonth() {
            const seq = ++loadSeq;
            // Đổi tiêu đề + làm mờ lưới NGAY khi bấm — mạng chậm không thấy gì thì NV bấm thêm, nhảy qua nhiều tháng
            titleEl.textContent = `Tháng ${curM}/${curY}`;
            grid.classList.add('mycal-loading');
            grid.setAttribute('aria-busy', 'true');
            const byDate = {};
            try {
                const url = `${rootUrl}Home/MyCalendar?year=${curY}&month=${curM}`;
                const resp = await fetch(url, { headers: { 'Accept': 'application/json' } });
                const json = await resp.json();
                if (json && json.success && Array.isArray(json.data)) {
                    json.data.forEach(ev => {
                        if (!byDate[ev.DATE]) byDate[ev.DATE] = [];
                        byDate[ev.DATE].push(ev);
                    });
                }
            } catch (e) { console.warn('[MyCalendar] load fail', e); }
            if (seq !== loadSeq) return;
            eventsByDate = byDate;
            grid.classList.remove('mycal-loading');
            grid.removeAttribute('aria-busy');
            addPaydayDecoration();
            renderGrid();
        }

        // Navigation
        root.addEventListener('click', (e) => {
            if (e.target.closest('#mycalTodayBtn')) {
                const t = new Date(); curY = t.getFullYear(); curM = t.getMonth() + 1; loadMonth(); return;
            }
            const nav = e.target.closest('.mycal-nav');
            if (nav) {
                const dir = nav.dataset.nav === 'next' ? 1 : -1;
                curM += dir;
                if (curM > 12) { curM = 1; curY++; }
                if (curM < 1)  { curM = 12; curY--; }
                loadMonth();
                return;
            }
            const cell = e.target.closest('.mycal-cell.mycal-has-event');
            if (cell && cell.dataset.date) showDetail(cell.dataset.date);
        });
        // Enter/Space trên ô ngày (role=button): bộ bắt phím chung ở hr-nav.js gọi click() → chạy nhánh click ở trên

        loadMonth();
    })();

    // ─────────────────────────────────────────────────────────
    // Lịch của team (22/12/2026) — quản lý / Expat: mỗi ngày số người nghỉ (đỏ) + ra cổng (vàng);
    // chạm 1 ngày -> danh sách hiện ngay dưới lịch (không popup, dễ đọc trên điện thoại cho quản lý lớn tuổi).
    // Nguồn giống trang "Lịch nghỉ & Cổng": Leave/GetTeamSchedulePage + phiếu ra cổng ĐÃ DUYỆT trong tháng
    // + lịch học của team (Leave/GetTeamTrainingSchedule, 26/12/2026 user: "lịch team bao gồm lịch học").
    // ─────────────────────────────────────────────────────────
    (function initTeamCalendar() {
        const root = document.getElementById('homeTeamCalendar');
        if (!root) return;
        const L = JSON.parse(root.dataset.i18n || '{}');
        const grid = root.querySelector('[data-tcal-grid]'), titleEl = root.querySelector('[data-tcal-title]');
        // Danh sách 1 ngày nằm trong popup #tcalDayModal (24/12/2026 — quản lý xin popup thay vì hiện dưới lịch)
        const dayModalEl = document.getElementById('tcalDayModal');
        const dayEl = (dayModalEl && dayModalEl.querySelector('[data-tcal-day]')) || root.querySelector('[data-tcal-day]');
        const [iy, im] = (root.dataset.initMonth || '').split('-').map(n => parseInt(n, 10));
        let curY = iy || new Date().getFullYear(), curM = im || (new Date().getMonth() + 1), seq = 0;
        let byDay = {}, selected = null;
        const pad = n => ('0' + n).slice(-2);
        const key = d => d.getFullYear() + '-' + pad(d.getMonth() + 1) + '-' + pad(d.getDate());
        const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
        const fmtD = v => { const d = new Date(v); return isNaN(d) ? '' : pad(d.getDate()) + '/' + pad(d.getMonth() + 1); };

        async function load() {
            const my = ++seq;
            titleEl.textContent = (L.month || '{m}/{y}').replace('{m}', curM).replace('{y}', curY);
            grid.classList.add('mycal-loading');
            const first = new Date(curY, curM - 1, 1), last = new Date(curY, curM, 0);
            const get = async u => { try { const r = await fetch(u, { headers: { 'X-Requested-With': 'XMLHttpRequest' }, credentials: 'same-origin' }); return r.ok ? r.json() : null; } catch { return null; } };
            const [lv, gp, tr] = await Promise.all([
                get(`${root.dataset.leaveUrl}?month=${curM}&year=${curY}`),
                get(`${root.dataset.gpUrl}?status=APPROVED&date_from=${key(first)}&date_to=${key(last)}&page=1&page_size=2000`),
                root.dataset.trUrl ? get(`${root.dataset.trUrl}?month=${curM}&year=${curY}`) : null
            ]);
            if (my !== seq) return;
            const map = {};
            const add = (k, kind, item) => { (map[k] = map[k] || { leave: [], gp: [], tr: [] })[kind].push(item); };
            ((lv && lv.data) || []).forEach(x => {
                if (!x.FROM_DATE || !x.TO_DATE || x.STATUS === 'REJECTED' || x.STATUS === 'CANCELLED') return;
                for (let d = new Date(x.FROM_DATE), end = new Date(x.TO_DATE); d <= end; d.setDate(d.getDate() + 1)) {
                    if (d.getMonth() !== curM - 1) continue;
                    if (d.getDay() === 0 && x.LEAVE_TYPE !== 'DS') continue;   // Chủ nhật không tính (trừ Dưỡng sức tính theo ngày lịch)
                    add(key(d), 'leave', x);
                }
            });
            ((gp && gp.data) || []).forEach(x => { const v = x.OUT_TIME || x.IN_TIME; if (v) add(key(new Date(v)), 'gp', x); });
            ((tr && tr.success && tr.data) || []).forEach(x => { if (x.SESSION_DATE && x.SESSION_STATUS !== 'CANCELLED') add(key(new Date(x.SESSION_DATE)), 'tr', x); });
            byDay = map;
            grid.classList.remove('mycal-loading');
            const t = new Date();
            if (!selected || !selected.startsWith(curY + '-' + pad(curM))) selected = (t.getFullYear() === curY && t.getMonth() + 1 === curM) ? key(t) : null;
            render();
        }

        function render() {
            const first = new Date(curY, curM - 1, 1), days = new Date(curY, curM, 0).getDate(), today = key(new Date());
            let h = (L.dows || []).map(d => `<div class="mycal-dow">${esc(d)}</div>`).join('');
            for (let i = 0; i < first.getDay(); i++) h += '<div class="mycal-cell mycal-empty"></div>';
            for (let d = 1; d <= days; d++) {
                const dt = new Date(curY, curM - 1, d), k = key(dt), e = byDay[k] || { leave: [], gp: [], tr: [] };
                const nl = new Set(e.leave.map(x => x.EMPCD)).size, ng = e.gp.length, nt = new Set((e.tr || []).map(x => x.EMPCD)).size;
                h += `<div class="mycal-cell tcal-cell${dt.getDay() === 0 ? ' mycal-sunday' : ''}${k === today ? ' mycal-today' : ''}${k === selected ? ' tcal-sel' : ''}" data-day="${k}" role="button" tabindex="0">
                    <span class="mycal-daynum">${d}</span><span class="tcal-badges">${nl ? `<span class="tb l">${nl}</span>` : ''}${ng ? `<span class="tb g">${ng}</span>` : ''}${nt ? `<span class="tb t">${nt}</span>` : ''}</span></div>`;
            }
            grid.innerHTML = h;
            renderDay();
        }

        // Danh sách 1 ngày. Quản lý lớn (vd 2.044 NV, có ngày 220 người nghỉ — 22/12/2026): từ GROUP_MIN người thì gom theo tổ,
        // mỗi tổ 1 dòng thu gọn "tổ — N nghỉ · M ra cổng", chạm mới mở; có ô tìm tên / mã. Ít người thì hiện thẳng như cũ.
        const GROUP_MIN = 15;
        let dayQuery = '';
        const norm = v => String(v || '').normalize('NFD').replace(/[̀-ͯ]/g, '').replace(/[đĐ]/g, 'd').toLowerCase();
        function lvRow(x) {
            return `<div class="tcal-row">
                <div class="tcal-name"><span class="vni-font">${esc(x.EMP_NAME || x.EMPCD)}</span> <span class="tcal-code">${esc(x.EMPCD)}</span></div>
                <div class="tcal-meta"><b>${esc((L.leaveTypes || {})[x.LEAVE_TYPE] || x.LEAVE_TYPE || '')}</b> · ${fmtD(x.FROM_DATE)}${fmtD(x.FROM_DATE) !== fmtD(x.TO_DATE) ? ' → ' + fmtD(x.TO_DATE) : ''}${x.TOTAL_DAYS ? ` (${x.TOTAL_DAYS} ${esc(L.days)})` : ''}${x.STATUS === 'PENDING' ? ` · <span class="tcal-pend">${esc(L.pending)}</span>` : ''}</div></div>`;
        }
        const clock = (v, x) => v ? (window.gpClock ? window.gpClock(v, x) : new Date(v).toTimeString().slice(0, 5)) : '';
        function gpRow(x) {
            return `<div class="tcal-row">
                <div class="tcal-name"><span class="vni-font">${esc(x.EMP_NAME || x.EMPCD)}</span> <span class="tcal-code">${esc(x.EMPCD)}</span></div>
                <div class="tcal-meta"><b>${esc((L.gpTypes || {})[x.GP_TYPE] || x.GP_TYPE || '')}</b> · ${[clock(x.OUT_TIME, x), clock(x.IN_TIME, x)].filter(Boolean).join(' → ')}</div></div>`;
        }
        const hm = v => v && v.length === 4 ? v.slice(0, 2) + ':' + v.slice(2) : (v || '');
        function trRow(x) {
            return `<div class="tcal-row">
                <div class="tcal-name"><span class="vni-font">${esc(x.EMP_NAME || x.EMPCD)}</span> <span class="tcal-code">${esc(x.EMPCD)}</span></div>
                <div class="tcal-meta"><b>${esc(x.CLASS_NAME || x.COURSE_TITLE || '')}</b> · ${hm(x.START_TIME)}${x.END_TIME ? ' → ' + hm(x.END_TIME) : ''}${x.LOCATION ? ' · ' + esc(x.LOCATION) : ''}</div></div>`;
        }
        const grpName = x => [x.LINE_NAME, x.WORK_NAME].filter(Boolean).join(' · ') || x.DEPT_NAME || '—';

        function renderDay() {
            if (!selected) { dayEl.innerHTML = `<div class="tcal-hint">${esc(L.pick)}</div>`; return; }
            const [y, m, d] = selected.split('-').map(Number), dt = new Date(y, m - 1, d);
            const e = byDay[selected] || { leave: [], gp: [], tr: [] };
            const trs = []; { const s2 = new Set(); (e.tr || []).forEach(x => { if (!s2.has(x.EMPCD)) { s2.add(x.EMPCD); trs.push(x); } }); }
            const head = (L.dayFmt || '{dow}, {d}/{m}').replace('{dow}', (L.dows || [])[dt.getDay()] || '').replace('{d}', pad(d)).replace('{m}', pad(m));
            if (!e.leave.length && !e.gp.length && !trs.length) { dayEl.innerHTML = `<div class="tcal-day-h">${esc(head)}</div><div class="tcal-hint">✓ ${esc(L.none)}</div>`; return; }
            const seen = new Set();
            const leaves = e.leave.filter(x => !seen.has(x.EMPCD) && seen.add(x.EMPCD));
            const total = leaves.length + e.gp.length + trs.length;
            const sum = `<div class="tcal-sum"><span class="tb l">${leaves.length}</span> ${esc(L.leave)} &nbsp; <span class="tb g">${e.gp.length}</span> ${esc(L.gp)}${trs.length ? ` &nbsp; <span class="tb t">${trs.length}</span> ${esc(L.tr)}` : ''}</div>`;

            if (total < GROUP_MIN) {
                dayEl.innerHTML = `<div class="tcal-day-h">${esc(head)}</div>` +
                    (leaves.length ? `<div class="tcal-sec l">${esc(L.leave)} (${leaves.length})</div>${leaves.map(lvRow).join('')}` : '') +
                    (e.gp.length ? `<div class="tcal-sec g">${esc(L.gp)} (${e.gp.length})</div>${e.gp.map(gpRow).join('')}` : '') +
                    (trs.length ? `<div class="tcal-sec t">${esc(L.tr)} (${trs.length})</div>${trs.map(trRow).join('')}` : '');
                return;
            }
            // Nhiều người: ô tìm + nhóm theo tổ (đông nhất lên trước)
            const q = norm(dayQuery.trim());
            const hit = x => !q || norm(x.EMP_NAME).includes(q) || norm(x.EMPCD).includes(q);
            const groups = {};
            const G = n => (groups[n] = groups[n] || { l: [], g: [], t: [] });
            leaves.filter(hit).forEach(x => G(grpName(x)).l.push(x));
            e.gp.filter(hit).forEach(x => G(grpName(x)).g.push(x));
            trs.filter(hit).forEach(x => G(grpName(x)).t.push(x));
            const cnt = gr => gr.l.length + gr.g.length + gr.t.length;
            const names = Object.keys(groups).sort((a, b) => cnt(groups[b]) - cnt(groups[a]) || a.localeCompare(b));
            const body = names.length ? names.map(n => {
                const gr = groups[n];
                return `<details class="tcal-grp"${q ? ' open' : ''}><summary><span class="vni-font tcal-grp-n">${esc(n)}</span>
                    <span class="tcal-grp-c">${gr.l.length ? `<span class="tb l">${gr.l.length}</span>` : ''}${gr.g.length ? `<span class="tb g">${gr.g.length}</span>` : ''}${gr.t.length ? `<span class="tb t">${gr.t.length}</span>` : ''}</span></summary>
                    ${gr.l.map(lvRow).join('')}${gr.g.map(gpRow).join('')}${gr.t.map(trRow).join('')}</details>`;
            }).join('') : `<div class="tcal-hint">${esc(L.notFound || '—')}</div>`;
            dayEl.innerHTML = `<div class="tcal-day-h">${esc(head)}</div>${sum}
                <input type="search" class="tcal-q" data-tcal-q placeholder="${esc(L.search || '')}" value="${esc(dayQuery)}">
                <div class="tcal-grps">${body}</div>`;
            const qi = dayEl.querySelector('[data-tcal-q]');
            qi.addEventListener('input', () => { clearTimeout(qi._t); qi._t = setTimeout(() => { dayQuery = qi.value; const pos = qi.selectionStart; renderDay(); const n = dayEl.querySelector('[data-tcal-q]'); n.focus(); n.setSelectionRange(pos, pos); }, 250); });
        }

        root.addEventListener('click', e => {
            const nav = e.target.closest('.mycal-nav');
            if (nav) { curM += nav.dataset.nav === 'next' ? 1 : -1; if (curM > 12) { curM = 1; curY++; } if (curM < 1) { curM = 12; curY--; } selected = null; load(); return; }
            const c = e.target.closest('.tcal-cell');
            if (c) {
                selected = c.dataset.day; dayQuery = ''; render();
                if (dayModalEl && window.bootstrap) bootstrap.Modal.getOrCreateInstance(dayModalEl).show();
                else dayEl.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
            }
        });
        load();
    })();

    // Tab [Lịch của tôi | Lịch của team] cho quản lý — mặc định Lịch của tôi, nhớ lựa chọn trên máy (chỉ tiện ích)
    (function initCalTabs() {
        const tabs = document.getElementById('calTabs');
        if (!tabs) return;
        let cur = 'me';
        try { cur = localStorage.getItem('home_cal_tab') || 'me'; } catch { }
        const show = v => {
            cur = v;
            document.querySelectorAll('[data-cal-panel]').forEach(p => { p.style.display = p.dataset.calPanel === v ? '' : 'none'; });
            tabs.querySelectorAll('[data-cal]').forEach(b => b.classList.toggle('on', b.dataset.cal === v));
            try { localStorage.setItem('home_cal_tab', v); } catch { }
        };
        tabs.addEventListener('click', e => { const b = e.target.closest('[data-cal]'); if (b) show(b.dataset.cal); });
        show(cur === 'team' ? 'team' : 'me');
    })();

})();
