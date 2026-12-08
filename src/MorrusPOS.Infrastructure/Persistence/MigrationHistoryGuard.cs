namespace MorrusPOS.Infrastructure.Persistence;

public static class MigrationHistoryGuard
{
    public static void Validate(IEnumerable<string> appliedMigrations, IEnumerable<string> knownMigrations)
    {
        var unknown = appliedMigrations.Except(knownMigrations, StringComparer.Ordinal).ToArray();
        if (unknown.Length > 0)
        {
            throw new InvalidOperationException(
                "Database tidak cocok dengan versi backend ini. Migration database tidak ditemukan di kode: " +
                string.Join(", ", unknown) +
                ". Gunakan database terpisah untuk branch ini atau backend yang sesuai. Jangan reset database yang berisi data.");
        }
    }
}
