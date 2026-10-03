namespace Släktkarta;

// SWEREF 99 TM (EPSG:3006) -> WGS84 (EPSG:4326).
// Transverse Mercator, centralmeridian 15°E, skalfaktor 0.9996.
// Datum SWEREF99 ~ WGS84 (skillnad < 1 m, försumbart för kartnålar).
public static class Swereref
{
    const double A = 6378137.0;
    const double F = 1.0 / 298.257222101;
    const double K0 = 0.9996;
    const double Lon0 = 15.0 * Math.PI / 180.0;
    const double E0 = 500000.0;

    public static (double Lat, double Lon) ToWgs84(double east, double north)
    {
        var e2 = 2 * F - F * F;
        var e4 = e2 * e2;
        var e6 = e4 * e2;
        var m = north / K0;
        var mu = m / (A * (1 - e2 / 4 - 3 * e4 / 64 - 5 * e6 / 256));
        var e1 = (1 - Math.Sqrt(1 - e2)) / (1 + Math.Sqrt(1 - e2));
        var j1 = 3 * e1 / 2 - 27 * e1 * e1 * e1 / 32;
        var j2 = 21 * e1 * e1 / 16 - 55 * e1 * e1 * e1 * e1 / 32;
        var j3 = 151 * e1 * e1 * e1 / 96;
        var fp = mu + j1 * Math.Sin(2 * mu) + j2 * Math.Sin(4 * mu) + j3 * Math.Sin(6 * mu);
        var sinFp = Math.Sin(fp);
        var c1 = e2 * Math.Cos(fp) * Math.Cos(fp) / (1 - e2);
        var t1 = Math.Tan(fp) * Math.Tan(fp);
        var n1 = A / Math.Sqrt(1 - e2 * sinFp * sinFp);
        var r1 = A * (1 - e2) / Math.Pow(1 - e2 * sinFp * sinFp, 1.5);
        var d = (east - E0) / (n1 * K0);
        var lat = fp - n1 * Math.Tan(fp) / r1 *
            (d * d / 2 - (5 + 3 * t1 + 10 * c1 - 4 * e4 - 9 * e2) * d * d * d * d / 24
             + (61 + 90 * t1 + 298 * c1 + 45 * t1 * t1 - 252 * e2 - 3 * c1 * c1) * d * d * d * d * d * d / 720);
        var lon = (d - (1 + 2 * t1 + c1) * d * d * d / 6
                   + (5 - 2 * c1 + 28 * t1 - 3 * c1 * c1 + 8 * e2 + 24 * t1 * t1) * d * d * d * d * d / 120)
                  / Math.Cos(fp) + Lon0;
        return (lat * 180.0 / Math.PI, lon * 180.0 / Math.PI);
    }
}
