namespace ObdLogger;

/// <summary>What to look at first for a stored fault code or a failed self-test: the cheap and likely before the expensive.</summary>
public static class Advice
{
    const string Ignition = "Nejdřív svíčka, kabel ke svíčce a cívka, potom vstřikovač. Když vynechává jen na LPG, tak plynový vstřikovač.";
    const string Catalyst = "Nekupuj hned katalyzátor. Nejdřív vyřeš vynechávání a těsnost výfuku, potom porovnej obě sondy.";
    const string Lean = "Hledej falešný vzduch v sání a netěsný výfuk před sondou, potom tlak paliva.";
    const string Rich = "Zkontroluj vzduchový filtr, vstřikovače a přední sondu.";
    const string Front = "Zkontroluj konektor a kabel přední sondy a těsnost výfuku před ní, teprve potom sondu.";
    const string Rear = "Zkontroluj konektor a kabel zadní sondy, teprve potom sondu.";
    const string Tank = "Zkontroluj víčko nádrže a hadičky odvětrání. Jet se s tím dá.";
    const string Throttle = "Zkontroluj konektor klapky a jestli klapka není zanesená.";

    /// <summary>Codes as SAE J2012 numbers them; null for one that is not here.</summary>
    public static string? ForCode(string code) => code switch
    {
        "P0300" => Ignition,
        "P0301" or "P0302" or "P0303" or "P0304" => $"Vynechává válec {code[^1]}. {Ignition}",
        "P0420" or "P0421" => Catalyst,
        "P0171" => $"Směs je chudá. {Lean}",
        "P0172" => $"Směs je bohatá. {Rich}",
        "P0105" or "P0106" or "P0107" or "P0108" => "Zkontroluj konektor a hadičku snímače tlaku v sání a falešný vzduch.",
        "P0110" or "P0111" or "P0112" or "P0113" => "Zkontroluj konektor snímače teploty nasávaného vzduchu.",
        "P0115" or "P0116" or "P0117" or "P0118" => "Zkontroluj konektor snímače teploty motoru a hladinu chladicí kapaliny. Do opravy sleduj, jestli se motor nepřehřívá.",
        "P0125" or "P0128" => "Motor se zahřívá pomalu. Zkontroluj termostat a hladinu chladicí kapaliny.",
        "P0120" or "P0121" or "P0122" or "P0123" or "P0220" or "P0221" or "P0222" or "P0223" or "P2135" => Throttle,
        "P0130" or "P0131" or "P0132" or "P0133" or "P0134" or "P0135" => Front,
        "P0136" or "P0137" or "P0138" or "P0139" or "P0140" or "P0141" => Rear,
        "P0201" or "P0202" or "P0203" or "P0204" => $"Zkontroluj konektor a kabel vstřikovače válce {code[^1]}.",
        "P0325" or "P0326" or "P0327" or "P0328" => "Zkontroluj konektor a utažení snímače klepání.",
        "P0335" or "P0336" => "Zkontroluj konektor a čistotu snímače otáček. Motor kvůli němu může zhasnout nebo nenastartovat.",
        "P0340" or "P0341" => "Zkontroluj konektor snímače vačky a nastavení rozvodů.",
        "P0350" or "P0351" or "P0352" or "P0353" or "P0354" => "Zkontroluj cívku, její konektor a kabely ke svíčkám.",
        "P0440" or "P0441" or "P0442" or "P0443" or "P0444" or "P0445" or "P0455" or "P0456" => Tank,
        "P0480" or "P0481" => "Zkontroluj ventilátor chladiče, jeho pojistku a relé. V koloně sleduj teplotu motoru.",
        "P0500" or "P0501" => "Zkontroluj snímač rychlosti a jeho kabel.",
        "P0505" or "P0506" or "P0507" => "Zkontroluj zanesenou klapku a falešný vzduch v sání.",
        "P0560" or "P0562" or "P0563" => "Změř baterii a dobíjení, zkontroluj svorky a kostru.",
        _ => null,
    };

    /// <param name="monitor">Number of the self-test as SAE J1979 has it.</param>
    public static string? ForTest(string monitor) => monitor switch
    {
        "21" => Catalyst,
        "01" or "41" => Front,
        "02" or "42" => Rear,
        "39" or "3A" or "3B" or "3C" or "3D" => Tank,
        "81" => $"{Lean} {Rich}",
        "A1" or "A2" or "A3" or "A4" or "A5" => Ignition,
        _ => null,
    };

    public static string After(string said, string? advice) => advice is null ? said : $"{said} {advice}";
}
