using System.Text.RegularExpressions;

namespace Släktkarta;

// Ahnentafel + grentilldelning + platsnormalisering.
public static class Analysis
{
    // Räkna Ahnentafel-nummer från proband. HUSB = far (2n), WIFE = mor (2n+1).
    public static void ComputeAhnentafel(GedcomData data, string probandId)
    {
        foreach (var p in data.Persons.Values) p.Ahnentafel = 0;
        if (!data.Persons.TryGetValue(probandId, out var proband)) return;
        proband.Ahnentafel = 1;
        var queue = new Queue<Person>();
        queue.Enqueue(proband);
        while (queue.Count > 0)
        {
            var p = queue.Dequeue();
            if (p.Famc == "" || !data.Families.TryGetValue(p.Famc, out var fam)) continue;
            if (fam.Husb != "" && data.Persons.TryGetValue(fam.Husb, out var father) && father.Ahnentafel == 0)
            {
                father.Ahnentafel = p.Ahnentafel * 2;
                queue.Enqueue(father);
            }
            if (fam.Wife != "" && data.Persons.TryGetValue(fam.Wife, out var mother) && mother.Ahnentafel == 0)
            {
                mother.Ahnentafel = p.Ahnentafel * 2 + 1;
                queue.Enqueue(mother);
            }
        }
    }

    // Gren för färgsättning. v1: 4 far/morföräldrar-grenar + proband/föräldrar/övrigt.
    public static string Branch4(int ahn)
    {
        return ahn switch
        {
            0 => "ovrigt",
            1 => "proband",
            2 or 3 => "foraldrar",
            _ => TopAncestor(ahn) switch
            {
                4 => "farfar",
                5 => "farmor",
                6 => "morfar",
                7 => "mormor",
                _ => "ovrigt"
            }
        };
    }

    static int TopAncestor(int ahn)
    {
        while (ahn > 7) ahn /= 2;
        return ahn;
    }

    public record NormalizedPlace(string Norm, string GardGiss, string SockenGiss, bool Osaker);

    // "Edånger, Vibyggerå?" -> norm "edånger, vibyggerå", gård "Edånger", socken "Vibyggerå", osäker=true.
    // "Båtsviken (GOCKO!), Varnum" -> gård "Båtsviken", behåller parentes-innehåll i norm-nyckel ej.
    public static NormalizedPlace Normalize(string raw)
    {
        var osaker = raw.Contains('?') || raw.Contains('!');
        var s = raw.Trim();
        s = Regex.Replace(s, @"\s+", " ");
        // Ta bort parenteser för nyckeln men behåll dem i råsträngen (finns kvar i events.csv).
        var utanParentes = Regex.Replace(s, @"\s*\(.*?\)\s*", " ").Trim();
        utanParentes = Regex.Replace(utanParentes, @"\s+", " ");
        utanParentes = utanParentes.Trim(',', '.', ' ').Replace(" ,", ",");
        var norm = utanParentes.ToLowerInvariant().TrimEnd('?', '!', '.', ' ');
        norm = Regex.Replace(norm, @"\s+", " ");

        // Dela "gård, socken". Sista delen = trolig socken.
        var delar = utanParentes.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var gard = delar.Length > 0 ? delar[0].TrimEnd('?', '!') : "";
        var socken = delar.Length > 1 ? delar[^1].TrimEnd('?', '!') : "";
        if (delar.Length == 1)
        {
            // Enbart ett namn: troligen socken/ort, ingen gård att söka på.
            socken = gard;
            gard = "";
        }
        return new NormalizedPlace(norm, gard, socken, osaker);
    }
}
