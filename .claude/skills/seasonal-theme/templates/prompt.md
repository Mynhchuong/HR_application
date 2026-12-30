Bạn là designer cho app nội bộ "My Samho" của Công ty TNHH Việt Nam SAMHO (nhà máy giày, ~3.000 công nhân
Việt Nam + quản lý Hàn Quốc). App chạy web + điện thoại, giao diện đổi theo ngày lễ.

PHONG CÁCH CHUNG
- Tinh tế kiểu app lớn dịp lễ (Toss, KakaoBank, Grab): 1 cảnh minh hoạ chính + màu đồng bộ, KHÔNG trang trí rời rạc.
- Minh hoạ phẳng có chiều sâu nhẹ (gradient mềm), nét sạch, ít chi tiết mà chỉn chu.
- TRÁNH: emoji, chữ kẹo, dây kim tuyến, chi tiết dày đặc, hình đè lên chữ / icon.
- KHÔNG có chữ, số, logo trong mọi hình (năm mới không ghi số năm, bao lì xì không chữ) — app có 3 ngôn ngữ.
- Chữ trắng/kem trên nền theme phải đạt tương phản ≥ 4.5:1.
{{MASCOT_STYLE}}
NHIỆM VỤ — làm bộ theme cho các dịp sau:
{{THEMES}}

CÁC FILE MỖI DỊP (<ma> = mã viết thường, vd tet). SVG thuần: không <image> link ngoài, không font ngoài, không script,
mọi id có tiền tố <ma>, mỗi SVG < 30KB.
{{FILES}}

CÁCH GIAO FILE (KHÔNG nén zip)
- Lưu thẳng từng file vào thư mục nháp trong dự án: HR_application/theme-drafts/{{DIR}}/ (đúng tên file ở trên, viết thường).
- Thêm theme-drafts/{{DIR}}/preview.html (mở bằng trình duyệt, không cần mạng, đường dẫn tương đối tới các file cùng thư mục):
  khung "Xin chào" + menu trái bản máy tính (1366px) và điện thoại (375px){{PREVIEW_MASCOT}}.
- Tôi mở preview.html để duyệt; góp ý thì sửa ĐÈ đúng file trong thư mục đó (không tạo bản _v2).
{{TRY_FIRST}}
