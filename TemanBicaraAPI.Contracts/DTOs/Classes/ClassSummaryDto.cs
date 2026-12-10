namespace TemanBicaraAPI.Contracts.DTOs.Classes;

public sealed record ClassSummaryDto(long Id, string ClassName, int StudentCount, DateTime CreatedAt);
