using TemanBicaraAPI.Commons.Exceptions;

namespace TemanBicaraAPI.Commons.Classes;

public sealed record ActiveClassJoinCode(long ClassId, Guid TeacherId, string Code,
    DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt);

public sealed class ClassJoinCodeStore(TimeProvider time, Func<string>? generate = null)
{
    public const int Capacity = 10_000;
    private readonly object gate = new();
    private readonly Dictionary<long, ActiveClassJoinCode> classes = new();
    private readonly Dictionary<string, long> codes = new(StringComparer.Ordinal);
    private readonly Func<string> generateCode = generate ?? ClassJoinCodes.Generate;
    private DateTimeOffset nextSweep = DateTimeOffset.MinValue;

    public ActiveClassJoinCode GetOrCreate(long classId, Guid teacherId, bool regenerate = false)
    {
        lock (gate)
        {
            var now = time.GetUtcNow();
            classes.TryGetValue(classId, out var previous);
            Sweep(now);
            if (previous is not null && previous.ExpiresAt > now && previous.TeacherId == teacherId && !regenerate)
                return previous;
            if (!classes.ContainsKey(classId) && classes.Count >= Capacity)
            {
                Sweep(now, true);
                if (classes.Count >= Capacity) throw Unavailable();
            }
            for (var attempt = 0; attempt < 5; attempt++)
            {
                var candidate = generateCode();
                if (!ClassJoinCodes.IsValid(candidate) || candidate == previous?.Code || codes.ContainsKey(candidate)) continue;
                var current = new ActiveClassJoinCode(classId, teacherId, candidate, now, now.Add(ClassJoinCodes.Lifetime));
                RemoveEntry(classId);
                classes.Add(classId, current);
                codes.Add(candidate, classId);
                return current;
            }
            throw Unavailable();
        }
    }

    public ActiveClassJoinCode? Find(string code)
    {
        lock (gate)
        {
            var now = time.GetUtcNow();
            Sweep(now);
            if (!codes.TryGetValue(code, out var classId)) return null;
            var current = classes[classId];
            if (current.ExpiresAt > now) return current;
            RemoveEntry(classId);
            return null;
        }
    }

    public void Remove(long classId) { lock (gate) RemoveEntry(classId); }

    public ActiveClassJoinCode[] GetSnapshot()
    {
        lock (gate)
        {
            Sweep(time.GetUtcNow(), true);
            return classes.Values.OrderBy(value => value.ClassId).ToArray();
        }
    }

    private void Sweep(DateTimeOffset now, bool force = false)
    {
        if (!force && now < nextSweep) return;
        foreach (var entry in classes.Values.Where(value => value.ExpiresAt <= now).ToArray()) RemoveEntry(entry.ClassId);
        nextSweep = now.AddSeconds(30);
    }

    private void RemoveEntry(long classId)
    {
        if (classes.Remove(classId, out var entry)) codes.Remove(entry.Code);
    }

    private static ApiProblem Unavailable() =>
        new(503, new("join_code_unavailable", "Kode kelas belum dapat dibuat. Silakan coba kembali."));
}
