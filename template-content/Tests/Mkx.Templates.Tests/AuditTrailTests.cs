using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mkx.Templates.Domain.Auditing;
using Mkx.Templates.Infrastructure;
using Mkx.Templates.Infrastructure.Auditing;
using Mkx.Templates.Sdk.Server.Domain.Identity;
using Mkx.Templates.Sdk.Server.Shared.Data;
using Mkx.Templates.Shared.Abstractions;
using Mkx.Templates.Shared.Authorization;
using Mkx.Templates.Shared.DTOs.Auditing;
using Mkx.Templates.Shared.Routes;
#if (IncludeSample)
using Mkx.Templates.Shared.DTOs.SampleItems;
using Mkx.Templates.Shared.DTOs.UserAccounts;
#endif

namespace Mkx.Templates.Tests;

public sealed class AuditTrailTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task LegacyActorNameCanBeResolvedWithoutChangingStoredHistory()
    {
        using var host = new TestHost();
        using var client = host.Client(AppPolicies.AuditTrail.View);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = new AppUser("Legacy Person", "legacy-user");
        db.Users.Add(user);
        var legacy = new AuditLog { ActorId = user.Id.ToString(), ActorName = "legacy-user", EntityName = "LegacyRecord", Action = "Update" };
        var snapshot = new AuditLog { ActorId = user.Id.ToString(), ActorName = "old-user", ActorFullName = "Historical Person", EntityName = "LegacyRecord", Action = "Update" };
        db.AuditLogs.AddRange(legacy, snapshot);
        await db.SaveChangesAsync(Token);
        var list = (await client.GetFromJsonAsync<PagedList<AuditSummary>>(ApiUrls.AuditTrail.List(new(Search: "Legacy Person")), Token))!;
        Assert.Equal("Legacy Person", Assert.Single(list.Data).ActorFullName);
        var detail = (await client.GetFromJsonAsync<AuditDetail>(ApiUrls.AuditTrail.Get(legacy.Id), Token))!;
        Assert.Equal("legacy-user", detail.Summary.ActorName);
        Assert.Equal("Legacy Person", detail.Summary.ActorFullName);
        var historical = (await client.GetFromJsonAsync<AuditDetail>(ApiUrls.AuditTrail.Get(snapshot.Id), Token))!;
        Assert.Equal("Historical Person", historical.Summary.ActorFullName);
        Assert.Null((await db.AuditLogs.AsNoTracking().SingleAsync(x => x.Id == legacy.Id, Token)).ActorFullName);
    }

    [Fact]
    public async Task ReadPolicyIsRequiredAndResponsesAreNotCached()
    {
        using var host = new TestHost();
        using var anonymous = host.Client();
        using var denied = host.Client(AppPolicies.Users.View);
        using var allowed = host.Client(AppPolicies.AuditTrail.View);
        var url = ApiUrls.AuditTrail.List(new());
        using var unauthorized = await anonymous.GetAsync(url, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        using var forbidden = await denied.GetAsync(url, Token);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var detailForbidden = await denied.GetAsync(ApiUrls.AuditTrail.Get(Guid.NewGuid()), Token);
        Assert.Equal(HttpStatusCode.Forbidden, detailForbidden.StatusCode);
        using var response = await allowed.GetAsync(url, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var windowUrl = ApiUrls.AuditTrail.Window(new());
        using var forbiddenWindow = await denied.GetAsync(windowUrl, Token);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenWindow.StatusCode);
        using var window = await allowed.GetAsync(windowUrl, Token);
        Assert.Equal(HttpStatusCode.OK, window.StatusCode);
        Assert.True(window.Headers.CacheControl?.NoStore);
        var hubUrl = ApiRoutes.AuditTrail.Live + "/negotiate?negotiateVersion=1";
        using var anonymousHub = await anonymous.PostAsync(hubUrl, null, Token);
        using var forbiddenHub = await denied.PostAsync(hubUrl, null, Token);
        using var authorizedHub = await allowed.PostAsync(hubUrl, null, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousHub.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenHub.StatusCode);
        Assert.Equal(HttpStatusCode.OK, authorizedHub.StatusCode);
        using var missing = await allowed.GetAsync(ApiUrls.AuditTrail.Get(Guid.NewGuid()), Token);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task SecretsAreExcludedNoOpUpdatesSkippedAndAuditIsAppendOnly()
    {
        using var host = new TestHost();
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = new AppUser("initial", "audit-user", "private@example.com", "09123456789")
        {
            PasswordHash = "secret-password-hash", SecurityStamp = "secret-security-stamp"
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(Token);
        var first = Assert.Single(await db.AuditLogs.AsNoTracking().ToListAsync(Token));
        Assert.Equal("System", first.Source);
        Assert.Null(first.ActorId);
        Assert.Equal(user.Id.ToString(), first.EntityId);
        Assert.DoesNotContain("secret-", first.ChangesJson);
        Assert.DoesNotContain("private@example.com", first.ChangesJson);
        Assert.DoesNotContain("09123456789", first.ChangesJson);
        user.ConcurrencyStamp = Guid.NewGuid().ToString();
        await db.SaveChangesAsync(Token);
        Assert.Equal(1, await db.AuditLogs.CountAsync(Token));
        user.SetName("updated");
        await db.SaveChangesAsync(Token);
        var change = Assert.Single(await db.AuditLogs.Where(x => x.Action == "Update").AsNoTracking().ToListAsync(Token));
        Assert.Contains("initial", change.ChangesJson);
        Assert.Contains("updated", change.ChangesJson);
        db.Remove(first);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Token));
    }

    [Fact]
    public async Task AuditRowsAndExplicitEventsRollBackWithBusinessTransaction()
    {
        var notifier = new RecordingNotifier();
        using var host = new TestHost(notifier);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var writer = scope.ServiceProvider.GetRequiredService<AuditEventWriter>();
        var user = new AppUser("test", "rollback-user");
        await using (var transaction = await db.Database.BeginTransactionAsync(Token))
        {
            db.Users.Add(user);
            writer.Stage("Workflow", "1", "Approved", new AuditChange("Status", "Pending", "Approved"));
            await db.SaveChangesAsync(Token);
            Assert.Equal(2, await db.AuditLogs.CountAsync(Token));
            Assert.Equal(0, notifier.Notifications);
            await transaction.RollbackAsync(Token);
        }
        db.ChangeTracker.Clear();
        Assert.Empty(await db.AuditLogs.ToListAsync(Token));
        Assert.False(await db.Users.AnyAsync(x => x.Id == user.Id, Token));
        Assert.Equal(0, notifier.Notifications);

        await using (var transaction = await db.Database.BeginTransactionAsync(Token))
        {
            writer.Stage("Workflow", "2", "Approved");
            await db.SaveChangesAsync(Token);
            writer.Stage("Workflow", "3", "Escalated");
            await db.SaveChangesAsync(Token);
            Assert.Equal(0, notifier.Notifications);
            await transaction.CommitAsync(Token);
        }
        Assert.Equal(1, notifier.Notifications);

        writer.Stage("Workflow", "4", "Approved");
        await db.SaveChangesAsync(Token);
        Assert.Equal(2, notifier.Notifications);
    }

    [Fact]
    public async Task VirtualWindowUsesActionFilterAndKeepsOverviewScopedToSearchAndDate()
    {
        using var host = new TestHost();
        using var client = host.Client(AppPolicies.AuditTrail.View);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTime.UtcNow;
        db.AuditLogs.AddRange(
            new AuditLog { EntityName = "Matching workflow", Action = "Create", OccurredUtc = now.AddMinutes(-3) },
            new AuditLog { EntityName = "Matching workflow", Action = "Approved", OccurredUtc = now.AddMinutes(-2) },
            new AuditLog { EntityName = "Matching workflow", Action = "Escalated", OccurredUtc = now.AddMinutes(-1) },
            new AuditLog { EntityName = "Matching workflow", Action = "Delete", OccurredUtc = now.AddDays(-2) },
            new AuditLog { EntityName = "Other record", Action = "Update", OccurredUtc = now });
        await db.SaveChangesAsync(Token);

        var result = (await client.GetFromJsonAsync<AuditWindow>(ApiUrls.AuditTrail.Window(
            new(Skip: 1, Take: 1, Search: "workflow", Action: "Event", FromUtc: now.AddDays(-1))), Token))!;
        Assert.Equal("Approved", Assert.Single(result.Entries).Action);
        Assert.Equal(2, result.Actions.Count);
        Assert.Contains(new AuditActionCount("Event", 2), result.Actions);
        Assert.Contains(new AuditActionCount("Create", 1), result.Actions);
    }

    [Fact]
    public async Task LegacyActorLookupHandlesLowerUpperAndMixedCaseIdsUnderCaseSensitiveCollation()
    {
        using var host = new TestHost();
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<IAuditTrailService>();
        var user = new AppUser("Mixed Case Actor", "mixed-actor");
        db.Users.Add(user);

        var lowerId = user.Id.ToString("D").ToLowerInvariant();
        var upperId = user.Id.ToString("D").ToUpperInvariant();
        var mixedId = new string(lowerId.Select((c, i) => i % 2 == 0 ? char.ToUpperInvariant(c) : c).ToArray());
        var now = DateTime.UtcNow;

        db.AuditLogs.AddRange(
            new AuditLog { ActorId = lowerId, ActorName = "mixed-actor", EntityName = "CaseEntityLower", Action = "Create", OccurredUtc = now.AddSeconds(-3) },
            new AuditLog { ActorId = upperId, ActorName = "mixed-actor", EntityName = "CaseEntityUpper", Action = "Update", OccurredUtc = now.AddSeconds(-2) },
            new AuditLog { ActorId = mixedId, ActorName = "mixed-actor", EntityName = "CaseEntityMixed", Action = "Delete", OccurredUtc = now.AddSeconds(-1) });
        await db.SaveChangesAsync(Token);

        var list = await service.GetAllAsync(new(Search: "Mixed Case Actor", Take: 10), Token);
        Assert.Equal(3, list.Total);
        Assert.Equal(["CaseEntityMixed", "CaseEntityUpper", "CaseEntityLower"], list.Data.Select(x => x.EntityName));
        Assert.All(list.Data, row => Assert.Equal("Mixed Case Actor", row.ActorFullName));

        var window = await service.GetWindowAsync(new(Search: "Mixed Case Actor", Take: 10), Token);
        Assert.Equal(3, window.Entries.Count);
        Assert.Equal(3, window.Actions.Sum(x => x.Count));
        Assert.All(window.Entries, row => Assert.Equal("Mixed Case Actor", row.ActorFullName));
    }

    [Fact]
    public async Task PageActorResolutionHandlesDeletedRenamedInvalidSystemNullAndDuplicateActors()
    {
        using var host = new TestHost();
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<IAuditTrailService>();

        var activeUser = new AppUser("Initial Active Name", "active-user");
        var deletedUserId = Guid.CreateVersion7();
        db.Users.Add(activeUser);
        await db.SaveChangesAsync(Token);

        // Rename user after creation; snapshot must preserve historical name while legacy rows resolve live name
        activeUser.SetName("Renamed Active Name");
        await db.SaveChangesAsync(Token);

        var now = DateTime.UtcNow.AddMinutes(1);
        var activeLower = activeUser.Id.ToString("D").ToLowerInvariant();
        var activeUpper = activeUser.Id.ToString("D").ToUpperInvariant();
        var deletedStr = deletedUserId.ToString("D");

        db.AuditLogs.AddRange(
            new AuditLog { ActorId = activeLower, ActorName = "active-user", EntityName = "DupLegacy1", Action = "Update", OccurredUtc = now.AddSeconds(-7) },
            new AuditLog { ActorId = activeUpper, ActorName = "active-user", EntityName = "DupLegacy2", Action = "Update", OccurredUtc = now.AddSeconds(-6) },
            new AuditLog { ActorId = activeLower, ActorName = "old-handle", ActorFullName = "Authoritative Snapshot", EntityName = "SnapshotRenamed", Action = "Update", OccurredUtc = now.AddSeconds(-5) },
            new AuditLog { ActorId = deletedStr, ActorName = "gone-user", EntityName = "DeletedLegacy", Action = "Update", OccurredUtc = now.AddSeconds(-4) },
            new AuditLog { ActorId = deletedStr, ActorName = "gone-user", ActorFullName = "Deleted Historical Name", EntityName = "DeletedSnapshot", Action = "Update", OccurredUtc = now.AddSeconds(-3) },
            new AuditLog { ActorId = "not-a-valid-guid", ActorName = "bad-id-actor", EntityName = "InvalidActorId", Action = "Update", OccurredUtc = now.AddSeconds(-2) },
            new AuditLog { ActorId = null, ActorName = null, Source = "System", EntityName = "SystemEvent", Action = "Create", OccurredUtc = now.AddSeconds(-1) });
        await db.SaveChangesAsync(Token);

        var page = await service.GetAllAsync(new(FromUtc: now.AddSeconds(-10), Take: 20), Token);
        var byEntity = page.Data.ToDictionary(x => x.EntityName);

        Assert.Equal("Renamed Active Name", byEntity["DupLegacy1"].ActorFullName);
        Assert.Equal("Renamed Active Name", byEntity["DupLegacy2"].ActorFullName);
        Assert.Equal("Authoritative Snapshot", byEntity["SnapshotRenamed"].ActorFullName);
        Assert.Null(byEntity["DeletedLegacy"].ActorFullName);
        Assert.Equal("Deleted Historical Name", byEntity["DeletedSnapshot"].ActorFullName);
        Assert.Null(byEntity["InvalidActorId"].ActorFullName);
        Assert.Null(byEntity["SystemEvent"].ActorFullName);

        // Searching by renamed live name must match legacy rows (DupLegacy1, DupLegacy2) and NOT the historical snapshot row
        var renamedSearch = await service.GetAllAsync(new(FromUtc: now.AddSeconds(-10), Search: "Renamed Active Name", Take: 20), Token);
        Assert.Equal(["DupLegacy2", "DupLegacy1"], renamedSearch.Data.Select(x => x.EntityName));

        // Searching by historical snapshot name must match the snapshot row even after user rename
        var snapshotSearch = await service.GetAllAsync(new(FromUtc: now.AddSeconds(-10), Search: "Authoritative Snapshot", Take: 20), Token);
        Assert.Equal("Authoritative Snapshot", Assert.Single(snapshotSearch.Data).ActorFullName);

        // Searching a term that matches no users omits the user-ID branch and still matches non-user columns
        var noUserSearch = await service.GetAllAsync(new(FromUtc: now.AddSeconds(-10), Search: "InvalidActorId", Take: 20), Token);
        Assert.Equal("InvalidActorId", Assert.Single(noUserSearch.Data).EntityName);
    }

    [Fact]
    public async Task BroadUserSearchPreservesCountsSortingAndPaginationParity()
    {
        using var host = new TestHost();
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<IAuditTrailService>();

        // Exceed ParameterizedContainsThreshold (1500) to exercise the EF.Parameter (OPENJSON/json_each) branch
        const int matchingUserCount = 1505;
        var users = new List<AppUser>(matchingUserCount);
        for (var i = 0; i < matchingUserCount; i++)
            users.Add(new AppUser($"BroadBatch User {i}", $"broad-user-{i}"));
        db.Users.AddRange(users);

        var baseTime = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var logs = new List<AuditLog>
        {
            new() { ActorId = users[0].Id.ToString("D").ToLowerInvariant(), EntityName = "BroadLog0", Action = "Create", OccurredUtc = baseTime.AddSeconds(1) },
            new() { ActorId = users[750].Id.ToString("D").ToUpperInvariant(), EntityName = "BroadLog750", Action = "Update", OccurredUtc = baseTime.AddSeconds(2) },
            new() { ActorId = users[1504].Id.ToString("D"), EntityName = "BroadLog1504", Action = "Approved", OccurredUtc = baseTime.AddSeconds(3) },
            new() { ActorId = users[10].Id.ToString("D"), ActorFullName = "Different Snapshot", EntityName = "ExcludedSnapshot", Action = "Delete", OccurredUtc = baseTime.AddSeconds(4) },
            new() { ActorId = null, EntityName = "BroadBatch Entity Match", Action = "Delete", OccurredUtc = baseTime.AddSeconds(5) }
        };
        db.AuditLogs.AddRange(logs);
        await db.SaveChangesAsync(Token);

        // Expected matches (newest first): BroadBatch Entity Match (Delete), BroadLog1504 (Approved/Event), BroadLog750 (Update), BroadLog0 (Create)
        var all = await service.GetAllAsync(new(Search: "BroadBatch", FromUtc: baseTime, Skip: 0, Take: 10), Token);
        Assert.Equal(4, all.Total);
        Assert.Equal(["BroadBatch Entity Match", "BroadLog1504", "BroadLog750", "BroadLog0"], all.Data.Select(x => x.EntityName));
        Assert.Equal("BroadBatch User 1504", all.Data[1].ActorFullName);
        Assert.Equal("BroadBatch User 750", all.Data[2].ActorFullName);
        Assert.Equal("BroadBatch User 0", all.Data[3].ActorFullName);

        // Verify pagination slice & action counts parity on GetWindowAsync
        var window = await service.GetWindowAsync(new(Search: "BroadBatch", FromUtc: baseTime, Skip: 1, Take: 2), Token);
        Assert.Equal(["BroadLog1504", "BroadLog750"], window.Entries.Select(x => x.EntityName));
        Assert.Equal(4, window.Actions.Sum(x => x.Count));
        Assert.Contains(new AuditActionCount("Create", 1), window.Actions);
        Assert.Contains(new AuditActionCount("Update", 1), window.Actions);
        Assert.Contains(new AuditActionCount("Delete", 1), window.Actions);
        Assert.Contains(new AuditActionCount("Event", 1), window.Actions);
    }

    [Fact]
    public async Task ServiceMethodsPropagateCancellationToken()
    {
        using var host = new TestHost();
        using var scope = host.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IAuditTrailService>();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetAllAsync(new(Search: "anything"), cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetWindowAsync(new(Search: "anything"), cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetAsync(Guid.NewGuid(), cts.Token));
    }

    private sealed class RecordingNotifier : IAuditChangeNotifier
    {
        public int Notifications { get; private set; }
        public void NotifyCommitted() => Notifications++;
    }

#if (IncludeSample)
    [Fact]
    public async Task CrudAuditRecordsActorDiffAndPagingWithoutRecordingFailedMutation()
    {
        using var host = new TestHost();
        using var client = host.Client(AppPolicies.SampleItems.View, AppPolicies.SampleItems.Manage, AppPolicies.AuditTrail.View);
        var csrf = await client.GetFromJsonAsync<AntiforgeryResponse>(ApiUrls.Accounts.Antiforgery(), Token);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf!.RequestToken);
        using var created = await client.PostAsJsonAsync(ApiUrls.SampleItems.Create(), new CreateSampleItemRequest("alpha", "initial"), Token);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var item = (await created.Content.ReadFromJsonAsync<GetSampleItemResponse>(Token))!;
        using var updated = await client.PutAsJsonAsync(ApiUrls.SampleItems.Get(item.Id), new UpdateSampleItemRequest("beta", "initial", item.Version), Token);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var next = (await updated.Content.ReadFromJsonAsync<GetSampleItemResponse>(Token))!;
        using var stale = await client.PutAsJsonAsync(ApiUrls.SampleItems.Get(item.Id), new UpdateSampleItemRequest("stale", null, item.Version), Token);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var deleted = await client.DeleteAsync(ApiUrls.SampleItems.Delete(item.Id, next.Version), Token);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        var list = (await client.GetFromJsonAsync<PagedList<AuditSummary>>(ApiUrls.AuditTrail.List(new(Take: 2, Search: item.Id.ToString())), Token))!;
        Assert.Equal(3, list.Total);
        Assert.Equal(2, list.Data.Count);
        Assert.Equal("Delete", list.Data[0].Action);
        var update = list.Data[1];
        Assert.Equal("Update", update.Action);
        Assert.Equal("test-user", update.ActorName);
        Assert.Equal("Test Person", update.ActorFullName);
        Assert.Equal("0195d5ee-0961-7000-9000-000000000001", update.ActorId);
        Assert.Equal("API", update.Source);
        Assert.Equal(1, update.ChangeCount);
        var detail = (await client.GetFromJsonAsync<AuditDetail>(ApiUrls.AuditTrail.Get(update.Id), Token))!;
        var change = Assert.Single(detail.Changes);
        Assert.Equal("Name", change.Property);
        Assert.Equal("alpha", change.OldValue);
        Assert.Equal("beta", change.NewValue);
        Assert.Null(detail.IpAddress);
        Assert.False(string.IsNullOrWhiteSpace(detail.CorrelationId));
        var filtered = (await client.GetFromJsonAsync<PagedList<AuditSummary>>(ApiUrls.AuditTrail.List(new(Action: "Update", Search: "test-user", FromUtc: DateTime.UtcNow.AddDays(-1))), Token))!;
        Assert.Single(filtered.Data);
    }
#endif
}
