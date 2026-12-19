#!/usr/bin/env bash
# Chạy trên EC2 (qua SSM Run Command, quyền root) sau khi bản build đã được giải nén.
# Cách dùng: ec2-deploy.sh <release-dir> <certificate-host> <db-secret> <smtp-secret> <region>
# <release-dir> chứa: server/ (kết quả dotnet publish) và deploy/ (các script + dantophong.service)
set -Eeuo pipefail

(($# == 5)) || { echo "Usage: $0 <release-dir> <certificate-host> <db-secret> <smtp-secret> <region>" >&2; exit 2; }
RELEASE_DIR=$1
CERT_HOST=$2
DB_SECRET=$3
SMTP_SECRET=$4
REGION=$5

APP_DIR=/opt/dantophong
PREV_DIR=/opt/dantophong.prev

[[ "$(id -u)" -eq 0 ]] || { echo "Chạy bằng root." >&2; exit 1; }
[[ -f "$RELEASE_DIR/server/DanToPhong.Server.dll" ]] || { echo "Thiếu server/DanToPhong.Server.dll" >&2; exit 1; }
[[ -f "$RELEASE_DIR/deploy/setup-ec2.sh" ]] || { echo "Thiếu deploy/setup-ec2.sh" >&2; exit 1; }

echo "Chờ EC2 bootstrap xong (cài .NET, AWS CLI)..."
for _ in $(seq 1 60); do
    [[ -f /var/lib/dtp-bootstrap-done ]] && break
    sleep 10
done
[[ -f /var/lib/dtp-bootstrap-done ]] || { echo "Bootstrap chưa hoàn tất sau 10 phút." >&2; exit 1; }

restore_previous() {
    echo "Deploy lỗi, khôi phục bản trước (nếu có)." >&2
    if [[ -d "$PREV_DIR" ]]; then
        systemctl stop dantophong.service 2>/dev/null || true
        rm -rf "${APP_DIR:?}"/*
        cp -a "$PREV_DIR"/. "$APP_DIR"/
        systemctl restart dantophong.service || true
    fi
}
trap restore_previous ERR

mkdir -p "$APP_DIR"
if [[ -f "$APP_DIR/DanToPhong.Server.dll" ]]; then
    rm -rf "$PREV_DIR"
    cp -a "$APP_DIR" "$PREV_DIR"
fi

systemctl stop dantophong.service 2>/dev/null || true
rm -rf "${APP_DIR:?}"/*
cp -a "$RELEASE_DIR/server"/. "$APP_DIR"/
chown -R ubuntu:ubuntu "$APP_DIR"

bash "$RELEASE_DIR/deploy/render-env.sh" "$DB_SECRET" "$SMTP_SECRET" "$REGION"

# Script có sẵn của repo: tạo/kiểm tra chứng chỉ, bật systemd, kiểm tra TCP+UDP 9000.
bash "$RELEASE_DIR/deploy/setup-ec2.sh" --certificate-host "$CERT_HOST"

trap - ERR
echo "Deploy thành công."
