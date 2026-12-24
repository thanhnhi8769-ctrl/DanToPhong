# Báo cáo rà soát đồng bộ: Báo cáo PDF vs Slide thuyết trình vs Repo

Tài liệu liệt kê các điểm sai khác giữa `BÁO CÁO ĐỒ ÁN CUỐI KÌ I.docx.pdf` (13/12/2026), slide `DÂN TỔ PHÓNG.pdf`, `docs/security-notes.md` và `docs/diagrams/`. Cần rà soát mã nguồn trước khi nộp bản cuối.

| # | Hạng mục | Trong Báo cáo PDF | Trong Slide / Repo | Hành động cần làm |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Hình 2.1 (Trang 6) | Đang dán nhầm ảnh sơ đồ **AWS EKS / ECR / ALB / RDS PostgreSQL**; chú thích lỗi chính tả `"Hybird"` | `docs/diagrams/` đã có sẵn `architecture.drawio` / `architecture.png` | Mở kiểm tra `architecture.png`, thay Hình 2.1 và sửa `Hybird` -> `Hybrid` |
| 2 | Bộ đệm nội suy xe từ xa | Tối đa **8 mẫu**, trễ **100 ms**, ngoại suy tối đa **300 ms**, dùng `Vector3.Lerp` + `Quaternion.Slerp` (Mục 4.3) | Slide ghi tối đa **12 mẫu**, trễ **120 ms**, ngoại suy tối đa **250 ms**, dùng `SmoothDamp()` + `Quaternion.Slerp()` | Đối chiếu `RemoteCarController.cs` rồi thống nhất số liệu |
| 3 | Timeout & phát hiện mất kết nối | Read timeout **10 giây**, Launcher PING **2 giây** (Mục 3.1.2) | `docs/security-notes.md` xác nhận read timeout **10 s**, TLS handshake **10 s**, Launcher deadline **10 s**, Unity timeout **8 s**, PING **2 s**; slide còn ghi phát hiện ngắt **6 s** / đóng TCP nhàn rỗi **10 phút** | Phân biệt rõ từng loại timeout (read, TLS, command deadline, idle/disconnect) |
| 4 | Tần suất gửi UDP `STATE` | Mục tiêu khoảng **20 Hz** | Slide ghi cấu hình **15–20 Hz** | Kiểm tra giá trị send interval trong `UdpMovementChannel.cs` |
| 5 | Tên lệnh bắt đầu trận | Dùng lẫn `ROOM_START`, `ROOM_START_GAME`, `START_ROOM` (Mục 2.4 & Phụ lục B) | Slide dùng `ROOM_START_GAME`, `LOAD_SCENE`, `READY`, `START_RACE` | Đối chiếu `Commands.cs` và thống nhất toàn báo cáo |
| 6 | Bảng CSDL & thanh toán QR | Liệt kê **8 bảng** SQL Server; không đề cập SePay / Photon | ERD ghi **8 bảng** nhưng kiến trúc slide có thêm `DepositOrders *`, webhook SePay (HTTP 5080) và Photon Fusion/Voice | Chú thích rõ tính năng tùy chọn/mở rộng vs tính năng đang chạy |
| 7 | Chi tiết Token & OTP | Mô tả có hạn dùng, không ghi con số cụ thể (Mục 3.4) | `docs/security-notes.md` xác nhận: Token **24 B** ngẫu nhiên, SHA-256 hash, hạn **6 giờ**; OTP **6 chữ số**, PBKDF2 **120.000 vòng**, hạn **60 s**, tối đa **5 lần thử**, cooldown **60 s** | Bổ sung các thông số đã xác nhận vào Mục 3.4 của báo cáo |
| 8 | Trạng thái test `TC02` | Bảng 5.4 ghi Hai Client GUI là `BLOCKED/NOT TESTED` | Trong `docs/evidence/` đã có `TC02-two-client-gui.log` | Mở đọc kết quả log để cập nhật chính xác trạng thái Bảng 5.4 |
| 9 | Phân công công việc & Sơ đồ | Mục 7.2 còn `[Điền nhiệm vụ]`; còn placeholder `[SƠ ĐỒ DRAW.IO]` | `docs/diagrams/` đã có sẵn `application-flow`, `architecture`, `gui-wireframe`, `user-stories` (`.drawio` + `.png`) | Điền phân công thực tế và chèn các sơ đồ đã có + 3 sơ đồ mới vào báo cáo |
| 10 | Số cổng ở ảnh nền bìa slide | TCP/UDP **9000**, SQL **1433** | Đoạn code trang trí nền bìa slide ghi `7777` (chỉ minh họa) | Giữ ghi chú hoặc chỉnh ảnh bìa thành `9000` để tránh gây hiểu nhầm |
