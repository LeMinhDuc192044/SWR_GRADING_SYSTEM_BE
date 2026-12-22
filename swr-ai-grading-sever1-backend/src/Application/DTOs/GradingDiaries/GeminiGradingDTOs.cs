using System.Text.Json.Serialization;
using Application.Common;
using Domain.Entities;

namespace Application.DTOs.GradingDiaries;

public sealed class CriterionScoreDto
{
    [JsonPropertyName("question_id")]
    public Guid? QuestionId { get; set; }

    [JsonPropertyName("criterion")]
    public string Criterion { get; set; } = string.Empty;

    [JsonPropertyName("max_score")]
    public decimal MaxScore { get; set; }

    [JsonPropertyName("actual_score")]
    public decimal ActualScore { get; set; }

    [JsonPropertyName("comment")]
    public string Comment { get; set; } = string.Empty;

    [JsonPropertyName("not_recognized")]
    public string? NotRecognized { get; set; }
    [JsonPropertyName("criteria_results")]
    public IReadOnlyList<CriterionResultDto> CriteriaResults { get; set; } = [];
}

public sealed class GradingResultDto
{
    [JsonPropertyName("total_score")]
    public decimal TotalScore { get; set; }

    [JsonPropertyName("criteria_scores")]
    public IReadOnlyList<CriterionScoreDto> CriteriaScores { get; set; } = [];

    [JsonPropertyName("missing_items")]
    public IReadOnlyList<string> MissingItems { get; set; } = [];

    [JsonPropertyName("overall_comment")]
    public string OverallComment { get; set; } = string.Empty;

    [JsonPropertyName("failing_criteria_results")]
    public IReadOnlyList<FailingCriteriaResultDto> FailingCriteriaResults { get; set; } = [];

    [JsonIgnore]
    public string RawAiLogJson { get; set; } = string.Empty;
}

public sealed class FailingCriteriaResultDto
{
    [JsonPropertyName("code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("area")]
    public string Area { get; set; } = string.Empty;

    [JsonPropertyName("matched")]
    public bool Matched { get; set; }

    [JsonPropertyName("comment")]
    public string Comment { get; set; } = string.Empty;
}

public sealed class GivenFileGradingContextDto
{
    public string DisplayName { get; set; } = string.Empty;
    public int Version { get; set; }
    public string Content { get; set; } = string.Empty;
    public string StudentFullName { get; set; } = string.Empty;
    public string StudentCode { get; set; } = string.Empty;
    public string ExamDate { get; set; } = string.Empty;
}

public sealed class DocxImageDto
{
    public string MimeType { get; set; } = "image/png";
    public string Base64Data { get; set; } = string.Empty;
    public string? Label { get; set; }   // tells the AI which question this image belongs to
}

public sealed class DocxExtractedContentDto
{
    public string Text { get; set; } = string.Empty;
    public List<DocxImageDto> Images { get; set; } = [];
}

public sealed class ExtractedQuestionAnswerDto
{
    [JsonPropertyName("question_id")]
    public Guid QuestionId { get; set; }

    [JsonPropertyName("extracted_text")]
    public string ExtractedText { get; set; } = string.Empty;

    [JsonPropertyName("image_indexes")]
    public List<int> ImageIndexes { get; set; } = [];
}

public sealed class ExtractedQuestionAnswersDto
{
    [JsonPropertyName("answers")]
    public List<ExtractedQuestionAnswerDto> Answers { get; set; } = [];
}

public sealed class CriterionResultDto
{
    [JsonPropertyName("criterion_no")]
    [JsonConverter(typeof(FlexibleTextJsonConverter))]
    public string CriterionNo { get; set; } = string.Empty;
    [JsonPropertyName("matched_items")]  public List<string> MatchedItems { get; set; } = [];
    [JsonPropertyName("rejected_items")] public List<string> RejectedItems { get; set; } = [];
    [JsonPropertyName("awarded_score")]  public decimal AwardedScore { get; set; }
    [JsonPropertyName("comment")]        public string Comment { get; set; } = string.Empty;
}
