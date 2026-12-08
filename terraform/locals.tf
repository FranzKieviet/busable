locals {
  project = "busable"

  # Each region holds exactly one stack (us-west-2 = prod, us-east-1 = dev), so regional
  # resources need no suffix. S3 bucket and IAM names are global, so they carry the region.
  global_suffix = var.aws_region
}
