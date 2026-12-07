namespace TemanBicaraAPI.Contracts.DTOs.Classes;

public sealed record WordFrequencyDto(string Word, long Frequency);
public sealed record StudentActivitySummaryDto(Guid Id, string Username, DateTimeOffset JoinedAt,
    long MessageCount, long TotalWords, long IgnoredMessageCount, IReadOnlyList<WordFrequencyDto> Words);
public sealed record ClassActivitySummaryDto(long ClassId, string ClassName, string Metric, string Scope,
    DateTimeOffset AsOf, IReadOnlyList<StudentActivitySummaryDto> Students);
