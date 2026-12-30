#!/usr/bin/env python3
"""Chụp Trang chủ đang mặc theme để tự kiểm (1 hình gộp, máy tính + điện thoại). Cần netlocal start (5050 + 5089).

  python3 .claude/skills/seasonal-theme/tools/themeshot.py TET XMAS [--out <thư mục scratchpad>] [--role Worker|Manager|Expat]
Xem thử bằng ?theme=MÃ (chỉ HR/CSR/Admin) -> cookie 24092522 vai Supervisor + phòng HR (đổi vai trò chỉ để CHỤP, không ghi dữ liệu).
Điện thoại mở sẵn menu (bấm "Menu") để thấy cảnh đáy menu + logo. In đường dẫn hình gộp -> mở 1 lần duy nhất.
"""
import sys, subprocess, tempfile, argparse
from pathlib import Path
from playwright.sync_api import sync_playwright
from PIL import Image
REPO = Path(__file__).resolve().parents[4]
MC = REPO / ".claude/skills/feature-guide/tools/mintcookie/bin/Debug/net9.0/mintcookie.dll"
ap = argparse.ArgumentParser(); ap.add_argument("codes", nargs="+"); ap.add_argument("--out", default=tempfile.gettempdir())
a = ap.parse_args()
cookie = subprocess.run(["dotnet", str(MC), "24092522", "Supervisor", "HR", "Nguyen Van A", "vi"], capture_output=True, text=True, check=True).stdout.strip()
out = Path(a.out); out.mkdir(parents=True, exist_ok=True); rows = []
with sync_playwright() as p:
    b = p.chromium.launch()
    for code in a.codes:
        shots = []
        for w, h, phone in [(1366, 760, False), (390, 844, False), (390, 844, True)]:
            c = b.new_context(viewport={"width": w, "height": h}); c.add_cookies([{"name": ".HR.Auth", "value": cookie, "url": "http://localhost:5050"}])
            pg = c.new_page(); pg.goto(f"http://localhost:5050/Home/Index?theme={code.upper()}", wait_until="load", timeout=60000); pg.wait_for_timeout(2500)   # Trang chủ gọi máy chủ định kỳ -> không chờ networkidle
            pg.evaluate("document.getElementById('anOverlay')?.remove(); document.querySelectorAll('canvas').forEach(e=>e.remove())")
            if phone:
                try: pg.click("xpath=//*[contains(@class,'nav-item-mobile')][contains(.,'Menu')]", timeout=3000); pg.wait_for_timeout(700)
                except Exception: pass
            f = out / f"_ts_{code}_{w}_{int(phone)}.png"; pg.screenshot(path=str(f)); shots.append(Image.open(f)); c.close()
        d = shots[0].resize((1093, 608)); hh = 608
        row = Image.new("RGB", (1093 + 2 * 330 + 30, hh), "white"); row.paste(d, (0, 0))
        for k, im in enumerate(shots[1:]): row.paste(im.resize((330, 714)).crop((0, 0, 330, hh)), (1103 + k * 340, 0))
        rows.append(row)
    b.close()
img = Image.new("RGB", (rows[0].width, sum(r.height + 10 for r in rows)), "white")
y = 0
for r in rows: img.paste(r, (0, y)); y += r.height + 10
fn = out / "theme_review.png"; img.save(fn)
for f in out.glob("_ts_*.png"): f.unlink()
print("Tự kiểm (mở 1 lần):", fn)
