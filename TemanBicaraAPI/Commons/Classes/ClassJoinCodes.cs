using System.Security.Cryptography;

namespace TemanBicaraAPI.Commons.Classes;

public static class ClassJoinCodes
{
    public const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    public const int Length = 8;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public static string Generate() => RandomNumberGenerator.GetString(Alphabet, Length);
    public static string Normalize(string? code) => code?.Trim().ToUpperInvariant() ?? "";
    public static bool IsValid(string code) => code.Length == Length && code.All(Alphabet.Contains);
}
