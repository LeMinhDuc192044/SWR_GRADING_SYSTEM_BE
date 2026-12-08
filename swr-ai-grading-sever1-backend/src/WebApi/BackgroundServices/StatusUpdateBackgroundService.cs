using Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace WebApi.BackgroundServices;

/// <summary>
/// Runs once a day (00:05 Vietnam time) and on startup, applying the same date driven rules as the
/// <c>POST /api/statuses/sync</c> endpoint (see <see cref="IStatusSyncService"/>).
/// </summary>
public sealed class StatusUpdateBackgroundService : BackgroundService
{
    private static readonly TimeSpan RunAt = new(0, 5, 0);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<StatusUpdateBackgroundService> _logger;

    public StatusUpdateBackgroundService(
        IServiceScopeFactory scopeFactory,
        ILogger<StatusUpdateBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await UpdateStatusesAsync(stoppingToken);
                await Task.Delay(DelayUntilNextRun(), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(
                    exception,
                    "Daily status update failed; retrying in 10 minutes.");

                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private static TimeSpan DelayUntilNextRun()
    {
        var now = Application.Common.VietnamTime.LocalNow;
        var next = now.Date.Add(RunAt);
        if (next <= now)
            next = next.AddDays(1);

        return next - now;
    }

    private async Task UpdateStatusesAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var sync = scope.ServiceProvider.GetRequiredService<IStatusSyncService>();

        var result = await sync.SyncAsync(ct);
        if (!result.IsSuccess)
        {
            _logger.LogWarning("Daily status update failed: {Error}", result.Error);
            return;
        }

        var data = result.Data!;
        if (data.TotalUpdated == 0)
        {
            _logger.LogInformation(
                "Daily status update: nothing to change for {Today}.", data.Today);
            return;
        }

        _logger.LogInformation(
            "Daily status update for {Today}: {Semesters} semester(s), {Examinations} examination(s), " +
            "{Sessions} examination session(s), {Assignments} assignment(s) updated.",
            data.Today,
            data.SemestersUpdated,
            data.ExaminationsUpdated,
            data.ExaminationSessionsUpdated,
            data.AssignmentsUpdated);
    }
}
