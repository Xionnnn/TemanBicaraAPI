namespace TemanBicaraAPI.Contracts.DTOs.Classes;

public sealed record ClassJoinCodeDto(long ClassId, string Code, DateTimeOffset ExpiresAt, DateTimeOffset ServerTime);
