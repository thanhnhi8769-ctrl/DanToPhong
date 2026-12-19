resource "random_password" "db" {
  length  = 32
  special = false # tránh ký tự ; = trong connection string
}

data "aws_rds_engine_version" "sqlserver" {
  engine  = "sqlserver-ex"
  version = var.db_engine_major_version
  latest  = true
}

resource "aws_db_subnet_group" "main" {
  name       = "${var.name_prefix}-db-subnets"
  subnet_ids = [aws_subnet.db_a.id, aws_subnet.db_b.id]

  tags = { Name = "${var.name_prefix}-db-subnets" }
}

resource "aws_db_instance" "main" {
  identifier = "${var.name_prefix}-sql"

  engine         = "sqlserver-ex"
  engine_version = var.db_engine_version != "" ? var.db_engine_version : data.aws_rds_engine_version.sqlserver.version
  license_model  = "license-included"
  instance_class = var.db_instance_class

  allocated_storage = var.db_allocated_storage
  storage_type      = "gp2"
  storage_encrypted = true

  username = var.db_username
  password = random_password.db.result

  db_subnet_group_name   = aws_db_subnet_group.main.name
  vpc_security_group_ids = [aws_security_group.db.id]
  publicly_accessible    = false
  multi_az               = false

  backup_retention_period    = 1
  auto_minor_version_upgrade = true
  apply_immediately          = true

  # Môi trường học tập/demo: cho phép `terraform destroy` gọn. Đổi lại khi chạy thật.
  skip_final_snapshot = true
  deletion_protection = false

  tags = { Name = "${var.name_prefix}-sql" }
}

# --- Secrets Manager -------------------------------------------------------
resource "aws_secretsmanager_secret" "db" {
  name                    = "${var.name_prefix}/db"
  description             = "Thong tin ket noi RDS SQL Server cua DanToPhong"
  recovery_window_in_days = 0
}

resource "aws_secretsmanager_secret_version" "db" {
  secret_id = aws_secretsmanager_secret.db.id
  secret_string = jsonencode({
    host     = aws_db_instance.main.address
    port     = aws_db_instance.main.port
    username = var.db_username
    password = random_password.db.result
    dbname   = "DanToPhongDB"
  })
}

resource "aws_secretsmanager_secret" "smtp" {
  name                    = "${var.name_prefix}/smtp"
  description             = "SMTP gui OTP. Dien gia tri that sau khi apply."
  recovery_window_in_days = 0
}

resource "aws_secretsmanager_secret_version" "smtp" {
  secret_id = aws_secretsmanager_secret.smtp.id
  secret_string = jsonencode({
    host     = "smtp.gmail.com"
    port     = "465"
    mode     = ""
    user     = ""
    password = ""
  })

  # Bạn sẽ sửa giá trị này bằng tay (CLI/Console); Terraform không ghi đè lại.
  lifecycle {
    ignore_changes = [secret_string]
  }
}
