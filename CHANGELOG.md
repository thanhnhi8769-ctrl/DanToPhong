# Changelog — DanToPhong

Tài liệu ghi nhận các mốc phát triển, kiểm thử và hoàn thiện cấu hình của đồ án **DanToPhong** (NT106.R14 — Nhóm 04).

## [Unreleased]
### Added
- Hoàn tất 4 sơ đồ `.drawio` **Cần có** còn lại của Phụ lục A tại `docs/diagrams/`: `fig-2-4-sequence-client-server.drawio`, `fig-3-4-sequence-auth-otp-token.drawio`, `fig-4-1-udp-sync-flow.drawio`, `fig-6-4-multiplayer-messages.drawio`.
- `.editorconfig` chuẩn hóa encoding UTF-8, indentation và line endings cho C#, JSON/YAML, script và Markdown.
- `.github/PULL_REQUEST_TEMPLATE.md` và `.github/ISSUE_TEMPLATE/` (`bug_report.md`, `feature_request.md`).
- Bộ tài liệu rà soát & vấn đáp trong `docs/`: `report-sync-audit.md`, `protocol-quickref.md`, `security-quickref.md`, `qa-checklist.md`, `defense-faq.md`, `aws-runbook-notes.md`.
- Bộ 3 sơ đồ draw.io đầu tiên (`fig-2-2`, `fig-2-3`, `fig-4-3`) cùng mục lục `docs/diagrams/README.md` (liệt kê cả 4 sơ đồ đã có sẵn: `application-flow`, `architecture`, `gui-wireframe`, `user-stories`).

## [2026-12-23] — Repo Hygiene & Báo cáo
### Changed
- Mở rộng `.gitignore` theo 7 nhóm (Windows/macOS/editor temp, IDE cá nhân, Unity 6 bổ sung, .NET test/package artifacts, Python cache/log kèm `!docs/**/*.log`, Terraform local state/tfvars, local secret configs) qua PR nhánh `chore/update-gitignore`.
- Cập nhật tài liệu báo cáo đồ án, `README.md` và `docs/security-notes.md`.

## [2026-12-13] — Bản thảo Báo cáo Cuối kì I
### Added
- Tổng hợp báo cáo 7 chương và phụ lục (kiến trúc TCP/TLS + UDP hybrid, bảo mật PBKDF2/OTP/pinning, đồng bộ thời gian thực, quy trình kiểm thử 4 mức và AWS EC2/RDS).

## [2026-11-27 ~ 2026-11-28] — Kiểm thử & Đóng gói cục bộ
### Recorded (trong `docs/evidence/`)
- Lưu log kiểm thử giao thức & framing (`TC09-framing-smoke`, `TC10-loopback-framing-test`, `T2-T8-protocol-console`).
- Lưu log TLS certificate pinning loopback (`TC05-pinned-local`, `TC05-local-tls-fail-closed`), `TC01-tcp-reachability`, `TC02-two-client-gui`, `TC04-prior-otp-delivery`, `TC08-unity-build`, `TC08-clean-clone-build`.
- Lưu log kiểm tra kết nối mail và trạng thái AWS (`aws-mail-connectivity-diagnosis`, `aws-status-readonly`).
