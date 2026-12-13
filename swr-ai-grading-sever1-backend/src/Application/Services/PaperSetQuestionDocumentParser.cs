using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Application.Common;
using Application.DTOs.PaperSets;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using IronOcr;

namespace Application.Services;

public static partial class PaperSetQuestionDocumentParser
{
    /// <summary>
    /// Parses a .docx question paper and also returns the shared context written before the first
    /// question (the scenario the questions refer to).
    /// </summary>
    public static Result<ParsedQuestionDocument> ParseDocument(MaterialFileUpload file)
    {
        if (!string.Equals(Path.GetExtension(file.FileName), ".docx", StringComparison.OrdinalIgnoreCase))
            return Result<ParsedQuestionDocument>.Failure("The question file must be a .docx Word document.", "INVALID_QUESTION_DOCUMENT");

        try
        {
            if (file.Content.CanSeek) file.Content.Position = 0;
            using var document = WordprocessingDocument.Open(file.Content, false);
            var paragraphs = document.MainDocumentPart?.Document.Body?.Descendants<Paragraph>()
                .Select(paragraph => string.Concat(paragraph.Descendants<Text>().Select(text => text.Text)).Trim())
                .Where(text => text.Length > 0)
                .ToList() ?? [];

            return BuildDocument(
                paragraphs,
                "The question document does not contain any headings such as 'Question 1' or 'C\u00e2u 1'.");
        }
        catch (Exception ex) when (ex is OpenXmlPackageException or InvalidDataException or FileFormatException)
        {
            return Result<ParsedQuestionDocument>.Failure("The question document is not a valid .docx file.", "INVALID_QUESTION_DOCUMENT");
        }
        finally
        {
            if (file.Content.CanSeek) file.Content.Position = 0;
        }
    }

    public static Result<IReadOnlyList<CreateQuestionInput>> Parse(MaterialFileUpload file)
    {
        var result = ParseDocument(file);
        return result.IsSuccess
            ? Result<IReadOnlyList<CreateQuestionInput>>.Success(result.Data!.Questions)
            : Result<IReadOnlyList<CreateQuestionInput>>.Failure(result.Error!, result.ErrorCode);
    }

    /// <summary>OCR variant of <see cref="ParseDocument"/> for scanned or image question papers.</summary>
    public static Result<ParsedQuestionDocument> ParseOcrDocument(MaterialFileUpload file)
    {
        try
        {
            if (file.Content.CanSeek) file.Content.Position = 0;
            using var memory = new MemoryStream();
            file.Content.CopyTo(memory);
            var ocr = new IronTesseract();
            using var input = new OcrInput();
            input.LoadImage(memory.ToArray());
            var result = ocr.Read(input);
            return ParseTextDocument(result.Text);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException)
        {
            return Result<ParsedQuestionDocument>.Failure("The question file could not be processed with OCR.", "OCR_FAILED");
        }
        finally
        {
            if (file.Content.CanSeek) file.Content.Position = 0;
        }
    }

    public static Result<IReadOnlyList<CreateQuestionInput>> ParseOcr(MaterialFileUpload file)
    {
        var result = ParseOcrDocument(file);
        return result.IsSuccess
            ? Result<IReadOnlyList<CreateQuestionInput>>.Success(result.Data!.Questions)
            : Result<IReadOnlyList<CreateQuestionInput>>.Failure(result.Error!, result.ErrorCode);
    }

    public static Result<IReadOnlyList<CreateQuestionInput>> ParseText(string text)
    {
        var result = ParseTextDocument(text);
        return result.IsSuccess
            ? Result<IReadOnlyList<CreateQuestionInput>>.Success(result.Data!.Questions)
            : Result<IReadOnlyList<CreateQuestionInput>>.Failure(result.Error!, result.ErrorCode);
    }

    public static Result<ParsedQuestionDocument> ParseTextDocument(string text)
    {
        var paragraphs = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim())
            .Where(value => value.Length > 0)
            .ToList();

        return BuildDocument(paragraphs, "The OCR text does not contain headings such as 'Question 1'.");
    }

    private static Result<ParsedQuestionDocument> BuildDocument(
        IReadOnlyList<string> paragraphs, string emptyError)
    {
        var questions = new List<CreateQuestionInput>();
        var contextLines = new List<string>();
        QuestionBlock? current = null;
        var beforeFirstQuestion = true;

        foreach (var paragraph in paragraphs)
        {
            var match = QuestionHeaderRegex().Match(paragraph);
            if (match.Success)
            {
                AddQuestion(questions, current);
                beforeFirstQuestion = false;

                var qNumStr = match.Groups["number"].Value;
                int.TryParse(qNumStr, out var qNum);
                var rawPoint = match.Groups["point"].Value;
                var subtitle = match.Groups["content"].Value.Trim();
                var title = string.IsNullOrWhiteSpace(subtitle)
                    ? $"Question {qNumStr}"
                    : $"Question {qNumStr}: {subtitle}";

                current = new QuestionBlock(
                    qNum,
                    title,
                    ParsePoint(rawPoint),
                    subtitle);
                continue;
            }

            if (beforeFirstQuestion)
            {
                // Everything before the first question belongs to the paper set description, not
                // to a single question, so it is collected separately.
                if (!IsPageMarker(paragraph))
                    contextLines.Add(paragraph);
                continue;
            }

            if (current is not null)
            {
                current.Content.AppendLine(paragraph);
            }
        }

        AddQuestion(questions, current);
        if (questions.Count == 0)
            return Result<ParsedQuestionDocument>.Failure(emptyError, "NO_QUESTIONS_FOUND");

        var context = string.Join('\n', contextLines).Trim();
        return Result<ParsedQuestionDocument>.Success(new ParsedQuestionDocument
        {
            Questions = questions,
            Context = context.Length == 0 ? null : context
        });
    }

    // Page footers such as "Page 1 | 1" are not part of the scenario text.
    private static bool IsPageMarker(string paragraph) =>
        Regex.IsMatch(paragraph, @"^(?:page|trang)\s*\d+", RegexOptions.IgnoreCase) ||
        Regex.IsMatch(paragraph, @"^\d+\s*/\s*\d+$");

    private static void AddQuestion(List<CreateQuestionInput> questions, QuestionBlock? question)
    {
        if (question is null || question.Content.Length == 0) return;
        var fullText = $"{question.Title} {question.Content}";
        questions.Add(new CreateQuestionInput
        {
            QuestionNumber = question.Number,
            Title = question.Title,
            Content = question.Content.ToString().Trim(),
            Point = question.Point,
            DetectedDiagramType = DetectDiagramType(fullText)
        });
    }

    public static string? DetectDiagramType(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var lower = text.ToLowerInvariant();
        if (lower.Contains("context diagram") || lower.Contains("ng\u1eef c\u1ea3nh")) return "Context Diagram";
        if (lower.Contains("use case") || lower.Contains("usecase")) return "Use Case Diagram";
        if (lower.Contains("erd") || lower.Contains("entity-relationship") || lower.Contains("th\u1ef1c th\u1ec3 li\u00ean k\u1ebft")) return "ERD";
        if (lower.Contains("swimlane") || lower.Contains("ph\u00e2n l\u00e0n") || lower.Contains("activity")) return "Swimlane Diagram";
        if (lower.Contains("dfd") || lower.Contains("data flow")) return "DFD";
        if (lower.Contains("dialog map") || lower.Contains("h\u1ed9i tho\u1ea1i")) return "Dialog Map";
        return null;
    }

    private static decimal ParsePoint(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0;
        value = value.Trim().Replace(',', '.');
        return decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var point) ? point : 0;
    }

    [GeneratedRegex(@"^(?:Question|C\u00e2u)\s+(?<number>\d+)\s*(?:\((?<point>[\d.,]+)\s*(?:points?|pts?|\u0111i\u1ec3m|\u0111)\))?\s*[:\-\u2013\u2014]?\s*(?<content>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex QuestionHeaderRegex();

    private sealed class QuestionBlock(int number, string title, decimal point, string initialContent)
    {
        public int Number { get; } = number;
        public string Title { get; } = title;
        public decimal Point { get; } = point;
        public StringBuilder Content { get; } = new(initialContent);
    }
}