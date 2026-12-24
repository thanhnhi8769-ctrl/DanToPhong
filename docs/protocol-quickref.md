# Protocol Quick Reference — DanToPhong

Bản tóm tắt nhanh giao thức mạng tự xây dựng cho **DanToPhong** (tham khảo `BÁO CÁO ĐỒ ÁN` Chương 2 & slide mục 04).

## 1. Tổng quan kênh truyền

| Kênh | Cổng | Định dạng | Bảo vệ | Mục đích |
| :--- | :--- | :--- | :--- | :--- |
| TCP / TLS | `9000` | Length-prefix 4B + UTF-8 JSON | TLS 1.2/1.3 (`SslStream`) + SHA-256 cert pinning | Auth, phòng, chat, snapshot, sự kiện, kết quả, TCP fallback |
| UDP | `9000` | Nhị phân Little-endian cố định | Session ID, IP match, uint16 sequence, rate limit (30 pkt/s) | Gửi pose xe (`STATE`) & relay (`PEER_STATE`) |
| TDS (SQL) | `1433` | `Microsoft.Data.SqlClient` | Security Group riêng (EC2 -> RDS) | Lưu trữ 8 bảng SQL Server trên Amazon RDS |
| SMTP | `465` / `587` | MailKit | TLS / STARTTLS | Gửi email OTP đăng ký & đặt lại mật khẩu |

## 2. TCP Framing (Length-Prefix)

- **Header:** 4 byte, số nguyên có dấu 32-bit (`Int32`), **Big-endian** — biểu diễn độ dài `N` của phần Body JSON.
- **Body:** `N` byte UTF-8 JSON (`1 <= N <= 65,536`).
- **Tổng kích thước frame:** `4 + N` byte.
- **Ví dụ:** `{"command":"PING"}` dài 18 byte -> Header hex `00 00 00 12`, tổng 22 byte trước khi bọc TLS.

## 3. Các gói nhị phân UDP (Little-endian)

Header chung **7 byte**: `Type` (offset 0, 1B), `Session ID` (offset 1, 4B), `Sequence` (offset 5, 2B `uint16`).

| Loại gói | Kích thước | Layout chi tiết |
| :--- | :--- | :--- |
| `HELLO` | 7 B | Header chung (đăng ký endpoint UDP với phiên đã xác thực) |
| `HELLO_ACK` | 7 B | Header chung (Server xác nhận liên kết endpoint) |
| `STATE` | 28 B | `[0..6]` Header · `[7..10]` PosX `float32` · `[11..14]` PosY · `[15..18]` PosZ · `[19..22]` RotY/Yaw · `[23..26]` Speed · `[27]` IsEliminated `1B` |
| `PEER_STATE` | 33 B | `[0..6]` Header · `[7]` SenderSlot `1B` · `[8..11]` PosX · `[12..15]` PosY · `[16..19]` PosZ · `[20..23]` RotY · `[24..27]` Speed · `[28]` IsEliminated `1B` · `[29..32]` ServerTimestamp `4B` |

- **Handshake & fallback:** Client gửi `HELLO` thử lại mỗi `200 ms` trong tối đa `3 s`; nếu không nhận `HELLO_ACK` sẽ chuyển sang gửi pose qua TCP `GAME_STATE`.
- **Sequence wrap-around (`uint16`):** Gói `seq_new` được coi là mới hơn `seq_old` khi hiệu modulo 65536 nằm trong `[1, 32767]` (ví dụ `0` mới hơn `65535`).
- **Băng thông lý thuyết (chỉ payload ứng dụng):** `28 B * 20 Hz = 560 B/s` mỗi tay đua (chưa tính UDP/IP header).

## 4. Nhóm lệnh TCP chính

- **Tài khoản:** `YEUCAUMADANGKY`, `DANGKY`, `DANGNHAP`, `XACTHUCTOKEN`, `DANGXUAT`, `LAYTHONGTIN`, `YEUCAUMADATLAI`, `DOIMATKHAU`.
- **Phòng & bắt đầu:** `ROOM_CREATE`, `ROOM_JOIN`, `ROOM_LEAVE`, `ROOM_STATE`, `ROOM_START_GAME` *(cần xác nhận lại trong `Commands.cs`)*, `LOAD_SCENE`, `READY`, `START_RACE`.
- **Gameplay & chat:** `GAME_INPUT`, `GAME_STATE`, `GAME_STREAM`, `GAME_SNAPSHOT`, `GAME_EVENT`, `GAME_RESULT`, `CHAT_SEND`, `CHAT_POLL`.
