using System.Text;
using System.Text.Json;

namespace Släktkarta;

public static class Program
{
    static string Csv(string s) =>
        s.Contains('"') || s.Contains(',') || s.Contains('\n')
            ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    public static int Main(string[] args)
    {
        // Användning: dotnet run -- [ged-fil] [--proband @I1@] [--out data]
        string? ged = null;
        string probandArg = "";
        string outDir = "data";
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--proband" && i + 1 < args.Length) { probandArg = args[++i]; }
            else if (args[i] == "--out" && i + 1 < args.Length) { outDir = args[++i]; }
            else if (!args[i].StartsWith("--") && ged == null) { ged = args[i]; }
        }
        ged ??= Directory.GetFiles("Släktkarta", "*.ged").FirstOrDefault()
            ?? Directory.GetFiles(".", "*.ged", SearchOption.AllDirectories).FirstOrDefault();
        if (ged == null)
        {
            Console.Error.WriteLine("Hittar ingen .ged-fil. Ange sökväg: dotnet run -- <fil.ged>");
            return 1;
        }

        var data = GedParser.Parse(ged);
        var proband = probandArg != "" ? probandArg
            : data.Persons.ContainsKey("@I1@") ? "@I1@" : data.ProbandId;
        Analysis.ComputeAhnentafel(data, proband);

        Directory.CreateDirectory(outDir);
        var nBlood = data.Persons.Values.Count(p => p.Ahnentafel > 0);
        var nEvents = data.Persons.Values.Sum(p => p.Events.Count);
        var nPlac = data.Persons.Values.Sum(p => p.Events.Count(e => e.PlaceRaw != ""));

        // 1) persons.csv
        var sb = new StringBuilder("id,namn,ahnentafel,gren\n");
        foreach (var p in data.Persons.Values.OrderBy(p => p.Ahnentafel == 0 ? int.MaxValue : p.Ahnentafel))
            sb.AppendLine($"{Csv(p.Id)},{Csv(p.Name)},{p.Ahnentafel},{Analysis.Branch4(p.Ahnentafel)}");
        File.WriteAllText(Path.Combine(outDir, "persons.csv"), sb.ToString(), Encoding.UTF8);

        // 2) events.csv — granskningslistan (lat/lon fylls i manuellt eller via geokodning)
        var ev = new StringBuilder("person_id,person_namn,typ,datum,plats_raw,plats_norm,gard_giss,socken_giss,gren,osaker,lat,lon,status\n");
        var placeGroups = new Dictionary<string, (Analysis.NormalizedPlace N, int Count, string Exempel)>();
        foreach (var p in data.Persons.Values)
        {
            var gren = Analysis.Branch4(p.Ahnentafel);
            foreach (var e in p.Events.Where(e => e.PlaceRaw != ""))
            {
                var n = Analysis.Normalize(e.PlaceRaw);
                ev.AppendLine(string.Join(",",
                    Csv(p.Id), Csv(p.Name), Csv(e.Type), Csv(e.Date),
                    Csv(e.PlaceRaw), Csv(n.Norm), Csv(n.GardGiss), Csv(n.SockenGiss),
                    gren, n.Osaker ? "ja" : "nej", "", "", "obehandlad"));
                if (!placeGroups.TryGetValue(n.Norm, out var g))
                    placeGroups[n.Norm] = (n, 1, $"{p.Name} ({e.Type} {e.Date})".Trim());
                else
                    placeGroups[n.Norm] = (g.N with { Osaker = g.N.Osaker || n.Osaker }, g.Count + 1, g.Exempel);
            }
        }
        File.WriteAllText(Path.Combine(outDir, "events.csv"), ev.ToString(), Encoding.UTF8);

        // 3) places.csv — en rad per unik normaliserad plats, sorterad på frekvens
        var pl = new StringBuilder("plats_norm,gard_giss,socken_giss,antal,osaker,exempel,lat,lon,status\n");
        foreach (var kv in placeGroups.OrderByDescending(kv => kv.Value.Count))
            pl.AppendLine(string.Join(",",
                Csv(kv.Key), Csv(kv.Value.N.GardGiss), Csv(kv.Value.N.SockenGiss),
                kv.Value.Count, kv.Value.N.Osaker ? "ja" : "nej",
                Csv(kv.Value.Exempel), "", "", "obehandlad"));
        File.WriteAllText(Path.Combine(outDir, "places.csv"), pl.ToString(), Encoding.UTF8);

        // 4) events.geojson — Leaflet-kartan läser denna. Koordinater fylls i vid granskning.
        var features = new List<object>();
        foreach (var p in data.Persons.Values)
        {
            var gren = Analysis.Branch4(p.Ahnentafel);
            foreach (var e in p.Events.Where(e => e.PlaceRaw != ""))
            {
                var n = Analysis.Normalize(e.PlaceRaw);
                features.Add(new Dictionary<string, object?>
                {
                    ["type"] = "Feature",
                    ["geometry"] = null, // null tills granskad koordinat finns
                    ["properties"] = new Dictionary<string, object?>
                    {
                        ["person"] = p.Name, ["typ"] = e.Type, ["datum"] = e.Date,
                        ["plats_raw"] = e.PlaceRaw, ["plats_norm"] = n.Norm,
                        ["gard"] = n.GardGiss, ["socken"] = n.SockenGiss,
                        ["gren"] = gren, ["ahnentafel"] = p.Ahnentafel,
                        ["lat"] = null, ["lon"] = null, ["status"] = "obehandlad"
                    }
                });
            }
        }
        var geojson = JsonSerializer.Serialize(new { type = "FeatureCollection", features },
            new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(outDir, "events.geojson"), geojson, new UTF8Encoding(false));

        Console.WriteLine($"GED: {ged}");
        Console.WriteLine($"Proband: {proband} ({nBlood} blodsband av {data.Persons.Count} personer)");
        Console.WriteLine($"Händelser: {nEvents}, med plats: {nPlac}, unika normaliserade platser: {placeGroups.Count}");
        Console.WriteLine($"Skrev {outDir}/persons.csv, events.csv, places.csv, events.geojson");
        Console.WriteLine("Nästa: granska places.csv (fyll i lat/lon + status=klar), lägg ev. Ortnamn-referens till.");
        return 0;
    }
}
