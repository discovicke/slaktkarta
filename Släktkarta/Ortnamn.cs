using System.Diagnostics;
using System.Text;

namespace Släktkarta;

// Matchar places.csv mot det nedladdade Ortnamn-registret (GeoPackage) via sqlite3-CLI.
// Kräver: data/ortnamn/ortnamn_se/ortnamn_se.gpkg (se --stac-ortnamn) + sqlite3 i PATH (macOS: förinstallerat).
public sealed record OrtnamnKandidat(
    string Namn, string Detaljtyp, string SockenStad, string Kommun,
    double East, double North, double Lat, double Lon);

// En rad i ortnamn-match.csv, med tolkade kandidater för webbgranskning.
public sealed record OrtnamnVal(
    string Namn, string Typ, string Socken, double Lat, double Lon);

public sealed record MatchRad(
    string PlatsNorm, string GardGiss, string SockenGiss, int Antal, string Status,
    double? ValdLat, double? ValdLon, string ValdBeskrivning, List<OrtnamnVal> Kandidater);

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
    // Bevarar tidigare manuella val (godkand/avvisad) vid omkörning.
    public static void Match(string outDir)
    {
        var gpkg = FindGpkg(outDir) ?? throw new InvalidOperationException(
            "Hittar ingen .gpkg under data/ortnamn/. Kör först --stac-ortnamn.");
        EnsureIndex(gpkg);
        var placesPath = Path.Combine(outDir, "places.csv");
        var matchPath = Path.Combine(outDir, "ortnamn-match.csv");

        // Tidigare granskning: behåll godkand/avvisad så omkörning inte nollar arbetet.
        var tidigareVal = new Dictionary<string, (string Status, string Lat, string Lon, string Beskrivning)>(StringComparer.Ordinal);
        if (File.Exists(matchPath))
        {
            foreach (var row in LoadMatches(outDir))
                if (row.Status is "godkand" or "avvisad")
                    tidigareVal[row.PlatsNorm] = (row.Status,
                        row.ValdLat?.ToString("F6", System.Globalization.CultureInfo.InvariantCulture) ?? "",
                        row.ValdLon?.ToString("F6", System.Globalization.CultureInfo.InvariantCulture) ?? "",
                        row.ValdBeskrivning);
        }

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
            if (tidigareVal.TryGetValue(norm, out var gammal))
            {
                // Redan granskad: behall valet, uppdatera bara kandidatlistan.
                status = gammal.Status; lat = gammal.Lat; lon = gammal.Lon; beskrivning = gammal.Beskrivning;
                if (hits.Count > 0)
                    kandText = string.Join(";", hits.Take(6).Select(h =>
                        $"{h.Namn}|{h.Detaljtyp}|{h.SockenStad}|{F(h.Lat)}|{F(h.Lon)}"));
                if (status == "godkand") saker++;
                else if (status == "avvisad") saknas++;
                else kand++;
            }
            else             if (metod != "prefix" && (iSocknen.Count == 1 && hits.Count <= 3 ||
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

    // ---- Webbgranskning: las/skriv match-rader som JSON-vänliga poster ----

    public static List<OrtnamnVal> ParseKandidater(string kandText)
    {
        var list = new List<OrtnamnVal>();
        if (string.IsNullOrWhiteSpace(kandText)) return list;
        foreach (var del in kandText.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var k = del.Split('|');
            if (k.Length < 5) continue;
            if (!double.TryParse(k[3], System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var lat)) continue;
            if (!double.TryParse(k[4], System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var lon)) continue;
            list.Add(new OrtnamnVal(k[0], k[1], k[2], lat, lon));
        }
        return list;
    }

    public static List<MatchRad> LoadMatches(string outDir)
    {
        var matchPath = Path.Combine(outDir, "ortnamn-match.csv");
        var res = new List<MatchRad>();
        if (!File.Exists(matchPath)) return res;
        foreach (var row in File.ReadLines(matchPath, Encoding.UTF8).Skip(1))
        {
            if (string.IsNullOrWhiteSpace(row)) continue;
            var cols = SplitCsv(row);
            if (cols.Length < 5) continue;
            var norm = cols[0];
            var gard = cols.Length > 1 ? cols[1] : "";
            var socken = cols.Length > 2 ? cols[2] : "";
            int.TryParse(cols.Length > 3 ? cols[3] : "0", out var antal);
            var status = cols[4];
            double? vlat = null, vlon = null;
            if (cols.Length > 5 && double.TryParse(cols[5],
                    System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var la)) vlat = la;
            if (cols.Length > 6 && double.TryParse(cols[6],
                    System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var lo)) vlon = lo;
            var beskrivning = cols.Length > 7 ? cols[7] : "";
            var kandText = cols.Length > 8 ? cols[8] : "";
            res.Add(new MatchRad(norm, gard, socken, antal, status, vlat, vlon,
                beskrivning, ParseKandidater(kandText)));
        }
        return res;
    }

    // Exempel + osaker-flagga fran places.csv (for UI-kontext).
    public static Dictionary<string, (int Antal, string Exempel, string Osaker)> LoadPlaceInfo(string outDir)
    {
        var d = new Dictionary<string, (int, string, string)>(StringComparer.Ordinal);
        var placesPath = Path.Combine(outDir, "places.csv");
        if (!File.Exists(placesPath)) return d;
        foreach (var row in File.ReadLines(placesPath, Encoding.UTF8).Skip(1))
        {
            if (string.IsNullOrWhiteSpace(row)) continue;
            var cols = SplitCsv(row);
            if (cols.Length < 6) continue;
            int.TryParse(cols[3], out var antal);
            d[cols[0]] = (antal, cols.Length > 5 ? cols[5] : "", cols.Length > 4 ? cols[4] : "");
        }
        return d;
    }

    // Spara ett val fran webbgranskningen. index >= 0 = godkand kandidat, -1 = avvisa.
    // Skriver tillbaka CSV-raden och tillampar direkt pa events.geojson.
    public static MatchRad SaveChoice(string outDir, string platsNorm, int index)
    {
        var matchPath = Path.Combine(outDir, "ortnamn-match.csv");
        if (!File.Exists(matchPath)) throw new InvalidOperationException("Kör först --matcha-ortnamn.");
        var lines = File.ReadAllLines(matchPath, Encoding.UTF8).ToList();
        MatchRad? updated = null;
        for (int i = 1; i < lines.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var cols = SplitCsv(lines[i]);
            if (cols.Length < 9) continue;
            if (!cols[0].Equals(platsNorm, StringComparison.Ordinal)) continue;
            var kandidater = ParseKandidater(cols[8]);
            if (index < 0)
            {
                cols[4] = "avvisad"; cols[5] = ""; cols[6] = ""; cols[7] = "avvisad av granskare";
                updated = new MatchRad(cols[0], cols[1], cols[2],
                    int.TryParse(cols[3], out var a) ? a : 0,
                    "avvisad", null, null, cols[7], kandidater);
            }
            else
            {
                if (index >= kandidater.Count)
                    throw new InvalidOperationException($"Kandidat {index} finns inte för '{platsNorm}'.");
                var k = kandidater[index];
                cols[4] = "godkand";
                cols[5] = F(k.Lat); cols[6] = F(k.Lon);
                cols[7] = $"{k.Namn} ({k.Typ}, {k.Socken})";
                updated = new MatchRad(cols[0], cols[1], cols[2],
                    int.TryParse(cols[3], out var a) ? a : 0,
                    "godkand", k.Lat, k.Lon, cols[7], kandidater);
            }
            lines[i] = string.Join(",", Csv(cols[0]), Csv(cols[1]), Csv(cols[2]), cols[3],
                cols[4], cols[5], cols[6], Csv(cols[7]), Csv(cols[8]));
            break;
        }
        if (updated == null) throw new InvalidOperationException($"Hittar ingen plats '{platsNorm}' i ortnamn-match.csv.");
        File.WriteAllLines(matchPath, lines, Encoding.UTF8);
        ApplyMatches(outDir);
        return updated;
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
