namespace Bannister.Services;

public sealed class TaskCompletionService(
    TaskService tasks,
    WeeklyChallengeService challenges)
{
    public async Task CompleteWithCommitmentAsync(string username, int taskId)
    {
        var task = await tasks.GetTaskAsync(username, taskId) ??
                   throw new InvalidOperationException("The task no longer exists.");
        if (!task.IsCompleted)
            await tasks.CompleteTaskAsync(task);

        // This method is already idempotent: it only finds an incomplete commitment.
        await challenges.MarkCommitmentCompletedAsync(task.Id);
    }
}
