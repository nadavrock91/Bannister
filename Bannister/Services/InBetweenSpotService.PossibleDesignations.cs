using Bannister.Models;

namespace Bannister.Services;

public sealed partial class InBetweenSpotService
{
    public async Task<bool> HasPossibleDesignationSchemaAsync()
    {
        var connection = await db.GetConnectionAsync();
        foreach (var type in new[] { typeof(PossibleSpotDesignation), typeof(PossibleSpotDesignationException) })
        {
            var mapping = await connection.GetMappingAsync(type);
            var columns = (await connection.GetTableInfoAsync(mapping.TableName)).Select(c => c.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (mapping.Columns.Any(c => !columns.Contains(c.Name))) return false;
        }
        return true;
    }

    private async Task RequirePossibleDesignationSchemaAsync()
    {
        if (!await HasPossibleDesignationSchemaAsync())
            throw new InvalidOperationException(db.IsReadOnly
                ? "Possible designations need a fresh sync from your primary device."
                : "Restart Bannister on the primary device to create Possible designations, then sync.");
    }

    private static void ValidatePossibleDesignation(PossibleSpotDesignation possible)
    {
        if (possible.Scope is not ("All" or "In-between" or "Whilst"))
            throw new InvalidOperationException("Choose All, In-between or Whilst.");
        if (string.IsNullOrWhiteSpace(possible.Text) || possible.DurationDays < 1)
            throw new InvalidOperationException("Enter a designation and a duration of at least one day.");
    }

    public async Task SavePossibleDesignationAsync(PossibleSpotDesignation possible, IReadOnlyCollection<int> exceptionSpotIds)
    {
        Writable();
        await RequirePossibleDesignationSchemaAsync();
        ValidatePossibleDesignation(possible);
        await (await db.GetConnectionAsync()).RunInTransactionAsync(connection =>
        {
            if (possible.Id != 0)
            {
                var existing = connection.Find<PossibleSpotDesignation>(possible.Id);
                if (existing == null || existing.Username != possible.Username)
                    throw new InvalidOperationException("This possible designation is no longer available.");
                possible.CreatedAt = existing.CreatedAt;
                possible.SourceDesignationId = existing.SourceDesignationId;
            }
            foreach (int id in exceptionSpotIds.Distinct())
            {
                var spot = connection.Find<InBetweenSpot>(id);
                if (spot == null || spot.Username != possible.Username)
                    throw new InvalidOperationException("An exemption spot is unavailable. Remove its checkbox or sync before saving.");
            }
            if (possible.Id == 0) connection.Insert(possible); else connection.Update(possible);
            connection.Execute("DELETE FROM in_between_possible_designation_exceptions WHERE Username = ? AND PossibleDesignationId = ?",
                possible.Username, possible.Id);
            foreach (int id in exceptionSpotIds.Distinct())
                connection.Insert(new PossibleSpotDesignationException { Username = possible.Username, PossibleDesignationId = possible.Id, SpotId = id });
        });
    }

    public async Task MoveDesignationToPossibleAsync(string username, int designationId)
    {
        Writable();
        await RequirePossibleDesignationSchemaAsync();
        await (await db.GetConnectionAsync()).RunInTransactionAsync(connection =>
        {
            var active = connection.Find<InBetweenDesignation>(designationId);
            string today = DayKey(DateTime.Today);
            if (active == null || active.Username != username || active.ActualEndDay.Length > 0 ||
                active.StartDay.CompareTo(today) > 0 || active.EndDay.CompareTo(today) < 0)
                throw new InvalidOperationException("This designation is no longer active.");
            var possible = new PossibleSpotDesignation { Username = username, Scope = active.Scope, Text = active.Text,
                DurationDays = (DateTime.ParseExact(active.EndDay, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) -
                    DateTime.ParseExact(active.StartDay, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).Days + 1,
                LinkKind = active.LinkKind, LinkId = active.LinkId, SourceDesignationId = active.Id };
            ValidatePossibleDesignation(possible);
            connection.Insert(possible);
            foreach (var exemption in connection.Table<InBetweenDesignationException>().Where(e => e.Username == username && e.DesignationId == designationId))
                connection.Insert(new PossibleSpotDesignationException { Username = username, PossibleDesignationId = possible.Id, SpotId = exemption.SpotId });
            // End today to retain an already-recorded kept day. No adherence rows,
            // deviation flags, completions or penalties are created or modified.
            active.ActualEndDay = today;
            active.Outcome = "Moved to Possible";
            active.EndReason = "Moved to Possible";
            connection.Update(active);
        });
    }

    public async Task DeletePossibleDesignationAsync(string username, int id)
    {
        Writable();
        await RequirePossibleDesignationSchemaAsync();
        await (await db.GetConnectionAsync()).RunInTransactionAsync(connection =>
        {
            connection.Execute("DELETE FROM in_between_possible_designation_exceptions WHERE Username = ? AND PossibleDesignationId = ?", username, id);
            connection.Execute("DELETE FROM in_between_possible_designations WHERE Username = ? AND Id = ?", username, id);
        });
    }
}
