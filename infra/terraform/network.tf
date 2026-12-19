data "aws_availability_zones" "available" {
  state = "available"
}

locals {
  az_a = data.aws_availability_zones.available.names[0]
  az_b = data.aws_availability_zones.available.names[1]
}

resource "aws_vpc" "main" {
  cidr_block           = var.vpc_cidr
  enable_dns_support   = true
  enable_dns_hostnames = true

  tags = { Name = "${var.name_prefix}-vpc" }
}

resource "aws_internet_gateway" "main" {
  vpc_id = aws_vpc.main.id
  tags   = { Name = "${var.name_prefix}-igw" }
}

# --- Public subnet: chỉ chứa EC2 chạy game server -------------------------
resource "aws_subnet" "public_a" {
  vpc_id            = aws_vpc.main.id
  cidr_block        = cidrsubnet(var.vpc_cidr, 8, 0)
  availability_zone = local.az_a

  tags = { Name = "${var.name_prefix}-public-1a" }
}

resource "aws_route_table" "public" {
  vpc_id = aws_vpc.main.id

  route {
    cidr_block = "0.0.0.0/0"
    gateway_id = aws_internet_gateway.main.id
  }

  tags = { Name = "${var.name_prefix}-public-rt" }
}

resource "aws_route_table_association" "public_a" {
  subnet_id      = aws_subnet.public_a.id
  route_table_id = aws_route_table.public.id
}

# --- DB subnets: 2 AZ (RDS bắt buộc), KHÔNG có đường ra Internet ----------
resource "aws_subnet" "db_a" {
  vpc_id            = aws_vpc.main.id
  cidr_block        = cidrsubnet(var.vpc_cidr, 8, 10)
  availability_zone = local.az_a

  tags = { Name = "${var.name_prefix}-db-1a" }
}

resource "aws_subnet" "db_b" {
  vpc_id            = aws_vpc.main.id
  cidr_block        = cidrsubnet(var.vpc_cidr, 8, 11)
  availability_zone = local.az_b

  tags = { Name = "${var.name_prefix}-db-1b" }
}

resource "aws_route_table" "db" {
  vpc_id = aws_vpc.main.id
  tags   = { Name = "${var.name_prefix}-db-rt" }
}

resource "aws_route_table_association" "db_a" {
  subnet_id      = aws_subnet.db_a.id
  route_table_id = aws_route_table.db.id
}

resource "aws_route_table_association" "db_b" {
  subnet_id      = aws_subnet.db_b.id
  route_table_id = aws_route_table.db.id
}

# --- Security groups -------------------------------------------------------
resource "aws_security_group" "game" {
  name        = "${var.name_prefix}-game-sg"
  description = "DanToPhong game server (TCP/TLS 9000 + UDP 9000)"
  vpc_id      = aws_vpc.main.id

  lifecycle {
    precondition {
      condition     = var.allow_public_game || !contains(var.allowed_game_cidrs, "0.0.0.0/0")
      error_message = "0.0.0.0/0 bị chặn. Nếu thật sự muốn mở cho cả Internet, đặt allow_public_game = true."
    }
  }

  tags = { Name = "${var.name_prefix}-game-sg" }
}

resource "aws_vpc_security_group_ingress_rule" "game_tcp" {
  for_each = toset(var.allowed_game_cidrs)

  security_group_id = aws_security_group.game.id
  description       = "Game TCP/TLS 9000"
  ip_protocol       = "tcp"
  from_port         = 9000
  to_port           = 9000
  cidr_ipv4         = each.value
}

resource "aws_vpc_security_group_ingress_rule" "game_udp" {
  for_each = toset(var.allowed_game_cidrs)

  security_group_id = aws_security_group.game.id
  description       = "Game UDP 9000 (movement)"
  ip_protocol       = "udp"
  from_port         = 9000
  to_port           = 9000
  cidr_ipv4         = each.value
}

# Không mở SSH: quản trị qua AWS Systems Manager (SSM).
resource "aws_vpc_security_group_egress_rule" "game_all" {
  security_group_id = aws_security_group.game.id
  description       = "Outbound (SSM, S3, Secrets Manager, SMTP, RDS)"
  ip_protocol       = "-1"
  cidr_ipv4         = "0.0.0.0/0"
}

resource "aws_security_group" "db" {
  name        = "${var.name_prefix}-db-sg"
  description = "SQL Server chi cho game server"
  vpc_id      = aws_vpc.main.id

  tags = { Name = "${var.name_prefix}-db-sg" }
}

resource "aws_vpc_security_group_ingress_rule" "db_from_game" {
  security_group_id            = aws_security_group.db.id
  description                  = "SQL Server 1433 tu game server"
  ip_protocol                  = "tcp"
  from_port                    = 1433
  to_port                      = 1433
  referenced_security_group_id = aws_security_group.game.id
}
