namespace TemanBicaraAPI.Entities;

public sealed class ClassJoinCode
{
    public long ClassRoomsid { get; set; }
    public string Code { get; set; } = null!;
    public DateTimeOffset IssuedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}
