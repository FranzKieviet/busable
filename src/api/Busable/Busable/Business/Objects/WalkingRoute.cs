using System.ComponentModel.DataAnnotations;
using Busable.Data.Utilities;

namespace Busable.Business.Objects
{
    /// <summary>
    /// A walk that follows streets and footpaths.
    /// </summary>
    public class WalkingRoute
    {
        // Length of the walk in meters
        public double DistanceM { get; init; }

        // Walking time in seconds
        public double TimeSec { get; init; }

        // The path in walking order, as [longitude, latitude] points
        public List<double[]> Path { get; init; } = new List<double[]>();
    }

    public class WalkingRouteRequest : IValidatableObject
    {
        // Longer walks aren't useful for reaching a stop, and each one uses the routing provider's quota
        public const double MaxStraightLineM = 5000;

        public required double FromLatitude { get; init; }
        public required double FromLongitude { get; init; }
        public required double ToLatitude { get; init; }
        public required double ToLongitude { get; init; }

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            var errors = new List<ValidationResult>();

            if (!Origin.IsInCaliforniaBoundingBox(FromLatitude, FromLongitude))
                errors.Add(new ValidationResult("The start is not in California.", new[] { nameof(FromLatitude), nameof(FromLongitude) }));

            if (!Origin.IsInCaliforniaBoundingBox(ToLatitude, ToLongitude))
                errors.Add(new ValidationResult("The destination is not in California.", new[] { nameof(ToLatitude), nameof(ToLongitude) }));

            if (errors.Count == 0 && CoordinateCalculator.GetDistanceInMeters(FromLatitude, FromLongitude, ToLatitude, ToLongitude) > MaxStraightLineM)
                errors.Add(new ValidationResult($"The start and destination must be within {MaxStraightLineM} meters of each other."));

            return errors;
        }
    }
}
