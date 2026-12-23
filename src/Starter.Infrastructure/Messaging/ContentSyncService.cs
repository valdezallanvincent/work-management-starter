using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Starter.Contracts;
using Starter.Infrastructure.Persistence;
using Starter.Messaging;

namespace Starter.Infrastructure.Messaging;

/// <summary>
/// Sends all content once after startup. Single messages only cover changes made while AI is on. This
/// covers the rest: content from before, a new and empty assistant database, and messages that were lost.
/// It does not go through the outbox, where thousands of rows would hold up notifications.
/// </summary>
/// <remarks>Copies of the API that start together share one sync.</remarks>
public sealed class ContentSyncService(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<ContentSyncService> logger) : BackgroundService
{
    private const int PageSize = 200;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int? latestAtStart = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                latestAtStart ??= await GetLatestNumberAsync(stoppingToken);
                if (await SyncUnlessCoveredAsync(latestAtStart.Value, stoppingToken))
                {
                    return;
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Content sync failed; starting again in {Delay}", RetryDelay);
            }

            await Task.Delay(RetryDelay, timeProvider, stoppingToken);
        }
    }

    public async Task<int> GetLatestNumberAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ContentReader>().GetSyncNumberAsync(cancellationToken);
    }

    /// <summary>
    /// Returns false while another copy of the API is syncing. A sync with a higher number than the latest one at
    /// the start of this copy began later than this copy did. When it has finished, there is nothing left to send.
    /// </summary>
    public async Task<bool> SyncUnlessCoveredAsync(int latestAtStart, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StarterDbContext>();
        return await db.TryRunAloneAsync("ContentSync", async () =>
        {
            if (await db.ContentSyncs.AnyAsync(s => s.Number > latestAtStart && s.FinishedAtUtc != null, cancellationToken))
            {
                logger.LogInformation("Another copy of the API has sent all content already");
                return;
            }

            await SyncAsync(cancellationToken);
        }, cancellationToken);
    }

    public async Task SyncAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StarterDbContext>();
        var content = scope.ServiceProvider.GetRequiredService<ContentReader>();
        var transport = scope.ServiceProvider.GetRequiredService<IMessageTransport>();

        // The number has to exist before any content is read. See ContentReader.
        var sync = new ContentSync { StartedAtUtc = timeProvider.GetUtcNow() };
        db.ContentSyncs.Add(sync);
        await db.SaveChangesAsync(cancellationToken);

        var users = await SendAllAsync(after => content.ReadAsync(db.Users.Where(u => u.Id > after).OrderBy(u => u.Id).Take(PageSize), cancellationToken), u => u.Id);
        var items = await SendAllAsync(after => content.ReadAsync(db.WorkItems.Where(w => w.Id > after).OrderBy(w => w.Id).Take(PageSize), cancellationToken), w => w.Id);
        var comments = await SendAllAsync(after => content.ReadAsync(db.WorkItemComments.Where(c => c.Id > after).OrderBy(c => c.Id).Take(PageSize), cancellationToken), c => c.Id);
        await SendAsync(new ContentSyncCompletedMessage(sync.Number));

        sync.FinishedAtUtc = timeProvider.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation(
            "Content sync {SyncNumber} sent {UserCount} users, {WorkItemCount} work items and {CommentCount} comments",
            sync.Number, users, items, comments);

        async Task<int> SendAllAsync<TMessage>(Func<Guid, Task<IReadOnlyList<TMessage>>> readPage, Func<TMessage, Guid> getId)
            where TMessage : class, IMessage
        {
            var (count, last) = (0, Guid.Empty);
            while (true)
            {
                var page = await readPage(last);
                foreach (var message in page)
                {
                    await SendAsync(message);
                }

                count += page.Count;
                if (page.Count < PageSize)
                {
                    return count;
                }

                last = getId(page[^1]);
            }
        }

        Task SendAsync<TMessage>(TMessage message)
            where TMessage : class, IMessage =>
            transport.SendAsync(OutgoingMessage.Create(message, Guid.CreateVersion7(), correlationId: null), cancellationToken);
    }
}
