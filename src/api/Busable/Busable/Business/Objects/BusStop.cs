namespace Busable.Business.Objects
{
    public class BusStop
    {
        public string Id { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string Agency { get; init; } = string.Empty;
        public double Longitude { get; init; }
        public double Latitude { get; init; }
        public double? DistanceM { get; init; }
        public List<RoutesServed> Routes { get; init; } = new List<RoutesServed>();
        /// <summary>Whether the routes here reach no places at all, e.g. at the end of a line; null if it wasn't checked.</summary>
        public bool? NoPlaces { get; set; }
    }

    public class RoutesServed
    {
        public string Id { get; init; } = string.Empty;
        public string LongName { get; init; } = string.Empty;
        public string ShortName { get; init; } = string.Empty;
        public string Color { get; init; } = string.Empty;
        /// <summary>Name of the last stop in this route's direction; null if it isn't known.</summary>
        public string? Destination { get; set; }
    }

}
