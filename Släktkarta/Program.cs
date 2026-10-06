using System.Text;
using System.Text.Json;

namespace Släktkarta;

public static class Program
{
    static string Csv(string s) =>
        s.Contains('"') || s.Contains(',') || s.Contains('\n')
            ? "\"" + s.Replace("\"", "\"\"") + "\"" 
            : s;

    public static async Task<int> Main(string[] args)
    {
        StacClient.LoadDotEnv(); // lokal .env (git-ignorerad) som fallback, miljön vinner
        // dotnet run --project Släktkarta -- [--out data] [--proband @I1@]
        //   [--arkivlista] [--hamta-bilder [--limit N] [--bredd 1200]]
        string? ged = null;
        string probandArg = "";
        string outDir = "data";
        bool hamtaBilder = false;
        string? enstakaBild = null;
        bool stacCollections = false;
        bool stacOrtnamn = false;
        bool matchaOrtnamn = false;
        bool tillampaMatch = false;
        bool stacForce = false;
        bool serve = false;
        int port = 5000;
        string webRoot = "web";
        int limit = int.MaxValue;
        int bredd = 1200;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--proband" && i + 1 < args.Length) { probandArg = args[++i]; }
            else if (args[i] == "--out" && i + 1 < args.Length) { outDir = args[++i]; }
            else if (args[i] == "--hamta-bilder") { hamtaBilder = true; }
            else if (args[i] == "--bildid" && i + 1 < args.Length) { enstakaBild = args[++i]; hamtaBilder = true; }
            else if (args[i] == "--stac-collections") { stacCollections = true; }
            else if (args[i] == "--stac-ortnamn") { stacOrtnamn = true; }
            else if (args[i] == "--matcha-ortnamn") { matchaOrtnamn = true; }
            else if (args[i] == "--tillampa-match") { tillampaMatch = true; }
            else if (args[i] == "--force") { stacForce = true; }
            else if (args[i] == "--serve") { serve = true; }
            else if (args[i] == "--port" && i + 1 < args.Length) { port = int.Parse(args[++i]); }
            else if (args[i] == "--web" && i + 1 < args.Length) { webRoot = args[++i]; }
            else if (args[i] == "--limit" && i + 1 < args.Length) { limit = int.Parse(args[++i]); }
            else if (args[i] == "--bredd" && i + 1 < args.Length) { bredd = int.Parse(args[++i]); }
            else if (args[i] == "--arkivlista") { /* ingår alltid, flaggan finns för tydlighet */ }
            else if (!args[i].StartsWith("--") && ged == null) { ged = args[i]; }
        }
        ged ??= (Directory.Exists("Släktkarta") ? Directory.GetFiles("Släktkarta", "*.ged").FirstOrDefault() : null)
            ?? Directory.GetFiles(".", "*.ged", SearchOption.AllDirectories).FirstOrDefault();
        if (ged == null)
        {
            Console.Error.WriteLine("Hittar ingen .ged-fil. Ange sökväg: dotnet run -- <fil.ged>");
            return 1;
        }

        var data = GedParser.Parse(ged);
        var proband = probandArg != "" 
            ? probandArg
            : data.Persons.ContainsKey("@I1@") 
                ? "@I1@" 
                : data.ProbandId;
        Analysis.ComputeAhnentafel(data, proband);
        Directory.CreateDirectory(outDir);

        if (serve)
        {
            WriteStandardOutputs(data, proband, ged, outDir);
            var refs0 = Arkiv.Extract(data);
            Arkiv.WriteCsv(refs0, Path.Combine(outDir, "arkiv-referenser.csv"));
            try { Ortnamn.ApplyMatches(outDir); } catch { /* ingen matchfil annu */ }
            await Server.RunAsync(outDir, webRoot, port);
            return 0;
        }

        WriteStandardOutputs(data, proband, ged, outDir);

        var refs = Arkiv.Extract(data);
        Arkiv.WriteCsv(refs, Path.Combine(outDir, "arkiv-referenser.csv"));
        Console.WriteLine($"Arkivreferenser: {refs.Count} (bildid) -> {outDir}/arkiv-referenser.csv");

        if (hamtaBilder)
            await FetchImages(refs, outDir, limit, bredd, enstakaBild);

        if (stacCollections || stacOrtnamn)
            await RunStac(outDir, stacOrtnamn, stacForce);

        if (matchaOrtnamn || tillampaMatch)
        {
            try
            {
                if (matchaOrtnamn) Ortnamn.Match(outDir);
                if (tillampaMatch) Ortnamn.ApplyMatches(outDir);
            }
            catch (Exception e) { Console.Error.WriteLine($"Ortnamn-fel: {e.Message}"); return 1; }
        }

        var key = Arkiv.LantmaterietKey();
        Console.WriteLine(key == null
            ? "LANTMATERIET_API_KEY saknas (behövs först för kartbakgrund online, se .env.example)."
            : "LANTMATERIET_API_KEY hittad i miljön.");
        return 0;
    }

    public static void WriteStandardOutputs(GedcomData data, string proband, string ged, string outDir)
    {
        var nBlood = data.Persons.Values.Count(p => p.Ahnentafel > 0);
        var nEvents = data.Persons.Values.Sum(p => p.Events.Count);
        var nPlac = data.Persons.Values.Sum(p => p.Events.Count(e => e.PlaceRaw != ""));

        var sb = new StringBuilder("id,namn,ahnentafel,gren\n");
        foreach (var p in data.Persons.Values.OrderBy(p => p.Ahnentafel == 0 
                     ? int.MaxValue 
                     : p.Ahnentafel))
            sb.AppendLine($"{Csv(p.Id)},{Csv(p.Name)},{p.Ahnentafel},{Analysis.Branch4(p.Ahnentafel)}");
        File.WriteAllText(Path.Combine(outDir, "persons.csv"), sb.ToString(), Encoding.UTF8);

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
                    gren, n.Osaker 
                        ? "ja" 
                        : "nej", "", "", "obehandlad"));
                if (!placeGroups.TryGetValue(n.Norm, out var g))
                    placeGroups[n.Norm] = (n, 1, $"{p.Name} ({e.Type} {e.Date})".Trim());
                else
                    placeGroups[n.Norm] = (g.N with { Osaker = g.N.Osaker || n.Osaker }, g.Count + 1, g.Exempel);
            }
        }
        File.WriteAllText(Path.Combine(outDir, "events.csv"), ev.ToString(), Encoding.UTF8);

        var pl = new StringBuilder("plats_norm,gard_giss,socken_giss,antal,osaker,exempel,lat,lon,status\n");
        foreach (var kv in placeGroups.OrderByDescending(kv => kv.Value.Count))
            pl.AppendLine(string.Join(",",
                Csv(kv.Key), Csv(kv.Value.N.GardGiss), Csv(kv.Value.N.SockenGiss),
                kv.Value.Count, kv.Value.N.Osaker 
                    ? "ja" 
                    : "nej",
                Csv(kv.Value.Exempel), "", "", "obehandlad"));
        File.WriteAllText(Path.Combine(outDir, "places.csv"), pl.ToString(), Encoding.UTF8);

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
    }

    static async Task RunStac(string outDir, bool downloadOrtnamn, bool force)
    {
        using var stac = StacClient.TryCreate();
        if (stac == null) 
            return; // felmeddelande redan utskrivet, utan hemligheter
        try
        {
            using var cols = await stac.Collections();
            Console.WriteLine("Samlingar din behörighet ger åtkomst till:");
            foreach (var c in cols.RootElement.GetProperty("collections").EnumerateArray())
            {
                var id = c.GetProperty("id").GetString();
                var title = c.TryGetProperty("title", out var t) ? t.GetString() : "";
                Console.WriteLine($"  {id} — {title}");
            }
            if (!downloadOrtnamn) 
                return;

            var ortnamnId = StacClient.FindOrtnamnId(cols);
            if (ortnamnId == null)
            {
                Console.Error.WriteLine("Hittar ingen ortnamn-samling bland dina behörigheter.");
                return;
            }
            Console.WriteLine($"Ortnamn-samling: {ortnamnId}");
            var antal = await stac.CountItems(ortnamnId);
            Console.WriteLine($"Antal poster: {(antal?.ToString("N0") ?? "okänt")}");

            var dest = Path.Combine(outDir, "ortnamn", "ortnamn.jsonl");
            if (force && File.Exists(dest)) 
                File.Delete(dest);
            var n = await stac.DownloadItems(ortnamnId, dest);
            if (n >= 0) 
                Console.WriteLine($"Sparade {n:N0} poster -> {dest}");
            InspectSchema(dest);

            var asset = StacClient.FindDataAsset(dest);
            if (asset == null)
            {
                Console.Error.WriteLine("Hittar ingen data-asset i samlingen.");
                return;
            }
            Console.WriteLine($"Datafil: {asset.Value.Href} ({asset.Value.Bytes / 1_000_000} MB)");
            var zipName = asset.Value.Href.Split('/').Last();
            var zipPath = Path.Combine(outDir, "ortnamn", zipName);
            if (force && File.Exists(zipPath)) 
                File.Delete(zipPath);
            if (!await stac.DownloadAsset(asset.Value.Href, zipPath)) 
                return;
            var unzipDir = Path.Combine(outDir, "ortnamn", Path.GetFileNameWithoutExtension(zipName));
            if (!Directory.Exists(unzipDir) || Directory.GetFiles(unzipDir).Length == 0)
            {
                Console.WriteLine($"Packar upp -> {unzipDir}/ ...");
                System.IO.Compression.ZipFile.ExtractToDirectory(zipPath, unzipDir, overwriteFiles: true);
            }
            foreach (var f in Directory.GetFiles(unzipDir, "*", SearchOption.AllDirectories))
                Console.WriteLine($"  {f} ({new FileInfo(f).Length / 1_000_000} MB)");
        }
        catch (HttpRequestException e)
        {
            Console.Error.WriteLine($"STAC-fel: {e.Message}");
        }
    }

    // Skriver ut egenskapsnamn + ett exempel ur cachen, så vi vet vad matchningen ska läsa.
    static void InspectSchema(string jsonlPath)
    {
        if (!File.Exists(jsonlPath)) 
            return;
        var first = File.ReadLines(jsonlPath).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
        if (first == null) 
            return;
        using var doc = JsonDocument.Parse(first);
        Console.WriteLine("Schema (första posten):");
        if (doc.RootElement.TryGetProperty("properties", out var props))
            foreach (var p in props.EnumerateObject())
                Console.WriteLine($"  {p.Name} = {p.Value.GetRawText()[..Math.Min(80, p.Value.GetRawText().Length)]}");
        if (doc.RootElement.TryGetProperty("geometry", out var g))
            Console.WriteLine($"  geometry.type = {g.GetProperty("type").GetString()}");
    }

    static async Task FetchImages(List<ArkivRef> refs, string outDir, int limit, int bredd, string? enstakaBild)
    {
        var bildids = enstakaBild != null
            ? new List<string> { enstakaBild }
            : refs.Select(r => r.Bildid).Distinct().Take(limit).ToList();
        Console.WriteLine($"Hämtar {bildids.Count} kyrkbokssidor (bredd {bredd}px) -> {outDir}/bilder/ ...");
        using var http = Arkiv.CreateHttpClient();
        int ok = 0;
        foreach (var id in bildids)
        {
            Console.Write($"  {id} ... ");
            if (await Arkiv.DownloadPage(http, id, Path.Combine(outDir, "bilder", id + ".jpg"), bredd))
            {
                Console.WriteLine("klar");
                ok++;
            }
            await Task.Delay(500); // var snäll mot Riksarkivets servrar
        }
        Console.WriteLine($"{ok}/{bildids.Count} bilder hämtade.");
    }
}
