using Oses.Update;

namespace Oses.Shell.Services;

/// <summary>Runs <see cref="SaveBackups"/> off the UI thread, one operation at a time.</summary>
internal sealed class BackupService
{
    private Task _last = Task.CompletedTask;

    /// <summary>Completes when everything started so far is done; never fails.</summary>
    public Task Idle => _last;

    public Task<T> Run<T>(Func<T> operation)
    {
        Task before = _last;
        Task<T> task = Task.Run(async () =>
        {
            await before.ConfigureAwait(false);
            return operation();
        });
        _last = task.ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
        return task;
    }

    /// <summary>
    /// Copies the saves that changed since their last copy. The shell starts after every game and after every boot,
    /// so a game that ended with the power cut is copied too. Returns an error text or null.
    /// </summary>
    public async Task<string?> CopyChangedAsync(IReadOnlyList<InstalledPackage> games, DateTimeOffset now)
    {
        string? error = null;
        foreach (InstalledPackage g in games.Where(g => g.Game!.HasBackups))
        {
            try
            {
                SaveBackup? made = await Run(() => new SaveBackups(g.Game!).Create(now));
                if (made != null) Log.Info($"saves of {g.Id} copied to {made.Path}");
            }
            catch (SaveBackupException ex)
            {
                Log.Warn($"saves of {g.Id}: {ex.Message} {ex.InnerException?.Message}");
                error = ex.Message;
            }
        }
        return error;
    }
}
