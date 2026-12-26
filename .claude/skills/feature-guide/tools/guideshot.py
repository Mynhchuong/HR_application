#!/usr/bin/env python3
"""guideshot — chụp hình hướng dẫn sử dụng cho skill feature-guide (không tốn token: mọi việc tay chân làm ở đây).

Dùng:  python3 guideshot.py spec.json
       python3 guideshot.py --probe /Leave/LeaveMyRequests [Worker] [390]   # liệt kê nút/ô nhập (y, selector, chữ) — khỏi đọc code view
spec.json:
{
  "out":  "HR_web/wwwroot/guides/<slug>",          # thư mục bài (tạo nếu chưa có), tính từ gốc repo
  "base": "http://localhost:5050",                  # HR_web local (netlocal start)
  "review": "/tmp/.../review.png",                  # (tuỳ chọn) hình gộp cả lượt; mặc định <out>/_review.png
  "login": {"empcd": "24092522", "role": "Worker", "dept": "-", "name": "Nguyen Van A", "lang": "vi"},   # bỏ trống = không đăng nhập
                                                    # (mỗi shot có thể ghi "login" riêng để chụp vai trò khác, null = không đăng nhập)
  "shots": [
    {
      "name": "1",                                  # -> <out>/1.webp
      "url": "/Gift/MyGifts",                       # trang thật trên local ...
      "html": "mock/1.html",                        # ... HOẶC file HTML dựng lại (đường dẫn tính từ thư mục spec)
      "width": 390, "height": 844,                  # 390 = điện thoại (công nhân/quản lý/thư ký), 1366 = máy tính (HR/CSR)
      "wait": 1200,                                 # ms chờ trang tải dữ liệu
      "click": ["#btnOpen"],                        # bấm trước khi chụp (mở modal, tab, chọn thẻ...) — KHÔNG bấm Gửi/Lưu
      "fill": {"#reason": "Đi khám bệnh"},          # điền chữ mẫu để hình thấy ô đã điền
      "select": {"#leaveType": "AL"},               # chọn giá trị cho ô chọn
      "steps": [{"fill": ["#code", "MC26-1"]}, {"click": "#btnFind"}],   # thao tác theo đúng thứ tự (chạy sau click/fill/select)
      "mock": {"**/Gift/GetMyPending*": {"success": true, "data": []}},   # dữ liệu mẫu cho AJAX (trang cần dữ liệu local không có)
      "hide": [".toast-container"],                 # ẩn hẳn
      "blur": [".emp-photo"],                       # làm mờ (ảnh / thông tin người thật)
      "text": {".emp-name": "Nguyễn Văn A"},        # thay chữ (tên người thật -> tên mẫu)
      "clip": ".gift-card",                         # cắt sát phần tử này (+ pad); bỏ trống = cả màn hình
      "pad": 16,
      "marks": [{"sel": "button.btn-success", "n": 1}, {"text": "Gửi đơn", "n": 2}],  # khoanh đỏ + số ①②; "text" = tìm theo chữ trên nút
      "out": "HR_web/wwwroot/guides/<slug khác>"    # (tuỳ chọn) shot này ghi vào bài khác — làm nhiều bài 1 lượt
    }
  ]
}
Kết quả: <out>/<name>.webp (rộng tối đa 900px) + <out>/_review.png (gộp mọi hình, chỉ để tự kiểm 1 lần — KHÔNG deploy,
đã có trong .gitignore). In ra kích thước từng file.
"""
import json, os, subprocess, sys
from pathlib import Path

from PIL import Image
from playwright.sync_api import sync_playwright

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[3]

MARK_JS = """
(args) => {
  const [marks, hide, blur, text, focus] = args;
  hide.forEach(s => document.querySelectorAll(s).forEach(e => e.style.setProperty('display','none','important')));
  blur.forEach(s => document.querySelectorAll(s).forEach(e => e.style.setProperty('filter','blur(6px)','important')));
  Object.entries(text).forEach(([s, t]) => document.querySelectorAll(s).forEach(e => e.textContent = t));
  // cuộn 1 lần tới vùng cắt (hoặc dấu đầu tiên) rồi mới vẽ mọi dấu — cuộn từng dấu làm dấu trước lệch chỗ
  // (trang có scroll-behavior:smooth -> cuộn tức thì, vẽ ở lượt gọi sau khi trang đứng yên)
  document.documentElement.style.scrollBehavior = 'auto';
  const f = (focus && document.querySelector(focus)) || (marks.length && window.__gsFind(marks[0]));
  if (f) f.scrollIntoView({block:'center', behavior:'instant'});
}
"""

FIND_JS = """
  // tìm phần tử theo selector ("sel") hoặc theo chữ hiển thị ("text": nút/link/nhãn nhỏ nhất chứa đúng chữ đó)
  window.__gsFind = (m) => {
    // chỉ phần tử đang hiện TRONG khung ngang màn hình (bỏ link của menu trượt đang ẩn bên trái)
    const vis = e => { const r = e.getBoundingClientRect(); return r.width > 0 && r.height > 0 && r.right > 0 && r.left < innerWidth; };
    if (m.sel) return [...document.querySelectorAll(m.sel)].filter(vis)[m.i || 0] || null;
    const want = (m.text || '').trim().toLowerCase();
    const c = [...document.querySelectorAll(m.tag || 'button,a,label,summary,[role=button],.btn,input[type=submit],h1,h2,h3,h4,h5,h6,th')]
      .filter(e => vis(e) && (e.innerText || e.value || '').trim().toLowerCase().includes(want));
    c.sort((a, b) => (a.innerText || '').length - (b.innerText || '').length);
    return c[m.i || 0] || null;
  };
"""

DRAW_JS = """
(marks) => {
  const out = [];
  marks.forEach(m => {
    const el = window.__gsFind(m); if (!el) { out.push(m.sel || m.text); return; }
    let r = el.getBoundingClientRect();
    // nhãn (label) -> khoanh cả nhãn + ô nhập đi kèm (label.control hoặc ô ngay sau nó)
    if (el.tagName === 'LABEL') {
      const c = el.control || (el.nextElementSibling && el.nextElementSibling.matches('input,select,textarea,.form-control,.form-select') ? el.nextElementSibling : null);
      if (c) { const q = c.getBoundingClientRect();
        r = { left: Math.min(r.left, q.left), top: Math.min(r.top, q.top), right: Math.max(r.right, q.right), bottom: Math.max(r.bottom, q.bottom) };
        r.width = r.right - r.left; r.height = r.bottom - r.top; }
    }
    if (r.bottom < 0 || r.top > innerHeight) { out.push((m.sel || m.text) + ' (ngoài màn hình)'); return; }
    const box = document.createElement('div');
    box.style.cssText = `position:fixed;left:${r.left-4}px;top:${r.top-4}px;width:${r.width+8}px;height:${r.height+8}px;`
      + 'border:3px solid #ef4444;border-radius:10px;z-index:2147483646;pointer-events:none;box-shadow:0 0 0 3px rgba(239,68,68,.18)';
    const n = document.createElement('div');
    n.textContent = m.n;
    n.style.cssText = `position:fixed;left:${Math.max(2, r.left-16)}px;top:${Math.max(2, r.top-16)}px;width:26px;height:26px;`
      + 'border-radius:50%;background:#ef4444;color:#fff;font:700 15px/26px Arial;text-align:center;z-index:2147483647;pointer-events:none';
    document.body.append(box, n);
  });
  return out;
}
"""


def mint(login):
    proj = HERE / "mintcookie"
    dll = proj / "bin/Debug/net9.0/mintcookie.dll"
    if not dll.exists():
        subprocess.run(["dotnet", "build", str(proj), "-nologo", "-v", "q"], check=True)
    a = [login.get("empcd", "24092522"), login.get("role", "CSR"), login.get("dept", "-"),
         login.get("name", "Nguyen Van A"), login.get("lang", "vi")]
    return subprocess.run(["dotnet", str(dll), *a], check=True, capture_output=True, text=True).stdout.strip()


def main(spec_path):
    spec_path = Path(spec_path).resolve()
    spec = json.loads(spec_path.read_text(encoding="utf-8"))
    out = Path(spec["out"]) if os.path.isabs(spec["out"]) else (REPO / spec["out"]).resolve()   # tuyệt đối = hình tự kiểm ngoài repo
    out.mkdir(parents=True, exist_ok=True)
    base = spec.get("base", "http://localhost:5050").rstrip("/")
    cookies = {}
    def cookie_for(login):   # mỗi hình có thể đăng nhập vai trò khác ("login" trong shot; null = không đăng nhập)
        if not login: return None
        k = json.dumps(login, sort_keys=True)
        if k not in cookies: cookies[k] = mint(login)
        return cookies[k]
    files, missing = [], []
    with sync_playwright() as p:
        b = p.chromium.launch()
        for s in spec["shots"]:
            ctx = b.new_context(viewport={"width": s.get("width", 390), "height": s.get("height", 844)},
                                device_scale_factor=2, locale="vi-VN")
            cookie = cookie_for(s["login"] if "login" in s else spec.get("login"))
            if cookie:
                ctx.add_cookies([{"name": ".HR.Auth", "value": cookie, "url": base}])
            pg = ctx.new_page()
            # "mock": {"**/Gift/GetMyPending*": {...}} — trả dữ liệu mẫu cho AJAX của trang thật (tài khoản test không có dữ liệu)
            for pat, body in (s.get("mock") or {}).items():
                pg.route(pat, lambda route, request=None, body=body: route.fulfill(status=200, content_type="application/json",
                                                                     body=json.dumps(body, ensure_ascii=False)))
            if s.get("html"):
                pg.goto((spec_path.parent / s["html"]).resolve().as_uri())
            else:
                pg.goto(base + s["url"])
            pg.wait_for_timeout(s.get("wait", 1200))
            # thao tác trước khi chụp để hình đúng TRẠNG THÁI của bước (đã chọn / đã điền) — không bấm nút gửi/lưu thật
            # thao tác lỗi (không thấy phần tử) chỉ ghi lại, không làm hỏng cả lượt chụp
            def act(kind, sel, fn):
                try: fn()
                except Exception: missing.append(f'{s["name"]}: {kind} {sel}')
            # "js": dựng TRẠNG THÁI mà dữ liệu test không có trên trang vẽ phía server (vd phiếu tăng ca "Chờ xác nhận"),
            # chèn đúng markup của view — chạy trước click/fill. Không gọi API ghi.
            if s.get("js"):
                act("js", "", lambda: pg.evaluate("() => {" + s["js"] + "}")); pg.wait_for_timeout(400)
            for c in s.get("click", []):
                act("click", c, lambda: pg.click(c, timeout=4000)); pg.wait_for_timeout(600)
            for sel, val in (s.get("fill") or {}).items():
                act("fill", sel, lambda: pg.fill(sel, val, timeout=4000))
            for sel, val in (s.get("select") or {}).items():
                act("select", sel, lambda: pg.select_option(sel, val, timeout=4000))
            # "steps": thao tác theo ĐÚNG THỨ TỰ, vd [{"fill": ["#code", "MC26-1"]}, {"click": "#btnFind"}]
            for st in s.get("steps", []):
                if "click" in st: act("click", st["click"], lambda: pg.click(st["click"], timeout=4000)); pg.wait_for_timeout(700)
                if "fill" in st: act("fill", st["fill"][0], lambda: pg.fill(st["fill"][0], st["fill"][1], timeout=4000))
                if "select" in st: act("select", st["select"][0], lambda: pg.select_option(st["select"][0], st["select"][1], timeout=4000))
                if "js" in st: act("js", "", lambda: pg.evaluate("() => {" + st["js"] + "}")); pg.wait_for_timeout(400)
                if "wait" in st: pg.wait_for_timeout(st["wait"])
            if s.get("fill") or s.get("select"): pg.wait_for_timeout(400)
            pg.evaluate("() => {" + FIND_JS + "}")
            pg.evaluate(MARK_JS, [s.get("marks", []), s.get("hide", []), s.get("blur", []), s.get("text", {}), s.get("clip")])
            pg.wait_for_timeout(500)
            missing += [f'{s["name"]}: {m}' for m in pg.evaluate(DRAW_JS, s.get("marks", []))]
            pg.wait_for_timeout(200)
            png = out / f'_{s["name"]}.png'
            if s.get("clip"):
                # chỉ lấy phần tử ĐANG HIỆN (bảng ẩn trên điện thoại / thẻ ẩn trên máy tính có cùng class)
                el = next((e for e in pg.query_selector_all(s["clip"]) if e.bounding_box()), None)
                if el is None:
                    missing.append(f'{s["name"]}: clip {s["clip"]}'); pg.screenshot(path=str(png))
                else:
                    bb = el.bounding_box(); pad = s.get("pad", 16)
                    vw, vh = s.get("width", 390), s.get("height", 844)
                    x, y = max(0, bb["x"] - pad), max(0, bb["y"] - pad)
                    pg.screenshot(path=str(png), clip={"x": x, "y": y, "width": min(vw - x, bb["width"] + 2 * pad),
                                                      "height": min(vh - y, bb["height"] + 2 * pad)})
            else:
                pg.screenshot(path=str(png))
            ctx.close()
            im = Image.open(png).convert("RGB")
            if im.width > 900:
                im = im.resize((900, round(im.height * 900 / im.width)), Image.LANCZOS)
            sout = (Path(s["out"]) if os.path.isabs(s["out"]) else (REPO / s["out"])) if s.get("out") else out
            sout.mkdir(parents=True, exist_ok=True)
            dst = sout / f'{s["name"]}.webp'
            im.save(dst, "WEBP", quality=80, method=6)
            png.unlink()
            files.append(dst)
        b.close()
    # 1 hình gộp để tự kiểm cho CẢ lượt chạy (nhiều bài) — xếp lưới, có nhãn thư mục/tên; xem 1 lần thay vì từng hình
    review = Path(spec["review"]) if spec.get("review") else out / "_review.png"
    if files:
        from PIL import ImageDraw
        H, W, G = 420, 2000, 12
        thumbs = []
        for f in files:
            i = Image.open(f).convert("RGB")
            k = min(1.0, H / i.height)   # không phóng to hình nhỏ (dải nút cắt sát bị kéo to cả màn hình)
            t = i.resize((max(1, round(i.width * k)), max(1, round(i.height * k))))
            if t.width > W - 2 * G: t = i.resize((W - 2 * G, round(i.height * (W - 2 * G) / i.width)))
            thumbs.append((f"{f.parent.name}/{f.stem}", t))
        rows, row, x = [], [], G
        for lab, t in thumbs:
            if row and x + t.width + G > W: rows.append(row); row, x = [], G
            row.append((lab, t)); x += t.width + G
        if row: rows.append(row)
        sheet = Image.new("RGB", (W, sum(max(t.height for _, t in r) + 30 for r in rows) + G), "white")
        d, y = ImageDraw.Draw(sheet), G
        for r in rows:
            x = G
            for lab, t in r:
                d.text((x, y), lab, fill=(220, 38, 38)); sheet.paste(t, (x, y + 14)); x += t.width + G
            y += max(t.height for _, t in r) + 30
        review.parent.mkdir(parents=True, exist_ok=True)
        sheet.save(review)
    rel = lambda f: f.relative_to(REPO) if REPO in f.parents else f
    for f in files:
        print(f"{rel(f)}  {f.stat().st_size // 1024} KB")
    if missing:
        print("KHÔNG TÌM THẤY:", "; ".join(missing))
    print(f"Tự kiểm: {rel(review)}")


PROBE_JS = """
() => {
  const vis = e => { const r = e.getBoundingClientRect(); const st = getComputedStyle(e);
    return r.width > 0 && r.height > 0 && st.visibility !== 'hidden' && st.display !== 'none'; };
  const seen = new Set(), out = [];
  document.querySelectorAll('h1,h2,h3,h4,h5,h6,button,a.btn,[role=button],summary,label,input,select,textarea,.card-header').forEach(e => {
    if (!vis(e) || e.closest('.mobile-bottom-nav,#hr-sidebar,nav.navbar,.dropdown-menu')) return;
    let t = (e.innerText || e.placeholder || e.value || e.title || '').trim().replace(/\s+/g, ' ').slice(0, 50);
    if (!t && e.tagName !== 'INPUT' && e.tagName !== 'SELECT') return;
    const sel = e.id ? '#' + e.id : e.tagName.toLowerCase() + (e.classList.length ? '.' + [...e.classList].slice(0, 2).join('.') : '');
    const k = sel + '|' + t; if (seen.has(k)) return; seen.add(k);
    out.push(`${Math.round(e.getBoundingClientRect().top + scrollY)}\t${sel}\t${t}`);
  });
  return out.slice(0, 80);
}
"""


def probe(url, role="Worker", width=390):
    """In danh sách nút / ô nhập / tiêu đề đang hiện trên trang (y, selector, chữ) — để viết spec khỏi đọc code view."""
    base = "http://localhost:5050"
    with sync_playwright() as p:
        b = p.chromium.launch()
        ctx = b.new_context(viewport={"width": int(width), "height": 900})
        ctx.add_cookies([{"name": ".HR.Auth", "value": mint({"role": role}), "url": base}])
        pg = ctx.new_page(); pg.goto(base + url); pg.wait_for_timeout(2500)
        print("URL cuối:", pg.url.replace(base, ""))
        for line in pg.evaluate(PROBE_JS): print(line)
        b.close()


if __name__ == "__main__":
    if len(sys.argv) >= 3 and sys.argv[1] == "--probe":
        probe(*sys.argv[2:]); sys.exit(0)
    if len(sys.argv) != 2:
        print(__doc__); sys.exit(1)
    main(sys.argv[1])
