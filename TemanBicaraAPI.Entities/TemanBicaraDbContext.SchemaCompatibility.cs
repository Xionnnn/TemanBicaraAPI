using Microsoft.EntityFrameworkCore;

namespace TemanBicaraAPI.Entities;

public partial class TemanBicaraDbContext
{
    private static void ConfigureApprovedClassSchema(ModelBuilder modelBuilder)
    {
        // The approved schema keeps the composite membership key without an extra unique owner index.
        var teachers = modelBuilder.Entity<ClassRoomsTeacher>().Metadata;
        var addedIndex = teachers.GetIndexes().SingleOrDefault(index =>
            index.GetDatabaseName() == "class_rooms_teachers_one_teacher_per_class");
        if (addedIndex is not null) teachers.RemoveIndex(addedIndex);
    }
}
