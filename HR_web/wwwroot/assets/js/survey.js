// ══════════════════════════════════════════════════════════════
// SURVEY — làm survey 1 câu / 1 màn hình, auto-save khi Next.
// Đọc dữ liệu từ window.SURVEY_DATA (Do.cshtml inject sẵn).
// ══════════════════════════════════════════════════════════════
(function () {
    const D    = window.SURVEY_DATA || {};
    const URLS = D.urls || {};
    if (!D.questions || D.questions.length === 0) return;

    const isEn      = D.lang === 'EN';
    const isQuiz    = D.type === 'QUIZ';
    const mode      = D.mode || 'do';    // 'do' = user thật | 'preview' | 'test'
    const t = {
        next:       isEn ? 'Next'       : 'Tiếp theo',
        submit:     isEn ? 'Submit'     : 'Gửi',
        required:   isEn ? 'This question is required'  : 'Câu hỏi bắt buộc',
        selectHint: isEn ? 'Select one option'          : 'Chọn 1 đáp án',
        // POLL không có đáp án đúng → "chọn được nhiều"; QUIZ giữ "chọn tất cả đáp án đúng"
        multiHint:  isQuiz ? (isEn ? 'Select all correct answers' : 'Chọn tất cả đáp án đúng')
                           : (isEn ? 'You can choose more than one' : 'Có thể chọn nhiều đáp án'),
        ratingHint: isEn ? 'Tap a star to rate'         : 'Chạm vào sao để đánh giá',
        textHint:   isEn ? 'Type your answer (max 1000)': 'Nhập câu trả lời (tối đa 1000)',
        thankPoll:  isEn ? 'Thank you for participating.' : 'Cảm ơn bạn đã tham gia khảo sát.',
        thankSub:   isEn ? 'Your response has been recorded successfully.' : 'Ý kiến của bạn đã được ghi nhận thành công.',
        thankTitle: isEn ? 'Thank you!' : 'Cảm ơn bạn!',
        pass:       isEn ? 'Congratulations, you passed!' : 'Xuất sắc! Bạn đã hoàn thành bài quiz',
        fail:       isEn ? 'Not quite, please try again' : 'Chưa đạt, cố gắng lần sau nhé!',
        passSub:    isEn ? 'Great job on completing the quiz.' : 'Chúc mừng bạn đã vượt qua bài kiểm tra!',
        failSub:    isEn ? 'Please review the material and retry when possible.' : 'Đừng nản, ôn tập lại và thử lại lần sau bạn nhé.',
        yourScore:  isEn ? 'Your score' : 'Điểm của bạn',
        saveErr:    isEn ? 'Save failed. Please try again.' : 'Lưu không thành công. Vui lòng thử lại.',
        submitErr:  isEn ? 'Submit failed. Please try again.' : 'Gửi không thành công. Vui lòng thử lại.',
        zoom:       isEn ? 'View larger' : 'Xem ảnh lớn',
        close:      isEn ? 'Close' : 'Đóng',
        picture:    isEn ? 'Picture' : 'Hình',
    };
    const imgUrl = f => URLS.image + '?fileName=' + encodeURIComponent(f);

    // ── State ─────────────────────────────────────────
    let currentIdx = 0;
    // answers: Map<questionId, {optionIds?: number[], text?: string, number?: number}>
    const answers = new Map();
    (D.answers || []).forEach(a => {
        const val = {};
        if (a.ANSWER_OPTION_IDS) val.optionIds = a.ANSWER_OPTION_IDS.split(',').map(x => parseInt(x, 10)).filter(x => !isNaN(x));
        if (a.ANSWER_TEXT)       val.text     = a.ANSWER_TEXT;
        if (a.ANSWER_NUMBER != null) val.number = Number(a.ANSWER_NUMBER);
        answers.set(a.QUESTION_ID, val);
    });

    // ── Rẽ nhánh (HR 23/12/2026) ─────────────────
    // Câu có SHOW_IF_QID chỉ hiện khi câu đó (đứng trước) chọn 1 trong SHOW_IF_OPTS; câu cha ẩn thì con cũng ẩn.
    // Câu bị ẩn: bỏ qua, không bắt buộc, không đếm vào tiến độ; đổi đáp án làm câu ẩn đi thì xoá câu trả lời
    // của nó (server cũng xoá lúc nộp — SurveyBranch.IsVisible bên HR_api).
    const qById = new Map(D.questions.map(q => [q.ID, q]));
    function isVisible(q, depth) {
        if (!q.SHOW_IF_QID) return true;
        const parent = qById.get(q.SHOW_IF_QID);
        if (!parent || (depth || 0) > 50) return true;
        if (!isVisible(parent, (depth || 0) + 1)) return false;
        const want = String(q.SHOW_IF_OPTS || '').split(',').map(x => parseInt(x, 10)).filter(x => !isNaN(x));
        if (!want.length) return true;
        const got = (answers.get(parent.ID) || {}).optionIds || [];
        return got.some(id => want.includes(id));
    }
    const visibleIdx = () => D.questions.map((q, i) => i).filter(i => isVisible(D.questions[i]));
    const nextVisible = from => { for (let i = from + 1; i < D.questions.length; i++) if (isVisible(D.questions[i])) return i; return -1; };
    const prevVisible = from => { for (let i = from - 1; i >= 0; i--) if (isVisible(D.questions[i])) return i; return -1; };
    function pruneHidden() {
        D.questions.forEach(q => { if (!isVisible(q)) answers.delete(q.ID); });
    }
    pruneHidden();

    // Resume: skip tới câu đầu tiên (đang hiện) chưa trả lời
    {
        const vis = visibleIdx();
        const firstUnanswered = vis.find(i => !hasAnswer(D.questions[i]));
        currentIdx = firstUnanswered !== undefined ? firstUnanswered : vis[vis.length - 1];
    }

    // ── DOM refs ─────────────────────────────────────
    const $wrapper       = document.getElementById('questionWrapper');
    const $progress      = document.getElementById('progressBar');
    const $progressText  = document.getElementById('progressText');
    const $btnBack       = document.getElementById('btnBack');
    const $btnNext       = document.getElementById('btnNext');
    const $btnNextLabel  = document.getElementById('btnNextLabel');
    const $btnIlliterate = document.getElementById('btnIlliterate');
    const $token         = document.querySelector('#antiForgeryForm input[name="__RequestVerificationToken"]');

    // ── Helpers ─────────────────────────────────────
    function hasAnswer(q) {
        const v = answers.get(q.ID);
        if (!v) return false;
        // CONFIRM_PERSONAL: number=1 (đã xác nhận Đúng) luôn hợp lệ; number=2 (Sai) hoặc 3 (tự khai
        // do thiếu dữ liệu gốc) BẮT BUỘC phải kèm text — chỉ chọn "Sai" mà chưa nhập gì thì chưa hợp lệ.
        if (q.QUESTION_TYPE === 'CONFIRM_PERSONAL') {
            if (v.number === 1) return true;
            if ((v.number === 2 || v.number === 3) && v.text && v.text.trim().length > 0) return true;
            return false;
        }
        if (v.optionIds && v.optionIds.length > 0) return true;
        if (v.text && v.text.trim().length > 0) return true;
        if (v.number != null) return true;
        return false;
    }

    function isAnswerValid(q) {
        if (q.IS_REQUIRED !== 1) return true;
        return hasAnswer(q);
    }

    function escapeHtml(s) {
        return String(s || '')
            .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;').replace(/'/g, '&#39;');
    }

    // ── Render 1 câu ─────────────────────────────────
    function render() {
        const q = D.questions[currentIdx];
        const v = answers.get(q.ID) || {};

        const requiredMark = q.IS_REQUIRED === 1
            ? '<span class="sv-question-required">*</span>' : '';

        let hintText = '';
        let bodyHtml = '';

        switch (q.QUESTION_TYPE) {
            case 'SINGLE':
            case 'DROPDOWN':
                hintText = t.selectHint;
                if (q.QUESTION_TYPE === 'DROPDOWN') {
                    bodyHtml = renderDropdown(q, v);
                } else {
                    bodyHtml = renderOptions(q, v, false);
                }
                break;
            case 'YESNO':
                hintText = t.selectHint;
                bodyHtml = renderOptions(q, v, false);
                break;
            case 'MULTI':
                hintText = t.multiHint;
                bodyHtml = renderOptions(q, v, true);
                break;
            case 'RATING':
                hintText = t.ratingHint;
                bodyHtml = renderRating(q, v);
                break;
            case 'TEXT':
                hintText = t.textHint;
                bodyHtml = renderTextarea(q, v);
                break;
            case 'CONFIRM_PERSONAL':
                bodyHtml = renderConfirmPersonal(q, v);
                break;
        }

        $wrapper.innerHTML = `
            <div class="sv-question" data-qid="${q.ID}">
                <div class="sv-question-text">${escapeHtml(q.QUESTION_TEXT)}${requiredMark}</div>
                ${q.IMAGE_FILE ? `
                <button type="button" class="sv-q-image" data-full="${imgUrl(q.IMAGE_FILE)}" aria-label="${t.zoom}">
                    <img src="${imgUrl(q.IMAGE_FILE)}" alt="" />
                    <span class="sv-zoom-badge"><i class="bi bi-arrows-fullscreen"></i> ${t.zoom}</span>
                </button>` : ''}
                <div class="sv-question-hint">${hintText}</div>
                ${bodyHtml}
            </div>`;

        wireQuestionEvents(q);
        updateProgress();
        updateFooter();
    }

    // Đáp án có ảnh (HR 23/12/2026) → lưới 2 cột, ảnh trên chữ dưới; chạm thẻ để chọn, nút kính lúp để xem lớn.
    // Đáp án chỉ có ảnh (OPTION_TEXT = " ") thì không có dòng chữ, đọc màn hình gọi "Hình N".
    function renderOptions(q, v, multi) {
        const selected = new Set(v.optionIds || []);
        const withImg = (q.OPTIONS || []).some(o => o.IMAGE_FILE);
        const rows = (q.OPTIONS || []).map((o, i) => {
            const isActive = selected.has(o.ID) ? 'active' : '';
            const text = (o.OPTION_TEXT || '').trim();
            const img = o.IMAGE_FILE ? `
                    <div class="sv-option-img">
                        <img src="${imgUrl(o.IMAGE_FILE)}" alt="" loading="lazy" />
                        <button type="button" class="sv-opt-zoom" data-full="${imgUrl(o.IMAGE_FILE)}" aria-label="${t.zoom}"><i class="bi bi-zoom-in"></i></button>
                    </div>` : (withImg ? '<div class="sv-option-img sv-option-img-empty"></div>' : '');
            return `
                <div class="sv-option ${isActive}" data-oid="${o.ID}" data-multi="${multi ? 1 : 0}"
                     role="${multi ? 'checkbox' : 'radio'}" aria-checked="${isActive ? 'true' : 'false'}" tabindex="0"
                     ${text ? '' : `aria-label="${t.picture} ${i + 1}"`}>
                    ${img}
                    <div class="sv-option-row">
                        <div class="sv-option-marker"></div>
                        ${text ? `<div class="sv-option-text">${escapeHtml(text)}</div>` : ''}
                    </div>
                </div>`;
        }).join('');
        return `<div class="sv-options ${withImg ? 'sv-options-grid' : ''}" data-multi="${multi ? 1 : 0}">${rows}</div>`;
    }

    // ── Xem ảnh toàn màn hình ─────────────────────
    let $viewer = null;
    function openViewer(src) {
        if (!$viewer) {
            $viewer = document.createElement('div');
            $viewer.className = 'sv-viewer';
            $viewer.setAttribute('role', 'dialog');
            $viewer.setAttribute('aria-modal', 'true');
            $viewer.innerHTML = `<img alt="" /><button type="button" class="sv-viewer-close" aria-label="${t.close}"><i class="bi bi-x-lg"></i></button>`;
            $viewer.addEventListener('click', e => { if (e.target.tagName !== 'IMG') closeViewer(); });
            document.addEventListener('keydown', e => { if (e.key === 'Escape' && $viewer.classList.contains('show')) closeViewer(); });
            document.body.appendChild($viewer);
        }
        $viewer.querySelector('img').src = src;
        $viewer.classList.add('show');
        $viewer.querySelector('.sv-viewer-close').focus();
    }
    function closeViewer() { $viewer?.classList.remove('show'); }

    function renderDropdown(q, v) {
        const selected = (v.optionIds && v.optionIds[0]) || null;
        const opts = (q.OPTIONS || []).map(o =>
            `<option value="${o.ID}" ${selected === o.ID ? 'selected' : ''}>${escapeHtml(o.OPTION_TEXT)}</option>`
        ).join('');
        return `<select class="sv-dropdown"><option value="">--- ${isEn ? 'Select' : 'Chọn'} ---</option>${opts}</select>`;
    }

    function renderRating(q, v) {
        const val = v.number || 0;
        const stars = [1, 2, 3, 4, 5].map(i =>
            `<i class="bi bi-star-fill sv-star ${i <= val ? 'filled' : ''}" data-val="${i}"></i>`
        ).join('');
        return `<div class="sv-rating">${stars}</div>
                <div class="sv-rating-label">${val ? val + ' / 5' : ''}</div>`;
    }

    function renderTextarea(q, v) {
        const text = v.text || '';
        return `
            <textarea class="sv-textarea" maxlength="1000"
                      placeholder="${isEn ? 'Your answer...' : 'Câu trả lời của bạn...'}">${escapeHtml(text)}</textarea>
            <div class="sv-char-count"><span class="cur">${text.length}</span>/1000</div>`;
    }

    // "Xác nhận thông tin cá nhân" — mỗi NV thấy giá trị RIÊNG của mình (q.PERSONAL_VALUE, do HR
    // import từ Excel). Thiếu dữ liệu (HR quên điền) → tự chuyển thành ô nhập tự do, không chặn NV.
    function renderConfirmPersonal(q, v) {
        const hasValue = q.PERSONAL_VALUE != null && q.PERSONAL_VALUE !== '';
        if (!hasValue) {
            const text = v.text || '';
            return `
                <div class="sv-confirm-missing-hint">${isEn ? 'Please fill in this information' : 'Vui lòng nhập thông tin này'}</div>
                <textarea class="sv-textarea sv-confirm-input" maxlength="500"
                          placeholder="${isEn ? 'Your answer...' : 'Câu trả lời của bạn...'}">${escapeHtml(text)}</textarea>`;
        }
        const choice = v.number;
        const showCorrection = choice === 2;
        return `
            <div class="sv-confirm-value">${isEn ? 'Current info' : 'Thông tin hiện tại'}: <strong>${escapeHtml(q.PERSONAL_VALUE)}</strong></div>
            <div class="sv-options">
                <div class="sv-option ${choice === 1 ? 'active' : ''}" data-confirm-choice="1">
                    <div class="sv-option-marker"></div><div class="sv-option-text">${isEn ? 'Correct' : 'Đúng'}</div>
                </div>
                <div class="sv-option ${choice === 2 ? 'active' : ''}" data-confirm-choice="2">
                    <div class="sv-option-marker"></div><div class="sv-option-text">${isEn ? 'Incorrect' : 'Sai'}</div>
                </div>
            </div>
            ${showCorrection ? `<textarea class="sv-textarea sv-confirm-input" maxlength="500"
                      placeholder="${isEn ? 'What is the correct info?' : 'Vậy thông tin đúng là gì?'}">${escapeHtml(v.text || '')}</textarea>` : ''}`;
    }

    // ── Wire event handlers cho từng loại ─────────
    function wireQuestionEvents(q) {
        const type = q.QUESTION_TYPE;

        $wrapper.querySelectorAll('.sv-q-image, .sv-opt-zoom').forEach(el => {
            el.addEventListener('click', e => { e.stopPropagation(); openViewer(el.dataset.full); });
        });
        // thẻ đáp án là div → Enter/Space chọn như bấm
        $wrapper.querySelectorAll('.sv-option[tabindex]').forEach(el => {
            el.addEventListener('keydown', e => {
                if ((e.key === 'Enter' || e.key === ' ') && e.target === el) { e.preventDefault(); el.click(); }
            });
        });

        if (type === 'SINGLE' || type === 'YESNO') {
            $wrapper.querySelectorAll('.sv-option').forEach(el => {
                el.addEventListener('click', () => {
                    $wrapper.querySelectorAll('.sv-option').forEach(x => { x.classList.remove('active'); x.setAttribute('aria-checked', 'false'); });
                    el.classList.add('active');
                    el.setAttribute('aria-checked', 'true');
                    answers.set(q.ID, { optionIds: [parseInt(el.dataset.oid, 10)] });
                    updateFooter();
                });
            });
        }
        else if (type === 'MULTI') {
            $wrapper.querySelectorAll('.sv-option').forEach(el => {
                el.addEventListener('click', () => {
                    el.classList.toggle('active');
                    el.setAttribute('aria-checked', el.classList.contains('active') ? 'true' : 'false');
                    const ids = Array.from($wrapper.querySelectorAll('.sv-option.active'))
                        .map(x => parseInt(x.dataset.oid, 10));
                    answers.set(q.ID, { optionIds: ids });
                    updateFooter();
                });
            });
        }
        else if (type === 'DROPDOWN') {
            const $sel = $wrapper.querySelector('.sv-dropdown');
            $sel.addEventListener('change', () => {
                const id = parseInt($sel.value, 10);
                if (id) answers.set(q.ID, { optionIds: [id] });
                else answers.delete(q.ID);
                updateFooter();
            });
        }
        else if (type === 'RATING') {
            $wrapper.querySelectorAll('.sv-star').forEach(el => {
                el.addEventListener('click', () => {
                    const val = parseInt(el.dataset.val, 10);
                    answers.set(q.ID, { number: val });
                    render();       // re-render để cập nhật star filled
                });
            });
        }
        else if (type === 'TEXT') {
            const $ta    = $wrapper.querySelector('.sv-textarea');
            const $count = $wrapper.querySelector('.sv-char-count .cur');
            const $wrap  = $wrapper.querySelector('.sv-char-count');
            $ta.addEventListener('input', () => {
                const val = $ta.value;
                $count.textContent = val.length;
                if (val.length > 950) $wrap.classList.add('warn');
                else $wrap.classList.remove('warn');
                if (val.length > 0) answers.set(q.ID, { text: val });
                else answers.delete(q.ID);
                updateFooter();
            });
        }
        else if (type === 'CONFIRM_PERSONAL') {
            const hasValue = q.PERSONAL_VALUE != null && q.PERSONAL_VALUE !== '';
            if (!hasValue) {
                const $ta = $wrapper.querySelector('.sv-confirm-input');
                $ta.addEventListener('input', () => {
                    const val = $ta.value;
                    if (val.trim().length > 0) answers.set(q.ID, { text: val, number: 3 });
                    else answers.delete(q.ID);
                    updateFooter();
                });
            } else {
                $wrapper.querySelectorAll('[data-confirm-choice]').forEach(el => {
                    el.addEventListener('click', () => {
                        const choice = parseInt(el.dataset.confirmChoice, 10);
                        if (choice === 1) {
                            answers.set(q.ID, { text: q.PERSONAL_VALUE, number: 1 });
                        } else {
                            const v = answers.get(q.ID) || {};
                            answers.set(q.ID, { number: 2, text: v.number === 2 ? v.text : '' });
                        }
                        render();
                    });
                });
                const $ta = $wrapper.querySelector('.sv-confirm-input');
                if ($ta) {
                    $ta.addEventListener('input', () => {
                        const val = $ta.value;
                        answers.set(q.ID, { number: 2, text: val });
                        updateFooter();
                    });
                }
            }
        }
    }

    // ── Progress + footer ─────────────────────────
    function updateProgress() {
        const vis = visibleIdx();
        const pos = Math.max(0, vis.indexOf(currentIdx)) + 1;
        const pct = Math.round((pos / vis.length) * 100);
        $progress.style.width = pct + '%';
        $progressText.textContent = `${pos} / ${vis.length}`;
    }
    function updateFooter() {
        const q = D.questions[currentIdx];
        // chọn đáp án có thể làm hiện/ẩn câu phía sau → tổng số câu + nút Gửi/Tiếp đổi theo
        pruneHidden();
        updateProgress();
        $btnBack.disabled = prevVisible(currentIdx) < 0;
        const isLast = nextVisible(currentIdx) < 0;
        $btnNextLabel.textContent = isLast ? (mode === 'preview' ? (isEn ? 'Finish' : 'Kết thúc') : t.submit) : t.next;
        $btnNext.disabled = !isAnswerValid(q);
    }

    // ── Navigation ─────────────────────────────
    $btnBack.addEventListener('click', () => {
        const prev = prevVisible(currentIdx);
        if (prev < 0) return;
        currentIdx = prev;
        render();
    });
    $btnNext.addEventListener('click', async () => {
        const q = D.questions[currentIdx];
        if (!isAnswerValid(q)) return;

        // Auto-save chỉ ở mode 'do'
        $btnNext.disabled = true;
        if (mode === 'do') {
            const ok = await saveAnswer(q);
            if (!ok) { toast(t.saveErr); $btnNext.disabled = false; return; }
        } else {
            $btnNext.disabled = false;
        }

        const next = nextVisible(currentIdx);
        if (next < 0) {
            updateFooter();   // bấm Huỷ ở hộp xác nhận nộp thì nút Gửi vẫn bấm lại được
            if (mode === 'preview') showResult(null);  // show thank-you & thoát
            else openModal('modalSubmit');
        } else {
            currentIdx = next;
            render();
        }
    });

    // ── AJAX ─────────────────────────────
    // Trả null khi lỗi (mất mạng, server lỗi) để nơi gọi báo + cho bấm lại — trước đây fetch ném lỗi
    // khi rớt wifi làm nút Tiếp theo / Nộp bài khoá luôn. Hết phiên 24h (401 hoặc bị chuyển sang trang
    // Login) → về Login?expired=1: layout Embed không nạp app-gate.js nên phải tự bắt (23/12/2026).
    async function post(url, payload) {
        let res;
        try {
            res = await fetch(url, {
                method: 'POST',
                headers: {
                    'Content-Type': 'application/json',
                    'RequestVerificationToken': $token?.value || '',
                },
                body: JSON.stringify(payload),
            });
        } catch { return null; }
        if (res.status === 401 || (res.redirected && /\/account\/login/i.test(res.url || ''))) {
            if (URLS.login) window.location.href = URLS.login + (URLS.login.includes('?') ? '&' : '?') + 'expired=1';
            return null;
        }
        if (!res.ok) return null;
        try { return await res.json(); } catch { return null; }
    }

    function toast(msg) {
        if (typeof window.showToast === 'function') window.showToast(msg, 'error');
    }

    async function saveAnswer(q) {
        const v = answers.get(q.ID) || {};
        const payload = {
            surveyId:        D.surveyId,
            questionId:      q.ID,
            answerOptionIds: v.optionIds ? v.optionIds.join(',') : null,
            answerText:      v.text || null,
            answerNumber:    v.number || null,
        };
        const r = await post(URLS.saveAnswer, payload);
        return r && r.success === true;
    }

    async function submitSurvey() {
        if (mode === 'test') {
            const payload = {
                SURVEY_ID: D.surveyId,
                ANSWERS: D.questions.filter(q => isVisible(q)).map(q => {
                    const v = answers.get(q.ID) || {};
                    return {
                        QUESTION_ID:       q.ID,
                        ANSWER_OPTION_IDS: v.optionIds ? v.optionIds.join(',') : null,
                        ANSWER_TEXT:       v.text   || null,
                        ANSWER_NUMBER:     v.number || null,
                    };
                }),
            };
            const r = await post(URLS.testSubmit, payload);
            return r || { success: false };
        }
        const r = await post(URLS.submit, { surveyId: D.surveyId });
        return r || { success: false };
    }

    async function skipIlliterate() {
        const r = await post(URLS.skip, { surveyId: D.surveyId });
        return r || { success: false };
    }

    // ── Modal open/close ─────────────────────────────
    function openModal(id)  { document.getElementById(id).classList.add('show'); }
    function closeModal(id) { document.getElementById(id).classList.remove('show'); }
    document.querySelectorAll('[data-close]').forEach(el => {
        el.addEventListener('click', () => closeModal(el.dataset.close));
    });

    // ── Submit modal actions ─────────────────────
    const $btnSubmitConfirm = document.getElementById('btnSubmitConfirm');
    if ($btnSubmitConfirm) {
        $btnSubmitConfirm.addEventListener('click', async () => {
            $btnSubmitConfirm.disabled = true;
            const r = await submitSurvey();
            $btnSubmitConfirm.disabled = false;
            closeModal('modalSubmit');
            if (!r.success) { toast(r.message || t.submitErr); return; }
            showResult(r.data);
        });
    }

    // ── Landing: nhấn Bắt đầu mới vô làm ─────────────
    const $landing   = document.getElementById('surveyLanding');
    const $container = document.getElementById('surveyContainer');
    const $btnStart  = document.getElementById('btnStartSurvey');
    const $btnIllLanding = document.getElementById('btnIlliterateLanding');
    if ($btnStart && $landing && $container) {
        $btnStart.addEventListener('click', () => {
            $landing.style.display = 'none';
            $container.classList.remove('d-none');
        });
    }
    if ($btnIllLanding) {
        $btnIllLanding.addEventListener('click', () => openModal('modalIlliterate'));
    }

    // ── Illiterate modal actions (chỉ mode 'do') ─────────
    if ($btnIlliterate) {
        $btnIlliterate.addEventListener('click', () => openModal('modalIlliterate'));
    }
    const $btnIlliterateConfirm = document.getElementById('btnIlliterateConfirm');
    if ($btnIlliterateConfirm) {
        $btnIlliterateConfirm.addEventListener('click', async () => {
            $btnIlliterateConfirm.disabled = true;
            const r = await skipIlliterate();
            $btnIlliterateConfirm.disabled = false;
            closeModal('modalIlliterate');
            if (!r.success) { toast(r.message || t.submitErr); return; }
            window.location.href = URLS.homeIndex;
        });
    }

    // ── Result modal (sau submit) ─────────────
    function showResult(data) {
        const $title = document.getElementById('resultTitle');
        const $body  = document.getElementById('resultBody');
        // Preview mode: không có modal → báo cảm ơn rồi về trang quản lý
        if (!$title || !$body) {
            if (typeof window.showToast === 'function') window.showToast(t.thankTitle + ' — ' + t.thankPoll, 'success');
            setTimeout(() => { window.location.href = URLS.adminIndex; }, 1200);
            return;
        }

        const mascot = document.getElementById('surveyContainer')?.dataset.mascot || '';
        const mascotImg = mascot ? `<div class="sv-congrats-mascot"><img src="${mascot}" alt="mascot" onerror="this.parentElement.style.display='none'"/></div>` : '';

        if (isQuiz && data) {
            const score = data.SCORE ?? 0;
            const max   = data.MAX_SCORE ?? 0;
            const pass  = data.IS_PASS === 1;
            $title.textContent = '';
            $body.innerHTML = `
                <div class="sv-congrats">
                    ${mascotImg}
                    <div class="sv-congrats-title ${pass ? '' : 'fail'}">${pass ? t.pass : t.fail}</div>
                    <div class="sv-congrats-sub">${pass ? t.passSub : t.failSub}</div>
                    <div class="sv-congrats-score">
                        <span class="sv-congrats-score-value">${score}</span>
                        <span class="sv-congrats-score-max">/ ${max}</span>
                    </div>
                </div>`;
        } else {
            $title.textContent = '';
            $body.innerHTML = `
                <div class="sv-congrats">
                    ${mascotImg}
                    <div class="sv-congrats-title">${t.thankTitle}</div>
                    <div class="sv-congrats-sub">${t.thankPoll}<br/><span class="text-muted">${t.thankSub}</span></div>
                </div>`;
        }
        openModal('modalResult');
    }

    // ── Kickoff ─────────────────────────────
    render();
})();
