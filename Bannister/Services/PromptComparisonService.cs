using System.Text.Json;
using System.Text.RegularExpressions;
using Bannister.Models;

namespace Bannister.Services;

public class PromptComparisonService
{
    private readonly DatabaseService _db;
    private bool _initialized;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public PromptComparisonService(DatabaseService db) => _db = db;
    public bool IsReadOnly => _db.IsReadOnly;

    private void EnsureWritable()
    {
        if (!_db.IsReadOnly) return;
        ReadOnlyModeNotifier.ShowBlockedWriteMessage();
        throw new ReadOnlyDatabaseException("Prompt comparisons are read-only on secondary devices.");
    }

    private async Task<List<T>> ReadRowsAsync<T>(Func<Task<List<T>>> query)
    {
        try
        {
            return await query();
        }
        catch (SQLite.SQLiteException ex) when (
            _db.IsReadOnly && ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlyModeNotifier.ShowFreshSyncRequiredMessage();
            return [];
        }
    }

    public async Task InitializeAsync()
    {
        if (_initialized) return;
        if (_db.IsReadOnly) { _initialized = true; return; }
        var conn = await _db.GetConnectionAsync();
        await conn.CreateTableAsync<PromptComparisonGroup>();
        await conn.CreateTableAsync<PromptComparisonTarget>();
        await conn.CreateTableAsync<PromptComparisonTemplate>();
        await conn.CreateTableAsync<PromptComparisonBatch>();
        await conn.CreateTableAsync<PromptComparisonTrial>();
        try { await conn.ExecuteAsync("ALTER TABLE prompt_comparison_groups ADD COLUMN CriteriaJson TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE prompt_comparison_groups ADD COLUMN BatchFieldsJson TEXT NOT NULL DEFAULT ''"); } catch { }
        await conn.ExecuteAsync("UPDATE prompt_comparison_groups SET Name = '' WHERE Name IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_groups SET Notes = '' WHERE Notes IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_groups SET CriteriaText = '' WHERE CriteriaText IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_groups SET BatchFieldsText = '' WHERE BatchFieldsText IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_groups SET CriteriaJson = '' WHERE CriteriaJson IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_groups SET BatchFieldsJson = '' WHERE BatchFieldsJson IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_groups SET MinimumTrials = 2 WHERE MinimumTrials IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_groups SET Archived = 0 WHERE Archived IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_targets SET ModelName = '' WHERE ModelName IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_targets SET Version = '' WHERE Version IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_targets SET Notes = '' WHERE Notes IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_targets SET Archived = 0 WHERE Archived IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_templates SET Name = '' WHERE Name IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_templates SET ApproachDescription = '' WHERE ApproachDescription IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_templates SET TemplateText = '' WHERE TemplateText IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_templates SET VariantHypothesis = '' WHERE VariantHypothesis IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_templates SET Archived = 0 WHERE Archived IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_batches SET PlaceholderValuesJson = '{}' WHERE PlaceholderValuesJson IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_batches SET BatchValuesJson = '{}' WHERE BatchValuesJson IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_batches SET SelectedTemplateIdsJson = '[]' WHERE SelectedTemplateIdsJson IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_trials SET FilledPrompt = '' WHERE FilledPrompt IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_trials SET ScoresJson = '{}' WHERE ScoresJson IS NULL");
        await conn.ExecuteAsync("UPDATE prompt_comparison_trials SET Notes = '' WHERE Notes IS NULL");
        var groups = await conn.Table<PromptComparisonGroup>().ToListAsync();
        foreach (var group in groups)
        {
            var changed = false;
            if (string.IsNullOrWhiteSpace(group.CriteriaJson))
            {
                group.CriteriaJson = JsonSerializer.Serialize(ParseCriteria(group.CriteriaText), JsonOptions);
                changed = true;
            }
            if (string.IsNullOrWhiteSpace(group.BatchFieldsJson))
            {
                group.BatchFieldsJson = JsonSerializer.Serialize(ParseFieldNames(group.BatchFieldsText), JsonOptions);
                changed = true;
            }
            if (changed) await conn.UpdateAsync(group);
        }
        _initialized = true;
    }

    public static IReadOnlyList<PromptComparisonCriterion> ParseCriteria(string text)
    {
        var result = new List<PromptComparisonCriterion>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in (text ?? "").ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var parts = line.Split('|', 2);
            var name = parts[0].Trim();
            if (name.Length == 0 || !names.Add(name)) continue;
            double min = 1, max = 10;
            if (parts.Length == 2)
            {
                var scale = parts[1].Trim().Split('-', 2);
                if (scale.Length == 2 &&
                    double.TryParse(scale[0].Trim(), out var parsedMin) &&
                    double.TryParse(scale[1].Trim(), out var parsedMax) &&
                    parsedMax > parsedMin)
                {
                    min = parsedMin;
                    max = parsedMax;
                }
            }
            result.Add(new(name, min, max));
        }
        return result;
    }

    public static IReadOnlyList<string> ParseFieldNames(string text) =>
        (text ?? "").ReplaceLineEndings("\n").Split('\n')
            .Select(value => value.Trim())
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static IReadOnlyList<PromptComparisonCriterion> GetCriteria(PromptComparisonGroup group)
    {
        if (!string.IsNullOrWhiteSpace(group.CriteriaJson))
        {
            try
            {
                return JsonSerializer.Deserialize<List<PromptComparisonCriterion>>(group.CriteriaJson, JsonOptions) ?? [];
            }
            catch { }
        }
        return ParseCriteria(group.CriteriaText);
    }

    public static IReadOnlyList<string> GetBatchFields(PromptComparisonGroup group)
    {
        if (!string.IsNullOrWhiteSpace(group.BatchFieldsJson))
        {
            try
            {
                return JsonSerializer.Deserialize<List<string>>(group.BatchFieldsJson, JsonOptions) ?? [];
            }
            catch { }
        }
        return ParseFieldNames(group.BatchFieldsText);
    }

    public async Task SaveGroupDefinitionsAsync(
        PromptComparisonGroup group,
        IReadOnlyList<PromptComparisonCriterion> criteria,
        IReadOnlyList<string> batchFields,
        IReadOnlyDictionary<string, string> criterionRenames,
        IReadOnlyDictionary<string, string> batchFieldRenames)
    {
        EnsureWritable();
        await InitializeAsync();
        group.CriteriaJson = JsonSerializer.Serialize(criteria, JsonOptions);
        group.BatchFieldsJson = JsonSerializer.Serialize(batchFields, JsonOptions);
        group.CriteriaText = string.Join("\n", criteria.Select(item => $"{item.Name} | {item.Minimum:g}-{item.Maximum:g}"));
        group.BatchFieldsText = string.Join("\n", batchFields);

        var conn = await _db.GetConnectionAsync();
        var trials = group.Id == 0
            ? new List<PromptComparisonTrial>()
            : await conn.Table<PromptComparisonTrial>().Where(item => item.GroupId == group.Id).ToListAsync();
        var batches = group.Id == 0
            ? new List<PromptComparisonBatch>()
            : await conn.Table<PromptComparisonBatch>().Where(item => item.GroupId == group.Id).ToListAsync();

        foreach (var trial in trials)
            trial.ScoresJson = RenameKeys(trial.ScoresJson, criterionRenames, ReadScores);
        foreach (var batch in batches)
            batch.BatchValuesJson = RenameKeys(batch.BatchValuesJson, batchFieldRenames, ReadValues);

        await conn.RunInTransactionAsync(db =>
        {
            if (group.Id == 0) db.Insert(group); else db.Update(group);
            foreach (var trial in trials) db.Update(trial);
            foreach (var batch in batches) db.Update(batch);
        });
    }

    private static string RenameKeys<T>(
        string json,
        IReadOnlyDictionary<string, string> renames,
        Func<string, Dictionary<string, T>> read)
    {
        if (renames.Count == 0) return json;
        var values = read(json);
        var moved = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach (var rename in renames)
            if (values.TryGetValue(rename.Key, out var value)) moved[rename.Value] = value;
        foreach (var oldName in renames.Keys) values.Remove(oldName);
        foreach (var move in moved) values[move.Key] = move.Value;
        return JsonSerializer.Serialize(values, JsonOptions);
    }

    public static IReadOnlyList<string> DetectPlaceholders(string templateText) =>
        Regex.Matches(templateText ?? "", "\\{([^{}]+)\\}")
            .Select(match => match.Groups[1].Value.Trim())
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static string FillTemplate(string templateText, IReadOnlyDictionary<string, string> values)
    {
        var result = templateText ?? "";
        foreach (var pair in values)
            result = Regex.Replace(result, "\\{" + Regex.Escape(pair.Key) + "\\}", pair.Value ?? "", RegexOptions.IgnoreCase);
        return result;
    }

    public async Task<List<PromptComparisonGroup>> GetGroupsAsync(string username, bool includeArchived = false)
    {
        await InitializeAsync();
        var conn = await _db.GetConnectionAsync();
        var rows = await ReadRowsAsync(() => conn.Table<PromptComparisonGroup>()
            .Where(item => item.Username == username).ToListAsync());
        return rows.Where(item => includeArchived || !item.Archived).OrderBy(item => item.Name).ToList();
    }

    public Task SaveGroupAsync(PromptComparisonGroup item) => SaveAsync(item);
    public Task SaveTargetAsync(PromptComparisonTarget item) => SaveAsync(item);
    public Task SaveTemplateAsync(PromptComparisonTemplate item) => SaveAsync(item);

    private async Task SaveAsync<T>(T item) where T : new()
    {
        EnsureWritable();
        await InitializeAsync();
        var conn = await _db.GetConnectionAsync();
        var id = (int)(typeof(T).GetProperty("Id")?.GetValue(item) ?? 0);
        if (id == 0) await conn.InsertAsync(item);
        else await conn.UpdateAsync(item);
    }

    public async Task<List<PromptComparisonTarget>> GetTargetsAsync(string username, int groupId, bool includeArchived = false)
    {
        await InitializeAsync();
        var conn = await _db.GetConnectionAsync();
        var rows = await ReadRowsAsync(() => conn.Table<PromptComparisonTarget>()
            .Where(item => item.Username == username && item.GroupId == groupId).ToListAsync());
        return rows.Where(item => includeArchived || !item.Archived)
            .OrderBy(item => item.ModelName).ThenBy(item => item.Version).ToList();
    }

    public async Task<List<PromptComparisonTemplate>> GetTemplatesAsync(string username, int groupId, bool includeArchived = false)
    {
        await InitializeAsync();
        var conn = await _db.GetConnectionAsync();
        var rows = await ReadRowsAsync(() => conn.Table<PromptComparisonTemplate>()
            .Where(item => item.Username == username && item.GroupId == groupId).ToListAsync());
        return rows.Where(item => includeArchived || !item.Archived)
            .OrderBy(item => item.Name).ToList();
    }

    public async Task<List<PromptComparisonBatch>> GetBatchesAsync(string username, int groupId)
    {
        await InitializeAsync();
        var conn = await _db.GetConnectionAsync();
        return await ReadRowsAsync(() => conn.Table<PromptComparisonBatch>()
            .Where(item => item.Username == username && item.GroupId == groupId)
            .OrderByDescending(item => item.BatchDate).ToListAsync());
    }

    public async Task<List<PromptComparisonTrial>> GetTrialsAsync(string username, int groupId)
    {
        await InitializeAsync();
        var conn = await _db.GetConnectionAsync();
        return await ReadRowsAsync(() => conn.Table<PromptComparisonTrial>()
            .Where(item => item.Username == username && item.GroupId == groupId).ToListAsync());
    }

    public async Task<List<PromptComparisonTrial>> GetTrialsForBatchAsync(string username, int batchId)
    {
        await InitializeAsync();
        var conn = await _db.GetConnectionAsync();
        return await ReadRowsAsync(() => conn.Table<PromptComparisonTrial>()
            .Where(item => item.Username == username && item.BatchId == batchId)
            .OrderBy(item => item.Id).ToListAsync());
    }

    public async Task<(PromptComparisonBatch Batch, List<PromptComparisonTrial> Trials)> CreateBatchAsync(
        string username,
        int groupId,
        int targetId,
        IReadOnlyList<PromptComparisonTemplate> templates,
        IReadOnlyDictionary<string, string> placeholderValues,
        IReadOnlyDictionary<string, string> batchValues)
    {
        EnsureWritable();
        await InitializeAsync();
        var batch = new PromptComparisonBatch
        {
            Username = username,
            GroupId = groupId,
            TargetId = targetId,
            PlaceholderValuesJson = JsonSerializer.Serialize(placeholderValues, JsonOptions),
            BatchValuesJson = JsonSerializer.Serialize(batchValues, JsonOptions),
            SelectedTemplateIdsJson = JsonSerializer.Serialize(templates.Select(item => item.Id).ToList(), JsonOptions),
            BatchDate = DateTime.UtcNow
        };
        var trials = templates.Select(template => new PromptComparisonTrial
        {
            Username = username,
            GroupId = groupId,
            TemplateId = template.Id,
            FilledPrompt = FillTemplate(template.TemplateText, placeholderValues),
            TrialDate = batch.BatchDate
        }).ToList();
        var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            db.Insert(batch);
            foreach (var trial in trials)
            {
                trial.BatchId = batch.Id;
                db.Insert(trial);
            }
        });
        return (batch, trials);
    }

    public async Task SaveTrialRatingAsync(
        PromptComparisonTrial trial,
        IReadOnlyDictionary<string, double> scores,
        string notes)
    {
        EnsureWritable();
        trial.ScoresJson = JsonSerializer.Serialize(scores, JsonOptions);
        trial.Notes = notes.ReplaceLineEndings("\n").Trim();
        var conn = await _db.GetConnectionAsync();
        await conn.UpdateAsync(trial);
    }

    public static Dictionary<string, double> ReadScores(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, double>>(json ?? "{}", JsonOptions) ?? new(); }
        catch { return new(); }
    }

    public static Dictionary<string, string> ReadValues(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json ?? "{}", JsonOptions) ?? new(); }
        catch { return new(); }
    }

    public async Task<List<PromptTemplateStatistics>> GetTemplateStatisticsAsync(
        string username,
        PromptComparisonGroup group,
        int targetId)
    {
        var templates = await GetTemplatesAsync(username, group.Id);
        var batches = (await GetBatchesAsync(username, group.Id)).Where(item => item.TargetId == targetId).ToList();
        var batchIds = batches.Select(item => item.Id).ToHashSet();
        var trials = (await GetTrialsAsync(username, group.Id)).Where(item => batchIds.Contains(item.BatchId)).ToList();
        var criteria = GetCriteria(group);
        return templates.Select(template =>
        {
            var templateTrials = trials.Where(item => item.TemplateId == template.Id).ToList();
            var averages = criteria.ToDictionary(
                criterion => criterion.Name,
                criterion => AverageOrNull(templateTrials.Select(item => ReadScores(item.ScoresJson))
                    .Where(scores => scores.ContainsKey(criterion.Name))
                    .Select(scores => scores[criterion.Name])),
                StringComparer.OrdinalIgnoreCase);
            var trialOverall = templateTrials.Select(trial => NormalizeOverall(ReadScores(trial.ScoresJson), criteria))
                .Where(value => value.HasValue).Select(value => value!.Value).ToList();
            return new PromptTemplateStatistics(
                template,
                templateTrials.Count,
                averages,
                AverageOrNull(trialOverall),
                trialOverall.Count == 0 ? null : trialOverall.Max(),
                templateTrials.Count == 0 ? null : templateTrials.Max(item => item.TrialDate));
        }).ToList();
    }

    private static double? AverageOrNull(IEnumerable<double> values)
    {
        var list = values.ToList();
        return list.Count == 0 ? null : list.Average();
    }

    private static double? NormalizeOverall(
        IReadOnlyDictionary<string, double> scores,
        IReadOnlyList<PromptComparisonCriterion> criteria)
    {
        var normalized = new List<double>();
        foreach (var criterion in criteria)
        {
            if (!scores.TryGetValue(criterion.Name, out var score)) continue;
            normalized.Add((score - criterion.Minimum) / (criterion.Maximum - criterion.Minimum) * 100d);
        }
        return normalized.Count == 0 ? null : normalized.Average();
    }

    public async Task<int> CopyTopTemplatesAsync(
        string username,
        PromptComparisonGroup group,
        int sourceTargetId,
        int count,
        string suffix)
    {
        var ranked = (await GetTemplateStatisticsAsync(username, group, sourceTargetId))
            .Where(item => item.OverallAverage.HasValue)
            .OrderByDescending(item => item.OverallAverage)
            .Take(Math.Max(1, count)).ToList();
        var created = 0;
        foreach (var row in ranked)
        {
            await SaveTemplateAsync(new PromptComparisonTemplate
            {
                Username = username,
                GroupId = group.Id,
                Name = $"{row.Template.Name} - {suffix}",
                ApproachDescription = row.Template.ApproachDescription,
                TemplateText = row.Template.TemplateText,
                ParentTemplateId = row.Template.Id,
                VariantHypothesis = $"Started from a top template on {suffix}.",
                CreatedDate = DateTime.UtcNow
            });
            created++;
        }
        return created;
    }
}
