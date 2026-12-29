// Tiptap rich editor for inquiry chat input. Loaded as ES module per view.
// Exposes window.InquiryEditor with getHTML/getText/getLength/clear/setHTML/focus.
import { Editor }     from 'https://esm.sh/@tiptap/core@2';
import StarterKit     from 'https://esm.sh/@tiptap/starter-kit@2';
import Underline      from 'https://esm.sh/@tiptap/extension-underline@2';
import TextStyle      from 'https://esm.sh/@tiptap/extension-text-style@2';
import Color          from 'https://esm.sh/@tiptap/extension-color@2';
import Highlight      from 'https://esm.sh/@tiptap/extension-highlight@2';
import Link           from 'https://esm.sh/@tiptap/extension-link@2';
import Placeholder    from 'https://esm.sh/@tiptap/extension-placeholder@2';
import Image          from 'https://esm.sh/@tiptap/extension-image@2';

const target = document.getElementById('msgEditor');
// inquiry-chat.js đã thay bằng ô chữ thường (thư viện tải quá lâu / không có Internet) → không dựng đè lên nữa
if (target && !window.__inqEditorFallback) {
    const editor = new Editor({
        element: target,
        extensions: [
            StarterKit.configure({
                heading: false, codeBlock: false, code: false,
                blockquote: false, horizontalRule: false
            }),
            Underline,
            TextStyle, Color,
            Highlight.configure({ multicolor: false }),
            Link.configure({ openOnClick: false, autolink: true }),
            // Điện thoại: ô gõ hẹp, câu dài bị cắt cụt trông như lỗi (phản ánh 2026-11-13) -> rút gọn.
            // Mẹo Enter/Shift+Enter chỉ có ý nghĩa với bàn phím rời, trên điện thoại không cần.
            Placeholder.configure({
                // Expat (window.UI_LANG en/ko): tiếng Anh, tiếng Hàn qua window.trExpat
                placeholder: (function () {
                    const fx = window.UI_LANG && window.UI_LANG !== 'vi'
                        ? (en => (window.trExpat ? window.trExpat(en) : en)) : null;
                    return window.matchMedia('(max-width: 991.98px)').matches
                        ? (fx ? fx('Type a message...') : 'Nhập tin nhắn...')
                        : (fx ? fx('Type a message... (Enter to send, Shift+Enter for a new line)') : 'Nhập tin nhắn... (Enter để gửi, Shift+Enter để xuống dòng)');
                })()
            }),
            // Không có node "image" trong schema thì insertContent() sẽ âm thầm loại bỏ thẻ <img>
            // ngay lúc chèn — đúng bug thật: chèn Câu trả lời mẫu có ảnh vào ô chat, ảnh biến mất
            // trước cả khi gửi (2026-09-22). allowBase64: false — ảnh canned reply luôn là URL
            // (GetBulletinImage), không cần base64, tránh phình payload/CONTENT NVARCHAR2(4000).
            Image.configure({ inline: true, allowBase64: false })
        ],
        editorProps: {
            attributes: { class: 'editor-content' },
            handleKeyDown(view, event) {
                // danh sách lệnh "/" đang mở: ↑↓ Enter Tab Esc dành cho danh sách, không gửi tin (29/12/2026)
                if (window.InquiryChat?.slashKey?.(event)) { event.preventDefault(); return true; }
                if (event.key === 'Enter' && !event.shiftKey) {
                    event.preventDefault();
                    if (window.InquiryChat?.sendMessage) window.InquiryChat.sendMessage();
                    return true;
                }
                return false;
            }
        },
        onUpdate({ editor }) {
            const len = editor.getText().length;
            if (window.InquiryChat?.onEditorUpdate) window.InquiryChat.onEditorUpdate(len);
            checkSlash();
        }
    });

    // Lệnh "/": chữ ngay trước con trỏ dạng "/abc" (đầu dòng hoặc sau khoảng trắng — "12/12" không tính) -> InquiryChat.onSlash
    function checkSlash() {
        const ic = window.InquiryChat; if (!ic?.onSlash) return;
        const { from, empty } = editor.state.selection;
        if (!empty) { ic.onSlash(null); return; }
        const before = editor.state.doc.textBetween(Math.max(0, from - 40), from, '\n', '\ufffc');
        const m = before.match(/(?:^|[\s\u00a0])\/([^\s\/]{0,30})$/);
        if (m) ic.onSlash(m[1], from - m[1].length - 1, from); else ic.onSlash(null);
    }

    // ─── Toolbar wiring ──────────────────────────────────────
    const cmd = (action, args) => editor.chain().focus()[action](args).run();

    document.getElementById('ed-bold')?.addEventListener('click',      () => cmd('toggleBold'));
    document.getElementById('ed-italic')?.addEventListener('click',    () => cmd('toggleItalic'));
    document.getElementById('ed-underline')?.addEventListener('click', () => cmd('toggleUnderline'));
    document.getElementById('ed-strike')?.addEventListener('click',    () => cmd('toggleStrike'));
    document.getElementById('ed-ul')?.addEventListener('click',        () => cmd('toggleBulletList'));
    document.getElementById('ed-ol')?.addEventListener('click',        () => cmd('toggleOrderedList'));
    document.getElementById('ed-highlight')?.addEventListener('click', () => editor.chain().focus().toggleHighlight({ color: '#fef08a' }).run());
    document.getElementById('ed-clear-fmt')?.addEventListener('click', () => editor.chain().focus().unsetAllMarks().clearNodes().run());
    document.getElementById('ed-color')?.addEventListener('input',     e => editor.chain().focus().setColor(e.target.value).run());

    document.getElementById('ed-link')?.addEventListener('click', async () => {
        const prev = editor.getAttributes('link').href || '';
        const vi = !window.UI_LANG || window.UI_LANG === 'vi';
        // Để trống = bỏ link
        const url  = await window.askPrompt(vi ? 'Để trống để bỏ link' : 'Leave empty to remove the link',
                                            { title: vi ? 'Chèn link' : 'Link', value: prev || 'https://', okText: 'OK', placeholder: 'https://' });
        if (url === null) return;
        if (url === '') { editor.chain().focus().unsetLink().run(); return; }
        editor.chain().focus().extendMarkRange('link').setLink({ href: url, target: '_blank' }).run();
    });
    document.getElementById('ed-unlink')?.addEventListener('click', () => editor.chain().focus().unsetLink().run());

    function syncActive() {
        const map = {
            'ed-bold':      editor.isActive('bold'),
            'ed-italic':    editor.isActive('italic'),
            'ed-underline': editor.isActive('underline'),
            'ed-strike':    editor.isActive('strike'),
            'ed-ul':        editor.isActive('bulletList'),
            'ed-ol':        editor.isActive('orderedList'),
            'ed-highlight': editor.isActive('highlight'),
            'ed-link':      editor.isActive('link')
        };
        for (const [id, on] of Object.entries(map)) {
            document.getElementById(id)?.classList.toggle('is-active', !!on);
        }
    }
    editor.on('selectionUpdate', syncActive);
    editor.on('selectionUpdate', checkSlash);   // đưa con trỏ ra khỏi "/abc" thì đóng danh sách
    editor.on('transaction',     syncActive);

    window.InquiryEditor = {
        getHTML:   () => editor.isEmpty ? '' : editor.getHTML(),
        getText:   () => editor.getText(),
        getLength: () => editor.getText().length,
        setHTML:   (html) => editor.commands.setContent(html || ''),
        // Chèn HTML tại vị trí con trỏ (không xoá nội dung đang gõ) — dùng cho "Chèn câu trả lời mẫu".
        insertContent: (html) => editor.chain().focus().insertContent(html || '').run(),
        clear:     () => editor.commands.clearContent(true),
        // xoá đoạn "/chữ" khi chèn trích dẫn từ lệnh "/"
        deleteRange: (from, to) => editor.chain().focus().deleteRange({ from, to }).run(),
        focus:     () => editor.commands.focus()
    };

    // Trigger initial char counter update
    if (window.InquiryChat?.onEditorUpdate) window.InquiryChat.onEditorUpdate(0);
}
