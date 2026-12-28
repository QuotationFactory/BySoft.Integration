using System;
using System.Linq;
using QF.BySoft.Entities.Repositories;

namespace QF.BySoft.LocalData;

public class WorkingStepResourceMappingRepository(ExcelWorkbookReader workbooks) : IWorkingStepResourceMappingRepository
{
    /// <summary>
    ///     A row for this resource goes before a row without resource. Columns: working step, resource, custom code
    /// </summary>
    public string GetCustomWorkingStepCode(string workingStepType, string resourceId)
    {
        var rows = workbooks.ReadRows("WorkingStepResourceMapping.xlsx").Skip(1)
            .Select(row => (Step: row[0].Trim(), Resource: row[1].Trim(), Code: row[2].Trim()))
            .Where(row => row.Code.Length > 0 && row.Step.Equals(workingStepType, StringComparison.OrdinalIgnoreCase))
            .ToList();

        return rows.FirstOrDefault(row => row.Resource.Equals(resourceId, StringComparison.OrdinalIgnoreCase)).Code
               ?? rows.FirstOrDefault(row => row.Resource.Length == 0).Code
               ?? string.Empty;
    }
}
