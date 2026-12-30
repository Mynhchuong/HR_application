#!/usr/bin/env python3
"""Sinh prompt Claude Design cho theme lễ (+ mascot). Không cần đọc code app — mọi quy cách nằm ở đây + themes.json.

  python3 .claude/skills/seasonal-theme/tools/prompt.py TET XMAS              # theme đầy đủ (cảnh, viền, logo...) + mascot
  python3 .claude/skills/seasonal-theme/tools/prompt.py --all --mascot-only   # chỉ mascot + cảnh card/scene chừa chỗ
  python3 .claude/skills/seasonal-theme/tools/prompt.py TET --no-mascot       # chỉ theme, không mascot
  --try-first TET,XMAS : yêu cầu làm thử 2 dịp trước rồi mới làm cả bộ (mặc định khi > 2 dịp). Nên làm TỪNG theme 1.
File giao thẳng vào HR_application/theme-drafts/<ma>/ (gitignore) — không zip. Duyệt xong: install_theme.py theme-drafts/<ma>
In prompt ra màn hình — dán thẳng cho user.
"""
import json, sys, argparse
from pathlib import Path
HERE = Path(__file__).resolve().parent
DATA = json.loads((HERE / "themes.json").read_text(encoding="utf-8"))["themes"]
TPL = (HERE.parent / "templates" / "prompt.md").read_text(encoding="utf-8")

ap = argparse.ArgumentParser()
ap.add_argument("codes", nargs="*"); ap.add_argument("--all", action="store_true")
ap.add_argument("--mascot-only", action="store_true"); ap.add_argument("--no-mascot", action="store_true")
ap.add_argument("--try-first", default=None)
a = ap.parse_args()
want = [t for t in DATA if a.all or t["code"] in [c.upper() for c in a.codes]]
if not want: sys.exit("Chọn mã theme (vd TET XMAS) hoặc --all. Mã: " + " ".join(t["code"] for t in DATA))
mascot = not a.no_mascot

lines = []
for i, t in enumerate(want, 1):
    s = f"{i}. {t['code']} ({t['vi']}, {t['when']}): màu {t['palette']}; hoạ tiết {t['decor']}."
    if mascot:
        s += (f"\n   Mascot — Chi: {t['chi']}; A: {t['a']}." if t["mascot"] else "\n   KHÔNG có mascot (dịp trang nghiêm).")
    if t["solemn"]: s += "\n   Trang nghiêm: màu trầm, không pháo hoa / chi tiết vui nhộn."
    lines.append(s)

files = []
files.append("- <ma>-card.svg  viewBox 0 0 600 120 — cảnh khung \"Xin chào\" Trang chủ, hình dồn sang PHẢI (xMaxYMax slice). "
             "Chừa trống x250–515, y0–65 cho câu chúc viết tay; bên trái là chữ chào nên để thoáng."
             + (" Vùng x480–600 để thấp/đơn giản: mascot đứng đè lên đây." if mascot else ""))
files.append("- <ma>-scene.svg viewBox 0 0 250 140 — cảnh đáy menu trái. Chừa trống x25–225, y0–40 cho câu chúc."
             + (" Góc phải dưới x170–250 để thấp cho mascot nhỏ." if mascot else ""))
if not a.mascot_only:
    files += ["- <ma>-edge.svg  viewBox 0 0 140 10 — dải hoa văn dưới header, lặp ngang phải nối liền.",
              "- <ma>-frame.svg viewBox 0 0 60 60 — khung trang trí quanh avatar tròn, giữa trống (bán kính ≈ 22).",
              "- <ma>-sky.svg   viewBox 0 0 180 60 — hoạ tiết chìm lặp trên header, rất mờ (stroke-opacity ≈ .08). Không bắt buộc.",
              "- logo-<ma>.svg  viewBox 0 0 120 120 — vòng logo công ty hoá thành đồ lễ, chữ \"S\" giữ nguyên; 24px vẫn nhận ra.",
              "- nav-<ma>.svg   viewBox 0 0 40 30 — chi tiết tí hon gắn góc nút đang chọn ở thanh dưới, rõ ở 20px.",
              "- <ma>-fall-1.svg, <ma>-fall-2.svg — 2 loại hạt rơi nhỏ (dịp trang nghiêm: bỏ qua).",
              "- <ma>-vars.css — khối html[data-theme=\"<MA>\"] { ... } chỉ các biến màu: --sky, --side, --card-bg (gradient nền header / "
              "menu / khung Xin chào), --on, --on-sub, --on-faint, --nav-idle, --p1, --p2 (màu hạt), --ring, --ring-soft, "
              "--theme-accent, --theme-accent-soft. NẾU nền khung \"Xin chào\" SÁNG: thêm --wish-grad (gradient chữ câu chúc, màu ĐẬM), "
              "--wish-sub, --wish-glow, --wish-shadow (quầng TRẮNG) — mặc định chữ vàng kim, chìm trên nền sáng."]
if mascot:
    files.append("- <ma>-chi.webp, <ma>-a.webp — mascot mặc đồ lễ: nửa người trên tới hông, quay nhẹ sang TRÁI, mép dưới cắt phẳng, "
                 "WebP nền trong suốt, cao 360px, < 40KB, sát người không lề thừa, không cắt tóc/tay.")

style = ("\nNHÂN VẬT MASCOT (đính kèm hello-chi.webp, hello-a.webp, peek-chi.webp — GIỮ ĐÚNG nhân vật, chỉ đổi trang phục/đạo cụ)\n"
         "- Chi (nữ): tóc nâu dài, áo hồng tay ngắn, cổ lá sen trắng, má hồng.\n"
         "- A (nam): da ngăm, tóc xoăn đen ngắn, áo xanh navy, cổ lá sen trắng.\n"
         "- 3D mềm kiểu đất sét (clay), nền trong suốt, biểu cảm vui nhẹ (không cường điệu).\n") if mascot else ""
first = a.try_first or (",".join(t["code"] for t in want[:2]) if len(want) > 2 else "")   # nên làm TỪNG theme (user 29/12/2026)
try_first = (f"\nTrước khi làm cả bộ, làm trước {first.replace(',', ' và ')} (đủ file + preview) để tôi duyệt phong cách."
             if first else "\nTrước khi vẽ, đưa 2–3 hướng ý tưởng ngắn (mỗi hướng 1–2 câu + bảng màu) để tôi chọn.")
folder = want[0]["code"].lower() if len(want) == 1 else "<ma>"   # theme-drafts/<ma>/ — mỗi theme 1 thư mục
out = (TPL.replace("{{MASCOT_STYLE}}", style).replace("{{THEMES}}", "\n".join(lines)).replace("{{FILES}}", "\n".join(files))
          .replace("{{DIR}}", folder).replace("{{PREVIEW_MASCOT}}", " có mascot đứng đúng chỗ" if mascot else "")
          .replace("{{TRY_FIRST}}", try_first))
if len(want) == 1:   # 1 theme: ghi thẳng tên file thật, khỏi <ma> chung chung
    c = want[0]["code"]
    out = (out.replace("CÁC FILE MỖI DỊP (<ma> = mã viết thường, vd tet).", f"CÁC FILE (tên đúng như dưới).")
              .replace("<MA>", c).replace("<ma>", c.lower()).replace("làm bộ theme cho các dịp sau", "làm bộ theme cho dịp"))
print(out)
if mascot:
    print("\n# (Đính kèm cho Claude Design: HR_web/wwwroot/assets/img/mascot/hello-chi.webp, hello-a.webp, peek-chi.webp)", file=sys.stderr)
