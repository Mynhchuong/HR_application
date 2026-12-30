---
name: seasonal-theme
description: Làm / nâng cấp giao diện theo mùa (theme ngày lễ) + mascot Chi & A mặc đồ lễ cho HR_application — sinh prompt Claude Design, nhận file thẳng vào theme-drafts/<mã>/, kiểm lỗi + gắn vào app 1 lệnh, chụp tự kiểm 1 hình. Dùng khi user nói "làm theme", "nâng cấp theme", "theme Tết/Noel/Trung thu…", "prompt theme", "mascot theo theme", "duyệt theme", "/seasonal-theme".
---

# Theme ngày lễ + mascot (seasonal-theme)

Mục tiêu: làm **từng theme một** (user chốt 29/12/2026: Năm mới trước, duyệt xong mới qua theme khác), ít token.
Đã xong (30/12/2026): ĐỦ 18 theme — CHILDREN (1/6, có mascot, lịch 30/5–1/6), NEWYEAR, TET, WOMEN, HUNGVUONG, REUNIFY, MARTYRS, MIDAUTUMN, NATIONAL, CULTURE, XMAS, WINTER, VALENTINE, APPDAY (16/4 tạm), UNION, VNWOMEN, MEN, TEACHER (20/11). Có mascot: NEWYEAR, TET, WOMEN, HUNGVUONG, REUNIFY, MIDAUTUMN, NATIONAL; còn lại chưa có mascot (thêm sau bằng prompt.py <MÃ> --mascot-only).
Việc tay chân để script làm — **không đọc themes.css / SVG / code view** trừ khi script báo lỗi cần sửa.

## Quy trình (mỗi theme)
1. **Sinh prompt** (không tự viết lại):
   `python3 .claude/skills/seasonal-theme/tools/prompt.py NEWYEAR` → dán nguyên văn cho user.
   - Thêm `--no-mascot` (chỉ theme) hoặc `--mascot-only` (chỉ mascot + cảnh card/scene chừa chỗ).
   - Nhắc user đính kèm 3 hình nhân vật: `HR_web/wwwroot/assets/img/mascot/hello-chi.webp`, `hello-a.webp`, `peek-chi.webp`.
   - Mã theme + ý tưởng trang phục / màu / hoạ tiết: `tools/themes.json` (sửa ở đó nếu user đổi ý, đừng sửa trong prompt).
2. **User dùng Claude Design** → file lưu thẳng `HR_application/theme-drafts/<mã>/` (đã gitignore, KHÔNG zip) + `preview.html`.
   User tự mở preview duyệt; góp ý thì Claude Design sửa đè.
3. **User nói "duyệt"** → kiểm rồi cài:
   `python3 .claude/skills/seasonal-theme/tools/install_theme.py theme-drafts/newyear --dry-run` (chỉ kiểm)
   `python3 .claude/skills/seasonal-theme/tools/install_theme.py theme-drafts/newyear` (chép + tăng `?v=` + gộp biến màu)
   - ❌ lỗi (link ngoài, script, sai viewBox, mascot không nền trong) → file đó KHÔNG chép; báo user nhờ Claude Design sửa.
   - ⚠️ cảnh báo (nặng, id thiếu tiền tố, có `<text>`) vẫn chép, báo user 1 dòng.
   - `--wish-*` trong vars được tách ra DÒNG RIÊNG sau dòng mặc định (để trong khối chính bị chữ vàng kim đè — lỗi 1/6).
   - Nền khung Xin chào SÁNG mà vars thiếu --wish-grad → script tự thêm màu câu chúc theo --theme-accent (dòng `↳`).
   - File hình mới mà themes.css chưa trỏ tới (sky / nav của theme cũ) → script tự thêm `--sky-pattern` / `--nav-deco` (dòng `↳`).
4. **Tự kiểm 1 hình**: `netlocal start` rồi
   `python3 .claude/skills/seasonal-theme/tools/themeshot.py NEWYEAR --out <scratchpad>` → mở **đúng 1 lần** file `theme_review.png`
   (máy tính + điện thoại + menu điện thoại). Xem thử trên trình duyệt: `/Home/Index?theme=NEWYEAR` (tài khoản HR/CSR/Admin).
5. Báo user + chờ duyệt trên máy thật. Commit chỉ khi user bảo. Xong theme → hỏi theme tiếp theo.

## Hệ thống theme (đủ để làm, khỏi đọc code)
- Lịch bật theme: bảng `HRMS.HR_UI_THEME`, HR đặt ở `/HomeAdmin/Theme`. Mã theme: `HR_web/Helpers/UiThemes.cs` (`Preset.All`) —
  WINTER XMAS NEWYEAR TET WOMEN HUNGVUONG REUNIFY MARTYRS MIDAUTUMN NATIONAL CULTURE. Lễ âm lịch (TET, HUNGVUONG, MIDAUTUMN) tự dời.
- CSS: `HR_web/wwwroot/css/themes.css` — mỗi theme 1 khối `html[data-theme="MÃ"] { biến }`. Biến màu: `--sky --side --card-bg --on
  --on-sub --on-faint --nav-idle --p1 --p2 --ring --ring-soft --theme-accent --theme-accent-soft`; biến hình: `--scene --card-scene
  --edge --frame --logo --sky-pattern`, `--fine` (hạt rơi), `--nav-deco` (nav-<ma>.svg).
- Hình: `HR_web/wwwroot/assets/img/themes/` — `<ma>-card.svg` 600×120 (khung Xin chào, chừa x250–515 y0–65 cho câu chúc),
  `<ma>-scene.svg` 250×140 (đáy menu, chừa x25–225 y0–40), `<ma>-edge.svg` 140×10, `<ma>-frame.svg` 60×60, `<ma>-sky.svg` 180×60,
  `logo-<ma>.svg` 120×120, `nav-<ma>.svg` 40×30, `<ma>-fall-1/2.svg`. SVG nền CSS KHÔNG tải được ảnh rời → không dùng `<image>` link.
- Câu chúc viết tay đè lên cảnh: `UiThemes.Wishes` (vi/en/ko) → `Views/Shared/_ThemeWish.cshtml`.
- Mascot thường (không theme): `assets/img/mascot/*.webp`, gọi `@Html.Mascot("peek")`; khung Xin chào `Views/Home/_GreetingBar.cshtml`
  chỉ hiện mascot khi KHÔNG có theme.
- **Mascot theo theme** (quy ước, 29/12/2026): `assets/img/themes/mascot/<ma>-chi.webp`, `<ma>-a.webp` (install_theme.py chép vào đây).
  Hiển thị ĐÃ CÓ (29/12/2026): `Helpers/MascotHelper.cs` → `Html.ThemeMascot(code)` / `ThemeMascotImg(code, "theme-mascot")` —
  khung Xin chào (`_GreetingBar`, lớp `home-greeting-bar--theme-mascot`), menu trái + bảng menu điện thoại (2 layout); CSS mục 8 cuối themes.css.
  Chỉ cần thả file đúng tên là hiện, theme thiếu file → như cũ. MARTYRS không mascot.
- Theme mùa thắng màu theo vai trò (`data-tone`, cuối app-k.css) — không cần đụng.

## Thêm dịp lễ MỚI (chưa có mã)
1. `HR_web/Helpers/UiThemes.cs`: thêm `new("MÃ", "tên", "emoji", lời chào vi, en, ko)` vào `Preset.All`, màu thẻ ở `Grad`, câu chúc viết tay ở `Wishes`.
2. `tools/themes.json`: thêm dòng (màu, hoạ tiết, trang phục Chi/A, solemn, mascot).
3. Làm hình như quy trình trên — `install_theme.py` TỰ TẠO khối `html[data-theme="MÃ"]` + nối --fine / --sky-pattern / --nav-deco.
4. Câu chúc tiếng Hàn dòng to dùng phông cắt sẵn (`assets/fonts/nanum-pen-script-wish.woff2`, chỉ có chữ của câu cũ) — chữ Hàn mới sẽ hiện phông dự phòng; muốn đẹp phải cắt lại phông.

## Quy tắc
- Không có chữ/số trong hình (app vi/en/ko; năm mới không ghi số năm). Dịp trang nghiêm (`solemn` trong themes.json) màu trầm, không pháo hoa.
- Theme sáng duy nhất: WOMEN. Chữ trên nền theme tương phản ≥ 4.5:1.
- Không chép ảnh ra Desktop; ảnh tự kiểm để scratchpad.

## Tiết kiệm token (bắt buộc)
1. Prompt: chạy `prompt.py`, không soạn tay. 2. Cài: `install_theme.py`, không tự copy/sửa `?v=` từng dòng.
3. Kiểm: `themeshot.py` → mở 1 hình gộp 1 lần. 4. Không đọc SVG (file 30–270KB). 5. Mỗi lượt chỉ 1 theme.
