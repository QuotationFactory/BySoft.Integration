using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ClosedXML.Excel;
using QF.BySoft.Entities;

namespace QF.BySoft.LocalData;

/// <summary>
///     Reads the mapping workbooks in the Data folder beside the program. A workbook is parsed again only after it changed.
/// </summary>
public class ExcelWorkbookReader(string applicationBasePath)
{
    private const string DataDirectory = "Data";
    private const int Columns = 3;
    private readonly Dictionary<string, (DateTime ChangedAt, long Length, IReadOnlyList<string[]> Rows)> _workbooks = [];
    private readonly Lock _lock = new();

    /// <summary>
    ///     The first three columns of the first sheet as text, header row included
    /// </summary>
    public IReadOnlyList<string[]> ReadRows(string fileName)
    {
        var file = new FileInfo(Path.Combine(GetDataDirectory(), fileName));
        if (!file.Exists)
        {
            throw new ManufacturabilityException(ManufacturabilityProblem.WorkbookNotFound, fileName);
        }

        lock (_lock)
        {
            if (_workbooks.TryGetValue(fileName, out var known) && known.ChangedAt == file.LastWriteTimeUtc && known.Length == file.Length)
            {
                return known.Rows;
            }

            var rows = Parse(file.FullName);
            _workbooks[fileName] = (file.LastWriteTimeUtc, file.Length, rows);
            return rows;
        }
    }

    /// <summary>
    ///     The second column of the row whose first column is the key
    /// </summary>
    public string Find(string fileName, string key)
    {
        return string.IsNullOrWhiteSpace(key) ? string.Empty : ReadRows(fileName).FirstOrDefault(row => row[0].Trim().Equals(key.Trim(), StringComparison.OrdinalIgnoreCase))?[1] ?? string.Empty;
    }

    private string GetDataDirectory()
    {
        // Linux tells Data and data apart. A folder mounted as data goes before the Data of the program
        return Directory.EnumerateDirectories(applicationBasePath)
                   .Where(x => Path.GetFileName(x).Equals(DataDirectory, StringComparison.OrdinalIgnoreCase))
                   .Order(StringComparer.Ordinal)
                   .LastOrDefault()
               ?? Path.Combine(applicationBasePath, DataDirectory);
    }

    private static IReadOnlyList<string[]> Parse(string path)
    {
        // ReadWrite: the workbook may be open in Excel
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var workbook = new XLWorkbook(stream);
        return workbook.Worksheets.First().RangeUsed()?.Rows()
            .Select(row => Enumerable.Range(1, Columns).Select(column => row.Cell(column).GetString()).ToArray())
            .ToList() ?? [];
    }
}
