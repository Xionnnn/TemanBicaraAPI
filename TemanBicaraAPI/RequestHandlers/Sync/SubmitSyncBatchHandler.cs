using MediatR;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Text.Json;
using System.Text.Json.Nodes;
using TemanBicaraAPI.Commons.Classes;
using TemanBicaraAPI.Commons.Exceptions;
using TemanBicaraAPI.Commons.Sync;
using TemanBicaraAPI.Contracts.RequestModels.Sync;
using TemanBicaraAPI.Entities;

namespace TemanBicaraAPI.RequestHandlers.Sync;

public sealed class SubmitSyncBatchHandler(TemanBicaraDbContext db, TimeProvider clock) : IRequestHandler<SubmitSyncBatchRequest>
{
    public async Task Handle(SubmitSyncBatchRequest request, CancellationToken ct)
    {
        var role = await ClassAccess.GetRole(db, request.UserId, ct);
        var batch = SyncBatchParser.Parse(request.Payload);
        if (role != "Student" && batch.Records.Any(record => record is not SyncAsset)) throw Forbidden();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var accountKey = "temanbicara-sync-account:" + request.UserId;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({accountKey}, 0))", ct);
        // Account locking serializes device batches; sorted record locks also protect cross-account UUID collisions.
        foreach (var key in batch.Records.Select(record => "temanbicara-sync-record:" + record.GetType().Name + ":" + record.Id)
            .Distinct().Order(StringComparer.Ordinal))
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);

        var incomingEvents = batch.Records.OfType<SyncEvent>().ToArray();
        var sessionIds = batch.Records.OfType<SyncSession>().Select(record => record.Id)
            .Concat(incomingEvents.Select(record => record.SessionId)).Distinct().ToArray();
        var assetIds = batch.Records.OfType<SyncAsset>().Select(record => record.Id)
            .Concat(incomingEvents.SelectMany(record => record.AssetIds)).Distinct().ToArray();
        var eventIds = incomingEvents.Select(record => record.Id).Distinct().ToArray();
        var sessions = await db.Sessions.Where(record => sessionIds.Contains(record.Id)).ToDictionaryAsync(record => record.Id, ct);
        var assets = await db.Assets.Where(record => assetIds.Contains(record.Id)).ToDictionaryAsync(record => record.Id, ct);
        var events = await db.EventLogs.Include(record => record.Sessions).Where(record => eventIds.Contains(record.Id))
            .ToDictionaryAsync(record => record.Id, ct);
        var originalAssets = assets.Keys.ToHashSet();
        var touchedAssets = new HashSet<Guid>();
        var deletedAssets = new HashSet<Guid>();
        var receivedAt = DateTime.SpecifyKind(clock.GetUtcNow().UtcDateTime, DateTimeKind.Unspecified);
        foreach (var record in batch.Records)
        {
            if (record is SyncSession incoming)
            {
                if (!sessions.TryGetValue(record.Id, out var saved))
                {
                    saved = new Session { Id = record.Id, Usersid = request.UserId,
                        CreatedAt = record.CreatedAt, StartedAt = incoming.StartedAt };
                    sessions.Add(saved.Id, saved);
                    db.Sessions.Add(saved);
                }
                if (saved.Usersid != request.UserId) throw Forbidden();
                if (saved.CreatedAt != record.CreatedAt || saved.StartedAt != incoming.StartedAt) throw Conflict();
                saved.UpdatedAt = Later(saved.UpdatedAt, record.UpdatedAt);
                if (incoming.EndedAt is { } ended) saved.EndedAt = Later(saved.EndedAt, ended);
            }
            else if (record is SyncAsset asset)
            {
                touchedAssets.Add(record.Id);
                if (assets.TryGetValue(record.Id, out var saved))
                {
                    if (saved.Usersid != request.UserId || saved.SourceType != "custom") throw Forbidden();
                    if (saved.CreatedAt != record.CreatedAt) throw Conflict();
                }
                if (asset.Delete) { deletedAssets.Add(record.Id); continue; }
                deletedAssets.Remove(record.Id);
                if (saved is null)
                {
                    saved = new Asset { Id = record.Id, Usersid = request.UserId, SourceType = "custom", CreatedAt = record.CreatedAt };
                    assets.Add(saved.Id, saved);
                }
                // The ordered Hot DB projection is authoritative, including edits after a device clock change.
                saved.AssetName = asset.AssetName;
                saved.DefaultName = asset.DefaultName;
                saved.UpdatedAt = record.UpdatedAt;
            }
            else if (record is SyncEvent activity)
            {
                if (!sessions.TryGetValue(activity.SessionId, out var parent))
                    throw new ApiProblem(409, new("sync_dependency_missing", "Sesi aktivitas harus dikirim terlebih dahulu."));
                if (parent.Usersid != request.UserId) throw Forbidden();
                foreach (var id in activity.AssetIds)
                    if (assets.TryGetValue(id, out var referenced) && referenced.Usersid != request.UserId
                        && !(referenced.SourceType == "builtin" && referenced.Usersid is null)) throw Forbidden();
                if (events.TryGetValue(record.Id, out var saved))
                {
                    if (saved.Sessions.Usersid != request.UserId) throw Forbidden();
                    if (saved.Sessionsid != activity.SessionId || saved.EventType != activity.EventType
                        || saved.CreatedAt != record.CreatedAt || !SamePayload(saved.Payload, activity.Payload)) throw Conflict();
                    saved.UpdatedAt = Later(saved.UpdatedAt, record.UpdatedAt);
                }
                else
                {
                    saved = new EventLog { Id = record.Id, Sessions = parent, Sessionsid = parent.Id,
                        EventType = activity.EventType, Payload = activity.Payload, CreatedAt = record.CreatedAt,
                        UpdatedAt = record.UpdatedAt, ReceivedAt = receivedAt };
                    events.Add(saved.Id, saved);
                    db.EventLogs.Add(saved);
                }
            }
        }
        foreach (var id in touchedAssets)
        {
            if (!assets.TryGetValue(id, out var asset)) continue;
            if (deletedAssets.Contains(id)) { if (originalAssets.Contains(id)) db.Assets.Remove(asset); }
            else if (!originalAssets.Contains(id)) db.Assets.Add(asset);
        }
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: "23505" or "23503" })
        {
            throw Conflict();
        }
    }

    private static DateTime Later(DateTime? saved, DateTime incoming) => saved is { } existing && existing > incoming ? existing : incoming;
    private static bool SamePayload(string? saved, string incoming)
    {
        try { return saved is not null && JsonNode.DeepEquals(JsonNode.Parse(saved), JsonNode.Parse(incoming)); }
        catch (JsonException) { return false; }
    }
    private static ApiProblem Forbidden() => new(403, new("forbidden", "Data sinkronisasi tidak dapat diakses oleh akun ini."));
    private static ApiProblem Conflict() => new(409, new("sync_conflict", "Identitas data sinkronisasi bertentangan dengan data yang tersimpan."));
}
