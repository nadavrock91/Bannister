using System.Text.Json;
using Bannister.Models;

namespace Bannister.Services;

public sealed record TaskMetricEstimateInput(
    int TaskId,
    double EstimatedImpact,
    double SuccessProbability,
    double? EstimatedEffort,
    string Reason,
    string Source);

public sealed class TaskMetricService(DatabaseService database)
{
    private readonly DatabaseService _database = database;
    private bool _initialized;

    private async Task<SQLite.ISQLiteAsyncConnection> ConnectionAsync()
    {
        var connection = await _database.GetConnectionAsync();
        if (_initialized) return connection;

        if (!_database.IsReadOnly)
        {
            await connection.CreateTableAsync<TaskPriorityMetric>();
            try { await connection.ExecuteAsync("ALTER TABLE task_priority_metrics ADD COLUMN PriorityRangeMin INTEGER NOT NULL DEFAULT 1"); } catch { }
            try { await connection.ExecuteAsync("ALTER TABLE task_priority_metrics ADD COLUMN PriorityRangeMax INTEGER NOT NULL DEFAULT 100"); } catch { }
            try { await connection.ExecuteAsync("ALTER TABLE task_priority_metrics ADD COLUMN PriorityDirection TEXT NOT NULL DEFAULT 'higher_number_more_urgent'"); } catch { }
            await connection.CreateTableAsync<TaskMetricEstimate>();
            await connection.CreateTableAsync<TaskMetricDataPoint>();
            await connection.ExecuteAsync(
                "CREATE UNIQUE INDEX IF NOT EXISTS IX_task_metric_estimate_task_metric " +
                "ON task_metric_estimates(TaskId, MetricId)");
        }

        _initialized = true;
        return connection;
    }

    public async Task<List<TaskPriorityMetric>> GetMetricsAsync(string username, bool activeOnly = false)
    {
        var connection = await ConnectionAsync();
        var metrics = await connection.Table<TaskPriorityMetric>()
            .Where(metric => metric.Username == username)
            .ToListAsync();
        return metrics
            .Where(metric => !activeOnly || metric.IsActive)
            .OrderBy(metric => metric.SortOrder)
            .ThenBy(metric => metric.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task SaveMetricAsync(TaskPriorityMetric metric, IReadOnlyCollection<string> categories)
    {
        var connection = await ConnectionAsync();
        metric.CategoriesJson = JsonSerializer.Serialize(categories
            .Where(category => !string.IsNullOrWhiteSpace(category))
            .Select(category => category.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(category => category, StringComparer.OrdinalIgnoreCase));
        metric.UpdatedAt = DateTime.UtcNow;
        if (metric.Id == 0)
        {
            metric.CreatedAt = metric.UpdatedAt;
            await connection.InsertAsync(metric);
        }
        else
        {
            await connection.UpdateAsync(metric);
        }
    }

    public async Task DeleteMetricAsync(TaskPriorityMetric metric)
    {
        var connection = await ConnectionAsync();
        await connection.RunInTransactionAsync(db =>
        {
            db.Execute("DELETE FROM task_metric_estimates WHERE MetricId = ?", metric.Id);
            db.Execute("DELETE FROM task_metric_data_points WHERE MetricId = ?", metric.Id);
            db.Delete(metric);
        });
    }

    public async Task<List<TaskMetricDataPoint>> GetDataPointsAsync(string username, int metricId)
    {
        var connection = await ConnectionAsync();
        var points = await connection.Table<TaskMetricDataPoint>()
            .Where(point => point.Username == username && point.MetricId == metricId)
            .ToListAsync();
        return points
            .OrderByDescending(point => point.Date)
            .ThenByDescending(point => point.UpdatedAt)
            .ToList();
    }

    public async Task SaveDataPointAsync(TaskMetricDataPoint point)
    {
        var connection = await ConnectionAsync();
        point.Date = point.Date.Date;
        point.UpdatedAt = DateTime.UtcNow;
        if (point.Id == 0)
        {
            point.CreatedAt = point.UpdatedAt;
            await connection.InsertAsync(point);
        }
        else
        {
            await connection.UpdateAsync(point);
        }
    }

    public async Task DeleteDataPointAsync(int dataPointId)
    {
        var connection = await ConnectionAsync();
        await connection.DeleteAsync<TaskMetricDataPoint>(dataPointId);
    }

    public static IReadOnlyList<string> GetCategories(TaskPriorityMetric metric)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(metric.CategoriesJson) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public static bool AppliesTo(TaskPriorityMetric metric, TaskItem task)
    {
        var categories = GetCategories(metric);
        return categories.Any(category =>
            string.Equals(category, task.Category, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<Dictionary<int, TaskMetricEstimate>> GetEstimatesAsync(
        string username,
        int metricId,
        IEnumerable<int>? taskIds = null)
    {
        var connection = await ConnectionAsync();
        var estimates = await connection.Table<TaskMetricEstimate>()
            .Where(estimate => estimate.Username == username && estimate.MetricId == metricId)
            .ToListAsync();
        if (taskIds != null)
        {
            var wanted = taskIds.ToHashSet();
            estimates = estimates.Where(estimate => wanted.Contains(estimate.TaskId)).ToList();
        }
        return estimates
            .GroupBy(estimate => estimate.TaskId)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(x => x.UpdatedAt).First());
    }

    public async Task SaveEstimateAsync(string username, int metricId, TaskMetricEstimateInput input)
    {
        var connection = await ConnectionAsync();
        var existing = await connection.Table<TaskMetricEstimate>()
            .Where(estimate => estimate.TaskId == input.TaskId && estimate.MetricId == metricId)
            .FirstOrDefaultAsync();
        ApplyEstimate(existing ?? new TaskMetricEstimate
        {
            Username = username,
            TaskId = input.TaskId,
            MetricId = metricId
        }, input, out var estimate);
        if (estimate.Id == 0) await connection.InsertAsync(estimate);
        else await connection.UpdateAsync(estimate);
    }

    public async Task SaveEstimatesTransactionAsync(
        string username,
        int metricId,
        IReadOnlyCollection<TaskMetricEstimateInput> inputs)
    {
        var connection = await ConnectionAsync();
        await connection.RunInTransactionAsync(db =>
        {
            foreach (var input in inputs)
            {
                var existing = db.Table<TaskMetricEstimate>()
                    .FirstOrDefault(estimate => estimate.TaskId == input.TaskId && estimate.MetricId == metricId);
                ApplyEstimate(existing ?? new TaskMetricEstimate
                {
                    Username = username,
                    TaskId = input.TaskId,
                    MetricId = metricId
                }, input, out var estimate);
                if (estimate.Id == 0) db.Insert(estimate);
                else db.Update(estimate);
            }
        });
    }

    public async Task DeleteEstimateAsync(int estimateId)
    {
        var connection = await ConnectionAsync();
        await connection.DeleteAsync<TaskMetricEstimate>(estimateId);
    }

    private static void ApplyEstimate(
        TaskMetricEstimate estimate,
        TaskMetricEstimateInput input,
        out TaskMetricEstimate result)
    {
        estimate.EstimatedImpact = input.EstimatedImpact;
        estimate.SuccessProbability = Math.Clamp(input.SuccessProbability, 0, 1);
        estimate.EstimatedEffort = input.EstimatedEffort;
        estimate.Reason = input.Reason;
        estimate.Source = input.Source;
        estimate.UpdatedAt = DateTime.UtcNow;
        result = estimate;
    }
}

public sealed class TaskMetricScoringService
{
    public static (int Minimum, int Maximum) GetPriorityRange(TaskPriorityMetric metric) =>
        metric.PriorityRangeMin < metric.PriorityRangeMax
            ? (metric.PriorityRangeMin, metric.PriorityRangeMax)
            : (1, 100);

    public double? CalculateExpectedChange(TaskMetricEstimate? estimate) => estimate == null
        ? null
        : estimate.EstimatedImpact * estimate.SuccessProbability;

    public double? CalculateExpectedGain(TaskPriorityMetric metric, TaskMetricEstimate? estimate)
    {
        double? expectedChange = CalculateExpectedChange(estimate);
        if (!expectedChange.HasValue) return null;

        double direction = string.Equals(metric.Direction, TaskMetricDirection.Lower, StringComparison.OrdinalIgnoreCase)
            ? -1d
            : 1d;
        double expectedGain = direction * expectedChange.Value;
        if (!string.Equals(metric.ScoringMode, TaskMetricScoringMode.GainPerEffort, StringComparison.OrdinalIgnoreCase))
            return expectedGain;

        return estimate!.EstimatedEffort is > 0
            ? expectedGain / estimate.EstimatedEffort.Value
            : null;
    }

    public IReadOnlyDictionary<int, int> CalculatePriorityRatings(
        TaskPriorityMetric metric,
        IEnumerable<TaskMetricEstimate> estimates)
    {
        var gains = estimates
            .GroupBy(estimate => estimate.TaskId)
            .Select(group => group.OrderByDescending(estimate => estimate.UpdatedAt).First())
            .Select(estimate => (estimate.TaskId, Gain: CalculateExpectedGain(metric, estimate)))
            .Where(item => item.Gain.HasValue && double.IsFinite(item.Gain.Value))
            .Select(item => (item.TaskId, Gain: item.Gain!.Value))
            .ToList();
        if (gains.Count == 0) return new Dictionary<int, int>();

        var (rangeMin, rangeMax) = GetPriorityRange(metric);
        double worstGain = gains.Min(item => item.Gain);
        double bestGain = gains.Max(item => item.Gain);
        bool lowerNumberMoreUrgent = string.Equals(
            metric.PriorityDirection,
            TaskMetricPriorityDirection.LowerNumberMoreUrgent,
            StringComparison.OrdinalIgnoreCase);
        int topRating = lowerNumberMoreUrgent ? rangeMin : rangeMax;

        if (bestGain.Equals(worstGain))
            return gains.ToDictionary(item => item.TaskId, _ => topRating);

        return gains.ToDictionary(
            item => item.TaskId,
            item =>
            {
                double position = (item.Gain - worstGain) / (bestGain - worstGain);
                double rating = lowerNumberMoreUrgent
                    ? rangeMax - position * (rangeMax - rangeMin)
                    : rangeMin + position * (rangeMax - rangeMin);
                return Math.Clamp(
                    (int)Math.Round(rating, MidpointRounding.AwayFromZero),
                    rangeMin,
                    rangeMax);
            });
    }

    public int ComparePriorityRatings(TaskPriorityMetric metric, int? left, int? right)
    {
        if (left.HasValue != right.HasValue) return left.HasValue ? -1 : 1;
        if (!left.HasValue) return 0;
        return string.Equals(
            metric.PriorityDirection,
            TaskMetricPriorityDirection.LowerNumberMoreUrgent,
            StringComparison.OrdinalIgnoreCase)
            ? left.Value.CompareTo(right!.Value)
            : right!.Value.CompareTo(left.Value);
    }
}
