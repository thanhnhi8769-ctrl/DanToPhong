locals {
  certificate_host = var.certificate_host != "" ? var.certificate_host : aws_eip.game.public_ip
}

output "server_ip" {
  description = "Elastic IP của game server."
  value       = aws_eip.game.public_ip
}

output "certificate_host" {
  description = "Giá trị phải điền vào launcher.json -> host."
  value       = local.certificate_host
}

output "rds_endpoint" {
  value = aws_db_instance.main.address
}

output "smtp_secret_name" {
  value = aws_secretsmanager_secret.smtp.name
}

# Dán các giá trị này vào GitHub: Settings -> Secrets and variables -> Actions -> Variables
output "github_actions_variables" {
  value = {
    AWS_REGION       = var.region
    AWS_ROLE_ARN     = aws_iam_role.github_deploy.arn
    ARTIFACT_BUCKET  = aws_s3_bucket.artifacts.bucket
    INSTANCE_ID      = aws_instance.game.id
    DB_INSTANCE_ID   = aws_db_instance.main.identifier
    CERT_HOST        = local.certificate_host
    DB_SECRET_NAME   = aws_secretsmanager_secret.db.name
    SMTP_SECRET_NAME = aws_secretsmanager_secret.smtp.name
  }
}
