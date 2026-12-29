---
name: feature-guide
description: Viết hướng dẫn sử dụng kiểu nhiều hình đánh số, ít chữ (mỗi thao tác 1 hình) cho chức năng vừa code xong trong HR_application, lưu vào HR_web/wwwroot/guides/<slug>/ và hiện ở trang /Guide đúng vai trò người xem. Dùng khi user nói "viết hướng dẫn", "làm hướng dẫn sử dụng", "/feature-guide", và TỰ ĐỀ XUẤT (hỏi 1 câu) ngay sau khi code xong một chức năng người dùng nhìn thấy (trang/nút/màn hình mới hoặc đổi cách thao tác).
---

# Hướng dẫn chức năng (feature-guide)

Mục tiêu: chức năng mới có hướng dẫn ngay, không chờ HR viết/quay. Bài nằm trong code, đi theo deploy, lọc theo vai trò.
**Tiết kiệm token là yêu cầu của user** — làm đúng 6 quy tắc ở mục "Tiết kiệm".

## Khi nào
- Code xong chức năng người dùng nhìn thấy → hỏi đúng 1 câu: "Viết hướng dẫn cho <chức năng> (vai trò: …) luôn không?". User đồng ý mới làm.
- Không đề xuất cho: sửa lỗi nhỏ, chỉnh chữ, trang chỉ Admin/IT, thay đổi không đổi cách thao tác.

## Cấu trúc bài
`HR_web/wwwroot/guides/<slug>/` (slug: chữ thường, số, dấu `-`, vd `phat-qua-xac-nhan`)
- `guide.json` — xem `templates/guide.json`: `category`, `title` (vi/en/ko), `roles`, `order`, `pages`.
  - `pages`: các trang bài hướng dẫn (vd `["/Leave/LeaveMyRequests"]`) → thanh trên cùng TỰ hiện nút "?" ở đó
    (`_Layout` gọi `Html.GuideHelpForPage()`) — KHÔNG phải sửa view. Chỉ dùng `@Html.GuideHelp("slug")` khi cần nút
    "?" cho 1 MỤC trong trang (vd mục Chữ ký trong Hồ sơ).
  - `roles`: `HR`, `CSR`, `Lean`, `Clerk`, `Manager` (= Supervisor/DeputyManager/Manager), `Expat`, `Worker`, hoặc `"*"`. Admin luôn thấy.
  - Lấy vai trò từ code: `[Authorize(Roles=…)]`, `SideMenuBuilder`, điều kiện hiện nút trong view.
  - `icon`: key icon 3D (wwwroot/assets/icons/3d, vd `overtime`, `leave`) — hiện trên thẻ ở /Guide, mỗi bài 1 hình.
  - `merge`: `[id HR_GUIDE]` khi HR đã có bài/video cho chức năng đó (xem /Guide trước khi viết). Danh sách chỉ còn 1 thẻ (bài HR,
    nằm ở nhóm + icon + tên của bài này), Detail/{id} hiện video HR + "Làm từng bước" (hình của mình); id sau = video gộp chung
    ("Video khác"); nút "?" mở thẳng bài HR. Bài HR tắt thì bài hình tự hiện lại. KHÔNG viết bài riêng trùng video HR.
  - Nhóm (`category`) dùng đúng tên trong thứ tự ở Views/Guide/Index.cshtml (`catOrder`); nhóm mới thì thêm vào đó.
- `vi.html` (bắt buộc), `en.html` + `ko.html` (chỉ khi Expat dùng chức năng) — xem `templates/vi.html`.
  Ảnh ghi `src="./1.webp"`. Class sẵn có: `fg-lead`, `fg-step`, `fg-t`, `fg-n`, `fg-note`.
- `1.webp`, `2.webp`… do `guideshot` tạo.
- Mỗi vai trò làm việc khác nhau → tách bài (vd `phat-qua-hr` cho HR, `phat-qua-xac-nhan` cho công nhân).

Trang `/Guide` (Helpers/CodeGuides.cs) tự đọc, gộp với bài HR viết, lọc vai trò + ngôn ngữ (Expat: ko → en → vi).
Nút "?" ở trang chức năng: khai báo `pages` trong guide.json là đủ.

## Văn phong — NHIỀU HÌNH, ÍT CHỮ (user chốt 26/12/2026: công nhân / NV chủ yếu xem hình)
- **Mỗi thao tác 1 hình**: hình bước vào (ô ở Trang chủ / Menu / menu dưới), từng lần bấm / chọn / điền (chụp ĐÚNG trạng thái
  sau thao tác: đã chọn, đã điền chữ mẫu), và hình **kết quả** (đơn "Chờ duyệt", màn hình sau khi gửi…). Thiếu hình
  vào / kết quả là "chưa tới".
- Mỗi bước chỉ 1 dòng ≤ 8 chữ, bắt đầu bằng động từ: "Bấm **Tạo đơn**", "Chọn ngày nghỉ". KHÔNG câu dẫn, không giải thích.
- `fg-note` tối đa 1 dòng, chỉ khi thật cần (vd "Chưa xác nhận thì chưa dùng tiếp app.").
- Số bước (vòng xanh `fg-n`) khác số đánh dấu trên hình (vòng đỏ).
- Tên nút **in đậm, đúng từng chữ trên màn hình** (lấy từ `--probe`, không đoán). Không thuật ngữ.
- en/ko: dịch ngắn như vậy; tên nút lấy đúng chữ giao diện Expat (ExpatText.cs).

## Chụp hình — `tools/guideshot.py`
1. `netlocal start` (HR_web 5050 + HR_api 5089).
2. **Dò trang trước, khỏi đọc code view:** `python3 .claude/skills/feature-guide/tools/guideshot.py --probe /Url [Vai_trò] [390]`
   → in (y, selector, chữ) của tiêu đề / nút / ô nhập đang hiện. Dò nhiều trang trong 1 lệnh (vòng for).
3. Viết spec vào scratchpad (mẫu `templates/spec.json`), chạy:
   `python3 .claude/skills/feature-guide/tools/guideshot.py <spec.json>`
   - Đăng nhập: cookie do `tools/mintcookie` tạo. **Chỉ dùng mã thẻ 24092522 của user**; đổi `role` chỉ để CHỤP màn hình
     theo vai trò — không bấm nút ghi dữ liệu. Tài khoản khác phải hỏi user.
   - Khổ: `390` điện thoại; Quản lý / Thư ký / Expat làm cả máy tính → thêm bộ `1366` (tên `d1`, `d2`…, user 29/12/2026); HR/CSR chỉ `1366`. `clip` cắt sát vùng.
   - Theme mùa đang bật (chỉ HR tắt được bằng ?theme=OFF) → bước đầu `{"js": "document.documentElement.removeAttribute('data-theme');document.querySelectorAll('canvas,.theme-wish').forEach(c=>c.remove())"}`.
   - Bảng máy tính rộng, nút ở cột cuối bị khuất → `js` cuộn `.table-responsive` sang phải trước khi đánh dấu. `marks.sel` là CSS thuần (không `:visible`).
   - Ô trong Menu điện thoại: `.hr-tiles a.hr-tile[href$='/Url']`; menu trái máy tính: mở nhóm bằng js `#hr-sidebar .collapse` thêm `show`.
   - `mintcookie` nhận thêm `[filterType] [mã,mã]` (phạm vi quản lý) — nhưng duyệt nghỉ/ra cổng lấy phạm vi từ DB, vẫn phải `mock`.
   - `marks`: `{"sel": "#id", "n": 1}` hoặc theo chữ `{"text": "Gửi đơn", "n": 2}` (thêm `"tag": "label"` để khoanh nhãn
     + ô nhập đi kèm). Chỉ chọn phần tử đang nằm trong màn hình (link menu trượt ẩn bị bỏ qua).
   - Thao tác trước khi chụp: `click: ["text=Tạo đơn"]`, `fill: {"#reason": "Đi khám bệnh"}`, `select: {...}`; cần đúng thứ tự
     (điền rồi mới bấm) thì dùng `steps: [{"fill": ["#code","MC26-1"]}, {"click": "#btnFind"}]`. KHÔNG bấm Gửi/Lưu thật.
     Thao tác lỗi chỉ báo "KHÔNG TÌM THẤY", lượt chụp vẫn chạy tiếp.
   - **Trang vẽ phía server thiếu trạng thái** (vd phiếu tăng ca "Chờ xác nhận" khi chỉ có ngày đã duyệt): `"js": "..."`
     chèn đúng markup của view (chép từ .cshtml) trước click/fill; dùng được cả trong `steps`. Che số thẻ thật bằng js/text. Popup gợi ý che màn hình → `click: ["text=Bỏ qua"]`.
   - Ô ở Trang chủ: đánh dấu theo chữ `{"text": "Thực đơn", "tag": "a"}`; chức năng không có ô → bấm `Menu` ở menu dưới.
   - **Nhiều bài 1 lượt:** mỗi shot có `"out"` riêng + `"review": "<scratchpad>/review.png"` → 1 hình gộp cho cả lượt.
   - **Trang thiếu dữ liệu** (tài khoản test không có quà / tăng ca…): `"mock": {"**/Gift/GetMyPending*": {...json...}}`
     trả dữ liệu mẫu cho AJAX của trang THẬT — ưu tiên hơn dựng HTML.
   - **Dữ liệu người thật**: local đọc DB thật → `text` đổi tên thành tên mẫu, `blur` ảnh NV / số thẻ người khác. Không để lộ.
   - Dữ liệu render phía server (không qua AJAX) mà local không có → dựng lại bằng `html` (CSS thật
     `HR_web/wwwroot/assets/css/material-dashboard.css` + css của trang, dữ liệu mẫu) — phương án cuối.
3. Ảnh NV trên ổ mạng không hiện ở local (NetworkShareHelper chỉ chạy Windows) — chấp nhận ô ảnh trống / làm mờ.

## Tiết kiệm token (bắt buộc)
1. Việc tay chân (đăng nhập, chụp, cắt, đánh số, webp) để `guideshot` làm — không tự viết lại script mỗi lần.
2. Ưu tiên chụp trang thật (+ `mock` khi thiếu dữ liệu); `--probe` thay cho đọc code view; chỉ dựng HTML khi bắt buộc.
3. en/ko chỉ khi Expat thật sự dùng chức năng.
4. Chỉ mở **1 lần** file `_review.png` (hình gộp) để tự kiểm; không mở từng ảnh. Sai thì sửa spec, chạy lại.
5. Làm ngay trong phiên vừa code (đã hiểu chức năng) — không đọc lại code đã biết.
6. Ít chữ (≤ 8 chữ/bước) — token dồn vào hình, không vào câu chữ. Gộp mọi bài của 1 đợt vào 1 spec, 1 hình review.

## Đã làm (đừng làm trùng)
`cap-nhat-chu-ky`, `ra-cong`, `nghi-phep`, `hop-thu-phan-anh`, `bao-may`, `dao-tao`, `thuc-don`, `nhan-qua` (công nhân, 26/12/2026), `tang-ca`, `khai-gio-cham-cong`, `phieu-luong`, `ban-tin`, `quy-dinh`, `tra-cuu-nhan-vien`, `so-do-to-chuc`, `kaizen`, `phieu-banh` (công nhân, 26/12/2026). Thư ký: `thu-ky-tang-ca`, `thu-ky-giay-nghi`, `thu-ky-ra-cong`. Quản lý (nhóm "Quản lý"): `quan-ly-duyet-nghi-phep`, `quan-ly-duyet-ra-cong`, `quan-ly-tang-ca`, `quan-ly-xac-nhan-cham-cong`. Expat (en/ko/vi): `expat-duyet-nghi-phep`, `expat-duyet-ra-cong`, `expat-tang-ca`, `expat-xac-nhan-cham-cong` (29/12/2026 — mỗi bài có phần điện thoại + máy tính, hình máy tính tên `d1…`). Còn thiếu: quản lý Đánh giá nhân viên / Sắp lịch nghỉ. Còn thiếu: Đánh giá nhân viên (công nhân được giao chấm — cần mock GetList/GetCase).
Thêm bài mới thì ghi slug vào đây.

## Kết thúc
- Xoá file spec/mock tạm khỏi repo (spec để scratchpad). `_review.png` đã gitignore.
- Mở `/Guide` bằng cookie vai trò đó (curl/guideshot) kiểm bài hiện đúng; ảnh mỗi file < 200 KB (guideshot in dung lượng).
- Báo user: slug, vai trò, số bước, link `/Guide/Doc/<slug>`. Commit cùng chức năng khi user duyệt.
