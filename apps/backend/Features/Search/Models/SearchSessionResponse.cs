namespace backend.Features.Search.Models;

using System.Text.Json.Serialization;

public record SearchSessionResponse(
    string SearchId,
    string Status,
    int TotalCombinations,
    int CompletedCombinations,
    int FailedCombinations,
    SearchResponse Response,
    string? ErrorMessage,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    SearchStagedResults? StagedResults = null,
    int FailedOutboundCombinations = 0,
    int FailedReturnCombinations = 0,
    int FailedRoundTripCombinations = 0,
    bool IsTruncated = false,
    DateTimeOffset? StartedAtUtc = null,
    DateTimeOffset? UpdatedAtUtc = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    SearchResult? SelectedOutbound = null
);
