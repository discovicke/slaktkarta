using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Släktkarta;

// Klient mot Lantmäteriets STAC-vektor (nedladdning av vektordata, bl.a. Ortnamn).
// Auth: Basic med Geotorget-inloggning (privatperson). Aldrig i kod eller loggar —
// läses från env LANTMATERIET_USER / LANTMATERIET_PASS.
public sealed class StacClient : IDisposable
{
    const string Root = "https://api.lantmateriet.se/stac-vektor/v1";
    readonly HttpClient _http;

    StacClient(HttpClient http) => _http = http;

    public void Dispose() => _http.Dispose();

    public static StacClient? TryCreate()
    {
        LoadDotEnv(); // lokal .env (git-ignorerad) som fallback när env saknas
        var user = Environment.GetEnvironmentVariable("LANTMATERIET_USER");
        var pass = Environment.GetEnvironmentVariable("LANTMATERIET_PASS");
        if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(pass))
        {
            Console.Error.WriteLine("Saknar LANTMATERIET_USER / LANTMATERIET_PASS i miljön.");
            Console.Error.WriteLine("Sätt dem så här (hemlighåll värdena, commtta aldrig):");
            Console.Error.WriteLine("  export LANTMATERIET_USER=\"din-epost\"");
            Console.Error.WriteLine("  export LANTMATERIET_PASS=\"ditt-geotorget-lösenord\"");
            return null;
        }
        var http = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All
        })
        {
            Timeout = TimeSpan.FromSeconds(120)
        };
        var basic = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{user}:{pass}"));
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", basic);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Slaktkarta-hobbyprojekt/0.1");
        return new StacClient(http);
    }

    // Minimal .env-läsare för lokal utveckling: KEY=VALUE, # kommentarer,
    // valfritt 'export '-prefix och enkla/dubbla citattecken. Sätter bara
    // variabler som inte redan finns i miljön (miljön vinner alltid).
    public static void LoadDotEnv()
    {
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        for (int i = 0; i < 4 && dir != null; i++, dir = dir.Parent)
        {
            var file = Path.Combine(dir.FullName, ".env");
            if (!File.Exists(file)) continue;
            foreach (var raw in File.ReadLines(file))
            {
                var line = raw.Trim();
                if (line == "" || line.StartsWith("#")) continue;
                if (line.StartsWith("export ")) line = line["export ".Length..].Trim();
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line[..eq].Trim();
                var val = line[(eq + 1)..].Trim().Trim('"', '\'');
                if (key.StartsWith("LANTMATERIET_") && Environment.GetEnvironmentVariable(key) == null)
                    Environment.SetEnvironmentVariable(key, val);
            }
            return;
        }
    }

    public async Task<JsonDocument> GetJson(string url)
    {
        using var resp = await _http.GetAsync(url);
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
        {
            // Logga aldrig headers (innehåller lösenordet). Bara status + kortFel.
            var kort = body.Length > 300 ? body[..300] + "..." : body;
            throw new HttpRequestException($"GET {ShortUrl(url)} -> HTTP {(int)resp.StatusCode}. Svar: {kort}");
        }
        return JsonDocument.Parse(body);
    }

    static string ShortUrl(string url) =>
        url.StartsWith(Root) ? url[Root.Length..] : url;

    public Task<JsonDocument> Collections() => GetJson($"{Root}/collections");

    // Hittar samlings-id:t för ortnamn genom att söka i id/titel. Returnerar null om ingen match.
    public static string? FindOrtnamnId(JsonDocument collectionsDoc)
    {
        foreach (var c in collectionsDoc.RootElement.GetProperty("collections").EnumerateArray())
        {
            var id = c.GetProperty("id").GetString() ?? "";
            var title = c.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
            if (id.Contains("ortnamn", StringComparison.OrdinalIgnoreCase) ||
                title.Contains("ortnamn", StringComparison.OrdinalIgnoreCase))
                return id;
        }
        return null;
    }

    // Räknar antal poster i en samling utan att ladda ner (limit=1 + numberMatched).
    public async Task<long?> CountItems(string collectionId)
    {
        using var doc = await GetJson($"{Root}/collections/{collectionId}/items?limit=1");
        if (doc.RootElement.TryGetProperty("numberMatched", out var n) &&
            n.TryGetInt64(out var count))
            return count;
        return null;
    }

    // Laddar ner alla poster sidvis (OGC API Features: limit + offset) till JSONL-cache.
    // Hoppar över om cachen redan finns. Returnerar antal nedladdade poster.
    public async Task<long> DownloadItems(string collectionId, string destPath, int pageSize = 1000)
    {
        if (File.Exists(destPath))
        {
            Console.WriteLine($"  Cache finns redan: {destPath} — hoppar över nedladdning.");
            return -1;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
        long total = 0;
        long offset = 0;
        using var out_ = new StreamWriter(destPath, false, new UTF8Encoding(false));
        while (true)
        {
            using var doc = await GetJson($"{Root}/collections/{collectionId}/items?limit={pageSize}&offset={offset}");
            var root = doc.RootElement;
            if (!root.TryGetProperty("features", out var features) || features.GetArrayLength() == 0)
                break;
            foreach (var f in features.EnumerateArray())
            {
                out_.WriteLine(f.GetRawText());
                total++;
            }
            Console.WriteLine($"  ... {total} poster hämtade");
            // Fler sidor? OGC: nästa-länk, annars jämför med numberMatched.
            var matched = root.TryGetProperty("numberMatched", out var nm) && nm.TryGetInt64(out var m) ? m : (long?)null;
            if (features.GetArrayLength() < pageSize || (matched != null && total >= matched))
                break;
            offset += pageSize;
            await Task.Delay(300); // var snäll mot API:et
        }
        return total;
    }

    // Laddar ner en STAC-asset (t.ex. GeoPackage-zip). Cachas, laddas inte om.
    public async Task<bool> DownloadAsset(string url, string destPath)
    {
        if (File.Exists(destPath))
        {
            Console.WriteLine($"  Cache finns redan: {destPath} — hoppar över.");
            return true;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
        using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        if (!resp.IsSuccessStatusCode)
        {
            Console.Error.WriteLine($"  Nedladdning misslyckades: HTTP {(int)resp.StatusCode}");
            return false;
        }
        var totalBytes = resp.Content.Headers.ContentLength;
        using var net = await resp.Content.ReadAsStreamAsync();
        using var file = File.Create(destPath + ".tmp");
        var buf = new byte[1 << 16];
        long done = 0;
        int n;
        var lastPct = -1;
        while ((n = await net.ReadAsync(buf)) > 0)
        {
            await file.WriteAsync(buf.AsMemory(0, n));
            done += n;
            if (totalBytes > 0)
            {
                var pct = (int)(done * 100 / totalBytes.Value);
                if (pct != lastPct && pct % 10 == 0) { Console.WriteLine($"  ... {pct}% ({done / 1_000_000} MB)"); lastPct = pct; }
            }
        }
        file.Close();
        File.Move(destPath + ".tmp", destPath, overwrite: true);
        Console.WriteLine($"  Sparade {done / 1_000_000} MB -> {destPath}");
        return true;
    }

    // Plockar data-assetens href + filstorlek ur nedladdade items (JSONL).
    public static (string Href, long? Bytes)? FindDataAsset(string jsonlPath)
    {
        foreach (var line in File.ReadLines(jsonlPath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            if (!doc.RootElement.TryGetProperty("assets", out var assets)) continue;
            foreach (var a in assets.EnumerateObject())
            {
                var roles = a.Value.TryGetProperty("roles", out var r)
                    ? r.EnumerateArray().Select(x => x.GetString()).ToList() : new();
                if (!roles.Contains("data")) continue;
                var href = a.Value.GetProperty("href").GetString()!;
                long? bytes = a.Value.TryGetProperty("file:size", out var s) && s.TryGetInt64(out var b) ? b : null;
                return (href, bytes);
            }
        }
        return null;
    }
}
