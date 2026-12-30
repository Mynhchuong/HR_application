#!/usr/bin/env python3
"""Cài file theme từ zip / thư mục Claude Design giao vào app — kiểm lỗi trước, chép, tăng ?v=, gộp biến màu.

  python3 .claude/skills/seasonal-theme/tools/install_theme.py ~/Desktop/samho-theme-tet.zip --dry-run   # chỉ kiểm, không chép
  python3 .claude/skills/seasonal-theme/tools/install_theme.py ~/Desktop/samho-theme-tet/                 # cài thật

Nhận diện theo TÊN FILE (ở bất kỳ thư mục con nào): <ma>-card|scene|edge|frame|sky|fall-1|fall-2.svg, logo-<ma>.svg,
nav-<ma>.svg, <ma>-vars.css, <ma>-chi.webp, <ma>-a.webp. File lạ / mã lạ -> bỏ qua và báo.
SVG -> HR_web/wwwroot/assets/img/themes/   ·   mascot WebP -> HR_web/wwwroot/assets/img/themes/mascot/
Có LỖI (link ngoài, script, sai viewBox...) thì KHÔNG chép file đó. Cảnh báo (nặng, id không tiền tố) vẫn chép.
"""
import json, re, sys, shutil, zipfile, tempfile
from pathlib import Path
HERE = Path(__file__).resolve().parent
REPO = HERE.parents[3]
THEMES_DIR = REPO / "HR_web/wwwroot/assets/img/themes"
MASCOT_DIR = THEMES_DIR / "mascot"
CSS = REPO / "HR_web/wwwroot/css/themes.css"
CODES = {t["code"].lower() for t in json.loads((HERE / "themes.json").read_text(encoding="utf-8"))["themes"]}
VIEWBOX = {"card": "0 0 600 120", "scene": "0 0 250 140", "edge": "0 0 140 10", "frame": "0 0 60 60", "sky": "0 0 180 60",
           "logo": "0 0 120 120", "nav": "0 0 40 30"}

def kind_of(name):
    m = re.fullmatch(r"(logo|nav)-([a-z]+)\.svg", name)
    if m: return m.group(2), m.group(1)
    m = re.fullmatch(r"([a-z]+)-(card|scene|edge|frame|sky|fall-1|fall-2)\.svg", name)
    if m: return m.group(1), m.group(2)
    m = re.fullmatch(r"([a-z]+)-(chi|a)\.webp", name)
    if m: return m.group(1), "mascot"
    m = re.fullmatch(r"([a-z]+)-vars\.css", name)
    if m: return m.group(1), "vars"
    return None, None

def check_svg(p, code, kind):
    err, warn = [], []
    t = p.read_text(encoding="utf-8", errors="replace")
    kb = p.stat().st_size / 1024
    if kb > 30: warn.append(f"nặng {kb:.0f}KB (> 30KB)")
    if re.search(r"<script|on\w+\s*=\s*[\"']|javascript:", t, re.I): err.append("có script / sự kiện JS")
    if re.search(r"<foreignObject", t, re.I): err.append("có foreignObject")
    for h in re.findall(r"(?:xlink:)?href\s*=\s*[\"']([^\"']+)", t):
        if not (h.startswith("#") or h.startswith("data:image/")): err.append(f"link ngoài: {h[:60]}")
    if re.search(r"@import|url\(\s*[\"']?https?:", t): err.append("tải tài nguyên ngoài (@import / url http)")
    vb = re.search(r"viewBox\s*=\s*[\"']([^\"']+)", t)
    if kind in VIEWBOX and (not vb or " ".join(vb.group(1).split()) != VIEWBOX[kind]):
        err.append(f"viewBox {vb.group(1) if vb else 'thiếu'} ≠ {VIEWBOX[kind]}")
    ids = re.findall(r"\sid\s*=\s*[\"']([^\"']+)", t)
    bad = [i for i in ids if not i.lower().startswith(code)]
    if bad: warn.append(f"{len(bad)} id không có tiền tố '{code}' (dễ trùng khi nhiều SVG cùng trang): {', '.join(bad[:3])}")
    if re.search(r"<text\b", t): warn.append("có <text> — app 3 ngôn ngữ, hình không nên có chữ")
    return err, warn

def check_webp(p):
    err, warn = [], []
    try:
        from PIL import Image
        im = Image.open(p)
        if im.format != "WEBP": err.append(f"không phải WebP ({im.format})")
        if im.mode not in ("RGBA", "LA") and "transparency" not in im.info: err.append("không có nền trong suốt")
        if im.height < 240: warn.append(f"cao {im.height}px (nên ~360px)")
    except Exception as e:
        err.append(f"không mở được ảnh: {e}")
    kb = p.stat().st_size / 1024
    if kb > 40: warn.append(f"nặng {kb:.0f}KB (> 40KB)")
    return err, warn

def bump(css, fname):
    # tăng ?v= của MỌI chỗ tham chiếu file trong themes.css (chưa có ?v= thì thêm ?v=2) -> trình duyệt tải hình mới
    def rep(m): return f"{fname}?v={int(m.group(2)) + 1 if m.group(2) else 2}"
    return re.sub(re.escape(fname) + r"(\?v=(\d+))?", rep, css)

def wire(css, code, kind, fname):
    # file hình mới mà themes.css chưa trỏ tới (theme cũ chưa có hoạ tiết chìm / icon thanh dưới) -> tự thêm đường dẫn
    if fname in css: return css, None
    url = f'url("../assets/img/themes/{fname}?v=2")'
    if kind == "sky":
        m = re.search(r'^html\[data-theme="%s"\] \{\n' % code.upper(), css, re.M)
        if not m: return css, f"không thấy khối {code.upper()} để thêm --sky-pattern"
        return css[:m.end()] + f"    --sky-pattern: {url};\n" + css[m.end():], f"thêm --sky-pattern ({fname})"
    if kind == "nav":
        last = list(re.finditer(r'^html\[data-theme="[A-Z]+"\]\s*\{ --nav-deco: url\([^\n]*\n', css, re.M))
        line = f'html[data-theme="{code.upper()}"] {{ --nav-deco: {url}; }}\n'
        if not last: return css + line, f"thêm --nav-deco ({fname})"
        e = last[-1].end(); return css[:e] + line + css[e:], f"thêm --nav-deco ({fname})"
    if kind == "fall-1":   # hạt rơi: 1 dòng --fine gồm cả fall-1 + fall-2, đặt sau dòng --fine cuối cùng
        last = list(re.finditer(r'^html\[data-theme="[A-Z]+"\]\s*\{ --fine:[^\n]*\n', css, re.M))
        two = f'url("../assets/img/themes/{code.lower()}-fall-2.svg?v=2")'
        line = f'html[data-theme="{code.upper()}"] {{ --fine: {url}, {two}; }}\n'
        e = last[-1].end() if last else len(css)
        return css[:e] + line + css[e:], f"thêm --fine ({fname} + fall-2)"
    if kind in ("card", "scene", "edge", "frame", "logo", "fall-2"):
        return css, f"⚠️ {fname} chưa có trong themes.css — thêm tay (--{ {'card':'card-scene'}.get(kind, kind) })"
    return css, None

def light_wish(css, code):
    # Nền khung "Xin chào" SÁNG mà chưa có --wish-grad -> câu chúc vàng kim mặc định chìm (lỗi 30/12/2026).
    # Tự thêm 1 dòng màu câu chúc theo --theme-accent (đậm -> đậm hơn) + quầng trắng, đặt sau các dòng --wish-grad sẵn có.
    m = re.search(r'^html\[data-theme="%s"\] \{\n(.*?)\n\}' % code.upper(), css, re.S | re.M)
    if not m or re.search(r'html\[data-theme="%s"\][^{]*\{[^}]*--wish-grad' % code.upper(), css): return css, None
    body = m.group(1)
    cb = re.search(r"--card-bg\s*:\s*([^;]+);", body); ac = re.search(r"--theme-accent\s*:\s*(#[0-9a-fA-F]{6})", body)
    def lum(h):
        v = [int(h[i:i + 2], 16) / 255 for i in (1, 3, 5)]; v = [x / 12.92 if x <= .03928 else ((x + .055) / 1.055) ** 2.4 for x in v]
        return .2126 * v[0] + .7152 * v[1] + .0722 * v[2]
    hexes = re.findall(r"#[0-9a-fA-F]{6}\b", cb.group(1) if cb else "")
    if not hexes or not ac or min(lum(h) for h in hexes) <= .4: return css, None
    a_ = ac.group(1); dark = "#" + "".join(f"{int(int(a_[i:i + 2], 16) * .68):02x}" for i in (1, 3, 5))
    line = (f'html[data-theme="{code.upper()}"] {{ --wish-grad: linear-gradient(180deg, {a_} 0%, {a_} 55%, {dark} 100%); '
            f'--wish-sub: {dark}; --wish-glow: rgba(255, 255, 255, .95); --wish-shadow: rgba(255, 255, 255, .9); }}   /* nền sáng: tự thêm (install_theme) */\n')
    last = list(re.finditer(r'^html\[data-theme[^\n]*--wish-grad[^\n]*\n', css, re.M))
    e = last[-1].end() if last else len(css)
    return css[:e] + line + css[e:], "nền sáng -> thêm màu câu chúc theo --theme-accent"

def wish_line(css, code, wish):
    # --wish-* PHẢI nằm ở dòng riêng SAU dòng mặc định `html[data-theme] { --wish-grad… }` (cùng độ ưu tiên, dòng sau thắng);
    # để trong khối chính (nằm trước) sẽ bị chữ vàng kim mặc định đè — lỗi theme 1/6 ngày 30/12/2026
    if not wish: return css
    c = code.upper()
    css = re.sub(r'^html\[data-theme="%s"\] \{ --wish-grad[^\n]*\n' % c, "", css, flags=re.M)   # thay dòng cũ nếu có
    line = f'html[data-theme="{c}"] {{ ' + " ".join(f"{k}: {v.strip()};" for k, v in wish) + " }\n"
    last = list(re.finditer(r'^html\[data-theme[^\n]*--wish-grad[^\n]*\n', css, re.M))
    e = last[-1].end() if last else len(css)
    return css[:e] + line + css[e:]

def merge_vars(css, code, block):
    # gộp biến màu vào khối chính html[data-theme="CODE"] { ... } (khối nhiều dòng đầu tiên); biến đã có -> thay giá trị, chưa có -> thêm
    decls = re.findall(r"(--[\w-]+)\s*:\s*([^;]+);", block)
    wish = [(k, v) for k, v in decls if k.startswith("--wish-")]
    decls = [(k, v) for k, v in decls if not k.startswith("--wish-")]
    css = wish_line(css, code, wish)
    m = re.search(r'^html\[data-theme="%s"\] \{\n(.*?)\n\}' % code.upper(), css, re.S | re.M)
    if not m:
        # theme MỚI (chưa có trong themes.css): tạo khối chính ngay sau khối theme cuối cùng — biến màu + đường dẫn hình chuẩn;
        # --fine / --nav-deco do wire() thêm khi chép file hạt rơi / nav
        c, lo = code.upper(), code.lower()
        img = lambda n: f'url("../assets/img/themes/{n}?v=2")'
        lines = [f"    {k}: {v.strip()};" for k, v in decls if not k.startswith("--scene") and k not in ("--card-scene", "--edge", "--frame", "--logo")]
        lines += [f"    --edge: {img(lo + '-edge.svg')};", f"    --scene: {img(lo + '-scene.svg')};", f"    --card-scene: {img(lo + '-card.svg')};",
                  f"    --frame: {img(lo + '-frame.svg')};", f"    --logo: {img('logo-' + lo + '.svg')};"]
        block = f'html[data-theme="{c}"] {{\n' + "\n".join(lines) + "\n}\n"
        last = list(re.finditer(r'^html\[data-theme="[A-Z]+"\] \{\n.*?\n\}\n', css, re.S | re.M))
        at = last[-1].end() if last else len(css)
        return css[:at] + block + css[at:], f"TẠO khối mới html[data-theme=\"{c}\"] ({len(decls)} biến màu + 5 hình)"
    body = m.group(1); changed = []
    for k, v in decls:
        if k in ("--scene", "--card-scene", "--edge", "--frame", "--logo", "--sky-pattern"): continue   # đường dẫn hình giữ nguyên
        if re.search(re.escape(k) + r"\s*:", body):
            body = re.sub(re.escape(k) + r"\s*:\s*[^;]+;", f"{k}: {v.strip()};", body, count=1)
        else:
            body += f"\n    {k}: {v.strip()};"
        changed.append(k)
    return css[:m.start(1)] + body + css[m.end(1):], f"gộp {len(changed)} biến: {', '.join(changed)}"

def main():
    args = [a for a in sys.argv[1:] if not a.startswith("--")]; dry = "--dry-run" in sys.argv
    if not args: sys.exit(__doc__)
    src = Path(args[0]).expanduser()
    tmp = None
    if src.suffix == ".zip":
        tmp = Path(tempfile.mkdtemp()); zipfile.ZipFile(src).extractall(tmp); src = tmp
    files = [p for p in src.rglob("*") if p.is_file() and not p.name.startswith((".", "__MACOSX"))]
    css = CSS.read_text(encoding="utf-8"); css0 = css
    ok = errs = 0; skipped = []
    files.sort(key=lambda p: (0 if p.name.lower().endswith("-vars.css") else 1, p.name))   # vars trước: theme mới cần khối CSS trước khi nối hình
    for p in files:
        code, kind = kind_of(p.name.lower())
        if not code or code not in CODES:
            if p.suffix.lower() in (".svg", ".webp", ".css"): skipped.append(p.name)
            continue
        if kind == "vars":
            css, msg = merge_vars(css, code, p.read_text(encoding="utf-8")); print(f"  🎨 {p.name}: {msg}")
            css, note = light_wish(css, code)
            if note: print(f"     ↳ {note}")
            continue
        e, w = check_webp(p) if kind == "mascot" else check_svg(p, code, kind)
        tag = "❌" if e else ("⚠️ " if w else "✅")
        print(f"  {tag} {p.name}" + (f"  — LỖI: {'; '.join(e)}" if e else "") + (f"  — {'; '.join(w)}" if w else ""))
        if e: errs += 1; continue
        dest = (MASCOT_DIR if kind == "mascot" else THEMES_DIR) / p.name.lower()
        if not dry:
            dest.parent.mkdir(parents=True, exist_ok=True); shutil.copyfile(p, dest)
            if kind != "mascot":
                css, note = wire(css, code, kind, p.name.lower())
                if note: print(f"     ↳ {note}")
                else: css = bump(css, p.name.lower())
        ok += 1
    if skipped: print("  · bỏ qua (tên/mã lạ):", ", ".join(skipped))
    if not dry and css != css0: CSS.write_text(css, encoding="utf-8")
    print(f"\n{'KIỂM (chưa chép)' if dry else 'ĐÃ CÀI'}: {ok} file hợp lệ, {errs} file lỗi" + ("" if dry else " · themes.css đã cập nhật ?v= / biến màu"))
    if tmp: shutil.rmtree(tmp, ignore_errors=True)

main()
