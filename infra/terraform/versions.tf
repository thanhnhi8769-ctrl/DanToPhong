terraform {
  required_version = ">= 1.6"

  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "~> 6.0"
    }
    random = {
      source  = "hashicorp/random"
      version = "~> 3.6"
    }
  }

  # Mặc định dùng state local (file terraform.tfstate, đã nằm trong .gitignore).
  # Khi muốn dùng chung nhiều máy/CI, tạo S3 bucket rồi bật backend dưới đây:
  # backend "s3" {
  #   bucket       = "ten-bucket-state-cua-ban"
  #   key          = "dantophong/terraform.tfstate"
  #   region       = "us-east-1"
  #   use_lockfile = true
  # }
}

provider "aws" {
  region = var.region

  default_tags {
    tags = {
      Project   = "DanToPhong"
      ManagedBy = "terraform"
    }
  }
}
