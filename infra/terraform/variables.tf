variable "region" {
  description = "AWS region (báo cáo của dự án đang dùng us-east-1)."
  type        = string
  default     = "us-east-1"
}

variable "name_prefix" {
  description = "Tiền tố đặt tên cho mọi tài nguyên."
  type        = string
  default     = "dantophong"
}

variable "vpc_cidr" {
  type    = string
  default = "10.0.0.0/16"
}

variable "allowed_game_cidrs" {
  description = <<-EOT
    Danh sách CIDR được phép vào TCP 9000 + UDP 9000, ví dụ ["203.0.113.10/32"].
    Repo yêu cầu chỉ mở cho IP tester dạng /32.
  EOT
  type        = list(string)

  validation {
    condition     = length(var.allowed_game_cidrs) > 0 && alltrue([for c in var.allowed_game_cidrs : can(cidrhost(c, 0))])
    error_message = "allowed_game_cidrs phải có ít nhất 1 CIDR IPv4 hợp lệ, ví dụ 203.0.113.10/32."
  }
}

variable "allow_public_game" {
  description = "Chỉ đặt true nếu CỐ Ý mở game cho toàn Internet (0.0.0.0/0)."
  type        = bool
  default     = false
}

variable "instance_type" {
  type    = string
  default = "t3.micro"
}

variable "db_instance_class" {
  type    = string
  default = "db.t3.micro"
}

variable "db_allocated_storage" {
  description = "GB. SQL Server Express yêu cầu tối thiểu 20."
  type        = number
  default     = 20
}

variable "db_engine_major_version" {
  description = "Phiên bản chính của SQL Server (15.00 = 2019, 16.00 = 2022)."
  type        = string
  default     = "16.00"
}

variable "db_engine_version" {
  description = "Đặt cụ thể (vd 16.00.4165.4.v1) nếu không muốn tự chọn bản mới nhất. Để trống = bản mới nhất."
  type        = string
  default     = ""
}

variable "db_username" {
  description = "Tên master user (SQL Server không cho dùng 'admin')."
  type        = string
  default     = "dtpadmin"
}

variable "certificate_host" {
  description = "DNS name cho chứng chỉ TLS của server. Để trống = dùng Elastic IP."
  type        = string
  default     = ""
}

variable "github_repo" {
  description = "owner/repo được phép deploy qua OIDC."
  type        = string
  default     = "thanhnhi8769-ctrl/DanToPhong"
}

variable "github_branch" {
  type    = string
  default = "main"
}

variable "create_github_oidc_provider" {
  description = "Đặt false nếu tài khoản AWS đã có OIDC provider của GitHub."
  type        = bool
  default     = true
}
