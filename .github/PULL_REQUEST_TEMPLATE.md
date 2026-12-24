## Mô tả thay đổi
- Tóm tắt ngắn gọn thay đổi thuộc phần nào (WinForms Launcher / Unity 6 Client / .NET 10 Server / Docs / Infra).

## Loại thay đổi
- [ ] `feat`: Tính năng mới
- [ ] `fix`: Sửa lỗi
- [ ] `docs`: Báo cáo, tài liệu, sơ đồ draw.io, QA
- [ ] `chore`: Cấu hình Git, CI, `.gitignore`, template

## Phạm vi kiểm tra
- [ ] Không commit thông tin bí mật (`.env`, `server.json`, `launcher.json`, chuỗi kết nối RDS, mật khẩu PFX/SMTP, token, OTP)
- [ ] Không làm hỏng framing TCP/TLS (port 9000) hoặc gói nhị phân UDP `STATE` 28B / `PEER_STATE` 33B
- [ ] Đã kiểm tra `git status` và `git diff` trước khi push
- [ ] Đã ghi rõ bằng chứng test (Harness / Loopback / LAN / Internet) nếu chạm vào mạng hoặc gameplay

## Lưu ý merge
- Nếu muốn giữ toàn bộ lịch sử commit con trên `main`, chọn **Create a merge commit**.
