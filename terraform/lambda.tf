# Lambda function using Docker image from ECR
# This avoids the 50 MB zip size limit - Docker images can be up to 10 GB
resource "aws_lambda_function" "dataloader" {
  function_name = "${local.project}-dataloader"
  role          = aws_iam_role.lambda_role.arn

  # Use Docker image instead of zip file
  package_type = "Image"
  image_uri    = "${aws_ecr_repository.dataloader.repository_url}:${var.image_tag}"

  # Sized for the Bay Area places load (DuckDB scan of Overture over S3)
  timeout     = 900
  memory_size = 2048

  # GTFS loads stream the agency's feed zip into /tmp (512 MB by default); large feeds such as LA Metro need more
  ephemeral_storage {
    size = 2048
  }

  environment {
    variables = {
      MONGO_URI = var.mongodb_uri
      # The dataloader reads MONGO_DATABASE_NAME (dataloaders/lib/mongodb.py)
      MONGO_DATABASE_NAME = local.database_name
      GTFS_511_API_KEY    = var.gtfs_511_api_key
    }
  }
}

# Asynchronous invocations (agency loads from the API, and the places trigger through EventBridge) run once:
# a failed load is recorded as failed in load_runs and is started again by hand, never retried automatically.
# An event Lambda has not started within 10 minutes is dropped; the API gives up on a load still queued after 15.
resource "aws_lambda_function_event_invoke_config" "dataloader" {
  function_name                = aws_lambda_function.dataloader.function_name
  maximum_retry_attempts       = 0
  maximum_event_age_in_seconds = 600
}

# ECR repository for dataloader
resource "aws_ecr_repository" "dataloader" {
  name = "${local.project}-dataloader"

  image_tag_mutability = "MUTABLE"

  image_scanning_configuration {
    scan_on_push = false
  }

  tags = {
    Name = "${local.project}-dataloader"
  }
}