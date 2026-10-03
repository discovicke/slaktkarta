namespace Släktkarta;

// En person i GEDCOM-filen.
public sealed class Person
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Famc { get; set; } = ""; // familj som barn
    public List<string> Fams { get; } = new();
    public List<Event> Events { get; } = new();
    public List<string> Notes { get; } = new(); // NOTE/CONT-råtext (bl.a. Riksarkivets volymreferenser)
    public int Ahnentafel { get; set; } // 0 = ej blodsband med proband
}

// En händelse med plats (BIRT/DEAT/MARR/OCCU/...).
public sealed class Event
{
    public string PersonId { get; set; } = "";
    public string Type { get; set; } = "";
    public string Date { get; set; } = "";
    public string PlaceRaw { get; set; } = "";
}

public sealed class Family
{
    public string Id { get; set; } = "";
    public string Husb { get; set; } = "";
    public string Wife { get; set; } = "";
    public List<string> Children { get; } = new();
}

public sealed class GedcomData
{
    public Dictionary<string, Person> Persons { get; } = new();
    public Dictionary<string, Family> Families { get; } = new();
    public string ProbandId { get; set; } = "";
}
