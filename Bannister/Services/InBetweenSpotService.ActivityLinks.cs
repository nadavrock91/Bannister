using Bannister.Models;

namespace Bannister.Services;

public sealed partial class InBetweenSpotService
{
    public async Task<bool> HasActivityLinksSchemaAsync()
    {
        var connection = await db.GetConnectionAsync();
        foreach (var type in new[] { typeof(SpotActivityLink), typeof(SpotActivityApplication) })
        {
            var mapping = await connection.GetMappingAsync(type);
            var columns = (await connection.GetTableInfoAsync(mapping.TableName)).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (mapping.Columns.Any(c => !columns.Contains(c.Name))) return false;
        }
        return true;
    }

    private async Task RequireActivityLinksSchemaAsync()
    {
        if (!await HasActivityLinksSchemaAsync()) throw new InvalidOperationException(db.IsReadOnly
            ? "Linked spot activities need a fresh sync from your primary device."
            : "Restart Bannister on the primary device to create linked spot activities, then sync.");
    }

    public async Task<List<SpotActivityApplication>> ReadActivityApplicationsAsync(string username, string firstDay, string lastDay, int? spotId = null)
    {
        if (!await HasActivityLinksSchemaAsync()) return [];
        return await db.ReadExistingColumnsAsync<SpotActivityApplication>(
            "WHERE Username = ? AND Day >= ? AND Day <= ?" + (spotId.HasValue ? " AND SpotId = ?" : ""),
            spotId.HasValue ? [username, firstDay, lastDay, spotId.Value] : [username, firstDay, lastDay]);
    }
}
