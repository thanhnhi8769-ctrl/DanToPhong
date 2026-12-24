# Câu hỏi & Trả lời ôn tập vấn đáp NT106 — DanToPhong

Tổng hợp các câu hỏi kỹ thuật thường gặp khi bảo vệ đề tài game đua xe Multiplayer TCP/TLS + UDP.

### 1. Vì sao phải tự viết Length-Prefix Framing 4 byte trên TCP?
TCP chỉ cung cấp luồng byte liên tục (byte stream), không giữ ranh giới thông điệp. Hai gói JSON gửi sát nhau có thể bị dính (sticky packet) hoặc một gói bị tách làm nhiều lần đọc (partial read). Đọc đủ 4 byte Header Big-endian để biết chính xác độ dài `N` (`1..65,536`) rồi gọi đọc đủ `N` byte giúp tái tạo đúng một JSON frame hoàn chỉnh.

### 2. Vì sao không gửi tất cả qua TCP hoặc tất cả qua UDP?
- **TCP/TLS** đảm bảo tin cậy, đúng thứ tự và mã hóa — phù hợp đăng nhập, token, tạo/vào phòng, mua xe, chat, sự kiện và kết quả.
- **UDP** không bắt tay lại và không retransmit gói cũ — phù hợp dữ liệu pose (`STATE` 28B, `15–20 Hz`) vì dữ liệu mới luôn quan trọng hơn gói cũ bị mất.

### 3. Khi mạng người chơi chặn UDP thì game xử lý ra sao?
Sau khi vào phòng, Client gửi `HELLO` (7B) lặp lại mỗi `200 ms` tối đa `3 s`. Nếu không nhận `HELLO_ACK`, Client tự chuyển sang **TCP Fallback** và gửi vị trí bằng lệnh `GAME_STATE` qua kết nối TCP/TLS sẵn có. Đánh đổi là độ trễ có thể tăng nhẹ nhưng vẫn duy trì được ván đua.

### 4. Vì sao `Sequence` 16-bit cần so sánh theo modulo?
`uint16` chạy từ `0` đến `65535` rồi quay vòng về `0`. So sánh số học thông thường sẽ hiểu nhầm gói `0` là cũ hơn `65535`. Server tính hiệu modulo `65536`: chỉ chấp nhận là gói mới khi hiệu nằm trong khoảng `1..32767`, giúp loại gói cũ đến muộn (tránh xe giật lùi) ngay cả khi quay vòng.

### 5. Hai người chơi cùng bấm `ROOM_JOIN` vào slot cuối (3/4) có bị vượt quá 4 người không?
Không. `TcpGameRoomRegistry` dùng chung khóa (`lock`) bảo vệ cả bước kiểm tra số người lẫn bước thêm thành viên. Người vào sau phải chờ khóa, kiểm tra lại thấy `4/4` nên bị từ chối.

### 6. Mua xe hoặc nhận thưởng 50 xu bị gửi lặp (retry) thì sao?
Hệ thống lưu dấu vân tay yêu cầu trong bảng `RequestIdempotency` (khóa `UserId, Command, RequestId`) và kiểm soát thưởng theo `GameMatchRewards` (`MatchId, UserId`). Trừ xu và thêm xe nằm trong cùng một SQL transaction nên gửi lại yêu cầu cũ chỉ trả kết quả đã lưu.

### 7. Vì sao nói Server hiện tại chưa authoritative hoàn toàn và UDP chưa an toàn tuyệt đối?
- TCP có TLS 1.2/1.3 + SHA-256 pinning, nhưng UDP hiện chỉ kiểm tra Session ID, IP, sequence và rate limit (`30 pkt/s`) — chưa có DTLS hay HMAC nên chưa chống giả mạo mật mã.
- Unity vẫn tự tính pose rồi gửi lên; Server kiểm tra giới hạn biên, checkpoint và Finish Protection (`1,5 s`), nhưng chưa mô phỏng lại toàn bộ vật lý từ input.

### 8. Khởi động fail-closed nghĩa là gì?
Server đọc biến môi trường, kiểm tra kết nối DB/schema và nạp chứng chỉ PFX (khóa + hạn dùng) xong thì mới mở TCP/UDP listener. Nếu thiếu phụ thuộc quan trọng, Server dừng sớm thay vì mở cổng trong trạng thái thiếu an toàn.

### 9. Phiên TCP và `UdpSessionId` có giống nhau không?
Không. Phiên TCP gắn với kết nối `SslStream` của Launcher hoặc Unity sau khi xác thực tài khoản/token. `UdpSessionId` 32-bit được cấp riêng để gắn các datagram UDP không trạng thái với đúng phiên người chơi trong phòng.

### 10. Server bị restart giữa chừng thì mất gì và giữ được gì?
Dữ liệu tài khoản, vật phẩm, xu, token hash, OTP, idempotency và thưởng trận nằm trên RDS SQL Server nên được bảo toàn. Phòng đua, thành viên đang online, checkpoint tạm và endpoint UDP nằm trong RAM (`TcpGameRoomRegistry`) nên sẽ mất khi tiến trình dừng.
