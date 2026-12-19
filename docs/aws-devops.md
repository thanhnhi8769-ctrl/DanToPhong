# Triển khai DanToPhong lên AWS theo hướng DevOps

Kiến trúc (khớp với thiết kế sẵn có của repo: 1 server + RDS SQL Server):

```
GitHub Actions ──OIDC──> S3 (bản build) ──SSM──> EC2 (public subnet, Elastic IP)
                                                  │  TCP/TLS 9000 + UDP 9000  <── Launcher/Unity
                                                  │  1433 (chỉ từ SG của EC2)
                                                  ▼
                                         RDS SQL Server Express (DB subnet, không public)
Secrets Manager: dantophong/db, dantophong/smtp  ──> EC2 đọc khi deploy
```

Vì sao không dùng EKS/ALB như sơ đồ: server giữ trạng thái phòng trong RAM
(chỉ chạy được 1 instance) và dùng UDP 9000 mà ALB không hỗ trợ.

## 0. Chuẩn bị

- Tài khoản AWS và AWS CLI đã `aws configure` (quyền đủ để tạo VPC/EC2/RDS/IAM).
- Terraform >= 1.6, `gh` (GitHub CLI) đã đăng nhập, `jq`.
- IP công khai của bạn/tester: `curl https://checkip.amazonaws.com`

## 1. Tạo hạ tầng (làm 1 lần, chạy trên máy bạn)

```bash
cd infra/terraform
cp terraform.tfvars.example terraform.tfvars   # sửa allowed_game_cidrs
terraform init
terraform plan
terraform apply
```

Nếu tài khoản đã có OIDC provider của GitHub và apply báo trùng, đặt
`create_github_oidc_provider = false` trong `terraform.tfvars`.

Việc này mất khoảng 10–15 phút (RDS tạo lâu nhất). File `terraform.tfstate`
chứa mật khẩu DB: không commit, không gửi cho ai.

## 2. Điền SMTP cho email OTP

```bash
aws secretsmanager put-secret-value --secret-id dantophong/smtp --secret-string \
  '{"host":"smtp.gmail.com","port":"465","mode":"","user":"EMAIL","password":"APP_PASSWORD"}'
```

## 3. Đưa giá trị vào GitHub Actions

```bash
cd infra/terraform
terraform output -json github_actions_variables \
 | jq -r 'to_entries[] | "\(.key)=\(.value)"' \
 | while IFS='=' read -r k v; do gh variable set "$k" --body "$v"; done
```

## 4. Deploy lần đầu

Đẩy code lên `main` (hoặc vào tab Actions → "Deploy server to AWS" → Run workflow).
Cuối job, phần Summary hiện **SHA-256 certificate thumbprint**.

## 5. Cấu hình Launcher

Từ `deploy/client/launcher.json.example`, điền:

- `host`: giá trị output `certificate_host`
- `port`: 9000, `udpPort`: 9000, `useTls`: true
- `certificateThumbprintSha256`: thumbprint ở bước 4

Sau đó kiểm thử theo `docs/demo-runbook.md` và lưu log vào `docs/evidence/`.

## 6. Hằng ngày

| Việc | Cách |
|---|---|
| Deploy bản mới | push lên `main` (chỉ chạy khi đổi Server/Protocol/deploy) |
| Tắt để đỡ tốn tiền | Actions → "Start or stop AWS environment" → `stop` |
| Bật lại | cùng workflow → `start` |
| Xem log server | `aws ssm start-session --target <INSTANCE_ID>` rồi `journalctl -u dantophong -f` |
| Xóa sạch | `terraform destroy` |

## Lưu ý chi phí và bảo mật

- EC2 đang tắt vẫn tính tiền Elastic IP/IPv4 công khai và ổ đĩa; RDS tắt vẫn tính tiền lưu trữ. AWS tự bật lại RDS sau 7 ngày. Hết demo thì `terraform destroy`.
- Secrets Manager tính phí theo secret mỗi tháng (2 secret).
- Không có SSH: vào máy bằng SSM Session Manager.
- `allowed_game_cidrs` mặc định bắt buộc là IP cụ thể; mở `0.0.0.0/0` cần `allow_public_game = true`.
- Chứng chỉ TLS self-signed hết hạn sau 365 ngày: dùng `deploy/aws/rotate-tls-certificate.sh` rồi cập nhật thumbprint trong `launcher.json`.
- Terraform state đang để local. Muốn làm việc nhóm thì bật backend S3 trong `versions.tf`.
