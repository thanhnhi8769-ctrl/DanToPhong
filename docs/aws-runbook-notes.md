# AWS Operations & Rollback Notes — DanToPhong

Ghi chú vận hành hạ tầng AWS của đồ án (tham chiếu Terraform `infra/terraform/` và slide mục 06).

## 1. Cấu trúc hạ tầng mặc định
- **VPC:** `10.0.0.0/16` có Internet Gateway.
- **Public Subnet:** `10.0.0.0/24` (AZ A) — EC2 Ubuntu 24.04 (`t3.micro`) + Elastic IP, chạy `DanToPhong.Server.dll` qua `systemd` (`RestartSec=5`).
- **DB Subnet Group:** Hai subnet riêng `10.0.10.0/24` (AZ A) và `10.0.11.0/24` (AZ B) — RDS SQL Server Express Single-AZ (`db.t3.micro`, 20 GB mã hóa).
- **Security Group:**
  - Game SG: mở `TCP 9000` và `UDP 9000` cho `allowed_game_cidrs`; không mở SSH cổng 22 chiều vào (quản trị qua AWS Systems Manager).
  - Database SG: chỉ nhận `TCP 1433` từ Game Security Group; Client không kết nối trực tiếp RDS.
- **Cấu hình bí mật:** EC2 dùng IAM Role đọc Secrets Manager và sinh biến môi trường qua `render-env.sh`.

## 2. CI/CD Pipelines (`.github/workflows/`)
- `ci.yml`: Chạy khi mở Pull Request hoặc push lên `main` — kiểm tra build `.NET 10`, Terraform và ShellCheck.
- `deploy.yml`: Tự động hoặc thủ công khi cập nhật Server, Protocol hoặc script AWS trên `main` — `dotnet publish`, nén ZIP theo mã commit, tải lên S3 bằng OIDC/IAM Role, gửi lệnh qua SSM Run Command để EC2 chạy `ec2-deploy.sh`.
- `lifecycle.yml`: Thủ công (`START` / `STOP`) — bật RDS trước EC2 khi khởi động; dừng EC2 trước RDS khi tắt.

## 3. Hành vi rollback ứng dụng
- Trước khi cài bản B, `ec2-deploy.sh` sao lưu bản A hiện có. Nếu kiểm tra dịch vụ sau khi cài bản B thất bại, script tự khôi phục bản A và thử khởi động lại.
- Lưu ý: Rollback chỉ áp dụng cho ứng dụng Server; dữ liệu đã ghi vào SQL Server vẫn giữ nguyên, còn các phòng đua đang chạy trong RAM sẽ mất khi tiến trình dừng.
