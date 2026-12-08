resource "aws_s3_bucket" "ingestion_bucket" {
  bucket = "${local.project}-ingestion-${local.global_suffix}"
}

resource "aws_s3_bucket_notification" "gtfs_ingestion" {
  bucket = aws_s3_bucket.ingestion_bucket.id

  eventbridge = true
}
