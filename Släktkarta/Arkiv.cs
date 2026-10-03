using System.Text;
using System.Text.RegularExpressions;

namespace Släktkarta;

// Riksarkivets volymreferenser ur GEDCOM-NOTE, t.ex:
// "Vibyggerå kyrkoarkiv, Födelse- och dopböcker, SE/HLA/1010224/C/9 (1918-1949), bildid: 00178903_00071, sida 67"
// Bildhämtning sker via Riksarkivets IIIF-API (lbiiif.riksarkivet.se). Viktigt: utropstecknet
// i "arkis!..." måste URL-kodas till %21, annars svarar servern 403.
public sealed record ArkivRef(
    string PersonId,
    string PersonNamn,
    string Gren,
    string Arkiv,      // "Vibyggerå kyrkoarkiv"
    string Serie,      // "Födelse- och dopböcker"
    string Signum,     // "SE/HLA/1010224/C/9 (1918-1949)"
    string Bildid,     // "00178903_00071" (volym 8 tecken + sidlöpnummer)
    string Sida,       // "67"
    string BildvisningUrl);

public static class Arkiv
{
    // En NOTE kan innehålla flera referenser (NOTE + CONT-rader), plocka alla bildid-förekomster.
    static readonly Regex RefRegex = new(
        @"(?<arkiv>[^,\n]+?),\s*(?<serie>.+?),\s*(?<signum>SE/[A-Z]+/[\w/.\- ]+?\(\d{4}[^)]*\))\s*,?\s*bildid:\s*(?<bildid>[A-Za-z0-9]{8}(?:_\d+)?)(?:\s*,\s*sida\s*(?<sida>\d+))?",
        RegexOptions.Compiled);
    static readonly Regex PrefixJunk = new(@"^(Bio notes:\s*)?(föd\.\s*)?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static List<ArkivRef> Extract(GedcomData data)
    {
        var refs = new List<ArkivRef>();
        foreach (var p in data.Persons.Values)
        {
            var gren = Analysis.Branch4(p.Ahnentafel);
            foreach (var note in p.Notes)
            {
                foreach (Match m in RefRegex.Matches(note))
                {
                    var bildid = m.Groups["bildid"].Value;
                    var arkivNamn = PrefixJunk.Replace(m.Groups["arkiv"].Value.Trim(), "");
                    refs.Add(new ArkivRef(
                        p.Id, p.Name, gren,
                        arkivNamn,
                        m.Groups["serie"].Value.Trim(),
                        m.Groups["signum"].Value.Trim(),
                        bildid,
                        m.Groups["sida"].Value,
                        $"https://sok.riksarkivet.se/bildvisning/{bildid}"));
                }
            }
        }
        return refs;
    }

    public static void WriteCsv(List<ArkivRef> refs, string path)
    {
        string Csv(string s) =>
            s.Contains('"') || s.Contains(',') || s.Contains('\n')
                ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        var sb = new StringBuilder("person_id,person_namn,gren,arkiv,serie,signum,bildid,sida,bildvisning_url\n");
        foreach (var r in refs)
            sb.AppendLine(string.Join(",", Csv(r.PersonId), Csv(r.PersonNamn), Csv(r.Gren),
                Csv(r.Arkiv), Csv(r.Serie), Csv(r.Signum), Csv(r.Bildid), Csv(r.Sida), Csv(r.BildvisningUrl)));
        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    }

    // Hämtar en kyrkbokssida som JPG. Bredd i pixlar, default 1200 (räcker för läsning på skärm,
    // fullupplösning behövs först om man ska köra HTR/OCR).
    public static async Task<bool> DownloadPage(HttpClient http, string bildid, string destPath, int bredd = 1200)
    {
        if (File.Exists(destPath)) return true; // hämta inte om redan
        var url = $"https://lbiiif.riksarkivet.se/v2/arkis%21{bildid}/full/{bredd},/0/default.jpg";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Referrer = new Uri($"https://sok.riksarkivet.se/bildvisning/{bildid}");
        using var resp = await http.SendAsync(req);
        if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            Console.Error.WriteLine($"  {bildid}: kräver inloggning hos Riksarkivet — öppna https://sok.riksarkivet.se/bildvisning/{bildid} i webbläsaren istället");
            return false;
        }
        if (!resp.IsSuccessStatusCode)
        {
            Console.Error.WriteLine($"  FEL {bildid}: HTTP {(int)resp.StatusCode}");
            return false;
        }
        var bytes = await resp.Content.ReadAsByteArrayAsync();
        if (bytes.Length < 10_000 || !bytes.Take(3).SequenceEqual(new byte[] { 0xFF, 0xD8, 0xFF }))
        {
            Console.Error.WriteLine($"  FEL {bildid}: svaret var ingen bild");
            return false;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
        await File.WriteAllBytesAsync(destPath, bytes);
        return true;
    }

    public static HttpClient CreateHttpClient() => new(new SocketsHttpHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.All
    })
    {
        DefaultRequestHeaders =
        {
            { "User-Agent", "Mozilla/5.0 (compatible; Slaktkarta-hobbyprojekt/0.1; slaektforskning)" }
        },
        Timeout = TimeSpan.FromSeconds(60)
    };

    public static string? LantmaterietKey() =>
        Environment.GetEnvironmentVariable("LANTMATERIET_API_KEY");
}
