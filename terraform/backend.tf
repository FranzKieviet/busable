terraform {
  # State bucket lives in us-west-2 for both stacks. The key is supplied at init:
  #   terraform init -backend-config="key=busable/<aws_region>/terraform.tfstate"
  backend "s3" {
    bucket         = "franzkieviet-infra-terraform"
    region         = "us-west-2"
    dynamodb_table = "franzkieviet-infra-terraform"
    encrypt        = true
  }
}
