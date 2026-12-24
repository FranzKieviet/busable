namespace Busable.Api.Models
{
    /// <summary>
    /// Body of a 400 or 404 response.
    /// </summary>
    public class ApiErrorResponse
    {
        public List<ApiError> Errors { get; init; } = new List<ApiError>();
    }

    public class ApiError
    {
        public string? ErrorMessage { get; init; }

        // Request fields the error is about; empty when it is not about a specific field
        public string[] Members { get; init; } = Array.Empty<string>();
    }
}
