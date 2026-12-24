# Security Quick Reference — DanToPhong

Bản tra cứu nhanh để ôn tập vấn đáp (chi tiết kết quả rà soát code đầy đủ nằm tại `docs/security-notes.md`).

| Hạng mục | Cơ chế / Thông số chính |
| :--- | :--- |
| Framing TCP | JSON UTF-8, length-prefix 4 byte Big-endian, tối đa `64 KiB` (đồng bộ cả Server & Unity) |
| Giới hạn kết nối | Tối đa `128` session toàn Server, `16` session/IP (chuẩn hóa IPv4-mapped IPv6), xử lý bất đồng bộ |
| Timeout & Keep-alive | Request-read `10 s`, TLS handshake `10 s`, Launcher command deadline `10 s`, Unity timeout `8 s`; Launcher `PING` mỗi `2 s`, chỉ trả `PONG` cho session đã xác thực |
| Mật khẩu | `PBKDF2-HMAC-SHA256`, salt ngẫu nhiên `16 byte`, `600.000` vòng, so sánh constant-time |
| Token phiên | Ngẫu nhiên `24 byte`, DB lưu `SHA-256` hash, hạn `6 giờ`; Launcher truyền qua env riêng tiến trình con (không dùng command line), Unity xóa biến sau khi đọc |
| OTP email | `6` chữ số, `PBKDF2-HMAC-SHA256` `120.000` vòng, hạn `60 s`, tối đa `5` lần thử, single-use, cooldown `60 s`; bỏ qua email job nếu đã hết hạn |
| Kênh UDP (giới hạn) | Chưa mã hóa/chưa có HMAC; chỉ kiểm tra `Session ID`, IP, sequence và rate limit |
| Giới hạn local admin | Token trong biến môi trường tiến trình con vẫn có thể bị tiến trình cùng user/debugger/quản trị đọc — không phải ranh giới chống local administrator |
| Quy tắc repo | Không commit `.env`, `server.json`, `launcher.json`, `*.pfx`, `*.pem`, `*.key`, `*.tfvars`, `*.tfstate`; che email/token/OTP/IP cá nhân khi chụp log |
