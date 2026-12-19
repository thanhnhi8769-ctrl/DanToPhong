#!/usr/bin/env bash
# Chạy 1 lần khi EC2 khởi tạo: cài runtime, tin cậy CA của RDS, tạo thư mục.
set -Eeuxo pipefail
export DEBIAN_FRONTEND=noninteractive

until curl -fsS -o /dev/null https://dot.net; do sleep 5; done

apt-get update -y
apt-get install -y unzip jq curl openssl ca-certificates iproute2

snap install aws-cli --classic
ln -sf /snap/bin/aws /usr/local/bin/aws

# .NET 10 runtime (framework-dependent) tại /usr/bin/dotnet — đúng điều setup-ec2.sh yêu cầu.
curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
bash /tmp/dotnet-install.sh --runtime dotnet --channel 10.0 --install-dir /usr/share/dotnet
ln -sf /usr/share/dotnet/dotnet /usr/bin/dotnet

# Để TrustServerCertificate=False hoạt động với RDS, cần CA bundle của RDS.
curl -fsSL https://truststore.pki.rds.amazonaws.com/global/global-bundle.pem -o /tmp/rds-bundle.pem
awk 'BEGIN{n=0} /BEGIN CERTIFICATE/{n++} {print > "/usr/local/share/ca-certificates/rds-ca-" n ".crt"}' /tmp/rds-bundle.pem
update-ca-certificates

mkdir -p /opt/dantophong /etc/dantophong
chown ubuntu:ubuntu /opt/dantophong

touch /var/lib/dtp-bootstrap-done
