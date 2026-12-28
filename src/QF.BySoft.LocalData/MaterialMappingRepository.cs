using System;
using System.Collections.Generic;
using System.Linq;
using QF.BySoft.Entities.Repositories;

namespace QF.BySoft.LocalData;

public class MaterialMappingRepository(ExcelWorkbookReader workbooks) : IMaterialMappingRepository
{
    private const string FileName = "MaterialMapping.xlsx";

    public string GetMaterialCodeFromArticle(string materialId)
    {
        return workbooks.Find(FileName, materialId);
    }

    /// <summary>
    ///     The first row that shares the most keywords. Columns: material group, keywords, BySoft material
    /// </summary>
    public string GetMaterialCodeFromKeywords(IEnumerable<string> keywords)
    {
        var wanted = keywords.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return workbooks.ReadRows(FileName).Skip(1)
            .Where(row => row.All(cell => !string.IsNullOrWhiteSpace(cell)))
            .Select(row => (Material: row[2], Shared: row[1]
                .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count(wanted.Contains)))
            .Where(x => x.Shared > 0)
            .OrderByDescending(x => x.Shared)
            .FirstOrDefault().Material ?? string.Empty;
    }
}
