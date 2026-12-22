namespace Application.Interfaces;

public sealed record FailingCriteriaRow(
    string Code,
    string Area,
    string FailingDescription,
    string Consequence);

public interface IFailingRubricExcelParser
{
    /// <summary>Reads the failing criteria lines from a failing rubric Excel file.</summary>
    /// <exception cref="InvalidDataException">The file is not a valid workbook or has no usable criteria rows.</exception>
    IReadOnlyList<FailingCriteriaRow> Read(Stream stream);
}
