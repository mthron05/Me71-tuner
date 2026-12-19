using System.Text.RegularExpressions;

namespace Me71Tuner.Core.Tuning;

/// <summary>
/// Plain-language help for map names, XDF categories and the German Bosch descriptions many XDF entries carry.
/// Translations are word-for-word hints, not a full translation.
/// </summary>
public static partial class MapHelp
{
    /// <summary>English names for the Bosch function codes used as XDF category names.</summary>
    private static readonly Dictionary<string, string> FunctionNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PROKON"] = "Project configuration (which hardware the ECU expects)",
        ["GGCASR"] = "CAN signals for traction control (ASR/MSR)",
        ["ESUKA"] = "Adaptive transient fuel compensation",
        ["GGTFM"] = "Coolant temperature sensor",
        ["MDZUL"] = "Maximum permitted torque",
        ["MDWAN"] = "Torque converter load (automatic only)",
        ["MDKOG"] = "Torque coordination for overall interventions",
        ["KOS"] = "AC compressor control",
        ["KDIAG"] = "Diagnostics",
        ["ARMD"] = "Anti-judder torque intervention",
    };

    /// <summary>Common German words in Bosch ME7 descriptions, longest first when applied.</summary>
    private static readonly (string German, string English)[] Words =
    [
        ("Motortemperatur", "engine temperature"),
        ("Öltemperatur", "oil temperature"),
        ("Bedingung", "condition"),
        ("Zyklusflag", "cycle flag"),
        ("Überschreitung", "exceeded"),
        ("Dauerklopfen", "constant knock"),
        ("Klopfschutz", "knock protection"),
        ("Bankindividueller", "bank-specific"),
        ("Selektion", "selection"),
        ("Ladedruckregelung", "boost control"),
        ("Umgebungsdruck", "ambient pressure"),
        ("Drucksensor", "pressure sensor"),
        ("Fehlerpfad", "fault path"),
        ("Fehlereintrag", "fault entry"),
        ("Tastverhältnis", "duty cycle"),
        ("Regelabweichung", "control error"),
        ("Sollwert", "setpoint"),
        ("Istwert", "actual value"),
        ("Nockenwelle", "camshaft"),
        ("Einlass", "intake"),
        ("Einlaß", "intake"),
        ("Auslass", "exhaust"),
        ("Sekundärluft", "secondary air"),
        ("Bandende", "end of line"),
        ("Funktionsanforderung", "function request"),
        ("Fehlerart", "fault type"),
        ("Signalfehler", "signal fault"),
        ("Ersatzwert", "substitute value"),
        ("Plausfehler", "plausibility fault"),
        ("Tester", "tester"),
        ("Überladefehler", "overboost fault"),
        ("Leck", "leak"),
        ("vor", "before"),
        ("hinter", "after"),
        ("Kat", "catalyst"),
        ("Sonde", "sensor"),
        ("Heizung", "heater"),
        ("Endstufe", "output stage"),
        ("Errorflag", "error flag"),
        ("Fehlerflag", "error flag"),
        ("aktiv", "active"),
        ("gesperrt", "locked"),
        ("Zähler", "counter"),
        ("Anzahl", "number of"),
        ("Abgastemperaturregelung", "exhaust gas temperature control"),
        ("Abgastemperatur", "exhaust gas temperature"),
        ("Bauteileschutz", "component protection"),
        ("Drehmomentenkoordination", "torque coordination"),
        ("Drehmomentaufnahme", "torque absorbed"),
        ("Fehlererkennung", "fault detection"),
        ("Unplausibilität", "implausibility"),
        ("Konfigurationsbyte", "configuration byte"),
        ("Botschaftsfehler", "message (CAN) error"),
        ("Entprellzeit", "debounce time"),
        ("Abschaltung", "switch-off"),
        ("Zündwinkel", "ignition angle"),
        ("Zuendwinkel", "ignition angle"),
        ("Ladedrucksensor", "boost pressure sensor"),
        ("Ladedruck", "boost pressure"),
        ("Drosselklappenwinkel", "throttle plate angle"),
        ("Drosselklappe", "throttle plate"),
        ("Drosselung", "throttling"),
        ("Erkennung", "detection"),
        ("Botschaftszählers", "message counter"),
        ("Botschaftszähler", "message counter"),
        ("Berücksichtigung", "consideration"),
        ("Gesamteingriffe", "overall interventions"),
        ("Kurzzeitanteil", "short-term part"),
        ("Funktion", "function"),
        ("kleinstes", "smallest"),
        ("Größtes", "largest"),
        ("erfolgt", "takes place"),
        ("mehr", "more"),
        ("über", "via"),
        ("zur", "for the"),
        ("der", "the"),
        ("die", "the"),
        ("das", "the"),
        ("des", "of the"),
        ("im", "in the"),
        ("ab", "from"),
        ("Temperaturfühler", "temperature sensor"),
        ("Kühlmittel", "coolant"),
        ("Kennfeld", "map"),
        ("Kennlinie", "curve"),
        ("Schwelle", "threshold"),
        ("Faktor", "factor"),
        ("abhängig", "depending on"),
        ("Drehzahl", "engine speed"),
        ("Motor", "engine"),
        ("Moment", "torque"),
        ("Signal", "signal"),
        ("Startende", "end of start"),
        ("nach", "after"),
        ("bei", "at"),
        ("für", "for"),
        ("von", "of"),
        ("und", "and"),
        ("oder", "or"),
        ("mit", "with"),
        ("ohne", "without"),
        ("Zeit", "time"),
        ("Wandler", "torque converter"),
        ("Wandlers", "torque converter"),
        ("model.", "modelled"),
        ("maximal", "maximum"),
        ("minimal", "minimum"),
        ("zulässiges", "permitted"),
        ("irreversible", "permanent"),
        ("Auswahl", "selection"),
        ("Ausgabe", "output"),
        ("Fehler", "faults"),
        ("Codewort", "code word"),
        ("keine", "no"),
        ("Diagnose", "diagnosis"),
    ];

    /// <summary>A category name made readable: "PROKON: 4.20   Projektkonfiguration" -> "PROKON: Project configuration ...".</summary>
    public static string CategoryDisplayName(string category)
    {
        var collapsed = Spaces().Replace(category.Trim(), " ");
        var match = FunctionCode().Match(collapsed);
        if (match.Success && FunctionNames.TryGetValue(match.Groups[1].Value, out var english))
        {
            return $"{match.Groups[1].Value}: {english}";
        }
        return collapsed;
    }

    /// <summary>
    /// A rough English reading of a German description, or null when the text doesn't look German
    /// (no umlauts and no known German words).
    /// </summary>
    public static string? RoughTranslation(string description)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return null;
        }
        if (!GermanMarker().IsMatch(description))
        {
            return null;
        }
        var text = description;
        var hits = 0;
        foreach (var (german, english) in Words.OrderByDescending(w => w.German.Length))
        {
            var pattern = german.Length <= 4 ? $@"(?<![\p{{L}}]){Regex.Escape(german)}(?![\p{{L}}])" : Regex.Escape(german);
            var replaced = Regex.Replace(text, pattern, english, RegexOptions.IgnoreCase);
            if (!ReferenceEquals(replaced, text) && replaced != text)
            {
                hits++;
                text = replaced;
            }
        }
        return hits > 0 ? Spaces().Replace(text, " ").Trim() : null;
    }

    /// <summary>How Bosch map names are built, shown in Help.</summary>
    public const string NamingGuide =
        "How Bosch ME7 names are built\n" +
        "  KF...  Kennfeld: a 2D map (rows x columns), e.g. KFZW = ignition timing map.\n" +
        "  KL...  Kennlinie: a 1D curve, e.g. KLAF.\n" +
        "  C... / CD... / CW...  Configuration bytes and code words (switches). CD... = 0 usually turns a diagnosis off.\n" +
        "  T...   A time or a temperature, depending on the map (check the units).\n" +
        "  N...   An engine speed (rpm), e.g. NMAX = rev limit.\n" +
        "  ...2   The bank 2 or second cam-state version of a map, e.g. KFZW2.\n\n" +
        "Signal names you will see\n" +
        "  rl  relative load in %, the ECU's main load signal (100% ~ cylinder full of air at standard conditions).\n" +
        "  ps / pvdk  manifold pressure / pressure before the throttle (hPa or mbar). 1013 hPa ~ atmosphere.\n" +
        "  pu  ambient (barometric) pressure.\n" +
        "  mshfm  air mass from the MAF (kg/h).\n" +
        "  wdkba  throttle angle (%).  wped  pedal position (%).\n" +
        "  lambda  air/fuel ratio relative to stoichiometric (1.0 = 14.7:1 on gasoline; lower = richer).\n" +
        "  zw / zwout  ignition advance (degrees before top dead centre).\n" +
        "  ldtvm  N75 (boost control valve) duty cycle.\n" +
        "  LDR  boost control (Ladedruckregelung).  LDRPID  boost PID controller.\n" +
        "  BTS  component protection (enrichment to protect the exhaust and turbos).\n\n" +
        "Units\n" +
        "  hPa = mbar.  % load (rl) is not % throttle.  °KW = degrees of crankshaft rotation.\n";

    /// <summary>How ME7's torque-based structure ties the maps together, in plain words. Summarised from Bosch's
    /// SAE paper 980801 ("A New Approach to Functional and Software Structure for Engine Management Systems - BOSCH ME7",
    /// Gerhardt, Hönninger and Bischof, 1998) and mapped to ME7.1 labels.</summary>
    public const string HowMe7Works =
        "How ME7 decides what the engine does (torque-based structure)\n\n" +
        "1. Torque requests. Everything that wants to change engine output asks for a torque (or an efficiency): the driver's pedal\n" +
        "   (pedal maps such as KFPED), cruise control, idle control, the rev and speed limiters, ASR/MSR from the ABS unit,\n" +
        "   the gearbox, component protection. The torque manager picks between them with min/max rules, so the lowest limiting\n" +
        "   request wins. Driveability filters and the anti-judder function (ARMD) then smooth the result.\n\n" +
        "2. Two paths turn the torque request into actuator outputs:\n" +
        "   - Slow (air) path: the long-term torque becomes a requested cylinder charge (load, rlsol) through the inverse torque\n" +
        "     map KFMIRL, then a throttle angle from the intake manifold model and, on a turbo engine, a boost request and wastegate\n" +
        "     (N75) duty (LDRXN/KFLDHBN cap the load, LDRPID drives N75). It reacts in hundreds of milliseconds.\n" +
        "   - Fast (spark/fuel) path: short torque cuts (gear shifts, traction control) are done by retarding timing or cutting\n" +
        "     individual injectors within the next combustion, without touching the air path.\n" +
        "   In normal driving all torque comes from the air path, so timing and lambda stay at your base calibration (KFZW/KFZW2,\n" +
        "   lambda maps). If the air path delivers more than requested, the fast path pulls timing to make up the difference.\n\n" +
        "3. Physical models. Calculated values are meant to match measurable ones: the manifold model turns MAF airflow into a\n" +
        "   modelled manifold pressure (ps_w) and actual load (rl_w). That is why ps_w should sit just below real boost, and why a\n" +
        "   wrong MAF scale throws off load, fueling and boost together.\n\n" +
        "4. Mixture. A separate lambda manager combines the requests (base mixture, component protection, warm-up) into one\n" +
        "   lambda target, then fuel is calculated from the actual load.\n\n" +
        "5. Monitoring. A torque monitor compares the calculated torque (mibas) with the allowed torque (miszul) and cuts timing,\n" +
        "   then fuel, if it is exceeded.\n\n" +
        "What this means when tuning\n" +
        "  - KFMIRL and KFMIOP are inverses of each other: keep them consistent (the app's linked maps do this), or the requested load\n" +
        "    and the calculated torque disagree and torque monitoring or the fast path pulls timing.\n" +
        "  - More boost comes from a higher requested load (KFMIRL, LDRXN, KFLDHBN), not from the boost PID maps; the PID only follows it.\n" +
        "  - Timing pulled without knock usually means the torque structure is limiting (see the log checks).\n\n" +
        "Source: Bosch, SAE paper 980801 (1998), summarised in the app's own words.\n";

    private static readonly Dictionary<string, string> StructureNotes = new(StringComparer.Ordinal)
    {
        ["KFMIRL"] = "Torque structure: KFMIRL is the inverse torque map that turns the torque request into requested load (slow air path). Keep KFMIOP its inverse.",
        ["KFMIOP"] = "Torque structure: KFMIOP turns load back into optimum torque; it must stay the inverse of KFMIRL or torque monitoring and timing reacts.",
        ["KFZWOP"] = "Torque structure: KFZWOP is the optimum timing the torque model assumes; the gap between it and actual timing is how the fast path cuts torque.",
        ["KFZWOP2"] = "Torque structure: KFZWOP2 is the optimum timing the torque model assumes (second cam state).",
        ["LDRXN"] = "Torque structure: the air path's load request is capped here before it becomes a boost request.",
        ["KFLDHBN"] = "Torque structure: caps the air path's load request by compressor pressure ratio.",
        ["KFDMDARO"] = "Torque structure: part of the anti-judder (ARMD) driveability filtering applied after the torque manager.",
        ["KFMIZUFIL"] = "Torque structure: allowed torque margin for the torque monitor (mibas vs miszul).",
    };

    /// <summary>A one-line note on where a map sits in ME7's torque structure, or null.</summary>
    public static string? StructureNote(string title)
    {
        foreach (var c in FunctionSheet.Candidates(title))
        {
            if (StructureNotes.TryGetValue(c, out var note))
            {
                return note;
            }
        }
        return null;
    }

    /// <summary>The usual order of work, shown in Help.</summary>
    public const string GettingStarted =
        "1. Open your stock file and its XDF (File > Open, or Ctrl+O). The app checks the stock checksums.\n" +
        "2. Enter your car's modifications on the Car setup page (injectors, MAF, MAP sensor, throttle body, load axis,\n" +
        "   deletes, switches) and Apply. Save it as a car setup file to reuse it on another file.\n" +
        "3. Edit maps. Every map in your XDF is sorted into its area (boost, fueling, timing...). Core tuning maps are\n" +
        "   starred and listed first in each area; tick \"★ only\" to hide the rest. Use Find map to search by name or by what it does.\n" +
        "   Bold = changed from stock. Grey = can't be edited (the reason is in its tooltip).\n" +
        "4. Read the safety checks under the map. Errors block saving; warnings need the tick box.\n" +
        "5. Save a new file (File > Save, or Ctrl+S). Checksums are corrected and verified with the built-in ME7Sum.\n" +
        "   Your stock file is never changed.\n" +
        "6. Flash it (ECU > Flash ECU). The app reads the ECU's ID first and shows any mismatch before writing.\n" +
        "7. Log a few pulls (Logging > Logs and suggestions), review the findings and any suggested edits, and repeat.\n\n" +
        "Tips\n" +
        "  - Save a profile (File > Save profile) before big changes, so you can go back.\n" +
        "  - Type straight into a cell, or select several cells and use Tools > Scale selected map by %.\n" +
        "  - Tools > Revert selected map to stock undoes all edits to one map.\n" +
        "  - Maps outside the core list are shown exactly as your XDF defines them. Change them only when you know what they do;\n" +
        "    any change to them is listed in the safety checks so you can double-check it.\n";

    /// <summary>Umlauts, ß, or common German function words: only then is a description treated as German.</summary>
    [GeneratedRegex(@"[äöüÄÖÜß]|(?<![\p{L}])(für|und|bei|nach|der|die|das|des|zur|mit|keine|ab|im|von)(?![\p{L}])", RegexOptions.IgnoreCase)]
    private static partial Regex GermanMarker();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^([A-Z]{2,8})\s*:")]
    private static partial Regex FunctionCode();
}
