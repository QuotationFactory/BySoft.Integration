namespace QF.BySoft.Manufacturability.Models;

/// <summary>
///     Everything BySoft said about one part. A technology is null when it was not asked or when BySoft gave no answer
/// </summary>
public record BySoftCheckResult(
    string PartUri,
    UpdatePartArgs Part,
    bool HasBending,
    SetTechnologyResponse? Bending,
    SetTechnologyResponse? Cutting,
    CheckPartResponse Check);
