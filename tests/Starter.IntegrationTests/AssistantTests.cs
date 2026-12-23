using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Starter.Assistant;
using Starter.Assistant.Content;
using Starter.Contracts;
using Starter.Domain.Users;
using Starter.Infrastructure.Messaging;
using Starter.Messaging;

namespace Starter.IntegrationTests;

/// <summary>
/// Real SQL Server vector search and the real outbox, with stand-ins for the models. Answer quality is
/// covered by <see cref="AssistantQualityTests"/>.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class AssistantTests(ApiFactory factory) : IAsyncDisposable
{
    private readonly WordEmbeddings _embeddings = new();
    private WebApplicationFactory<Program>? _enabled;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private WebApplicationFactory<Program> Enabled => _enabled ??= factory.WithWebHostBuilder(builder => builder.UseFakeModels(_embeddings));

    private IMessageSubscriber Assistant => Enabled.Services.GetServices<IMessageSubscriber>().Single(s => s.Name == AssistantModule.SubscriberName);

    public async ValueTask DisposeAsync()
    {
        if (_enabled is not null)
        {
            await _enabled.DisposeAsync();
        }

        _embeddings.Dispose();
    }

    [Fact]
    public async Task Nothing_is_stored_or_served_when_the_feature_is_off()
    {
        using var client = await factory.SignInAsync(await factory.CreateUserAsync(UserRole.Manager));
        var project = await client.CreateProjectAsync();
        var item = await client.CreateWorkItemAsync(project.Id);

        Assert.False((await (await client.GetAsync("/api/v1/assistant", Ct)).ReadAsync<AssistantStatusDto>()).Enabled);
        var ask = await PostQuestionAsync(client, project.Id, "What is left?");
        Assert.Equal(HttpStatusCode.NotFound, ask.StatusCode);
        Assert.Equal("feature_disabled", (await ask.ReadAsync<ProblemResponse>()).Code);
        Assert.False(await factory.WithDbAsync(db => db.OutboxMessages.AnyAsync(m => m.Payload.Contains(item.Id.ToString()), Ct)));
        Assert.Null(factory.Services.GetService<AssistantDbContext>());
    }

    [Fact]
    public async Task Saved_work_is_indexed_and_found_only_within_its_project()
    {
        using var client = await SignInAsync();
        var project = await client.CreateProjectAsync();
        var other = await client.CreateProjectAsync();
        var item = await client.CreateWorkItemAsync(project.Id, "Handheld scanner battery drains quickly");
        await client.CreateWorkItemAsync(other.Id, "Handheld scanner battery drains fast");
        await client.CreateWorkItemAsync(project.Id, "Translate customer invoice footer");
        await CatchUpAsync();

        var similar = Assert.Single(await SimilarAsync(client, project.Id, "Scanner battery drains"));
        Assert.Equal((item.Id, "Open"), (similar.Id, similar.Status));

        await client.PutAsJsonAsync($"/api/v1/work-items/{item.Id}", new { title = "Repaint loading dock", priority = "Low", item.RowVersion }, Ct);
        await CatchUpAsync();
        Assert.Empty(await SimilarAsync(client, project.Id, "Scanner battery drains"));
    }

    [Fact]
    public async Task Questions_use_comments_cite_them_and_forget_deleted_ones()
    {
        using var client = await SignInAsync();
        var project = await client.CreateProjectAsync();
        var item = await client.CreateWorkItemAsync(project.Id, "Pilot rollout");
        var comment = await CommentAsync(client, item.Id, "Supplier delayed replacement chargers");
        await CatchUpAsync();

        var answer = await AskAsync(client, project.Id, "Supplier delayed chargers");
        Assert.NotNull(answer.Answer);
        Assert.Contains(answer.Sources, s => s.IsComment && s.WorkItemId == item.Id && s.Excerpt.StartsWith("Supplier", StringComparison.Ordinal));

        await client.DeleteAsync($"/api/v1/work-items/{item.Id}/comments/{comment}", Ct);
        await CatchUpAsync();
        Assert.Null((await AskAsync(client, project.Id, "Supplier delayed chargers")).Answer);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostQuestionAsync(client, project.Id, "Once more?")).StatusCode);
    }

    [Fact]
    public async Task A_new_title_also_updates_the_vectors_of_the_comments()
    {
        using var client = await SignInAsync();
        var item = await client.CreateWorkItemAsync((await client.CreateProjectAsync()).Id, "Pilot rollout");
        await CommentAsync(client, item.Id, "Agreed, Monday");
        await CatchUpAsync();
        _embeddings.Texts.Clear();

        await client.PutAsJsonAsync($"/api/v1/work-items/{item.Id}", new { title = "Pallet labels", priority = "Low", item.RowVersion }, Ct);
        await CatchUpAsync();

        Assert.Equal(["search_document: Pallet labels", "search_document: Pallet labels\nAgreed, Monday"], _embeddings.Texts.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_model_is_not_called_again_when_the_text_stays_the_same()
    {
        using var client = await SignInAsync();
        var project = await client.CreateProjectAsync();
        var item = await client.CreateWorkItemAsync(project.Id, "Calibrate conveyor");
        await CatchUpAsync();
        _embeddings.Texts.Clear();

        await client.PutAsJsonAsync($"/api/v1/work-items/{item.Id}/priority", new { priority = "High", item.RowVersion }, Ct);
        await SyncAsync();
        await CatchUpAsync();

        Assert.DoesNotContain(_embeddings.Texts, t => t.Contains("Calibrate conveyor", StringComparison.Ordinal));
        Assert.Equal("High", (await FindAsync(db => db.WorkItems.SingleAsync(w => w.Id == item.Id, Ct))).Priority);
    }

    [Fact]
    public async Task Text_that_changes_while_its_vector_is_being_made_is_indexed_again()
    {
        using var client = await SignInAsync();
        var project = await client.CreateProjectAsync();
        var item = await client.CreateWorkItemAsync(project.Id, "Order forklift tyres");
        await Enabled.Services.DrainOutboxAsync(Ct);

        _embeddings.DuringNextCall = async () =>
        {
            await client.PutAsJsonAsync($"/api/v1/work-items/{item.Id}", new { title = "Paint loading dock", priority = "Low", item.RowVersion }, Ct);
            await Enabled.Services.DrainOutboxAsync(Ct);
        };
        await Enabled.Services.IndexAsync(Ct);

        Assert.Equal(item.Id, Assert.Single(await SimilarAsync(client, project.Id, "Paint loading dock")).Id);
        Assert.Empty(await SimilarAsync(client, project.Id, "Order forklift tyres"));
    }

    [Fact]
    public async Task Messages_in_the_wrong_order_do_not_bring_back_old_or_deleted_text()
    {
        var (project, item, comment) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var sync = await factory.WithDbAsync(async db => await db.ContentSyncs.MaxAsync(s => (int?)s.Number, Ct) ?? 0);

        // The comment arrives before its work item, the newer title before the older one, and the
        // deletion before the text of the comment.
        await ReceiveAsync(new CommentChangedMessage(comment, item, "Keep this comment", 5, sync));
        await ReceiveAsync(Item("Newer title", version: 9));
        await ReceiveAsync(Item("Older title", version: 7));
        var deleted = Guid.NewGuid();
        await ReceiveAsync(new CommentDeletedMessage(deleted, item, sync));
        await ReceiveAsync(new CommentChangedMessage(deleted, item, "Deleted comment", 4, sync));
        await Enabled.Services.IndexAsync(Ct);

        using var client = await SignInAsync();
        var sources = (await AskAsync(client, project, "Newer title comment")).Sources;
        Assert.All(sources, s => Assert.Equal("Newer title", s.Title));
        Assert.DoesNotContain(await FindAsync(db => db.Documents.Where(d => d.WorkItemId == item && d.Embedding != null).Select(d => d.Text).ToListAsync(Ct)), t => t == "Deleted comment");
        Assert.Contains(_embeddings.Texts, t => t.EndsWith("Newer title\nKeep this comment", StringComparison.Ordinal));

        WorkItemChangedMessage Item(string title, long version) => new(item, project, title, null, "Open", "Medium", null, null, version, sync);
    }

    [Fact]
    public async Task Messages_about_the_same_item_can_be_handled_at_the_same_moment()
    {
        var (project, item) = (Guid.NewGuid(), Guid.NewGuid());

        await Task.WhenAll(Enumerable.Range(1, 3).Select(version =>
            ReceiveAsync(new WorkItemChangedMessage(item, project, $"Title {version}", null, "Open", "Medium", null, null, version, SyncNumber: 0))));

        var copy = await FindAsync(db => db.WorkItems.SingleAsync(w => w.Id == item, Ct));
        Assert.Equal(("Title 3", 3), (copy.Title, copy.Version));
    }

    [Fact]
    public async Task Archiving_a_project_updates_the_items_it_cancels()
    {
        using var client = await SignInAsync();
        var project = await client.CreateProjectAsync();
        await client.CreateWorkItemAsync(project.Id, "Label pallets");
        await CatchUpAsync();

        (await client.PostAsJsonAsync($"/api/v1/projects/{project.Id}/archive", new { project.RowVersion }, Ct)).EnsureSuccessStatusCode();
        await CatchUpAsync();

        Assert.Equal("Cancelled", Assert.Single(await SimilarAsync(client, project.Id, "Label pallets")).Status);
    }

    [Fact]
    public async Task A_sync_adds_what_was_written_while_ai_was_off_and_removes_what_was_deleted()
    {
        using var client = await SignInAsync();
        var project = await client.CreateProjectAsync();
        var item = await client.CreateWorkItemAsync(project.Id, "Pilot rollout");
        var comment = await CommentAsync(client, item.Id, "Supplier delayed replacement chargers");
        await CatchUpAsync();

        // The same data through an API that has AI switched off, so nobody is told about these changes.
        using var plain = factory.CreateHttpsClient();
        plain.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;
        await plain.DeleteAsync($"/api/v1/work-items/{item.Id}/comments/{comment}", Ct);
        var added = await plain.CreateWorkItemAsync(project.Id, "Calibrate conveyor weighing station");
        await CatchUpAsync();
        Assert.Empty(await SimilarAsync(client, project.Id, "Conveyor weighing station"));
        Assert.NotNull((await AskAsync(client, project.Id, "Supplier delayed chargers")).Answer);

        await SyncAsync();

        Assert.Equal(added.Id, Assert.Single(await SimilarAsync(client, project.Id, "Conveyor weighing station")).Id);
        Assert.Null((await AskAsync(client, project.Id, "Supplier delayed chargers")).Answer);
        Assert.False(await FindAsync(db => db.Documents.AnyAsync(d => d.Id == comment, Ct)));
    }

    [Fact]
    public async Task Copies_of_the_api_that_start_together_share_one_sync()
    {
        var service = Enabled.Services.GetRequiredService<ContentSyncService>();
        var atStart = await service.GetLatestNumberAsync(Ct);
        var before = await CountSyncsAsync();

        // The first copy is still busy, so the second one has to come back later.
        await factory.WithDbAsync(db => db.TryRunAloneAsync("ContentSync", async () => Assert.False(await service.SyncUnlessCoveredAsync(atStart, Ct)), Ct));
        Assert.Equal(before, await CountSyncsAsync());

        // The first copy crashed before it was finished, so that does not count.
        await factory.WithDbAsync(async db =>
        {
            db.ContentSyncs.Add(new ContentSync { StartedAtUtc = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync(Ct);
        });
        Assert.True(await service.SyncUnlessCoveredAsync(atStart, Ct));
        Assert.Equal(before + 2, await CountSyncsAsync());

        // Now everything has been sent. Only a copy that starts later does it again.
        Assert.True(await service.SyncUnlessCoveredAsync(atStart, Ct));
        Assert.Equal(before + 2, await CountSyncsAsync());
        Assert.True(await service.SyncUnlessCoveredAsync(await service.GetLatestNumberAsync(Ct), Ct));
        Assert.Equal(before + 3, await CountSyncsAsync());

        Task<int> CountSyncsAsync() => factory.WithDbAsync(db => db.ContentSyncs.CountAsync(Ct));
    }

    [Fact]
    public async Task An_unavailable_model_gives_503_and_holds_up_nothing_else()
    {
        using var client = await SignInAsync();
        var project = await client.CreateProjectAsync();
        var assignee = await factory.CreateUserAsync(UserRole.Member);
        _embeddings.IsDown = true;

        var item = await client.CreateWorkItemAsync(project.Id, "Saved while the model is down", assignee.Id);
        await Enabled.Services.DrainOutboxAsync(Ct);
        var similar = await client.PostAsJsonAsync("/api/v1/assistant/similar-work-items", new { projectId = project.Id, title = "Saved while down" }, Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, similar.StatusCode);
        Assert.Equal("ai_unavailable", (await similar.ReadAsync<ProblemResponse>()).Code);
        Assert.Equal(0, await factory.WithDbAsync(db => db.OutboxMessages.CountAsync(m => m.ProcessedAtUtc == null && m.Payload.Contains(item.Id.ToString()), Ct)));
        using var assigneeClient = await factory.SignInAsync(assignee);
        Assert.Equal(1, (await (await assigneeClient.GetAsync("/api/v1/notifications", Ct)).ReadAsync<Notifications.NotificationListDto>()).UnreadCount);

        _embeddings.IsDown = false;
        await Enabled.Services.IndexAsync(Ct);
        Assert.Equal(item.Id, Assert.Single(await SimilarAsync(client, project.Id, "Saved while the model is down")).Id);
    }

    [Fact]
    public async Task A_text_the_model_refuses_does_not_keep_others_from_being_indexed()
    {
        using var client = await SignInAsync();
        var project = await client.CreateProjectAsync();
        await client.CreateWorkItemAsync(project.Id, "Unreadable barcode archive");
        var item = await client.CreateWorkItemAsync(project.Id, "Replace barcode printer");
        _embeddings.RejectedWord = "Unreadable";

        await CatchUpAsync();

        Assert.Equal(item.Id, Assert.Single(await SimilarAsync(client, project.Id, "Barcode")).Id);
    }

    [Fact]
    public async Task Wrong_settings_do_not_mark_every_text_as_refused()
    {
        using var client = await SignInAsync();
        var project = await client.CreateProjectAsync();
        var item = await client.CreateWorkItemAsync(project.Id, "Inspect dock doors");
        await Enabled.Services.DrainOutboxAsync(Ct);

        // Refuses everything, like a model that does not support the requested number of dimensions.
        _embeddings.RejectedWord = "search_document";
        await Assert.ThrowsAnyAsync<Exception>(() => Enabled.Services.IndexAsync(Ct));

        _embeddings.RejectedWord = null;
        await Enabled.Services.IndexAsync(Ct);
        Assert.Equal(item.Id, Assert.Single(await SimilarAsync(client, project.Id, "Inspect dock doors")).Id);
    }

    private async Task<HttpClient> SignInAsync() =>
        await ApiFactory.SignInAsync(await factory.CreateUserAsync(UserRole.Manager), Enabled.CreateClient(new() { BaseAddress = new Uri("https://localhost") }));

    /// <summary>Does what the background services do: deliver the messages, then index the text.</summary>
    private async Task CatchUpAsync()
    {
        await Enabled.Services.DrainOutboxAsync(Ct);
        await Enabled.Services.IndexAsync(Ct);
    }

    private async Task SyncAsync()
    {
        await Enabled.Services.GetRequiredService<ContentSyncService>().SyncAsync(Ct);
        await Enabled.Services.IndexAsync(Ct);
    }

    private Task<bool> ReceiveAsync<TMessage>(TMessage message)
        where TMessage : class, IMessage =>
        Assistant.ConsumeAsync(new IncomingMessage(Guid.NewGuid(), TMessage.Name, MessageJson.Serialize(message), null, 1), Ct);

    private Task<T> FindAsync<T>(Func<AssistantDbContext, Task<T>> query) => Enabled.Services.WithDbAsync(query);

    private static async Task<Guid> CommentAsync(HttpClient client, Guid workItemId, string body) =>
        (await (await client.PostAsJsonAsync($"/api/v1/work-items/{workItemId}/comments", new { body }, Ct)).ReadAsync<CommentResponse>()).Id;

    private static async Task<List<SimilarWorkItemDto>> SimilarAsync(HttpClient client, Guid projectId, string title)
    {
        var response = await client.PostAsJsonAsync("/api/v1/assistant/similar-work-items", new { projectId, title }, Ct);
        response.EnsureSuccessStatusCode();
        return await response.ReadAsync<List<SimilarWorkItemDto>>();
    }

    private static async Task<ProjectAnswerDto> AskAsync(HttpClient client, Guid projectId, string question)
    {
        var response = await PostQuestionAsync(client, projectId, question);
        response.EnsureSuccessStatusCode();
        return await response.ReadAsync<ProjectAnswerDto>();
    }

    private static Task<HttpResponseMessage> PostQuestionAsync(HttpClient client, Guid projectId, string question) =>
        client.PostAsJsonAsync($"/api/v1/assistant/projects/{projectId}/questions", new { question }, Ct);

    private sealed record CommentResponse(Guid Id);
}
