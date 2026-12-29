/* ============================================================
   Inquiry Chat — shared client logic for AdminInquiry / EmployeeInquiry / HrInquiry
   Pair with inquiry-chat-editor.js (loaded as module) for the rich editor.
   Falls back to plain <textarea id="msgInput"> if InquiryEditor not present.
   ============================================================ */
window.InquiryChat = (function () {
    'use strict';

    const MAX_CHARS = 2000;

    // Giao diện Expat (_LayoutExpat đặt window.UI_LANG = 'en' | 'ko'): chữ tiếng Anh, tiếng Hàn tra window.trExpat.
    // Công nhân / HR (_Layout, không có UI_LANG) giữ nguyên tiếng Việt. (Hộp thư Expat 05/12/2026)
    function L(vi, en) {
        const lg = window.UI_LANG;
        return lg && lg !== 'vi' ? (window.trExpat ? window.trExpat(en) : en) : vi;
    }

    let cfg = null;
    let lastMsgId = 0;
    let uploadedFiles = [];
    let selectedRefs  = [];   // [{ refType, refId, refTitle, category }]
    let token = '';
    let chatMsgs = null;
    let pollTimer = null;
    let refreshing = false;
    const seenIds = new Set();
    let titleFlashTimer = null;
    let origTitle = '';
    // Nguồn dữ liệu duy nhất cho các loại trích dẫn — thêm loại mới chỉ cần thêm 1 phần tử ở đây
    // (tab picker, icon, nhãn, urlKey/urlParam đều tự suy ra), không phải sửa nhiều chỗ rải rác.
    const REF_TYPES = [
        { type: 'POLICY',   label: L('Quy định', 'Policy'),  icon: 'gavel',       urlKey: 'policyDetail',   urlParam: 'ids' },
        { type: 'GUIDE',    label: L('Hướng dẫn', 'Guide'), icon: 'play_circle', urlKey: 'guideDetail',    urlParam: 'id'  },
        { type: 'BULLETIN', label: L('Bản tin', 'Bulletin'),   icon: 'campaign',    urlKey: 'bulletinDetail', urlParam: 'id'  },
    ];
    const REF_ICONS  = Object.fromEntries(REF_TYPES.map(t => [t.type, t.icon]));
    const REF_LABELS = Object.fromEntries(REF_TYPES.map(t => [t.type, t.label]));
    function refUrlFor(type, id) {
        const def = REF_TYPES.find(t => t.type === type);
        const base = def && cfg?.urls?.[def.urlKey];
        return base ? `${base}?${def.urlParam}=${encodeURIComponent(id)}` : '#';
    }

    // ─── Lọc HTML tin nhắn — VIẾT LẠI 2026-11-21 (bảo mật) ─────────────────────────
    // Bản cũ chỉ xoá vài mẫu xấu bằng regex → lách dễ (<svg/onload=...>, "jav&#x61;script:"), công nhân gửi
    // tin là mã chạy trong phiên HR/CSR. Giờ để trình duyệt tự phân tích HTML trong 1 tài liệu "chết"
    // (DOMParser: không chạy script, không tải ảnh), rồi chỉ DỰNG LẠI thẻ/thuộc tính trong danh sách cho
    // phép. Cùng luật với ChatHtmlHelper.Sanitize phía server.
    const SAFE_TAGS = new Set(['p', 'br', 'span', 'a', 'img', 'strong', 'b', 'em', 'i', 'u', 's', 'mark',
        'ul', 'ol', 'li', 'blockquote', 'code', 'pre', 'h1', 'h2', 'h3', 'h4', 'hr']);
    const VOID_TAGS = new Set(['br', 'img', 'hr']);
    const DROP_TAGS = new Set(['script', 'style', 'iframe', 'object', 'embed', 'template', 'noscript',
        'textarea', 'title', 'svg', 'math', 'select']);
    const CSS_COLOR = /^(#[0-9a-f]{3,8}|rgba?\(\s*[0-9.%\s,]+\)|[a-z]{3,20})$/i;

    function safeUrl(v, imageOnly) {
        const c = String(v || '').replace(/[\s\u0000-\u001f\u007f-\u009f]/g, '');
        if (!c) return null;
        if (imageOnly) return (c[0] === '/' && c[1] !== '/' && c[1] !== '\\') ? c : null;
        const colon = c.indexOf(':');
        const stop = c.search(/[\/?#]/);
        if (colon < 0 || (stop >= 0 && stop < colon)) return c;
        return /^(https?|mailto|tel)$/i.test(c.slice(0, colon)) ? c : null;
    }

    function safeStyle(v) {
        const out = [];
        String(v || '').split(';').forEach(decl => {
            const i = decl.indexOf(':');
            if (i <= 0) return;
            const prop = decl.slice(0, i).trim().toLowerCase();
            const val = decl.slice(i + 1).trim();
            if ((prop === 'color' || prop === 'background-color') && CSS_COLOR.test(val)) out.push(prop + ': ' + val);
            else if (prop === 'text-align' && /^(left|right|center|justify)$/i.test(val)) out.push('text-align: ' + val.toLowerCase());
        });
        return out.length ? out.join('; ') : null;
    }

    function safeHtml(html) {
        if (html == null || html === '') return '';
        const doc = new DOMParser().parseFromString('<!doctype html><body>' + String(html), 'text/html');
        const box = doc.createElement('div');
        (function walk(src, dst) {
            src.childNodes.forEach(n => {
                if (n.nodeType === 3) { dst.appendChild(doc.createTextNode(n.nodeValue)); return; }
                if (n.nodeType !== 1) return;
                const tag = n.nodeName.toLowerCase();
                if (DROP_TAGS.has(tag)) return;
                if (!SAFE_TAGS.has(tag)) { walk(n, dst); return; }   // bỏ thẻ lạ, giữ chữ bên trong
                const el = doc.createElement(tag);
                const get = a => n.getAttribute(a);
                if (tag === 'a') {
                    const href = safeUrl(get('href'), false);
                    if (href) { el.setAttribute('href', href); el.setAttribute('target', '_blank'); el.setAttribute('rel', 'noopener noreferrer nofollow'); }
                } else if (tag === 'img') {
                    const src = safeUrl(get('src'), true);
                    if (!src) return;                                   // ảnh ngoài/không hợp lệ → bỏ
                    el.setAttribute('src', src);
                    ['alt', 'filename'].forEach(a => { if (n.hasAttribute(a)) el.setAttribute(a, get(a)); });
                    ['width', 'height'].forEach(a => { if (/^\d{1,5}$/.test(get(a) || '')) el.setAttribute(a, get(a)); });
                } else if (tag === 'ol' && /^\d{1,5}$/.test(get('start') || '')) {
                    el.setAttribute('start', get('start'));
                } else if (tag === 'mark' && CSS_COLOR.test((get('data-color') || '').trim())) {
                    el.setAttribute('data-color', get('data-color').trim());
                }
                const st = safeStyle(get('style'));
                if (st) el.setAttribute('style', st);
                dst.appendChild(el);
                if (!VOID_TAGS.has(tag)) walk(n, el);
            });
        })(doc.body, box);
        return box.innerHTML;
    }

    function esc(s) {
        return (s == null ? '' : String(s))
            .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;').replace(/'/g, '&#39;');
    }

    function classify(senderType) {
        if (senderType === 'SYS') return 'sys';
        return senderType === cfg.mySide ? 'mine' : 'theirs';
    }

    // Avatar 1 tin (28/12/2026, cùng luật Helpers/InquiryAvatarHelper.cs): HR/CSR = mascot, NV = ảnh thu nhỏ
    // (lỗi ảnh -> chữ cái đầu tên), hội thoại ẩn danh = mascot ẩn danh. cfg.avatars thiếu (trang cũ) -> chữ cái như trước.
    function avatarHtml(m, avCls, initial) {
        const a = cfg.avatars;
        const ini = esc(initial);
        if (!a) return `<div class="msg-avatar ${avCls}">${ini}</div>`;
        const img = (src, fb) => `<div class="msg-avatar msg-avatar-img ${avCls}"${fb ? ` data-initial="${ini}"` : ''}><img src="${src}" alt=""${fb ? ` onerror="var p=this.parentNode;p.classList.remove('msg-avatar-img');p.textContent=p.dataset.initial;"` : ''}></div>`;
        if (m.senderType !== 'EMP') return img(a.hr, false);
        if (a.isAnon) return img(a.anon, false);
        return a.emp ? img(a.emp, true) : `<div class="msg-avatar ${avCls}">${ini}</div>`;
    }

    function avatarClass(senderType) {
        return senderType === cfg.mySide ? 'av-mine' : 'av-theirs';
    }

    function scrollBottom(force) {
        if (!chatMsgs) return;
        const atBottom = chatMsgs.scrollHeight - chatMsgs.scrollTop - chatMsgs.clientHeight < 100;
        if (force || atBottom) chatMsgs.scrollTop = chatMsgs.scrollHeight;
    }

    function init(config) {
        cfg = Object.assign({
            mySide: 'HR',
            isAnon: false,
            anonToken: '',
            isClosed: false,
            pollIntervalMs: 30000,
            reloadOnLock: false,
            recallableIfUnreadBy: 'EMP',
            defaultTheirsName: '',
            urls: {}
        }, config || {});

        token = document.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
        chatMsgs = document.getElementById('chatMsgs');

        // Trình soạn Tiptap (inquiry-chat-editor.js) tải thư viện từ esm.sh — cần Internet. Wifi nhà máy không ra
        // được Internet thì #msgEditor trống trơn, không gõ được tin (rà UI 21/12/2026). Chờ 6 giây chưa có
        // InquiryEditor thì thay bằng ô chữ thường; editor về muộn thấy cờ __inqEditorFallback sẽ không dựng nữa.
        setTimeout(installPlainInputIfNeeded, 6000);

        ensureRefViewerInjected();

        // populate seenIds from existing rendered messages
        if (chatMsgs) {
            chatMsgs.querySelectorAll('[data-msg-id]').forEach(el => {
                const id = parseInt(el.dataset.msgId || '0', 10);
                if (id > 0) { seenIds.add(id); if (id > lastMsgId) lastMsgId = id; }
            });
        }

        // sanitize any server-rendered .msg-content blocks
        document.querySelectorAll('.msg-content').forEach(el => {
            el.innerHTML = safeHtml(el.innerHTML);
        });

        // wire image lightbox via event delegation
        if (chatMsgs) {
            chatMsgs.addEventListener('click', onChatClick);
        }

        updateReadStatusOnLastMine();
        scrollBottom(true);

        // Ảnh trong tin tải xong SAU lần cuộn đầu làm khung dài thêm -> tin mới nhất bị đẩy khuất xuống dưới
        // (mạng yếu gần như luôn bị; công nhân báo "bấm vô không thấy tin nhắn mới", 05/12/2026).
        // Đang ở cuối (chưa tự cuộn lên đọc tin cũ) thì ảnh nào tải xong cũng kéo lại xuống cuối.
        if (chatMsgs) {
            let stick = true;
            chatMsgs.addEventListener('scroll', () => {
                stick = chatMsgs.scrollHeight - chatMsgs.scrollTop - chatMsgs.clientHeight < 150;
            }, { passive: true });
            chatMsgs.addEventListener('load', e => {
                if (stick && e.target && e.target.tagName === 'IMG') chatMsgs.scrollTop = chatMsgs.scrollHeight;
            }, true);
        }

        if (!cfg.isClosed && cfg.pollIntervalMs > 0) {
            origTitle = document.title;
            pollTimer = setInterval(() => {
                if (document.hidden) return; // skip while tab hidden
                refreshMessages();
            }, cfg.pollIntervalMs);
            // Stop title flash whenever user comes back to tab
            document.addEventListener('visibilitychange', () => {
                if (!document.hidden) stopTitleFlash();
            });
        }

        // initial char counter sync (in case editor restored content)
        updateCharCounter(getInputLength());

        // Dán ảnh (Ctrl+V) / kéo thả file vào ô soạn = đính kèm (29/12/2026). Bắt ở pha capture để Tiptap không tự chèn ảnh.
        const wrap = document.querySelector('.chat-input-wrap');
        const canAttach = !!document.querySelector('.btn-attach, .ed-ins-btn[onclick*="fileInput"]');
        if (wrap && canAttach && document.getElementById('fileInput') && cfg.urls.uploadFile) {
            wrap.addEventListener('paste', e => {
                const files = [...(e.clipboardData?.files || [])];
                if (files.length) { e.preventDefault(); e.stopPropagation(); handleFiles(files); }
            }, true);
            ['dragenter', 'dragover'].forEach(ev => wrap.addEventListener(ev, e => {
                if ([...(e.dataTransfer?.types || [])].includes('Files')) { e.preventDefault(); wrap.classList.add('is-drop'); }
            }));
            wrap.addEventListener('dragleave', e => { if (!wrap.contains(e.relatedTarget)) wrap.classList.remove('is-drop'); });
            wrap.addEventListener('drop', e => {
                wrap.classList.remove('is-drop');
                const files = [...(e.dataTransfer?.files || [])];
                if (files.length) { e.preventDefault(); e.stopPropagation(); handleFiles(files); }
            }, true);
        }

        // Nút "Aa": mở/đóng dòng định dạng chữ — máy nhớ lựa chọn
        const fmtBtn = document.getElementById('edFmtToggle'), fmtRow = document.getElementById('edFmt');
        if (fmtBtn && fmtRow) {
            const setFmt = on => { fmtRow.classList.toggle('open', on); fmtBtn.classList.toggle('is-active', on); fmtBtn.setAttribute('aria-expanded', on ? 'true' : 'false'); };
            let on = false; try { on = localStorage.getItem('inq_fmt_open') === '1'; } catch { }
            setFmt(on);
            fmtBtn.addEventListener('click', () => { on = !on; setFmt(on); try { localStorage.setItem('inq_fmt_open', on ? '1' : '0'); } catch { } });
        }

        document.addEventListener('click', e => { if (slash.open && !e.target.closest('#slashPop')) slashClose(); });
    }

    // ─── Image lightbox — dùng chung MediaViewer (media-viewer.js): pinch-zoom, vuốt chuyển ảnh, vuốt
    // xuống để đóng, nút Lưu ảnh. Gom hết ảnh trong CÙNG 1 tin nhắn thành 1 "album" để vuốt qua lại
    // (yêu cầu 2026-10-26: xem ảnh mượt hơn, ưu tiên web trước — MediaViewer chạy thuần JS, không phụ
    // thuộc app native).
    function onChatClick(e) {
        const videoThumb = e.target.closest('.attach-video-thumb');
        const imgTarget = e.target.closest('img');
        const anchorTarget = e.target.closest('a');

        const img = imgTarget || anchorTarget?.querySelector('img');
        if (!img && !videoThumb) return;

        const anchorEl = videoThumb || img;
        if (!anchorEl.closest('#chatMsgs, .msg-attachments, .msg-bubble, .msg-content')) return;

        e.preventDefault();
        e.stopPropagation();

        if (!window.MediaViewer) return;

        // Gom chung ảnh + video trong cùng 1 tin nhắn thành 1 "album" để vuốt qua lại, đồng bộ cách
        // xem (yêu cầu 2026-10-26: chat mobile chưa tối ưu — video giờ cũng mở qua chung MediaViewer).
        const group = (videoThumb || img).closest('.msg-attachments');
        let fullUrl, items, startIndex;
        if (group) {
            items = Array.from(group.children).map(child => {
                if (child.matches('.attach-video-thumb')) {
                    return { url: child.getAttribute('data-video-url'), type: 'video' };
                }
                const a = child.querySelector('img.attach-img') ? child : null;
                const href = a?.getAttribute('href');
                return href ? { url: href, type: 'image' } : null;
            }).filter(Boolean);
            fullUrl = videoThumb ? videoThumb.getAttribute('data-video-url') : (anchorTarget || img.closest('a'))?.getAttribute('href');
            startIndex = Math.max(0, items.findIndex(it => it.url === fullUrl));
        } else {
            fullUrl = videoThumb ? videoThumb.getAttribute('data-video-url') : ((anchorTarget || img.closest('a'))?.getAttribute('href') || img.src);
            items = [{ url: fullUrl, type: videoThumb ? 'video' : 'image' }];
            startIndex = 0;
        }
        if (!fullUrl) return;
        window.MediaViewer.open(items, startIndex);
    }

    // ─── Append message ──────────────────────────────────────
    function appendMsg(m) {
        if (!chatMsgs) return;
        if (seenIds.has(m.id)) return;
        seenIds.add(m.id);
        if (m.id > lastMsgId) lastMsgId = m.id;

        const cls = classify(m.senderType);
        const avCls = avatarClass(m.senderType);
        const initial = m.senderName ? m.senderName[0].toUpperCase() : (m.senderType === 'EMP' ? 'E' : 'H');
        const t = new Date(m.sentDt).toLocaleTimeString('vi-VN', { hour: '2-digit', minute: '2-digit', hour12: false });

        let attachHtml = '';
        if (m.attachments?.length > 0) {
            attachHtml = '<div class="msg-attachments">' + m.attachments.map(a => {
                let fullUrl = `${cfg.urls.getFile}?path=${encodeURIComponent(a.filePath)}`;
                if (a.fileType === 'IMAGE') {
                    const thumbUrl = `${cfg.urls.getFile}?path=${encodeURIComponent(a.thumbPath || a.filePath)}`;
                    return `<a class="no-loading" href="${fullUrl}"><img class="attach-img" src="${thumbUrl}" alt="${esc(a.fileName)}"></a>`;
                }
                if (a.fileType === 'VIDEO') {
                    // Token ký sẵn (InquiryService.SignVideoAttachments, HR_web) — video trong WKWebView
                    // có thể bị trình phát native gọi mạng không mang cookie, cùng fix đã dùng cho
                    // training video (yêu cầu 2026-10-26: xem clip mượt hơn, kể cả không có cookie).
                    if (a.exp && a.sig) fullUrl += `&exp=${a.exp}&sig=${encodeURIComponent(a.sig)}`;
                    // Chỉ hiện thumbnail nhỏ + nút play (giống attach-img), KHÔNG nhúng thẳng <video>
                    // preload="metadata" cho mọi tin nhắn — trước đây mỗi video hiện nguyên khung đen to
                    // (chưa có poster) ngay trong dòng chat, chiếm cả màn hình, lại tự tải metadata dù
                    // chưa bấm xem (báo "chat mobile chưa tối ưu" 2026-10-26). Bấm vào mới phát qua
                    // MediaViewer (media-viewer.js), đồng bộ 1 kiểu xem với ảnh.
                    return `<div class="attach-video-thumb" data-video-url="${esc(fullUrl)}" role="button" aria-label="Xem video">
                        <span class="material-symbols-rounded">play_arrow</span>
                    </div>`;
                }
                return `<a class="attach-file" href="${fullUrl}" download="${esc(a.fileName)}"><span class="material-symbols-rounded" style="font-size:1.1rem">description</span>${esc(a.fileName)}</a>`;
            }).join('') + '</div>';
        }

        let refsHtml = '';
        if (m.refs?.length > 0) {
            // "Đã xem / Chưa xem" chỉ hiện ở phía HR/Admin cho tin của bên HR
            const showSeen = cfg.mySide !== 'EMP' && m.senderType !== 'EMP';
            refsHtml = '<div class="msg-refs">' + m.refs.map(r => refCardHtml(r, showSeen)).join('') + '</div>';
        }

        const contentHtml = m.isDeleted
            ? '<span>' + L('Tin nhắn đã thu hồi', 'Message recalled') + '</span>'
            : (m.content ? `<div class="msg-content">${safeHtml(m.content)}</div>` : '') + attachHtml + refsHtml;

        const showName = cls !== 'sys';
        const displayName = m.senderName
            || (m.senderType === cfg.mySide ? '' : (cfg.defaultTheirsName || (m.senderType === 'EMP' ? 'Nhân viên' : 'HR')));
        // Nhãn phòng có màu (nhiều phòng cùng trả lời 1 hội thoại, 2026-11-25). Công nhân chỉ thấy nhãn phòng;
        // HR thấy tên người + nhãn phòng. Nhãn để ngoài vùng font VNI.
        const deptColor = /^#[0-9a-f]{6}$/i.test(m.senderColor || '') ? m.senderColor : '#64748b';
        const deptName  = m.senderRole === 'Canteen' ? L('Căn tin', 'Canteen') : m.senderRole === 'Công đoàn' ? L('Công đoàn', 'Trade Union') : m.senderRole;
        const deptTag   = (m.senderType === 'HR' && m.senderRole)
            ? `<span class="msg-dept" style="--dc:${deptColor}">${esc(deptName)}</span>` : '';
        const nameRow = (cfg.mySide === 'EMP' && deptTag)
            ? `<div class="msg-sender-name">${deptTag}</div>`
            : (showName && displayName)
                ? `<div class="msg-sender-name"><span class="vni-font">${esc(displayName)}</span>${deptTag}</div>` : '';

        const isMine = m.senderType === cfg.mySide
            && (cfg.mySide === 'EMP' || m.senderCd === cfg.myEmpCd);
        const unreadFlag = cfg.recallableIfUnreadBy === 'EMP' ? !m.isReadEmp : !m.isReadHr;
        const canRecall = isMine && !m.isDeleted && unreadFlag;
        const recallBtn = canRecall
            ? `<button type="button" class="msg-recall-btn" onclick="InquiryChat.recallMsg(${m.id})" title="${L('Thu hồi', 'Recall')}" aria-label="${L('Thu hồi tin nhắn', 'Recall message')}"><span class="material-symbols-rounded">undo</span></button>`
            : '';

        const avatar = cls !== 'sys' ? avatarHtml(m, avCls, initial) : '';

        const bubbleHtml = `<div class="msg-bubble ${m.isDeleted ? 'deleted' : ''}">${contentHtml}<div class="msg-time">${t}</div></div>`;
        const bubbleRow = cls === 'sys'
            ? bubbleHtml
            : `<div class="msg-bubble-row">${bubbleHtml}${recallBtn}</div>`;

        const div = document.createElement('div');
        div.className = `msg-row ${cls}`;
        div.dataset.msgId = m.id;
        div.dataset.senderCd = m.senderCd || '';
        div.dataset.senderType = m.senderType;
        div.dataset.isMine = isMine ? '1' : '0';
        div.dataset.isReadHr  = m.isReadHr  ? '1' : '0';
        div.dataset.isReadEmp = m.isReadEmp ? '1' : '0';
        div.innerHTML = `${avatar}<div>${nameRow}${bubbleRow}</div>`;
        chatMsgs.appendChild(div);
    }

    // ─── Read status indicator on last "mine" message ────────
    function updateReadStatusOnLastMine() {
        if (!chatMsgs) return;
        chatMsgs.querySelectorAll('.msg-read-status').forEach(el => el.remove());
        const mineRows = chatMsgs.querySelectorAll('.msg-row.mine');
        if (mineRows.length === 0) return;
        const last = mineRows[mineRows.length - 1];
        const isReadByOther = cfg.recallableIfUnreadBy === 'EMP'
            ? last.dataset.isReadEmp === '1'
            : last.dataset.isReadHr === '1';
        const innerCol = last.querySelector('div:last-child');
        if (!innerCol) return;
        const status = document.createElement('div');
        status.className = 'msg-read-status' + (isReadByOther ? ' is-read' : '');
        status.innerHTML = isReadByOther
            ? '<span class="material-symbols-rounded" style="font-size:.85rem;vertical-align:middle">done_all</span> ' + L('Đã đọc', 'Seen')
            : '<span class="material-symbols-rounded" style="font-size:.85rem;vertical-align:middle">done</span> ' + L('Đã gửi', 'Sent');
        innerCol.appendChild(status);
    }

    async function refreshMessages() {
        if (refreshing) return;
        refreshing = true;
        try {
            // anonToken bắt buộc gửi kèm với hội thoại ANON — server dùng để xác minh chủ sở hữu
            // trước khi trả nội dung chat (sửa cùng lúc với lỗ hổng IDOR phát hiện 2026-11-04).
            const anonQs = cfg.isAnon ? `&anonToken=${encodeURIComponent(cfg.anonToken)}` : '';
            const res = await fetch(`${cfg.urls.getMessages}?id=${cfg.inquiryId}&afterMsgId=${lastMsgId}${anonQs}`);
            const data = await res.json();
            if (data.success && data.messages?.length > 0) {
                const newFromOther = data.messages.filter(m =>
                    m.senderType && m.senderType !== 'SYS' && m.senderType !== cfg.mySide
                );
                data.messages.forEach(appendMsg);
                scrollBottom(true);
                if (newFromOther.length > 0) notifyIncoming(newFromOther.length);
            }
            // also refresh read flags on currently-rendered mine messages
            if (data.success && data.allReadStatus) {
                applyReadStatusBatch(data.allReadStatus);
            }
            updateReadStatusOnLastMine();

            // Detect status change OPEN → CLOSED (other party closed the chat)
            const newStatus = data?.inquiry?.status;
            if (newStatus === 'CLOSED' && !cfg.isClosed) {
                cfg.isClosed = true;
                if (pollTimer) { clearInterval(pollTimer); pollTimer = null; }
                stopTitleFlash();
                // For employee: reload so the rating modal can pop up automatically
                if (cfg.mySide === 'EMP') {
                    setTimeout(() => location.reload(), 600);
                } else {
                    // For HR/Admin: just show a toast; no need to reload
                    if (window.showToast) showToast('Hội thoại đã được đóng', 'info');
                }
            }
        } catch { /* ignore */ }
        finally { refreshing = false; }
    }

    function notifyIncoming(count) {
        try {
            const ctx = new (window.AudioContext || window.webkitAudioContext)();
            const o = ctx.createOscillator(), g = ctx.createGain();
            o.connect(g); g.connect(ctx.destination);
            o.frequency.value = 880; g.gain.value = 0.05;
            o.start(); setTimeout(() => { o.stop(); ctx.close(); }, 180);
        } catch {}
        if (document.hidden) flashTitle(`(${count}) ${L('Tin mới', 'New message')} — ${origTitle}`);
    }

    function flashTitle(msg) {
        if (titleFlashTimer) return; // already flashing
        let on = false;
        titleFlashTimer = setInterval(() => {
            document.title = on ? origTitle : msg;
            on = !on;
        }, 1000);
    }
    function stopTitleFlash() {
        if (titleFlashTimer) { clearInterval(titleFlashTimer); titleFlashTimer = null; }
        if (origTitle) document.title = origTitle;
    }

    function applyReadStatusBatch(arr) {
        if (!Array.isArray(arr)) return;
        arr.forEach(s => {
            const row = chatMsgs?.querySelector(`[data-msg-id="${s.id}"]`);
            if (!row) return;
            row.dataset.isReadHr  = s.isReadHr  ? '1' : '0';
            row.dataset.isReadEmp = s.isReadEmp ? '1' : '0';
        });
    }

    // ─── Input helpers (editor or textarea fallback) ─────────
    // Thẻ trích dẫn — cùng markup Views/Shared/_InquiryRefCard.cshtml (sửa 2 nơi). Bài hướng dẫn hình: ảnh bước 1 + "N bước".
    function refCardHtml(r, showSeen) {
        const icon  = REF_ICONS[r.refType] || 'link';
        const label = REF_LABELS[r.refType] || r.refType;
        const url   = refUrlFor(r.refType, r.refId);
        const cg    = r.refType === 'GUIDE' ? cfg.codeGuides?.[String(r.refId)] : null;
        const thumb = cg?.thumb;
        const seen  = !showSeen ? '' : r.viewedDt
            ? `<div class="mrc-seen">✓ ${L('Đã xem', 'Seen')} ${fmtSeen(r.viewedDt)}</div>`
            : `<div class="mrc-seen no">${L('Chưa xem', 'Not seen')}</div>`;
        return `<a class="msg-ref-card${thumb ? ' has-thumb' : ''}" href="${url}" data-ref-row="${r.id || 0}">
            ${thumb ? `<img class="mrc-thumb" src="${esc(thumb)}" alt="" loading="lazy">`
                    : `<div class="mrc-icon"><span class="material-symbols-rounded" style="font-size:1.1rem">${icon}</span></div>`}
            <div class="mrc-info">
                <div class="mrc-label">${label}${cg?.steps ? ` · ${cg.steps} ${L('bước', 'steps')}` : ''}</div>
                <div class="mrc-title">${esc(r.refTitle || `#${r.refId}`)}</div>
                ${seen}
            </div>
            <span class="material-symbols-rounded mrc-arrow">chevron_right</span>
        </a>`;
    }
    function fmtSeen(d) {
        const x = new Date(d); if (isNaN(x)) return '';
        const p = n => String(n).padStart(2, '0');
        return `${p(x.getHours())}:${p(x.getMinutes())} ${p(x.getDate())}/${p(x.getMonth() + 1)}`;
    }

    function installPlainInputIfNeeded() {
        const host = document.getElementById('msgEditor');
        if (window.InquiryEditor || !host || document.getElementById('msgInput')) return;
        window.__inqEditorFallback = true;
        const ta = document.createElement('textarea');
        ta.id = 'msgInput';
        ta.className = 'form-control';
        ta.rows = 3;
        ta.maxLength = MAX_CHARS;
        ta.placeholder = L('Nhập tin nhắn…', 'Type a message…');
        ta.setAttribute('aria-label', L('Nội dung tin nhắn', 'Message'));
        ta.addEventListener('input', () => {
            updateCharCounter(ta.value.length);
            const pos = ta.selectionStart, m = ta.value.slice(Math.max(0, pos - 40), pos).match(/(?:^|\s)\/([^\s\/]{0,30})$/);
            if (m) onSlash(m[1], pos - m[1].length - 1, pos); else onSlash(null);
        });
        ta.addEventListener('keydown', e => { if (slashKey(e)) e.preventDefault(); });
        host.innerHTML = '';
        host.appendChild(ta);
        // nút định dạng cần editor — chỉ ẩn dòng định dạng + nút "Aa"; nhóm Chèn (đính kèm, trích dẫn) vẫn dùng được
        document.querySelectorAll('#edFmt, #edFmtToggle, .editor-toolbar:not(.ed-v2):not(.ed-fmt)').forEach(el => el.classList.add('d-none'));
    }
    function getInputHTML() {
        if (window.InquiryEditor) return window.InquiryEditor.getHTML();
        const input = document.getElementById('msgInput');
        // Ô chữ thường: tin được hiển thị như HTML → thoát ký tự + giữ xuống dòng
        const txt = (input?.value ?? '').trim();
        return txt.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/\n/g, '<br>');
    }
    function getInputLength() {
        if (window.InquiryEditor) return window.InquiryEditor.getLength();
        return (document.getElementById('msgInput')?.value ?? '').length;
    }
    function clearInput() {
        if (window.InquiryEditor) window.InquiryEditor.clear();
        else { const input = document.getElementById('msgInput'); if (input) input.value = ''; }
        updateCharCounter(0);
    }

    function updateCharCounter(len) {
        const el = document.getElementById('charCounter');
        if (!el) return;
        el.textContent = `${len}/${MAX_CHARS}`;
        el.classList.toggle('warn',   len >= MAX_CHARS - 200 && len < MAX_CHARS);
        el.classList.toggle('danger', len >= MAX_CHARS);
        const btnSend = document.getElementById('btnSend');
        if (btnSend) btnSend.disabled = len > MAX_CHARS;
    }

    function onEditorUpdate(textLength) {
        updateCharCounter(textLength);
    }

    function autoResize(el) {
        el.style.height = 'auto';
        el.style.height = Math.min(el.scrollHeight, 120) + 'px';
        updateCharCounter(el.value.length);
    }

    function handleKeyDown(e) {
        if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); sendMessage(); }
    }

    // ─── File upload ─────────────────────────────────────────
    async function handleFiles(fileList) {
        if (uploadedFiles.length + fileList.length > 5) { showToast(L('Tối đa 5 file', 'Maximum 5 files'), 'error'); return; }
        for (const file of fileList) {
            const isVid    = /\.(mp4|webm|mov|m4v)$/i.test(file.name);
            const maxBytes = isVid ? 50 * 1024 * 1024 : 10 * 1024 * 1024;
            if (file.size > maxBytes) { showToast(`"${file.name}" ${L('vượt', 'exceeds')} ${isVid ? '50MB' : '10MB'}`, 'error'); continue; }
            const fd = new FormData(); fd.append('file', file);
            try {
                const res = await fetch(cfg.urls.uploadFile, {
                    method: 'POST',
                    headers: { 'RequestVerificationToken': token },
                    body: fd
                });
                const d = await res.json();
                if (!d.success) { showToast(d.message || L('Upload thất bại', 'Upload failed'), 'error'); continue; }
                uploadedFiles.push(d);
                renderFilePreviews();
            } catch { showToast(L('Lỗi upload', 'Upload error'), 'error'); }
        }
        const input = document.getElementById('fileInput');
        if (input) input.value = '';
    }

    function renderFilePreviews() {
        const strip = document.getElementById('filePreviewStrip');
        if (!strip) return;
        strip.innerHTML = uploadedFiles.map((f, i) => {
            let thumb;
            if (f.thumbPath) {
                thumb = `<img src="${cfg.urls.getFile}?path=${encodeURIComponent(f.thumbPath)}" alt="">`;
            } else if (f.fileType === 'VIDEO') {
                thumb = `<span class="material-symbols-rounded" style="font-size:1.2rem;color:#7c3aed">movie</span>`;
            } else {
                thumb = `<span class="material-symbols-rounded" style="font-size:1.2rem;color:#64748b">description</span>`;
            }
            const shortName = f.fileName.length > 15 ? f.fileName.substr(0, 12) + '...' : f.fileName;
            return `<div class="file-chip">${thumb}<span>${esc(shortName)}</span><span class="fc-remove" onclick="InquiryChat.removeFile(${i})">✕</span></div>`;
        }).join('');
    }

    function removeFile(i) {
        uploadedFiles.splice(i, 1);
        renderFilePreviews();
    }

    // ─── Send ────────────────────────────────────────────────
    let sendingPromise = null;
    function sendMessage() {
        if (sendingPromise) return sendingPromise;
        sendingPromise = (async () => {
            const content = getInputHTML();
            const textLen = getInputLength();
            if (!content && uploadedFiles.length === 0 && selectedRefs.length === 0) return;
            if (textLen > MAX_CHARS) { showToast(L(`Tin nhắn vượt quá ${MAX_CHARS} ký tự`, `Message exceeds ${MAX_CHARS} characters`), 'error'); return; }

            const btn = document.getElementById('btnSend');
            if (btn) btn.disabled = true;

            const body = {
                inquiryId: cfg.inquiryId,
                inquiryNo: cfg.inquiryNo,
                content: content || null,
                files: uploadedFiles.length > 0 ? uploadedFiles : null,
                refs:  selectedRefs.length > 0
                    ? selectedRefs.map(r => ({ refType: r.refType, refId: r.refId, refTitle: r.refTitle }))   // refTitle: bài hình trong code (HR_api không có bảng tra)
                    : null
            };
            if (cfg.isAnon) body.anonToken = cfg.anonToken;
            // CSR đang sửa bản nháp của HR/GA → gửi kèm draftId để duyệt bản đã sửa
            const editingDraft = window.InquiryDrafts ? window.InquiryDrafts.editingId() : 0;
            if (editingDraft) body.draftId = editingDraft;

            try {
                const res = await fetch(cfg.urls.send, {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token },
                    body: JSON.stringify(body)
                });
                const data = await res.json();
                if (!data.success) {
                    showToast(data.message || L('Gửi thất bại', 'Could not send'), 'error');
                    if (editingDraft && window.InquiryDrafts) window.InquiryDrafts.refresh();
                } else {
                    clearInput();
                    uploadedFiles = [];
                    renderFilePreviews();
                    selectedRefs = [];
                    renderRefChips();
                    if (data.draft) {
                        // HR/GA: tin chưa tới công nhân, đang chờ CSR duyệt
                        showToast('Đã gửi CSR duyệt — công nhân sẽ nhận sau khi CSR duyệt', 'success');
                        if (window.InquiryDrafts) window.InquiryDrafts.refresh();
                    } else {
                        if (editingDraft && window.InquiryDrafts) window.InquiryDrafts.done();
                        await refreshMessages();
                        if (cfg.reloadOnLock && data.justLocked) location.reload();
                    }
                }
            } catch { showToast(L('Lỗi kết nối', 'Connection error'), 'error'); }
            finally {
                if (btn) btn.disabled = false;
            }
        })();
        sendingPromise.finally(() => { sendingPromise = null; });
        return sendingPromise;
    }

    function recallMsg(msgId) {
        showConfirm(L('Thu hồi tin nhắn này?', 'Recall this message?'), async () => {
            const body = cfg.mySide === 'EMP'
                ? { msgId, anonToken: cfg.isAnon ? cfg.anonToken : null }
                : { id: msgId };
            const res = await fetch(cfg.urls.recall, {
                method: 'POST',
                headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token },
                body: JSON.stringify(body)
            });
            const data = await res.json();
            if (!data.success) { showToast(data.message || L('Không thể thu hồi', 'Could not recall'), 'error'); return; }
            const row = document.querySelector(`[data-msg-id="${msgId}"]`);
            if (row) {
                const bubble = row.querySelector('.msg-bubble');
                if (bubble) {
                    const timeHtml = bubble.querySelector('.msg-time')?.innerHTML ?? '';
                    bubble.innerHTML = '<span>' + L('Tin nhắn đã thu hồi', 'Message recalled') + '</span><div class="msg-time">' + timeHtml + '</div>';
                    bubble.classList.add('deleted');
                }
                const btn = row.querySelector('.msg-recall-btn');
                if (btn) btn.remove();
            }
        }, { title: L('Thu hồi tin nhắn', 'Recall message'), okText: L('Thu hồi', 'Recall'), okClass: 'btn-danger', icon: 'undo', iconColor: '#ef4444', iconBg: '#fef2f2' });
    }

    function confirmClose() {
        // Công nhân hay nhầm "Kết thúc" với "Thoát" → nói rõ hậu quả + chỉ cách thoát (2026-11-19)
        const msg = cfg.mySide === 'EMP'
            ? '<span style="display:block;background:#fef2f2;color:#b91c1c;font-weight:800;font-size:1rem;border-radius:10px;padding:10px 12px">' + L('Kết thúc rồi sẽ KHÔNG nhắn tiếp được nữa.', 'After ending you can NOT send more messages.') + '</span>'
            : 'Đóng hội thoại này?';
        showConfirm(msg, async () => {
            const body = { inquiryId: cfg.inquiryId, closeNote: null };
            if (cfg.isAnon) body.anonToken = cfg.anonToken;
            const res = await fetch(cfg.urls.close, {
                method: 'POST',
                headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token },
                body: JSON.stringify(body)
            });
            const data = await res.json();
            if (!data.success) { showToast(data.message || L('Không thể đóng', 'Could not close'), 'error'); return; }
            showToast(cfg.mySide === 'EMP' ? L('Hội thoại đã kết thúc', 'Conversation ended') : 'Đã đóng hội thoại', 'success');
            setTimeout(() => location.reload(), 800);
        }, cfg.mySide === 'EMP'
            ? { title: L('Kết thúc hội thoại?', 'End conversation?'), html: true, okText: L('Kết thúc', 'End'), cancelText: L('Ở lại', 'Stay'), okClass: 'btn-success', icon: 'task_alt', iconColor: '#16a34a', iconBg: '#dcfce7' }
            : { title: 'Đóng hội thoại', okText: 'Đóng', okClass: 'btn-warning', icon: 'close', iconColor: '#d97706', iconBg: '#fef3c7' });
    }

    function confirmUnlock() {
        if (!cfg.urls.unlock) return;
        showConfirm('Mở khóa hội thoại này? HR hiện tại sẽ mất quyền phụ trách.', async () => {
            const res = await fetch(cfg.urls.unlock, {
                method: 'POST',
                headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token },
                body: JSON.stringify({ id: cfg.inquiryId })
            });
            const data = await res.json();
            if (!data.success) { showToast(data.message || 'Không thể mở khóa', 'error'); return; }
            showToast('Đã mở khóa hội thoại', 'success');
            setTimeout(() => location.reload(), 800);
        }, { title: 'Mở khóa hội thoại', okText: 'Mở khóa', okClass: 'btn-secondary', icon: 'lock_open', iconColor: '#475569', iconBg: '#f1f5f9' });
    }

    // ─── Ref picker (HR/Admin only) ──────────────────────────
    function renderRefChips() {
        const strip = document.getElementById('refChipsStrip');
        if (!strip) return;
        strip.innerHTML = selectedRefs.map((r, i) => {
            const icon = REF_ICONS[r.refType] || 'link';
            return `<div class="ref-chip">
                <span class="material-symbols-rounded rc-icon">${icon}</span>
                <span class="rc-title" title="${esc(r.refTitle || '')}">${esc(r.refTitle || ('#' + r.refId))}</span>
                <span class="rc-remove" onclick="InquiryChat.removeRef(${i})">✕</span>
            </div>`;
        }).join('');
    }

    function removeRef(i) {
        selectedRefs.splice(i, 1);
        renderRefChips();
    }

    // seq: chỉ nhận kết quả của lần tải MỚI NHẤT — đổi tab / gõ nhanh thì phản hồi cũ về sau không đè (11/12/2026:
    // trước đây bấm tab Hướng dẫn có lúc vẫn hiện danh sách Quy định của lần gọi trước, chọn nhầm loại)
    // 29/12/2026: "💡 Gợi ý cho câu hỏi này" (3 bài khớp nội dung NV hỏi), CHỌN NHIỀU (tick rồi bấm Chèn), nút "Xem" xem trước bài.
    let pickerState = { type: 'POLICY', q: '', searchTimer: null, seq: 0 };
    const picked = new Map();   // key "TYPE:id" -> { refType, refId, refTitle, category }
    const pKey = (t, id) => `${t}:${id}`;

    function itemHtml(it, withType) {
        const type = it.refType, k = pKey(type, it.id), on = picked.has(k) || selectedRefs.some(r => r.refType === type && r.refId === it.id);
        const icon = REF_ICONS[type] || 'link';
        const meta = [withType ? REF_LABELS[type] : '', it.forRole ? '⭐' : '', it.category || '', it.steps ? `${it.steps} bước` : ''].filter(Boolean).join(' · ');
        return `<div class="refp-item${on ? ' is-picked' : ''}" data-ref-type="${esc(type)}" data-ref-id="${it.id}" data-ref-title="${esc(it.title || '')}" data-ref-cat="${esc(it.category || '')}">
                <div class="ri-check"><span class="material-symbols-rounded">${on ? 'check_box' : 'check_box_outline_blank'}</span></div>
                ${it.thumb ? `<img class="ri-thumb" src="${esc(it.thumb)}" alt="" loading="lazy">`
                           : `<div class="ri-icon"><span class="material-symbols-rounded" style="font-size:1.1rem">${icon}</span></div>`}
                <div class="ri-info">
                    <div class="ri-cat">${esc(meta)}</div>
                    <div class="ri-title">${esc(it.title || '')}</div>
                </div>
                <button type="button" class="ri-view" data-action="view" title="Xem trước"><span class="material-symbols-rounded">visibility</span></button>
            </div>`;
    }

    function onPickerClick(e) {
        const item = e.target.closest('.refp-item'); if (!item) return;
        const type = item.dataset.refType, id = parseInt(item.dataset.refId, 10), title = item.dataset.refTitle;
        if (e.target.closest('[data-action="view"]')) { openRefViewer(refUrlFor(type, id), title, REF_ICONS[type]); return; }
        if (selectedRefs.some(r => r.refType === type && r.refId === id)) { showToast('Đã chèn nội dung này rồi', 'warning'); return; }
        const k = pKey(type, id);
        if (picked.has(k)) picked.delete(k);
        else {
            if (picked.size + selectedRefs.length >= 5) { showToast('Tối đa 5 trích dẫn mỗi tin nhắn', 'warning'); return; }
            picked.set(k, { refType: type, refId: id, refTitle: title, category: item.dataset.refCat });
        }
        // cùng 1 bài có thể nằm ở cả "Gợi ý" và danh sách -> cập nhật mọi chỗ
        document.querySelectorAll(`#refPickerModal .refp-item[data-ref-type="${type}"][data-ref-id="${id}"]`).forEach(el => {
            el.classList.toggle('is-picked', picked.has(k));
            el.querySelector('.ri-check .material-symbols-rounded').textContent = picked.has(k) ? 'check_box' : 'check_box_outline_blank';
        });
        updatePickFoot();
    }
    function updatePickFoot() {
        const n = picked.size, btn = document.getElementById('refpInsert');
        if (btn) { btn.disabled = n === 0; btn.textContent = n ? `Chèn ${n} trích dẫn` : 'Chèn'; }
    }
    function insertPicked() {
        picked.forEach(r => { if (selectedRefs.length < 5 && !selectedRefs.some(x => x.refType === r.refType && x.refId === r.refId)) selectedRefs.push(r); });
        picked.clear();
        renderRefChips();
        closeRefPicker();
    }

    // nội dung NV hỏi (chủ đề + 3 tin gần nhất của NV) để gợi ý trích dẫn
    function questionText() {
        const msgs = [...document.querySelectorAll('#chatMsgs .msg-row.theirs .msg-content')].slice(-3).map(el => el.textContent || '');
        return [cfg.subject || '', ...msgs].join(' ').replace(/\s+/g, ' ').trim().slice(0, 600);
    }
    async function loadSuggest() {
        const box = document.getElementById('refpSuggest'); if (!box) return;
        box.innerHTML = '';
        const text = questionText();
        if (!cfg.urls.refsAll || !text) return;
        try {
            const d = await (await fetch(`${cfg.urls.refsAll}?id=${encodeURIComponent(cfg.inquiryId || 0)}&suggest=${encodeURIComponent(text)}`)).json();
            const items = d.success ? (d.data || []) : [];
            if (items.length) box.innerHTML = `<div class="refp-sec">💡 Gợi ý cho câu hỏi này</div>` + items.map(it => itemHtml(it, true)).join('');
        } catch { }
    }

    function openRefPicker() {
        if (!cfg.urls.searchRefs) return;
        let modal = document.getElementById('refPickerModal');
        if (!modal) {
            modal = document.createElement('div');
            modal.id = 'refPickerModal';
            modal.className = 'refp-overlay no-ic3d';
            modal.innerHTML = `
                <div class="refp-modal" onclick="event.stopPropagation()">
                    <div class="refp-header">
                        <div class="refp-title">Chọn nội dung trích dẫn</div>
                        <button class="refp-close" onclick="InquiryChat.closeRefPicker()">✕</button>
                    </div>
                    <div class="refp-search">
                        <input type="text" id="refPickerSearch" placeholder="Tìm theo tiêu đề / danh mục... (không dấu cũng được)" oninput="InquiryChat.onRefSearch(this.value)">
                    </div>
                    <div class="refp-body">
                        <div id="refpSuggest"></div>
                        <div class="refp-tabs">
                            ${REF_TYPES.map((t, i) => `<button class="refp-tab${i === 0 ? ' is-active' : ''}" data-type="${t.type}" onclick="InquiryChat.switchRefTab('${t.type}')">${t.label}</button>`).join('')}
                        </div>
                        <div class="refp-list" id="refPickerList">
                            <div class="refp-empty">Đang tải...</div>
                        </div>
                    </div>
                    <div class="refp-foot">
                        <span class="refp-foot-hint">Bấm để chọn nhiều bài · <span class="material-symbols-rounded" style="font-size:1rem;vertical-align:-3px">visibility</span> xem trước</span>
                        <button type="button" class="refp-insert" id="refpInsert" disabled onclick="InquiryChat.insertPicked()">Chèn</button>
                    </div>
                </div>`;
            document.body.appendChild(modal);
            modal.addEventListener('click', e => {
                if (e.target === modal) closeRefPicker();
            });
            modal.querySelector('.refp-body').addEventListener('click', onPickerClick);
        }
        modal.style.display = 'flex';
        document.body.style.overflow = 'hidden';
        picked.clear(); updatePickFoot();
        pickerState.type = 'POLICY';
        pickerState.q = '';
        const input = document.getElementById('refPickerSearch');
        if (input) input.value = '';
        const sg = document.getElementById('refpSuggest'); if (sg) sg.style.display = '';
        document.querySelectorAll('#refPickerModal .refp-tab').forEach(t => {
            t.classList.toggle('is-active', t.dataset.type === 'POLICY');
        });
        loadSuggest();
        loadRefList();
    }

    function closeRefPicker() {
        const modal = document.getElementById('refPickerModal');
        if (modal) modal.style.display = 'none';
        document.body.style.overflow = '';
    }

    function switchRefTab(type) {
        pickerState.type = type;
        document.querySelectorAll('#refPickerModal .refp-tab').forEach(t => {
            t.classList.toggle('is-active', t.dataset.type === type);
        });
        loadRefList();
    }

    function onRefSearch(val) {
        pickerState.q = val;
        const sg = document.getElementById('refpSuggest');
        if (sg) sg.style.display = val.trim() ? 'none' : '';   // đang tìm thì ẩn gợi ý cho gọn
        clearTimeout(pickerState.searchTimer);
        pickerState.searchTimer = setTimeout(loadRefList, 300);
    }

    async function loadRefList() {
        const list = document.getElementById('refPickerList');
        if (!list) return;
        const my = ++pickerState.seq, type = pickerState.type;
        list.innerHTML = '<div class="refp-empty">Đang tải...</div>';
        try {
            // id hội thoại: tab Hướng dẫn thêm bài hình đúng vai trò người hỏi (29/12/2026)
            const url = `${cfg.urls.searchRefs}?type=${type}&q=${encodeURIComponent(pickerState.q || '')}&id=${encodeURIComponent(cfg.inquiryId || 0)}`;
            const res = await fetch(url);
            const data = await res.json();
            if (my !== pickerState.seq) return;   // đã có lần tải mới hơn (đổi tab / gõ tiếp)
            if (!data.success) {
                list.innerHTML = `<div class="refp-empty">Lỗi: ${esc(data.message || '')}</div>`;
                return;
            }
            const items = data.data || [];
            const askerBar = data.askerRole
                ? `<div class="refp-asker"><span class="material-symbols-rounded">person</span>Người hỏi: <b>${esc(data.askerRole)}</b> — ⭐ là bài dành riêng vai trò này</div>` : '';
            if (items.length === 0) {
                list.innerHTML = askerBar + '<div class="refp-empty">Không tìm thấy kết quả</div>';
                return;
            }
            const cg = cfg.codeGuides || {};
            items.forEach(it => { const c = it.refType === 'GUIDE' ? cg[String(it.id)] : null; if (c) { it.thumb = c.thumb; it.steps = c.steps; } });
            list.innerHTML = askerBar + items.map(it => itemHtml(it, false)).join('');
        } catch (e) {
            if (my === pickerState.seq) list.innerHTML = `<div class="refp-empty">Lỗi kết nối</div>`;
        }
    }

    function pickRef(refType, refId, refTitle, category) {
        // tránh trùng
        if (selectedRefs.some(r => r.refType === refType && r.refId === refId)) {
            showToast('Đã chọn nội dung này rồi', 'warning');
            return false;
        }
        if (selectedRefs.length >= 5) {
            showToast('Tối đa 5 trích dẫn mỗi tin nhắn', 'warning');
            return false;
        }
        selectedRefs.push({ refType, refId, refTitle, category });
        renderRefChips();
        return true;
    }

    // ─── Lệnh "/" trong ô soạn (29/12/2026): gõ /nghi phep -> danh sách trích dẫn (cả 3 loại, bài vai trò người hỏi lên đầu),
    // ↑↓ chọn, Enter/Tab chèn, Esc đóng. inquiry-chat-editor.js gọi onSlash(chữ sau "/", vị trí đầu, vị trí cuối) mỗi lần gõ.
    const slash = { open: false, q: null, from: 0, to: 0, items: [], idx: 0, timer: null, seq: 0 };
    function slashBox() {
        let b = document.getElementById('slashPop');
        if (!b) {
            // gắn vào .chat-input-wrap: .editor-wrap có overflow:hidden (bo góc) sẽ cắt mất danh sách nổi phía trên
            const host = document.querySelector('.chat-input-wrap'); if (!host) return null;
            b = document.createElement('div'); b.id = 'slashPop'; b.className = 'slash-pop no-ic3d';
            host.appendChild(b);
            b.addEventListener('mousedown', e => {   // mousedown: không làm ô soạn mất con trỏ trước khi chèn
                const it = e.target.closest('.sp-item'); if (!it) return;
                e.preventDefault(); slashPick(parseInt(it.dataset.i, 10));
            });
        }
        return b;
    }
    function onSlash(q, from, to) {
        if (!cfg?.urls?.refsAll) return;
        if (q === null || q === undefined) { if (slash.open || slash.q !== null) slashClose(); return; }
        Object.assign(slash, { q, from, to });
        clearTimeout(slash.timer);
        slash.timer = setTimeout(async () => {
            const my = ++slash.seq;
            try {
                const d = await (await fetch(`${cfg.urls.refsAll}?id=${encodeURIComponent(cfg.inquiryId || 0)}&q=${encodeURIComponent(q)}`)).json();
                if (my !== slash.seq || slash.q === null) return;
                slash.items = d.success ? (d.data || []) : []; slash.idx = 0; slash.open = true;
                slashRender();
            } catch { if (my === slash.seq) slashClose(); }   // lỗi mạng: đóng, không kẹt trạng thái "đang tải" (Enter không gửi được)
        }, 200);
    }
    function slashRender() {
        const b = slashBox(); if (!b) return;
        b.innerHTML = slash.items.length
            ? `<div class="sp-head">Chèn trích dẫn · ↑↓ chọn · Enter chèn · Esc đóng</div>` + slash.items.map((it, i) => `
                <div class="sp-item${i === slash.idx ? ' on' : ''}" data-i="${i}">
                    ${it.thumb ? `<img src="${esc(it.thumb)}" alt="">` : `<span class="material-symbols-rounded">${REF_ICONS[it.refType] || 'link'}</span>`}
                    <span class="sp-t">${it.forRole ? '⭐ ' : ''}${esc(it.title || '')}</span><span class="sp-c">${esc(REF_LABELS[it.refType] || '')}</span>
                </div>`).join('')
            : `<div class="sp-head">Không có trích dẫn khớp "${esc(slash.q)}"</div>`;
        b.style.display = 'block';
    }
    function slashClose() {
        slash.open = false; slash.q = null; slash.seq++; clearTimeout(slash.timer);
        const b = document.getElementById('slashPop'); if (b) b.style.display = 'none';
    }
    function slashPick(i) {
        const it = slash.items[i]; if (!it) return;
        const { from, to } = slash;
        slashClose();
        if (window.InquiryEditor?.deleteRange) window.InquiryEditor.deleteRange(from, to);
        else { const ta = document.getElementById('msgInput'); if (ta) { ta.value = ta.value.slice(0, from) + ta.value.slice(to); ta.selectionStart = ta.selectionEnd = from; } }
        pickRef(it.refType, it.id, it.title, it.category);
    }
    // phím khi danh sách "/" đang mở — trả true = đã xử lý (editor không gửi tin khi Enter)
    function slashKey(e) {
        // vừa gõ "/abc", danh sách chưa kịp hiện (đang tải 200ms) -> nuốt Enter, tránh gửi luôn chữ "/abc"
        if (!slash.open) return slash.q !== null && e.key === 'Enter' && !e.shiftKey;
        if (e.key === 'Escape') { slashClose(); return true; }
        if (!slash.items.length) return false;
        if (e.key === 'ArrowDown') { slash.idx = (slash.idx + 1) % slash.items.length; slashRender(); return true; }
        if (e.key === 'ArrowUp')   { slash.idx = (slash.idx - 1 + slash.items.length) % slash.items.length; slashRender(); return true; }
        if (e.key === 'Enter' || e.key === 'Tab') { slashPick(slash.idx); return true; }
        return false;
    }

    // ─── Câu trả lời mẫu (yêu cầu HR 2026-09-12) ───────────────────────────
    // Mirror cấu trúc openRefPicker/loadRefList/pickRef ở trên, nhưng đơn giản hơn: 1 danh sách
    // (không tab), chọn 1 mẫu sẽ CHÈN nội dung vào ô soạn tin (không tự gửi) rồi đóng picker.
    let cannedSearchTimer = null;

    function openCannedPicker() {
        if (!cfg.urls.cannedReplies) return;
        let modal = document.getElementById('cannedPickerModal');
        if (!modal) {
            modal = document.createElement('div');
            modal.id = 'cannedPickerModal';
            modal.className = 'refp-overlay no-ic3d';
            modal.innerHTML = `
                <div class="refp-modal" onclick="event.stopPropagation()">
                    <div class="refp-header">
                        <div class="refp-title">Chèn câu trả lời mẫu</div>
                        <button class="refp-close" onclick="InquiryChat.closeCannedPicker()">✕</button>
                    </div>
                    <div class="refp-search">
                        <input type="text" id="cannedPickerSearch" placeholder="Tìm theo tiêu đề..." oninput="InquiryChat.onCannedSearch(this.value)">
                    </div>
                    <div class="refp-list" id="cannedPickerList">
                        <div class="refp-empty">Đang tải...</div>
                    </div>
                </div>`;
            document.body.appendChild(modal);
            modal.addEventListener('click', e => { if (e.target === modal) closeCannedPicker(); });
        }
        modal.style.display = 'flex';
        document.body.style.overflow = 'hidden';
        const input = document.getElementById('cannedPickerSearch');
        if (input) input.value = '';
        loadCannedList('');
    }

    function closeCannedPicker() {
        const modal = document.getElementById('cannedPickerModal');
        if (modal) modal.style.display = 'none';
        document.body.style.overflow = '';
    }

    function onCannedSearch(val) {
        clearTimeout(cannedSearchTimer);
        cannedSearchTimer = setTimeout(() => loadCannedList(val), 300);
    }

    async function loadCannedList(q) {
        const list = document.getElementById('cannedPickerList');
        if (!list) return;
        list.innerHTML = '<div class="refp-empty">Đang tải...</div>';
        try {
            const res  = await fetch(`${cfg.urls.cannedReplies}?q=${encodeURIComponent(q || '')}`);
            const data = await res.json();
            if (!data.success) { list.innerHTML = `<div class="refp-empty">Lỗi: ${esc(data.message || '')}</div>`; return; }
            const items = data.data || [];
            if (items.length === 0) { list.innerHTML = '<div class="refp-empty">Không tìm thấy mẫu nào</div>'; return; }
            list.innerHTML = items.map(it => `
                <div class="refp-item" data-id="${it.id}">
                    <div class="ri-icon"><span class="material-symbols-rounded" style="font-size:1.1rem">quickreply</span></div>
                    <div class="ri-info"><div class="ri-title">${esc(it.title || '')}</div></div>
                    <button class="ri-pick" data-action="pick">Chèn</button>
                </div>`).join('');
            list.onclick = (e) => {
                const item = e.target.closest('.refp-item');
                if (!item) return;
                const found = items.find(it => String(it.id) === item.dataset.id);
                if (found) pickCanned(found);
            };
        } catch (e) {
            list.innerHTML = `<div class="refp-empty">Lỗi kết nối</div>`;
        }
    }

    function pickCanned(item) {
        if (!window.InquiryEditor?.insertContent) {
            window.showToast('Ô soạn tin đang tải, vui lòng chờ vài giây rồi bấm Chèn lại.', 'warning');
            return;
        }
        // Mẫu soạn ở bản test lưu ảnh dạng "/HR_test/Image/..." — đổi về đúng site đang chạy, không thì ảnh không hiện.
        // Dùng cho cả trang HrInquiry lẫn AdminInquiry (trước chỉ cắt "HrInquiry/" -> trang Admin ra src hỏng)
        const base = cfg.urls.cannedReplies.replace(/[A-Za-z]+Inquiry\/.*$/i, '');
        const html = (item.content || '').replace(/src="\/[A-Za-z_]+\/Image\//g, 'src="' + base + 'Image/');
        window.InquiryEditor.insertContent(html);
        closeCannedPicker();
    }

    // ─── Ref viewer modal (mobile-friendly) ───────────────────────────────
    let _refViewerInjected = false;
    function ensureRefViewerInjected() {
        if (_refViewerInjected) return;
        _refViewerInjected = true;

        const style = document.createElement('style');
        style.textContent = `
            .rv-modal {
                position: fixed; inset: 0; background: rgba(15,23,42,.55);
                z-index: 2147483600; display: none;
                align-items: center; justify-content: center;
            }
            .rv-modal.show { display: flex; }
            .rv-modal-box {
                background: #fff; width: 100%; height: 100%;
                display: flex; flex-direction: column; overflow: hidden;
            }
            @media (min-width: 768px) {
                .rv-modal-box {
                    width: min(960px, 92vw); height: min(720px, 88vh);
                    border-radius: 14px; box-shadow: 0 18px 50px rgba(0,0,0,.28);
                }
            }
            .rv-head {
                display: flex; align-items: center; gap: .6rem;
                padding: .65rem .85rem;
                background: linear-gradient(135deg, #7f1d1d, #dc2626);
                color: #fff;
            }
            .rv-head .rv-icon { font-size: 1.2rem; }
            .rv-head .rv-title { flex: 1; font-weight: 800; font-size: .95rem;
                white-space: nowrap; overflow: hidden; text-overflow: ellipsis; color: #fff; }
            .rv-head .rv-btn {
                background: rgba(255,255,255,.18); border: 1px solid rgba(255,255,255,.32);
                color: #fff; border-radius: 8px; padding: .3rem .55rem;
                font-size: .75rem; font-weight: 700; cursor: pointer;
                display: inline-flex; align-items: center; gap: .2rem;
            }
            .rv-head .rv-btn:hover { background: rgba(255,255,255,.28); }
            .rv-head .rv-close { padding: .3rem .5rem; }
            .rv-body { flex: 1; position: relative; background: #f8fafc; }
            .rv-body iframe { position: absolute; inset: 0; width: 100%; height: 100%;
                border: 0; background: #fff; }
            .rv-loading {
                position: absolute; inset: 0; display: flex; align-items: center;
                justify-content: center; color: #94a3b8; font-size: .85rem; gap: .35rem;
            }
            .rv-modal.show .rv-loading.hidden { display: none; }
        `;
        document.head.appendChild(style);

        const modal = document.createElement('div');
        modal.className = 'rv-modal';
        modal.id = 'rvModal';
        modal.innerHTML = `
            <div class="rv-modal-box">
                <div class="rv-head">
                    <span class="material-symbols-rounded rv-icon" id="rvHeadIcon">link</span>
                    <span class="rv-title" id="rvHeadTitle">${L('Trích dẫn', 'Reference')}</span>
                    <button class="rv-btn rv-open-new" id="rvOpenNew" title="${L('Mở trong tab mới', 'Open in new tab')}">
                        <span class="material-symbols-rounded" style="font-size:1rem">open_in_new</span>
                    </button>
                    <button class="rv-btn rv-close" id="rvClose" title="${L('Đóng', 'Close')}">
                        <span class="material-symbols-rounded" style="font-size:1.1rem">close</span>
                    </button>
                </div>
                <div class="rv-body">
                    <div class="rv-loading" id="rvLoading">
                        <span class="material-symbols-rounded">hourglass_top</span> ${L('Đang tải...', 'Loading...')}
                    </div>
                    <iframe id="rvFrame" src="about:blank"></iframe>
                </div>
            </div>
        `;
        document.body.appendChild(modal);

        modal.addEventListener('click', (e) => {
            if (e.target === modal) closeRefViewer();
        });
        document.getElementById('rvClose').addEventListener('click', closeRefViewer);
        document.getElementById('rvOpenNew').addEventListener('click', () => {
            const u = document.getElementById('rvFrame').src;
            // Điều hướng cùng tab thay vì window.open — tránh bug rớt session trên WebView mobile
            // (đây là link nội bộ cần cookie đăng nhập, không phải trang ngoài).
            if (u && u !== 'about:blank') window.location.href = u;
        });
        document.addEventListener('keydown', (e) => {
            if (e.key === 'Escape' && modal.classList.contains('show')) closeRefViewer();
        });

        // delegate clicks on ref cards
        document.addEventListener('click', (e) => {
            const a = e.target.closest('.msg-ref-card');
            if (!a) return;
            const href = a.getAttribute('href');
            if (!href || href === '#') return;
            e.preventDefault();
            markRefViewed(a);
            const titleEl = a.querySelector('.mrc-title');
            const iconEl  = a.querySelector('.mrc-icon .material-symbols-rounded');
            openRefViewer(
                href,
                titleEl ? titleEl.textContent.trim() : L('Trích dẫn', 'Reference'),
                iconEl  ? iconEl.textContent.trim()  : 'link'
            );
        });
    }

    // Người hỏi mở trích dẫn -> HR thấy "✓ Đã xem" (29/12/2026). Chỉ trang NV có urls.refViewed; mỗi thẻ gửi 1 lần.
    function markRefViewed(card) {
        const id = parseInt(card?.dataset?.refRow || '0', 10);
        if (!cfg?.urls?.refViewed || !id || card.dataset.viewSent) return;
        card.dataset.viewSent = '1';
        fetch(cfg.urls.refViewed, {
            method: 'POST', keepalive: true,
            headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token },
            body: JSON.stringify({ refRowId: id, inquiryId: cfg.inquiryId, anonToken: cfg.isAnon ? cfg.anonToken : null })
        }).catch(() => { });
    }

    function openRefViewer(url, title, icon) {
        const modal   = document.getElementById('rvModal');
        const frame   = document.getElementById('rvFrame');
        const loading = document.getElementById('rvLoading');
        document.getElementById('rvHeadTitle').textContent = title || L('Trích dẫn', 'Reference');
        document.getElementById('rvHeadIcon').textContent  = icon  || 'link';
        loading.classList.remove('hidden');
        frame.onload = () => loading.classList.add('hidden');
        // Append embed=1 so the loaded page renders without header/sidebar/bottom-nav
        const sep   = url.includes('?') ? '&' : '?';
        const embed = url.includes('embed=1') ? url : url + sep + 'embed=1';
        frame.src   = embed;
        modal.classList.add('show');
        document.body.style.overflow = 'hidden';
    }

    function closeRefViewer() {
        const modal = document.getElementById('rvModal');
        const frame = document.getElementById('rvFrame');
        modal.classList.remove('show');
        frame.src = 'about:blank';
        document.body.style.overflow = '';
    }

    return {
        init, appendMsg, refreshMessages,
        sendMessage, recallMsg, confirmClose, confirmUnlock,
        handleFiles, removeFile, autoResize, handleKeyDown,
        onEditorUpdate, safeHtml, MAX_CHARS,
        openRefPicker, closeRefPicker, switchRefTab, onRefSearch, pickRef, removeRef, insertPicked,
        onSlash, slashKey,
        openCannedPicker, closeCannedPicker, onCannedSearch
    };
})();
