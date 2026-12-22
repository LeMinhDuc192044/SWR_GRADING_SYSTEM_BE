using Application.Interfaces;
using ClosedXML.Excel;

namespace Application.Services;

/// <summary>
/// Reads a question-level failing criteria workbook. The header row can sit below title rows, so the
/// parser scans for the row that holds the ID, Area, Failing condition and Result columns.
/// </summary>
public sealed class FailingRubricExcelParser : IFailingRubricExcelParser
{
    private static readonly HashSet<string> CodeHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "code", "criteria id"
    };

    private static readonly HashSet<string> AreaHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "section"
    };

    private static readonly HashSet<string> DescriptionHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "failing condition", "failing description", "condition"
    };

    private static readonly HashSet<string> ConsequenceHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "result", "consequence"
    };

    public IReadOnlyList<FailingCriteriaRow> Read(Stream stream)
    {
        if (stream.CanSeek) stream.Position = 0;

        XLWorkbook workbook;
        try
        {
            workbook = new XLWorkbook(stream);
        }
        catch (Exception exception)
        {
            throw new InvalidDataException("The file is not a valid Excel (.xlsx) workbook.", exception);
        }

        using (workbook)
        {
            var worksheet = workbook.Worksheets.FirstOrDefault()
                ?? throw new InvalidDataException("The workbook has no worksheet.");
            var range = worksheet.RangeUsed()
                ?? throw new InvalidDataException("The worksheet is empty.");

            var lastRow = range.LastRow().RowNumber();
            var lastColumn = range.LastColumn().ColumnNumber();

            var headerRow = 0;
            var codeColumn = 0;
            var areaColumn = 0;
            var descriptionColumn = 0;
            var consequenceColumn = 0;

            for (var row = 1; row <= lastRow && headerRow == 0; row++)
            {
                var foundCode = 0;
                var foundArea = 0;
                var foundDescription = 0;
                var foundConsequence = 0;

                for (var column = 1; column <= lastColumn; column++)
                {
                    var text = CellText(worksheet.Cell(row, column));
                    if (foundCode == 0 && CodeHeaders.Contains(text)) foundCode = column;
                    else if (foundArea == 0 && AreaHeaders.Contains(text)) foundArea = column;
                    else if (foundDescription == 0 && DescriptionHeaders.Contains(text)) foundDescription = column;
                    else if (foundConsequence == 0 && ConsequenceHeaders.Contains(text)) foundConsequence = column;
                }

                if (foundCode > 0 && foundArea > 0 && foundDescription > 0 && foundConsequence > 0)
                {
                    headerRow = row;
                    codeColumn = foundCode;
                    areaColumn = foundArea;
                    descriptionColumn = foundDescription;
                    consequenceColumn = foundConsequence;
                }
            }

            if (headerRow == 0)
                throw new InvalidDataException(
                    "The Excel file must have a header row with: ID, Area, Failing condition, Result.");

            var criteria = new List<FailingCriteriaRow>();
            for (var row = headerRow + 1; row <= lastRow; row++)
            {
                var code = CellText(worksheet.Cell(row, codeColumn));
                var area = CellText(worksheet.Cell(row, areaColumn));
                var description = CellText(worksheet.Cell(row, descriptionColumn));
                var consequence = CellText(worksheet.Cell(row, consequenceColumn));

                if (code.Length == 0 && area.Length == 0 && description.Length == 0 && consequence.Length == 0)
                    continue;

                if (code.Length == 0 || area.Length == 0 || description.Length == 0 || consequence.Length == 0)
                    throw new InvalidDataException(
                        $"Row {row} must have an ID, Area, Failing condition and Result.");

                if (code.Length > 50)
                    throw new InvalidDataException($"Row {row}: ID must be 50 characters or fewer.");
                if (area.Length > 255)
                    throw new InvalidDataException($"Row {row}: Area must be 255 characters or fewer.");

                criteria.Add(new FailingCriteriaRow(code, area, description, consequence));
            }

            if (criteria.Count == 0)
                throw new InvalidDataException("The Excel file has no failing criteria rows.");

            return criteria;
        }
    }

    private static string CellText(IXLCell cell) => cell.GetString().Trim();
}
