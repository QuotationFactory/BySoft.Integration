using System;
using System.Collections.Generic;

namespace QF.BySoft.Entities;

public enum MessageLanguage
{
    En,
    Nl
}

/// <summary>
///     Why a check gave no verdict. The first group is for the user to solve, the second for whoever runs the integration.
/// </summary>
public enum ManufacturabilityProblem
{
    MaterialNotSet,
    MaterialNotMapped,
    ThicknessNotSet,
    CuttingMachineNotSet,
    BendingMachineNotSet,
    MachineNotMapped,
    PartNameNotUsable,
    PartWithoutKey,
    PartOfAnotherProject,
    PartNotUnique,

    DrawingNotAvailable,
    PartNotImported,
    WorkbookNotFound,
    UnitNotSupported,
    BySoftNotReachable,
    BySoftTimeout,
    BySoftCallFailed,
    Unexpected
}

/// <summary>
///     A check that stops with a known cause. The text for the user comes from the problem and its details, never from the exception.
/// </summary>
public class ManufacturabilityException(ManufacturabilityProblem problem, Exception? innerException, params string[] details)
    : ApplicationException($"{problem}: {string.Join(", ", details)}", innerException)
{
    public ManufacturabilityException(ManufacturabilityProblem problem, params string[] details) : this(problem, null, details)
    {
    }

    public ManufacturabilityProblem Problem { get; } = problem;
    public IReadOnlyList<string> Details { get; } = details;
    public bool IsRefusal => Problem < ManufacturabilityProblem.DrawingNotAvailable;
}
