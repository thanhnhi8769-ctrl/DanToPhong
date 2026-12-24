# QA Test Levels & Submission Checklist — DanToPhong

Danh sách kiểm tra theo mô hình 4 mức kiểm thử (Chương 5) và các việc cần chốt trước khi nộp đồ án (Phụ lục B).

## 1. Bốn mức kiểm thử

| Mức | Phạm vi | Chứng minh được | Không chứng minh được |
| :--- | :--- | :--- | :--- |
| 1. Harness / In-memory | Framing TCP, JSON, codec UDP, modulo sequence, mailbox | Logic giao thức & biên gói tin | GUI Unity, NAT, tải thực tế |
| 2. Loopback | Client & Server cùng máy, TLS pinning loopback | Luồng xử lý cục bộ trên 1 host | Độ trễ Internet, firewall, mất gói |
| 3. LAN | Tối thiểu 2 máy Windows chạy Launcher + Unity | Nhiều Client cùng phòng & đồng bộ thực | Hoạt động ngoài mạng LAN / NAT |
| 4. Internet | Client ngoài mạng kết nối AWS EC2 (`TCP/UDP 9000`) | Đường truyền Internet, Security Group, NAT | Tải cao kéo dài (cần benchmark riêng) |

## 2. Quy ước trạng thái test case
Sử dụng nhất quán một trong các nhãn: `PASS`, `FAIL`, `BLOCKED`, `NOT TESTED`, `NEEDS INVESTIGATION`. Không đánh `PASS` cho kịch bản chưa chạy trên bản build nộp.

## 3. Checklist trước khi nộp đồ án (Phụ lục B)
- [ ] Điền đúng bảng phân công thực tế tại Mục 7.2 (Hồng Mỹ Như, Tô Thị Thanh Nhi, Trương Vũ Hoàng Ngân, Võ Thị Minh Thư) và đối chiếu lịch sử Git.
- [ ] Xử lý các điểm lệch trong `docs/report-sync-audit.md` (đặc biệt Hình 2.1, số mẫu nội suy, timeout và tên lệnh `Commands.cs`).
- [ ] Chạy test 2 Client LAN và (nếu kịp) 2 Client Internet qua EC2; lưu log/ảnh/video kèm người test và ngày chạy.
- [ ] Kiểm tra lại nội dung `docs/evidence/TC02-two-client-gui.log` để cập nhật đúng trạng thái trong Bảng 5.4.
- [ ] Che toàn bộ email, token, OTP, IP cá nhân trong ảnh chụp và log đính kèm.
- [ ] Thay placeholder `[SƠ ĐỒ DRAW.IO]` trong báo cáo bằng sơ đồ xuất từ `docs/diagrams/`.
- [ ] Đánh số lại hình/bảng/mục lục tự động trước khi xuất PDF nộp.
