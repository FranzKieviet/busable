# Published by franzkieviet-infra in the same region as this stack (us-west-2 = prod, us-east-1 = dev).
# The auth stack must be deployed in a region before this one can deploy there.
data "aws_ssm_parameter" "auth_issuer" {
  name = "/auth/issuer"
}

data "aws_ssm_parameter" "auth_client_id" {
  name = "/auth/client-id"
}
