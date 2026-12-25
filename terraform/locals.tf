locals {
  project = "busable"

  # Each region holds exactly one stack (us-west-2 = prod, us-east-1 = dev), so regional
  # resources need no suffix. S3 bucket and IAM names are global, so they carry the region.
  global_suffix = var.aws_region

  # Search counter collection: separate counts for prod (us-west-2) and dev (us-east-1)
  search_stats_collection = var.aws_region == "us-west-2" ? "search_stats" : "search_stats_dev"

  # Dev gets its own database, so dev loads can never touch prod data. Used by both the API and the dataloader.
  database_name = var.aws_region == "us-west-2" ? "busable" : "busable_dev"
}
