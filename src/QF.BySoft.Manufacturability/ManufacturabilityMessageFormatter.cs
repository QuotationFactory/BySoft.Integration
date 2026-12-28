using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using QF.BySoft.Entities;

namespace QF.BySoft.Manufacturability;

public enum CheckArea
{
    Geometry,
    Cutting,
    Bending
}

/// <summary>
///     The sentences QuotationFactory shows: what is wrong and what to do about it, in the language of the settings
/// </summary>
public class ManufacturabilityMessageFormatter(MessageLanguage language)
{
    private const int MaxVendorTextLength = 300;

    // The labels of Parts/CheckPart, in the two languages of the lists in docs/, and the sentence for each
    private static readonly (string LabelEn, string LabelNl, string En, string Nl)[] s_details =
    [
        ("Contours present", "Contouren aanwezig",
            "The contours of the part are not right. Check the outline of the drawing.",
            "De contouren van het onderdeel kloppen niet. Controleer de omtrek in de tekening."),
        ("Outside contours", "Uitwendige contouren",
            "The outside contour is not right. Check that the drawing has exactly one closed outline.",
            "De buitencontour klopt niet. Controleer of de tekening precies één gesloten omtrek heeft."),
        ("Texts lie outside part", "Tekst buiten deel",
            "A text lies outside the part. Remove or move it in the drawing.",
            "Er staat tekst buiten het onderdeel. Verwijder of verplaats die in de tekening."),
        ("Open contours", "Open contouren",
            "A contour is not closed. Close it in the drawing.",
            "Een contour is niet gesloten. Sluit de contour in de tekening."),
        ("Contours shorter than X mm", "Contouren korter X mm",
            "A contour is very short. Check for loose line pieces in the drawing.",
            "Een contour is erg kort. Controleer de tekening op losse lijnstukjes."),
        ("Short segmentation", "Korte segmentering",
            "A contour consists of many short pieces. Draw it with whole lines and arcs.",
            "Een contour bestaat uit veel korte stukjes. Teken die met hele lijnen en bogen."),
        ("Overlapping contour(s)", "Overlappen contour(en)",
            "Contours overlap. Remove the double lines from the drawing.",
            "Contouren overlappen elkaar. Verwijder de dubbele lijnen uit de tekening."),

        ("Contours/texts without cutting technology", "Contouren/teksten zonder snijtechnologie",
            "A contour or text has no cutting technology. Assign it in BySoft CAM.",
            "Een contour of tekst heeft geen snijtechnologie. Wijs die toe in BySoft CAM."),
        ("Contours without tool correction", "Contouren zonder gereedschapscorrectie",
            "A contour has no tool correction. Set it in BySoft CAM.",
            "Een contour heeft geen gereedschapscorrectie. Stel die in BySoft CAM in."),
        ("Contours without machining sequence or with same machining sequence", "Contouren zonder of met dezelfde bewerkingsvolgorde",
            "The cutting order of the contours is missing or not unique. Set the order in BySoft CAM.",
            "De snijvolgorde van de contouren ontbreekt of is dubbel. Stel de volgorde in BySoft CAM in."),
        ("Lead-ins/lead-outs intersects contours", "Aan-/eindsnede snijden contouren",
            "A lead-in or lead-out crosses a contour. Move it in BySoft CAM.",
            "Een aansnijding of uitloop kruist een contour. Verplaats die in BySoft CAM."),
        ("Reverse segment side for lead-ins/lead-outs", "Aan-/afsnijding segmentzijde invers",
            "A lead-in or lead-out is on the wrong side of the contour. Change the side in BySoft CAM.",
            "Een aansnijding of uitloop zit aan de verkeerde kant van de contour. Wissel de kant in BySoft CAM."),
        ("Risk of collision", "Botsingsgevaar",
            "The cutting head can collide. Check the cutting order in BySoft CAM.",
            "De snijkop kan botsen. Controleer de snijvolgorde in BySoft CAM."),
        ("Cutting parameter set", "Snijparameter ingesteld",
            "The cutting parameters need attention. Check material, thickness and cutting machine.",
            "De snijparameters vragen aandacht. Controleer materiaal, dikte en snijmachine."),

        ("Bend lines that do not end on contour", "Niet op contour eindigende buiglijnen",
            "A bend line does not end on the contour. Extend the bend line to the edge of the part.",
            "Een buiglijn eindigt niet op de contour. Trek de buiglijn door tot de rand van het onderdeel."),
        ("Overlapping bend zones", "Overlappende buigzones",
            "Two bends are too close to each other. Put them further apart.",
            "Twee zettingen liggen te dicht bij elkaar. Zet ze verder uit elkaar."),
        ("Contours in entry zone", "Contouren in inloopzone",
            "A hole or cutout is too close to a bend. Move it away from the bend line.",
            "Een gat of uitsparing zit te dicht bij een zetting. Zet die verder van de buiglijn."),
        ("Violations of minimum side length", "Inbreuk op de minimale beenlengte",
            "A flange is too short to bend. Make the flange longer or choose other tools.",
            "Een flens is te kort om te zetten. Maak de flens langer of kies ander gereedschap."),
        ("Bending sequence", "Buigvolgorde",
            "BySoft finds no possible bending order. Change the bends or set the order in BySoft CAM.",
            "BySoft vindt geen mogelijke zetvolgorde. Pas de zettingen aan of stel de volgorde in BySoft CAM in."),
        ("Tool setup plan", "Instellingsschema",
            "BySoft finds no tool setup for the bends. Choose the tools in BySoft CAM.",
            "BySoft vindt geen gereedschapsopstelling voor de zettingen. Kies het gereedschap in BySoft CAM."),
        ("Backgauges", "Aanslagen",
            "The part cannot be put against the backgauges. Set the backgauges in BySoft CAM.",
            "Het onderdeel kan niet tegen de aanslagen. Stel de aanslagen in BySoft CAM in."),
        ("Angle measurement system", "Hoekmeetsysteem",
            "The angle measurement does not fit this part. Check its settings in BySoft CAM.",
            "De hoekmeting past niet bij dit onderdeel. Controleer de instelling in BySoft CAM."),
        ("Automatically calculated bend data", "Automatisch berekende buiggegevens",
            "BySoft cannot calculate the bend data. Check material, thickness, radius and bending machine.",
            "BySoft kan de buiggegevens niet berekenen. Controleer materiaal, dikte, radius en kantbank.")
    ];

    private static readonly Dictionary<string, (string En, string Nl)> s_byLabel = s_details
        .SelectMany(x => new[] { (Label: x.LabelEn, x.En, x.Nl), (Label: x.LabelNl, x.En, x.Nl) })
        .ToDictionary(x => Normalize(x.Label), x => (x.En, x.Nl), StringComparer.OrdinalIgnoreCase);

    public string Detail(CheckArea area, string? description)
    {
        var label = Clean(description);
        return s_byLabel.TryGetValue(Normalize(label), out var known)
            ? $"{Text(known.En, known.Nl)} (BySoft: {label})"
            : Text($"BySoft reports '{label}' for the {Name(area)}. Check this in BySoft CAM.",
                $"BySoft meldt '{label}' bij {Name(area)}. Controleer dit in BySoft CAM.");
    }

    public string TechnologyFailed(CheckArea area, string? message)
    {
        return Text($"BySoft cannot calculate the {Name(area)} of this part: {Reason(message)} Change the part or its settings in BySoft CAM and check again.",
            $"BySoft kan het {Name(area)} van dit onderdeel niet berekenen: {Reason(message)} Pas het onderdeel of de instellingen in BySoft CAM aan en controleer opnieuw.");
    }

    public string TechnologyWarning(CheckArea area, string? message)
    {
        return Text($"BySoft has a remark about the {Name(area)} of this part: {Reason(message)} Check this in BySoft CAM.",
            $"BySoft heeft een opmerking over het {Name(area)} van dit onderdeel: {Reason(message)} Controleer dit in BySoft CAM.");
    }

    public string Manufacturable(string partName, bool hasRemarks)
    {
        return hasRemarks
            ? Text($"BySoft check OK, with remarks: part {partName} can be made.", $"BySoft-controle OK, met opmerkingen: onderdeel {partName} is maakbaar.")
            : Text($"BySoft check OK: part {partName} can be made.", $"BySoft-controle OK: onderdeel {partName} is maakbaar.");
    }

    public string RefusedWithoutReason()
    {
        return Text("BySoft refuses this part without a reason. Open the part in BySoft CAM to see what is wrong.",
            "BySoft keurt dit onderdeel af zonder reden. Open het onderdeel in BySoft CAM om te zien wat er mis is.");
    }

    public string UnknownState(string? state)
    {
        return Text($"BySoft gave no known check result ('{Clean(state)}'). Check the part in BySoft CAM.",
            $"BySoft gaf geen bekend controleresultaat ('{Clean(state)}'). Controleer het onderdeel in BySoft CAM.");
    }

    public string PartReady(string partName)
    {
        return Text($"Part {partName} is in BySoft.", $"Onderdeel {partName} staat in BySoft.");
    }

    public string TechnologyReady()
    {
        return Text("BySoft has calculated cutting and bending.", "BySoft heeft snijden en zetten berekend.");
    }

    public string Problem(ManufacturabilityException exception)
    {
        var (en, nl) = GetProblemTexts(exception.Problem);
        return string.Format(Text(en, nl), exception.Details.Select(object (x) => Clean(x)).ToArray());
    }

    private static (string En, string Nl) GetProblemTexts(ManufacturabilityProblem problem)
    {
        return problem switch
        {
            ManufacturabilityProblem.MaterialNotSet => (
                "The part has no material. Choose a material in QuotationFactory and check again.",
                "Het onderdeel heeft geen materiaal. Kies een materiaal in QuotationFactory en controleer opnieuw."),
            ManufacturabilityProblem.MaterialNotMapped => (
                "Material '{0}' is not linked to a BySoft material. Add it to MaterialMapping.xlsx and check again.",
                "Materiaal '{0}' is niet gekoppeld aan een BySoft-materiaal. Voeg het toe aan MaterialMapping.xlsx en controleer opnieuw."),
            ManufacturabilityProblem.ThicknessNotSet => (
                "The material of the part has no thickness. Choose a material with a thickness in QuotationFactory and check again.",
                "Het materiaal van het onderdeel heeft geen dikte. Kies in QuotationFactory een materiaal met een dikte en controleer opnieuw."),
            ManufacturabilityProblem.CuttingMachineNotSet => (
                "The part has no cutting machine. Choose one in QuotationFactory and check again.",
                "Het onderdeel heeft geen snijmachine. Kies die in QuotationFactory en controleer opnieuw."),
            ManufacturabilityProblem.BendingMachineNotSet => (
                "The part has no bending machine. Choose one in QuotationFactory and check again.",
                "Het onderdeel heeft geen kantbank. Kies die in QuotationFactory en controleer opnieuw."),
            ManufacturabilityProblem.MachineNotMapped => (
                "Machine '{0}' is not linked to a BySoft machine. Add it to MachineMapping.xlsx and check again.",
                "Machine '{0}' is niet gekoppeld aan een BySoft-machine. Voeg die toe aan MachineMapping.xlsx en controleer opnieuw."),
            ManufacturabilityProblem.PartNameNotUsable => (
                "The part name gives file name '{0}', which is empty or too long. Change the part name in QuotationFactory and check again.",
                "De onderdeelnaam geeft bestandsnaam '{0}', en die is leeg of te lang. Pas de naam in QuotationFactory aan en controleer opnieuw."),
            ManufacturabilityProblem.PartWithoutKey => (
                "Part {0} already exists in BySoft and has no key of this check. Nothing is changed. Remove or rename {1} in BySoft and check again.",
                "Onderdeel {0} bestaat al in BySoft en heeft geen sleutel van deze controle. Er is niets gewijzigd. Verwijder of hernoem {1} in BySoft en controleer opnieuw."),
            ManufacturabilityProblem.PartOfAnotherProject => (
                "Part {0} already exists in BySoft and belongs to another project ({1}). Rename the part in QuotationFactory and check again.",
                "Onderdeel {0} bestaat al in BySoft en hoort bij een ander project ({1}). Hernoem het onderdeel in QuotationFactory en controleer opnieuw."),
            ManufacturabilityProblem.PartNotUnique => (
                "BySoft has {1} parts with name {0}. Keep one of them and check again: {2}",
                "BySoft heeft {1} onderdelen met naam {0}. Laat er één staan en controleer opnieuw: {2}"),
            ManufacturabilityProblem.DrawingNotAvailable => (
                "The drawing could not be downloaded from QuotationFactory ({0}). Start the check again.",
                "De tekening kon niet worden opgehaald uit QuotationFactory ({0}). Start de controle opnieuw."),
            ManufacturabilityProblem.PartNotImported => (
                "BySoft did not import part {0}. Open the drawing in BySoft CAM to see why, and check again.",
                "BySoft heeft onderdeel {0} niet geïmporteerd. Open de tekening in BySoft CAM om te zien waarom, en controleer opnieuw."),
            ManufacturabilityProblem.WorkbookNotFound => (
                "Mapping file {0} is missing on the server of the BySoft check. Put it in the Data folder and check again.",
                "Koppelbestand {0} ontbreekt op de server van de BySoft-controle. Zet het in de map Data en controleer opnieuw."),
            ManufacturabilityProblem.UnitNotSupported => (
                "The BySoft check has an unknown unit '{0}'. Set MachineUnitOfMeasurement to mm or inch.",
                "De BySoft-controle heeft een onbekende eenheid '{0}'. Zet MachineUnitOfMeasurement op mm of inch."),
            ManufacturabilityProblem.BySoftNotReachable => (
                "BySoft cannot be reached. Check that the BySoft CAM API is running and check again.",
                "BySoft is niet bereikbaar. Controleer of de BySoft CAM API draait en controleer opnieuw."),
            ManufacturabilityProblem.BySoftTimeout => (
                "BySoft gave no answer in time ({0}). Check whether BySoft is busy and check again.",
                "BySoft gaf niet op tijd antwoord ({0}). Kijk of BySoft bezig is en controleer opnieuw."),
            ManufacturabilityProblem.BySoftCallFailed => (
                "BySoft could not carry out step {0} ({1}). Check the part in BySoft CAM and check again.",
                "BySoft kon stap {0} niet uitvoeren ({1}). Bekijk het onderdeel in BySoft CAM en controleer opnieuw."),
            _ => (
                "The check stopped because of an unexpected fault. Check again; the log of the BySoft check has the details.",
                "De controle stopte door een onverwachte fout. Controleer opnieuw; de details staan in het logboek van de BySoft-controle.")
        };
    }

    private string Text(string en, string nl) => language == MessageLanguage.Nl ? nl : en;

    private string Name(CheckArea area)
    {
        return area switch
        {
            CheckArea.Cutting => Text("cutting", "snijden"),
            CheckArea.Bending => Text("bending", "zetten"),
            _ => Text("geometry", "de geometrie")
        };
    }

    private string Reason(string? message)
    {
        var reason = Clean(message);
        return reason.Length > 0 ? $"'{reason.TrimEnd('.')}'." : Text("no reason given.", "geen reden opgegeven.");
    }

    /// <summary>
    ///     The first line of a text of BySoft, without exception names, stack trace and signed addresses
    /// </summary>
    private static string Clean(string? text)
    {
        var line = text?.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? string.Empty;
        line = Regex.Replace(line, @"\s+(--->|at [\w.<>`+\[\]]+\().*$", "");
        line = Regex.Replace(line, @"\b[\w.]+(Exception|Error)( \(0x[0-9A-Fa-f]+\))?: ", "");
        line = Regex.Replace(line, @"(https?://[^\s?'""]+)\?[^\s'""]*", "$1");
        return line.Length > MaxVendorTextLength ? $"{line[..MaxVendorTextLength]}…" : line;
    }

    // The label for short contours holds the length that is set in BySoft
    private static string Normalize(string label) => Regex.Replace(label, @"\d+([.,]\d+)?", "X");
}
