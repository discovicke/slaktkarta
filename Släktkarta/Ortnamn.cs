using System.Diagnostics;
using System.Text;

namespace Släktkarta;

// Matchar places.csv mot det nedladdade Ortnamn-registret (GeoPackage) via sqlite3-CLI.
// Kräver: data/ortnamn/ortnamn_se/ortnamn_se.gpkg (se --stac-ortnamn) + sqlite3 i PATH (macOS: förinstallerat).
public sealed record OrtnamnKandidat(
    string Namn, string Detaljtyp, string SockenStad, string Kommun,
    double East, double North, double Lat, double Lon);

public static class Ortnamn
{
    // Detaljtyper i prioritetsordning för gårds-/by-matchning.
    static readonly string[] TypPrio = ["BEBTX", "BEBTÄTTX", "KYRKATX", "TRAKTTX", "KULTURTX", "SANKTX", "NATTX", "ANLTX"];

    static int TypRank(string t)
    {
        var i = Array.IndexOf(TypPrio, t);
        return i < 0 ? 99 : i;
    }

    public static string? FindGpkg(string outDir)
    {
        var dir = Path.Combine(outDir, "ortnamn");
        if (!Directory.Exists(dir)) return null;
        return Directory.GetFiles(dir, "*.gpkg", SearchOption.AllDirectories).FirstOrDefault();
    }

    public static void EnsureIndex(string gpkg)
    {
        RunSqlite(gpkg, "CREATE INDEX IF NOT EXISTS idx_ortnamn_lower ON ortnamn(lower(ortnamn));");
        RunSqlite(gpkg, "CREATE INDEX IF NOT EXISTS idx_socken_lower ON ortnamn(lower(sockenstadnamn));");
    }

    // Bebyggelsetyper som ensamma i rätt socken räcker för auto-accept.
    static bool ArBebyggelse(string t) => t is "BEBTX" or "BEBTÄTTX" or "KYRKATX";

    // Prefix-sökning som fallback för historiska stavningar (Åhs/Ås, Wisn/Visn ...).
    public static List<OrtnamnKandidat> LookupPrefix(string gpkg, string prefix, string sockenGiss)
    {
        var clean = new string(prefix.ToLowerInvariant().Take(3).ToArray()).Replace("'", "''");
        var sql = $"SELECT ortnamn, detaljtyp, sockenstadnamn, kommunkod, ekoordinat, nkoordinat " +
                  $"FROM ortnamn WHERE lower(ortnamn) LIKE '{clean}%' LIMIT 60;";
        var res = new List<OrtnamnKandidat>();
        foreach (var row in RunSqlite(gpkg, sql).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var c = row.Split('|');
            if (c.Length < 6) continue;
            if (!double.TryParse(c[4], System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var e)) continue;
            if (!double.TryParse(c[5], System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var n)) continue;
            var (lat, lon) = Swereref.ToWgs84(e, n);
            res.Add(new OrtnamnKandidat(c[0], c[1], c[2], c[3], e, n, lat, lon));
        }
        var socken = sockenGiss.ToLowerInvariant();
        return res
            .OrderBy(k => k.SockenStad.ToLowerInvariant() == socken ? 0 : 1)
            .ThenBy(k => TypRank(k.Detaljtyp))
            .ToList();
    }

    static string Q(string s) => "'" + s.Replace("'", "''") + "'";

    static IEnumerable<string> StavningsVarianter(string s)
    {
        var utanH = s.Replace("h", "").Replace("H", "");
        if (utanH != s) yield return utanH;
        if (s.StartsWith("w", StringComparison.OrdinalIgnoreCase))
            yield return "v" + s[1..];
        if (s.StartsWith("hv", StringComparison.OrdinalIgnoreCase))
            yield return s[1..]; // Hven -> Ven etc.
    }

    // Alla registerposter med exakt namn (case-okänsligt), sorterade: sockenmatch först, sedan typprio.
    public static List<OrtnamnKandidat> Lookup(string gpkg, string namn, string sockenGiss)
    {
        var sql = $"SELECT ortnamn, detaljtyp, sockenstadnamn, kommunkod, ekoordinat, nkoordinat " +
                  $"FROM ortnamn WHERE lower(ortnamn)=lower({Q(namn)});";
        var res = new List<OrtnamnKandidat>();
        foreach (var row in RunSqlite(gpkg, sql).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var c = row.Split('|');
            if (c.Length < 6) continue;
            if (!double.TryParse(c[4], System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var e)) continue;
            if (!double.TryParse(c[5], System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var n)) continue;
            var (lat, lon) = Swereref.ToWgs84(e, n);
            res.Add(new OrtnamnKandidat(c[0], c[1], c[2], c[3], e, n, lat, lon));
        }
        var socken = sockenGiss.ToLowerInvariant();
        return res
            .OrderBy(k => k.SockenStad.ToLowerInvariant() == socken ? 0 : 1)
            .ThenBy(k => TypRank(k.Detaljtyp))
            .ToList();
    }

    static string RunSqlite(string gpkg, string sql)
    {
        var psi = new ProcessStartInfo("sqlite3")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add(gpkg);
        psi.ArgumentList.Add("-separator");
        psi.ArgumentList.Add("|");
        using var p = Process.Start(psi)!;
        p.StandardInput.WriteLine(sql);
        p.StandardInput.Close();
        var output = p.StandardOutput.ReadToEnd();
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"sqlite3 fel: {err.Trim()}");
        return output;
    }

    // Huvudflöde: places.csv -> data/ortnamn-match.csv
    // status: saker (1 tydlig träff), kandidater (välj manuellt), saknas (ingen träff).
    public static void Match(string outDir)
    {
        var gpkg = FindGpkg(outDir) ?? throw new InvalidOperationException(
            "Hittar ingen .gpkg under data/ortnamn/. Kör först --stac-ortnamn.");
        EnsureIndex(gpkg);
        var placesPath = Path.Combine(outDir, "places.csv");
        var matchPath = Path.Combine(outDir, "ortnamn-match.csv");

        using var reader = new StreamReader(placesPath, Encoding.UTF8);
        reader.ReadLine(); // header
        var sb = new StringBuilder("plats_norm,gard_giss,socken_giss,antal,status,vald_lat,vald_lon,vald_beskrivning,kandidater\n");
        int saker = 0, kand = 0, saknas = 0;
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            var cols = SplitCsv(line);
            if (cols.Length < 4) continue;
            var (norm, gard, socken) = (cols[0], cols[1], cols[2]);
            var sokNamn = gard != "" ? gard : socken;
            var hits = Lookup(gpkg, sokNamn, socken);
            var metod = "exakt";
            if (hits.Count == 0)
            {
                // Historiska stavningsvarianter: h bort (Åhs/Ås), w->v (Warnum/Varnum).
                foreach (var variant in StavningsVarianter(sokNamn))
                {
                    var alt = Lookup(gpkg, variant, socken);
                    if (alt.Count > 0) { hits = alt; metod = "variant"; break; }
                }
            }
            if (hits.Count == 0 && sokNamn.Contains(' '))
            {
                // Saknar komma i GEDCOM (t.ex. "Edånger Vibyggerå"): tolka sista ordet som socken.
                var cut = sokNamn.Trim().LastIndexOf(' ');
                var gardDel = sokNamn[..cut].Trim();
                var sockenDel = sokNamn[(cut + 1)..].Trim();
                var alt = Lookup(gpkg, gardDel, sockenDel)
                    .Where(h => h.SockenStad.Equals(sockenDel, StringComparison.OrdinalIgnoreCase)).ToList();
                if (alt.Count > 0) { hits = alt; metod = "delad"; }
            }
            if (hits.Count == 0 && sokNamn.Length >= 3)
            {
                // Historisk stavning? Prefix-sökning, granskas alltid manuellt.
                hits = LookupPrefix(gpkg, sokNamn, socken);
                if (hits.Count > 0) metod = "prefix";
            }
            var iSocknen = hits.Where(h => h.SockenStad.Equals(socken, StringComparison.OrdinalIgnoreCase)).ToList();
            string status, lat = "", lon = "", beskrivning = "", kandText = "";
            var bebyggelseISocknen = iSocknen.Where(h => ArBebyggelse(h.Detaljtyp)).ToList();
            if (metod != "prefix" && (iSocknen.Count == 1 && hits.Count <= 3 ||
                                     bebyggelseISocknen.Count == 1))
            {
                // En tydlig träff i rätt socken (syskonposter som by + trakt är ok).
                status = "saker";
                var h = bebyggelseISocknen.Count == 1 ? bebyggelseISocknen[0] : iSocknen[0];
                lat = F(h.Lat); lon = F(h.Lon);
                beskrivning = $"{h.Namn} ({h.Detaljtyp}, {h.SockenStad})";
                saker++;
            }
            else if (hits.Count == 0)
            {
                status = "saknas"; saknas++;
            }
            else
            {
                status = "kandidater"; kand++;
                kandText = string.Join(";", hits.Take(6).Select(h =>
                    $"{h.Namn}|{h.Detaljtyp}|{h.SockenStad}|{F(h.Lat)}|{F(h.Lon)}"));
            }
            sb.AppendLine(string.Join(",", Csv(norm), Csv(gard), Csv(socken),
                hits.Count, status, lat, lon, Csv(beskrivning), Csv(kandText)));
        }
        File.WriteAllText(matchPath, sb.ToString(), Encoding.UTF8);
        Console.WriteLine($"Matchning: {saker} säkra, {kand} behöver granskning, {saknas} utan träff -> {matchPath}");
    }

    static string F(double d) =>
        d.ToString("F6", System.Globalization.CultureInfo.InvariantCulture);

    static string Csv(string s) =>
        s.Contains('"') || s.Contains(',') || s.Contains('\n') || s.Contains(';')
            ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    static string[] SplitCsv(string line)
    {
        // Enkel CSV-delare som hanterar citattecken (räcker för våra filer).
        var parts = new List<string>();
        var cur = new StringBuilder();
        bool inQ = false;
        for (int i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (inQ && ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
            else if (ch == '"') inQ = !inQ;
            else if (ch == ',' && !inQ) { parts.Add(cur.ToString()); cur.Clear(); }
            else cur.Append(ch);
        }
        parts.Add(cur.ToString());
        return parts.ToArray();
    }

    // För in säkra (+ manuellt godkända) träffar i events.geojson så kartan visar dem.
    public static void ApplyMatches(string outDir)
    {
        var matchPath = Path.Combine(outDir, "ortnamn-match.csv");
        var geoPath = Path.Combine(outDir, "events.geojson");
        if (!File.Exists(matchPath)) throw new InvalidOperationException("Kör först --matcha-ortnamn.");
        var klara = new Dictionary<string, (double Lat, double Lon)>();
        foreach (var row in File.ReadLines(matchPath, Encoding.UTF8).Skip(1))
        {
            var cols = SplitCsv(row);
            if (cols.Length < 8) continue;
            var (norm, status, latS, lonS) = (cols[0], cols[4], cols[5], cols[6]);
            if (status is "saker" or "godkand" &&
                double.TryParse(latS, System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var lat) &&
                double.TryParse(lonS, System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var lon))
                klara[norm] = (lat, lon);
        }
        var json = File.ReadAllText(geoPath, new UTF8Encoding(false));
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        int n = 0;
        var sb = new StringBuilder("{\"type\":\"FeatureCollection\",\"features\":[");
        bool first = true;
        foreach (var f in doc.RootElement.GetProperty("features").EnumerateArray())
        {
            var props = f.GetProperty("properties");
            var norm = props.GetProperty("plats_norm").GetString() ?? "";
            double? lat = null, lon = null;
            var status = "obehandlad";
            if (klara.TryGetValue(norm, out var k)) { lat = k.Lat; lon = k.Lon; status = "klar"; n++; }
            if (!first) sb.Append(',');
            first = false;
            sb.Append("{\"type\":\"Feature\",\"geometry\":");
            sb.Append(lat == null ? "null"
                : $"{{\"type\":\"Point\",\"coordinates\":[{LonStr(lon!.Value)},{LonStr(lat.Value)}]}}");
            sb.Append(",\"properties\":{");
            var firstP = true;
            foreach (var p in props.EnumerateObject())
            {
                if (!firstP) sb.Append(',');
                firstP = false;
                sb.Append($"\"{p.Name}\":");
                if (p.Name is "lat") sb.Append(lat == null ? "null" : LonStr(lat.Value));
                else if (p.Name is "lon") sb.Append(lon == null ? "null" : LonStr(lon.Value));
                else if (p.Name is "status") sb.Append($"\"{status}\"");
                else sb.Append(p.Value.GetRawText());
            }
            sb.Append("}}");
        }
        sb.Append("]}");
        File.WriteAllText(geoPath, sb.ToString(), new UTF8Encoding(false));
        Console.WriteLine($"Satte koordinater på {n} händelser i events.geojson. Öppna web/ i webbläsare för att se.");
    }

    static string LonStr(double d) =>
        d.ToString("F6", System.Globalization.CultureInfo.InvariantCulture);
}
