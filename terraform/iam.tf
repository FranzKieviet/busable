resource "aws_iam_role_policy" "ingestion_lambda_policy" {
  name = "AllowS3ImportsAndTriggers"
  role = aws_iam_role.lambda_role.name

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Effect = "Allow"
        Action = [
          "s3:GetObject",
          "s3:HeadObject",
          "s3:DeleteObject",
          "s3:DeleteObjectVersion"
        ]
        Resource = [
          "${aws_s3_bucket.ingestion_bucket.arn}/triggers/*"
        ]
      },
      {
        Effect   = "Allow"
        Action   = "s3:ListBucket"
        Resource = aws_s3_bucket.ingestion_bucket.arn
        Condition = {
          StringLike = {
            "s3:prefix" = [
              "triggers/*"
            ]
          }
        }
      }
    ]
  })
}

resource "aws_iam_role" "api_lambda_role" {
  name = "${local.project}-api-lambda-role-${local.global_suffix}"

  assume_role_policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Action = "sts:AssumeRole"
        Effect = "Allow"
        Principal = {
          Service = "lambda.amazonaws.com"
        }
      }
    ]
  })
}

resource "aws_iam_role_policy_attachment" "api_lambda_role_policy" {
  role       = aws_iam_role.api_lambda_role.name
  policy_arn = "arn:aws:iam::aws:policy/service-role/AWSLambdaBasicExecutionRole"
}

# POST /admin/loads starts a load by invoking the dataloader; the API may invoke that function and nothing else
resource "aws_iam_role_policy" "api_invoke_dataloader" {
  name = "AllowInvokeDataloader"
  role = aws_iam_role.api_lambda_role.name

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Effect   = "Allow"
        Action   = "lambda:InvokeFunction"
        Resource = aws_lambda_function.dataloader.arn
      }
    ]
  })
}

resource "aws_iam_role" "lambda_role" {
  name = "${local.project}-dataloader-lambda-role-${local.global_suffix}"

  assume_role_policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Action = "sts:AssumeRole"
        Effect = "Allow"
        Principal = {
          Service = "lambda.amazonaws.com"
        }
      }
    ]
  })
  managed_policy_arns = [
    "arn:aws:iam::aws:policy/service-role/AWSLambdaBasicExecutionRole",
  ]
}