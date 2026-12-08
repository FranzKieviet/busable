using static Busable.Common.Objects.Objects;

namespace Busable.Business.Objects
{
    public class SearchStatsResponse
    {
        public Error? Error { get; set; }

        public long TotalSearches { get; set; }
    }
}
