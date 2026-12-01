using Microsoft.EntityFrameworkCore;

namespace TemanBicaraAPI.Entities;

public partial class TemanBicaraDbContext
{
    public DbSet<ClassJoinCode> ClassJoinCodes => Set<ClassJoinCode>();

    private static void ConfigureClassJoinCodes(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ClassJoinCode>(entity =>
        {
            entity.ToTable("class_join_codes", "public", table =>
            {
                table.HasCheckConstraint("class_join_codes_code_check", "code ~ '^[ABCDEFGHJKLMNPQRSTUVWXYZ23456789]{8}$'");
                table.HasCheckConstraint("class_join_codes_expiry_check", "expires_at > issued_at");
            });
            entity.HasKey(value => value.ClassRoomsid).HasName("class_join_codes_pkey");
            entity.HasIndex(value => value.Code, "class_join_codes_code_key").IsUnique();
            entity.Property(value => value.ClassRoomsid).HasColumnName("class_roomsid");
            entity.Property(value => value.Code).HasColumnName("code").HasMaxLength(8);
            entity.Property(value => value.IssuedAt).HasColumnName("issued_at");
            entity.Property(value => value.ExpiresAt).HasColumnName("expires_at");
            entity.HasOne<ClassRoom>().WithMany().HasForeignKey(value => value.ClassRoomsid)
                .OnDelete(DeleteBehavior.Cascade).HasConstraintName("class_join_codes_class_roomsid_fkey");
        });
    }
}
