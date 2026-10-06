namespace Släktkarta;

// Webbserver för granskning + karta i samma vy, samt uppladdning av GED.
// Kör: dotnet run --project Släktkarta -- --serve [--out data] [--port 5000]
public static class Server
{
    public static async Task RunAsync(string outDir, string webRoot, int port)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls($"http://localhost:{port}");
        var app = builder.Build();

        Directory.CreateDirectory(outDir);
        var fullWebRoot = Path.GetFullPath(ResolveWebRoot(webRoot));
        var fullOutDir = Path.GetFullPath(outDir);

        // API måste registreras före static files-fallbacken.
        app.MapGet("/api/overview", () => Overview(fullOutDir));

        app.MapGet("/api/granska", () => Granska(fullOutDir));

        app.MapPost("/api/val", (ValBody body) =>
        {
            if (body == null || body.PlatsNorm == "")
                return Results.BadRequest(new { fel = "plats_norm saknas" });
            try
            {
                var rad = Ortnamn.SaveChoice(fullOutDir, body.PlatsNorm, body.Index);
                return Results.Ok(new
                {
                    plats_norm = rad.PlatsNorm,
                    status = rad.Status,
                    vald_lat = rad.ValdLat,
                    vald_lon = rad.ValdLon,
                    vald_beskrivning = rad.ValdBeskrivning,
                    oversikt = Overview(fullOutDir)
                });
            }
            catch (Exception e) { return Results.BadRequest(new { fel = e.Message }); }
        });

        // Ladda upp .ged, kör parser + standardutdata (+ matchning om gpkg finns).
        app.MapPost("/api/upload", async (HttpRequest req) =>
        {
            if (!req.HasFormContentType) return Results.BadRequest(new { fel = "väntar formulär med ged-fil" });
            var form = await req.ReadFormAsync();
            var file = form.Files["ged"] ?? form.Files.FirstOrDefault();
            if (file == null) return Results.BadRequest(new { fel = "ingen fil" });
            var proband = form["proband"].ToString().Trim();

            var tmp = Path.Combine(fullOutDir, "upload-" + Guid.NewGuid().ToString("N") + ".ged");
            await using (var fs = File.Create(tmp))
                await file.CopyToAsync(fs);
            try
            {
                var data = GedParser.Parse(tmp);
                var pb = proband != "" ? proband
                    : data.Persons.ContainsKey("@I1@") ? "@I1@" : data.ProbandId;
                Analysis.ComputeAhnentafel(data, pb);
                Program.WriteStandardOutputs(data, pb, file.FileName, fullOutDir);
                var refs = Arkiv.Extract(data);
                Arkiv.WriteCsv(refs, Path.Combine(fullOutDir, "arkiv-referenser.csv"));
                // Spara som aktuell ged så omstarter återanvänder den.
                var dest = Path.Combine(fullOutDir, "aktuell.ged");
                File.Copy(tmp, dest, overwrite: true);
                File.Delete(tmp);

                string? matchInfo = null;
                if (Ortnamn.FindGpkg(fullOutDir) != null)
                {
                    Ortnamn.Match(fullOutDir);
                    try { Ortnamn.ApplyMatches(fullOutDir); } catch { }
                    matchInfo = "matchad";
                }
                return Results.Ok(new
                {
                    personer = data.Persons.Count,
                    proband = pb,
                    arkivreferenser = refs.Count,
                    matchning = matchInfo ?? "hoppar över (ingen .gpkg ännu)",
                    oversikt = Overview(fullOutDir)
                });
            }
            catch (Exception e) { return Results.BadRequest(new { fel = e.Message }); }
        });

        app.MapPost("/api/matcha", () =>
        {
            try
            {
                Ortnamn.Match(fullOutDir);
                try { Ortnamn.ApplyMatches(fullOutDir); } catch { }
                return Results.Ok(new { oversikt = Overview(fullOutDir) });
            }
            catch (Exception e) { return Results.BadRequest(new { fel = e.Message }); }
        });

        // events.geojson direkt (kartan kan även läsa den som statisk fil).
        app.MapGet("/api/events", () =>
        {
            var geo = Path.Combine(fullOutDir, "events.geojson");
            return File.Exists(geo) ? Results.File(geo, "application/geo+json") : Results.NotFound();
        });

        app.UseDefaultFiles(new DefaultFilesOptions
        {
            FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(fullWebRoot),
            RequestPath = ""
        });
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(fullWebRoot),
            RequestPath = ""
        });
        // Exponera data/events.geojson även som /data/events.geojson för bakåtkompatibilitet.
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(fullOutDir),
            RequestPath = "/data"
        });

        app.MapFallbackToFile("index.html", new StaticFileOptions
        {
            FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(fullWebRoot),
        });

        Console.WriteLine($"Släktkarta-webb: http://localhost:{port}/  (out={fullOutDir})");
        await app.RunAsync();
    }

    // Foredra React-bygget (frontend/dist) framfor legacy-web/ nar det finns.
    static string ResolveWebRoot(string webRoot)
    {
        var repoRot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", ".."));
        foreach (var c in new[]
        {
            Path.Combine(repoRot, "frontend", "dist"),
            Path.GetFullPath(Path.Combine("frontend", "dist")),
            Path.GetFullPath(Path.Combine("..", "frontend", "dist")),
        })
            if (File.Exists(Path.Combine(c, "index.html")))
                return c;
        return webRoot;
    }

    static object Overview(string outDir)
    {
        var rader = Ortnamn.LoadMatches(outDir);
        int saker = 0, godkand = 0, kandidater = 0, saknas = 0, avvisad = 0;
        foreach (var r in rader)
            switch (r.Status)
            {
                case "saker": saker++; break;
                case "godkand": godkand++; break;
                case "kandidater": kandidater++; break;
                case "saknas": saknas++; break;
                case "avvisad": avvisad++; break;
            }
        int klaraEvents = 0, totalEvents = 0;
        var geo = Path.Combine(outDir, "events.geojson");
        if (File.Exists(geo))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(geo));
                foreach (var f in doc.RootElement.GetProperty("features").EnumerateArray())
                {
                    totalEvents++;
                    var p = f.GetProperty("properties");
                    if (p.TryGetProperty("lat", out var la) && la.ValueKind == System.Text.Json.JsonValueKind.Number)
                        klaraEvents++;
                }
            }
            catch { }
        }
        return new
        {
            platser = rader.Count,
            saker,
            godkand,
            kandidater,
            saknas,
            avvisad,
            klara = saker + godkand,
            events_total = totalEvents,
            events_klara = klaraEvents,
            har_matchfil = File.Exists(Path.Combine(outDir, "ortnamn-match.csv")),
            har_gpkg = Ortnamn.FindGpkg(outDir) != null
        };
    }

    static object Granska(string outDir)
    {
        var info = Ortnamn.LoadPlaceInfo(outDir);
        var list = new List<object>();
        foreach (var r in Ortnamn.LoadMatches(outDir))
        {
            info.TryGetValue(r.PlatsNorm, out var pi);
            list.Add(new
            {
                plats_norm = r.PlatsNorm,
                gard_giss = r.GardGiss,
                socken_giss = r.SockenGiss,
                antal = r.Antal != 0 ? r.Antal : pi.Antal,
                exempel = pi.Exempel,
                osaker = pi.Osaker,
                status = r.Status,
                vald_lat = r.ValdLat,
                vald_lon = r.ValdLon,
                vald_beskrivning = r.ValdBeskrivning,
                kandidater = r.Kandidater.Select(k => new
                {
                    namn = k.Namn,
                    typ = k.Typ,
                    socken = k.Socken,
                    lat = k.Lat,
                    lon = k.Lon,
                    sockenmatch = k.Socken.Equals(r.SockenGiss, StringComparison.OrdinalIgnoreCase)
                }).ToList()
            });
        }
        // Vanligaste först — mest värde per klick.
        list.Sort((a, b) => ((dynamic)b).antal.CompareTo(((dynamic)a).antal));
        return list;
    }

    sealed record ValBody(
        [property: System.Text.Json.Serialization.JsonPropertyName("plats_norm")] string PlatsNorm,
        [property: System.Text.Json.Serialization.JsonPropertyName("index")] int Index);
}
