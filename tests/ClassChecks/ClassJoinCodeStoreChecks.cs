using Microsoft.Extensions.DependencyInjection;
using TemanBicaraAPI.Commons.Classes;
using TemanBicaraAPI.Commons.Exceptions;

static class ClassJoinCodeStoreChecks
{
    public static int Run()
    {
        var checks = 0;
        void Check(bool condition, string message) { if (!condition) throw new Exception(message); checks++; }
        void Unavailable(Action action)
        {
            try { action(); throw new Exception("Generation should fail without replacing a valid code"); }
            catch (ApiProblem error) { Check(error.Status == 503 && error.Error.Code == "join_code_unavailable", "Generation failure contract"); }
        }
        var clock = new ClassTestClock();
        var teacher = Guid.NewGuid();
        var otherTeacher = Guid.NewGuid();
        var store = new ClassJoinCodeStore(clock);
        var first = store.GetOrCreate(1, teacher);
        Check(ClassJoinCodes.IsValid(first.Code) && first.ExpiresAt - first.IssuedAt == ClassJoinCodes.Lifetime, "Code format and lifetime");
        clock.Advance(TimeSpan.FromMinutes(2));
        Check(store.GetOrCreate(1, teacher) == first, "Reading an active code extended its lifetime");
        var ownerChange = store.GetOrCreate(1, otherTeacher);
        Check(ownerChange.Code != first.Code && ownerChange.TeacherId == otherTeacher && store.Find(first.Code) is null, "Owner change retained the old code");
        var replacement = store.GetOrCreate(1, otherTeacher, true);
        Check(store.Find(ownerChange.Code) is null && store.Find(replacement.Code) == replacement, "Regeneration did not invalidate old code");
        clock.Set(replacement.ExpiresAt.AddTicks(-1));
        Check(store.Find(replacement.Code) is not null, "Code expired before exact boundary");
        clock.Set(replacement.ExpiresAt);
        Check(store.Find(replacement.Code) is null, "Code remains valid at expiry boundary");
        var afterExpiry = store.GetOrCreate(1, teacher);
        Check(afterExpiry.ExpiresAt == clock.GetUtcNow().AddMinutes(10), "Expired entry was not renewed");
        var restarted = new ClassJoinCodeStore(clock);
        Check(restarted.Find(afterExpiry.Code) is null && restarted.GetSnapshot().Length == 0, "A new server instance retained old runtime codes");
        store.Remove(1);
        Check(store.Find(afterExpiry.Code) is null, "Explicit removal retained the lookup");

        var candidates = new Queue<string>(new[] { "ABCDEFGH", "BCDEFGHJ", "ABCDEFGH", "CDEFGHJK" });
        var collisions = new ClassJoinCodeStore(clock, () => candidates.Dequeue());
        var a = collisions.GetOrCreate(1, teacher);
        var b = collisions.GetOrCreate(2, teacher);
        var c = collisions.GetOrCreate(2, teacher, true);
        Check(c.Code == "CDEFGHJK" && collisions.Find(a.Code) == a && collisions.Find(b.Code) is null, "Collision retry corrupted another class or retained replaced code");
        var generated = "ABCDEFGH";
        var failed = new ClassJoinCodeStore(clock, () => generated);
        var unchanged = failed.GetOrCreate(1, teacher);
        Unavailable(() => failed.GetOrCreate(1, teacher, true));
        Check(failed.Find(unchanged.Code) == unchanged, "Exhausted attempts destroyed the previous code");
        generated = "invalid!";
        Unavailable(() => failed.GetOrCreate(1, teacher, true));
        Check(failed.Find(unchanged.Code) == unchanged, "Invalid generator output destroyed valid state");

        var concurrent = new ClassJoinCodeStore(clock);
        var results = new ActiveClassJoinCode[32];
        Parallel.For(0, results.Length, i => results[i] = concurrent.GetOrCreate(1, teacher));
        Check(results.Select(value => value.Code).Distinct().Count() == 1 && concurrent.GetSnapshot().Length == 1, "Concurrent reads issued multiple active codes");
        Parallel.For(0, results.Length, i => results[i] = concurrent.GetOrCreate(1, teacher, true));
        Check(results.Select(value => value.Code).Distinct().Count() == results.Length && concurrent.GetSnapshot().Length == 1, "Concurrent replacements lost uniqueness");
        Check(results.Count(value => concurrent.Find(value.Code) is not null) == 1, "More than one replaced code remained active");
        var bounded = new ClassJoinCodeStore(clock);
        for (var id = 1; id <= ClassJoinCodeStore.Capacity; id++) bounded.GetOrCreate(id, teacher);
        Unavailable(() => bounded.GetOrCreate(ClassJoinCodeStore.Capacity + 1, teacher));
        Check(bounded.GetSnapshot().Length == ClassJoinCodeStore.Capacity, "Runtime capacity evicted unexpired codes");
        clock.Advance(ClassJoinCodes.Lifetime);
        bounded.GetOrCreate(ClassJoinCodeStore.Capacity + 1, teacher);
        Check(bounded.GetSnapshot().Length == 1, "Expired codes were not reclaimed at capacity");

        var services = new ServiceCollection().AddSingleton<TimeProvider>(clock).AddSingleton<ClassJoinCodeStore>();
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
        using var scope = provider.CreateScope();
        Check(ReferenceEquals(provider.GetRequiredService<ClassJoinCodeStore>(), scope.ServiceProvider.GetRequiredService<ClassJoinCodeStore>()), "HTTP requests do not share the server-local store");
        Console.WriteLine($"PASS: process-local join-code store ({checks} expiry/collision/concurrency/capacity/restart/DI assertions).");
        return checks;
    }
}
