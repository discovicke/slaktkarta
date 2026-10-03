using System.Text.RegularExpressions;

namespace Släktkarta;

// Minimal GEDCOM 5.5.1-läsare. Räcker för Family Echo-exporter:
// 0 @I1@ INDI / 1 NAME / 1 BIRT + 2 DATE/2 PLAC / 1 FAMC / 0 @F1@ FAM + 1 HUSB/WIFE/CHIL.
public static class GedParser
{
    static readonly Regex ZeroRegex = new(@"^0 (@(?<id>[^@]+)@)?\s*(?<tag>\w+)", RegexOptions.Compiled);

    public static GedcomData Parse(string path)
    {
        var data = new GedcomData();
        Person? curPerson = null;
        Family? curFam = null;
        string? curEvent = null;
        string curDate = "";
        string curPlac = "";
        List<string>? curNote = null; // pågående NOTE (inkl. CONT-rader)

        void FlushNote()
        {
            if (curPerson != null && curNote != null)
                curPerson.Notes.Add(string.Join("\n", curNote));
            curNote = null;
        }

        void FlushEvent()
        {
            if (curPerson != null && curEvent != null && (curDate != "" || curPlac != ""))
            {
                curPerson.Events.Add(new Event
                {
                    PersonId = curPerson.Id,
                    Type = curEvent,
                    Date = curDate,
                    PlaceRaw = curPlac
                });
            }
            curEvent = null;
            curDate = "";
            curPlac = "";
        }

        foreach (var rawLine in File.ReadLines(path))
        {
            var line = rawLine.TrimEnd('\r', '\n');
            if (line.Length < 2) continue;
            char level = line[0];

            if (level == '0')
            {
                FlushEvent();
                FlushNote();
                var m = ZeroRegex.Match(line);
                var tag = m.Groups["tag"].Value;
                var id = m.Groups["id"].Value;
                curPerson = null;
                curFam = null;
                if (tag is "INDI" or "SUBM" && id != "")
                {
                    curPerson = new Person { Id = "@" + id + "@" };
                    data.Persons[curPerson.Id] = curPerson;
                    if (data.ProbandId == "" && tag == "INDI")
                        data.ProbandId = curPerson.Id; // fallback: första personen
                }
                else if (tag == "FAM" && id != "")
                {
                    curFam = new Family { Id = "@" + id + "@" };
                    data.Families[curFam.Id] = curFam;
                }
                continue;
            }

            if (level == '1')
            {
                var rest = line[2..];
                var sp = rest.IndexOf(' ');
                var tag = sp < 0 ? rest : rest[..sp];
                var value = sp < 0 ? "" : rest[(sp + 1)..].Trim();

                if (curPerson != null && curFam == null)
                {
                    switch (tag)
                    {
                        case "NAME":
                            curPerson.Name = value.Replace("/", "").Trim();
                            break;
                        case "FAMC":
                            curPerson.Famc = value;
                            break;
                        case "FAMS":
                            curPerson.Fams.Add(value);
                            break;
                        case "BIRT":
                        case "DEAT":
                        case "MARR":
                        case "OCCU":
                        case "RESI":
                        case "CHR":
                        case "BAPM":
                        case "BURI":
                            FlushEvent();
                            curEvent = tag;
                            break;
                        default:
                            FlushEvent();
                            if (tag == "NOTE")
                                curNote = new List<string> { value };
                            else
                                FlushNote();
                            break;
                    }
                }
                else if (curFam != null)
                {
                    switch (tag)
                    {
                        case "HUSB": curFam.Husb = value; break;
                        case "WIFE": curFam.Wife = value; break;
                        case "CHIL": curFam.Children.Add(value); break;
                    }
                }
                continue;
            }

            if (level == '2' && curPerson != null)
            {
                var rest = line[2..];
                if (rest.StartsWith("CONT") && curNote != null)
                {
                    curNote.Add(rest.Length > 4 ? rest[4..].Trim() : "");
                }
                else if (curEvent != null)
                {
                    if (rest.StartsWith("DATE ")) curDate = rest["DATE ".Length..].Trim();
                    else if (rest.StartsWith("PLAC")) curPlac = rest.Length > 4 ? rest[4..].Trim() : "";
                }
            }
        }
        FlushEvent();
        FlushNote();
        return data;
    }
}
