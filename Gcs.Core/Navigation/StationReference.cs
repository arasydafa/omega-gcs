using Gcs.Core.Geo;

namespace Gcs.Core.Navigation;

/// <summary>
/// The first position heard on the live link, used to give distance and bearing when the
/// station's own position is unknown. It is not the station position and never stands in
/// for it where a wrong value would matter.
/// </summary>
public sealed class FirstFix
{
    public (double Latitude, double Longitude)? Position { get; private set; }

    public void Offer(double latitude, double longitude, bool fromLink)
    {
        if (Position is null && fromLink && GeoDistance.HasFix(latitude, longitude))
            Position = (latitude, longitude);
    }
}
