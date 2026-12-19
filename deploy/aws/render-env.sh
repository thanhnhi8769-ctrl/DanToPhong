#!/usr/bin/env bash
# Dựng /etc/dantophong/server.env từ AWS Secrets Manager (chạy trên EC2, quyền root).
# Cách dùng: render-env.sh <db-secret> <smtp-secret> <region>
set -Eeuo pipefail
umask 077

(($# == 3)) || { echo "Usage: $0 <db-secret> <smtp-secret> <region>" >&2; exit 2; }
DB_SECRET=$1
SMTP_SECRET=$2
REGION=$3
ENV_FILE=/etc/dantophong/server.env

get_secret() {
    aws secretsmanager get-secret-value --region "$REGION" --secret-id "$1" \
        --query SecretString --output text
}

DB_JSON=$(get_secret "$DB_SECRET")
SMTP_JSON=$(get_secret "$SMTP_SECRET")

DB_HOST=$(jq -er '.host' <<<"$DB_JSON")
DB_PORT=$(jq -er '.port' <<<"$DB_JSON")
DB_USER=$(jq -er '.username' <<<"$DB_JSON")
DB_PASS=$(jq -er '.password' <<<"$DB_JSON")
DB_NAME=$(jq -er '.dbname' <<<"$DB_JSON")

SMTP_HOST=$(jq -r '.host // ""' <<<"$SMTP_JSON")
SMTP_PORT=$(jq -r '.port // ""' <<<"$SMTP_JSON")
SMTP_MODE=$(jq -r '.mode // ""' <<<"$SMTP_JSON")
SMTP_USER=$(jq -r '.user // ""' <<<"$SMTP_JSON")
SMTP_PASS=$(jq -r '.password // ""' <<<"$SMTP_JSON")

if [[ -z "$SMTP_USER" || -z "$SMTP_PASS" ]]; then
    echo "CẢNH BÁO: secret SMTP chưa có user/password; email OTP sẽ không gửi được." >&2
fi

# setup-ec2.sh tự tạo CERT_PATH/CERT_PASSWORD; giữ lại để không làm mất chứng chỉ.
KEEP=
if [[ -f "$ENV_FILE" ]]; then
    KEEP=$(grep -E '^DANTOPHONG_CERT_(PATH|PASSWORD)=' "$ENV_FILE" || true)
fi

mkdir -p /etc/dantophong
TMP=$(mktemp /etc/dantophong/server.env.XXXXXX)
{
    echo "DANTOPHONG_PORT=9000"
    echo "DANTOPHONG_UDP_PORT=9000"
    echo "DANTOPHONG_LISTEN_ADDRESS=0.0.0.0"
    echo "DANTOPHONG_USE_TLS=true"
    echo "DANTOPHONG_DB_CONNECTION=Server=$DB_HOST,$DB_PORT;Database=$DB_NAME;User Id=$DB_USER;Password=$DB_PASS;Encrypt=True;TrustServerCertificate=False;"
    echo "DANTOPHONG_SMTP_HOST=$SMTP_HOST"
    echo "DANTOPHONG_SMTP_PORT=$SMTP_PORT"
    echo "DANTOPHONG_SMTP_MODE=$SMTP_MODE"
    echo "DANTOPHONG_SMTP_USER=$SMTP_USER"
    echo "DANTOPHONG_SMTP_PASSWORD=$SMTP_PASS"
    if [[ -n "$KEEP" ]]; then
        printf '%s\n' "$KEEP"
    fi
} >"$TMP"
chown root:root "$TMP"
chmod 0600 "$TMP"
mv -f -- "$TMP" "$ENV_FILE"
echo "Đã dựng $ENV_FILE từ Secrets Manager (không in giá trị bí mật)."
