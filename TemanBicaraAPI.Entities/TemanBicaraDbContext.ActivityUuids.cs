using Microsoft.EntityFrameworkCore;

namespace TemanBicaraAPI.Entities;

public partial class TemanBicaraDbContext
{
    private static void ConfigureActivityUuids(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Asset>().Property(value => value.Id)
            .HasColumnType("uuid").HasDefaultValueSql("gen_random_uuid()");
        modelBuilder.Entity<Session>().Property(value => value.Id)
            .HasColumnType("uuid").HasDefaultValueSql("gen_random_uuid()");
        modelBuilder.Entity<EventLog>().Property(value => value.Id)
            .HasColumnType("uuid").HasDefaultValueSql("gen_random_uuid()");
        modelBuilder.Entity<EventLog>().Property(value => value.Sessionsid).HasColumnType("uuid");
    }
}
