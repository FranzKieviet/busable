variable "aws_region" {
  description = "AWS region to deploy into: us-west-2 (prod) or us-east-1 (dev)"
  type        = string

  validation {
    condition     = contains(["us-west-2", "us-east-1"], var.aws_region)
    error_message = "aws_region must be us-west-2 (prod) or us-east-1 (dev)."
  }
}

variable "mongodb_uri" {
  type        = string
  description = "MongoDB Connection String"
  sensitive   = true
}

variable "gtfs_511_api_key" {
  type        = string
  description = "511.org API key, needed to download Bay Area agencies' GTFS feeds (GitHub secret GTFS_511_API_KEY)"
  sensitive   = true
  default     = ""
}

variable "geoapify_api_key" {
  type        = string
  description = "Geoapify API key for walking routes (GitHub secret GEOAPIFY_API_KEY); without it /walking-route answers 503"
  sensitive   = true
  default     = ""
}

variable "image_tag" {
  type        = string
  description = "The container image tag to deploy (Git commit SHA)"
  default     = "latest"
}
