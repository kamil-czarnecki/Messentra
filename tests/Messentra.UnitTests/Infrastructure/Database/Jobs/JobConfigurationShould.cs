using Messentra.Domain;
using Messentra.Features.Explorer.Messages;
using Messentra.Features.Jobs;
using Messentra.Features.Jobs.ExportMessages;
using Messentra.Features.Jobs.ImportMessages;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace Messentra.UnitTests.Infrastructure.Database.Jobs;

public sealed class JobConfigurationShould : InMemoryDbTestBase
{
    private const string Secret = "SECRETKEY123=";
    private const string ConnectionString =
        $"Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey={Secret}";

    [Fact]
    public async Task NotStoreConnectionStringInPlainTextForExportJob()
    {
        // Arrange
        var job = new ExportMessagesJob
        {
            Label = "export",
            CreatedAt = DateTime.UtcNow,
            Input = new ExportMessagesJobRequest(
                ConnectionConfig.CreateConnectionString(ConnectionString),
                new ResourceTarget.Queue("queue1", SubQueue.Active),
                10)
        };

        // Act
        await DbContext.Set<Job>().AddAsync(job, TestContext.Current.CancellationToken);
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Assert
        var inputRaw = await ReadRawInput(job.Id);
        inputRaw.ShouldNotBeNull();
        inputRaw.ShouldNotContain(Secret);
    }

    [Fact]
    public async Task NotStoreConnectionStringInPlainTextForImportJob()
    {
        // Arrange
        var job = new ImportMessagesJob
        {
            Label = "import",
            CreatedAt = DateTime.UtcNow,
            Input = new ImportMessagesJobRequest(
                ConnectionConfig.CreateConnectionString(ConnectionString),
                new ResourceTarget.Queue("queue1", SubQueue.Active),
                "/tmp/messages.json",
                "hash")
        };

        // Act
        await DbContext.Set<Job>().AddAsync(job, TestContext.Current.CancellationToken);
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Assert
        var inputRaw = await ReadRawInput(job.Id);
        inputRaw.ShouldNotBeNull();
        inputRaw.ShouldNotContain(Secret);
    }

    [Fact]
    public async Task RoundTripProtectedJobInput()
    {
        // Arrange
        var job = new ExportMessagesJob
        {
            Label = "export",
            CreatedAt = DateTime.UtcNow,
            Input = new ExportMessagesJobRequest(
                ConnectionConfig.CreateConnectionString(ConnectionString),
                new ResourceTarget.Queue("queue1", SubQueue.Active),
                10)
        };
        await DbContext.Set<Job>().AddAsync(job, TestContext.Current.CancellationToken);
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        DbContext.ChangeTracker.Clear();

        // Act
        var loaded = await DbContext.Set<ExportMessagesJob>()
            .SingleAsync(x => x.Id == job.Id, TestContext.Current.CancellationToken);

        // Assert
        loaded.Input.ShouldNotBeNull();
        loaded.Input.ConnectionConfig.ConnectionStringConfig!.ConnectionString.ShouldBe(ConnectionString);
        loaded.Input.TotalNumberOfMessagesToFetch.ShouldBe(10);
    }

    [Fact]
    public async Task ReadLegacyPlainTextJobInput()
    {
        // Arrange
        var job = new ExportMessagesJob
        {
            Label = "export",
            CreatedAt = DateTime.UtcNow,
            Input = new ExportMessagesJobRequest(
                ConnectionConfig.CreateConnectionString(ConnectionString),
                new ResourceTarget.Queue("queue1", SubQueue.Active),
                10)
        };
        await DbContext.Set<Job>().AddAsync(job, TestContext.Current.CancellationToken);
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        var plainJson = System.Text.Json.JsonSerializer.Serialize(
            job.Input,
            Messentra.Infrastructure.Database.JsonSerializerOptions.Default);
        await DbContext.Database.ExecuteSqlAsync(
            $"UPDATE Jobs SET InputRaw = {plainJson} WHERE Id = {job.Id}",
            TestContext.Current.CancellationToken);
        DbContext.ChangeTracker.Clear();

        // Act
        var loaded = await DbContext.Set<ExportMessagesJob>()
            .SingleAsync(x => x.Id == job.Id, TestContext.Current.CancellationToken);

        // Assert
        loaded.Input.ShouldNotBeNull();
        loaded.Input.ConnectionConfig.ConnectionStringConfig!.ConnectionString.ShouldBe(ConnectionString);
    }

    [Fact]
    public async Task ReturnNullInput_WhenProtectedInputCannotBeUnprotected()
    {
        // Arrange
        var job = new ExportMessagesJob
        {
            Label = "export",
            CreatedAt = DateTime.UtcNow,
            Input = new ExportMessagesJobRequest(
                ConnectionConfig.CreateConnectionString(ConnectionString),
                new ResourceTarget.Queue("queue1", SubQueue.Active),
                10)
        };
        await DbContext.Set<Job>().AddAsync(job, TestContext.Current.CancellationToken);
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        const string unreadableCipherText = "CfDJ8LostKeyOrCorruptedPayload";
        await DbContext.Database.ExecuteSqlAsync(
            $"UPDATE Jobs SET InputRaw = {unreadableCipherText} WHERE Id = {job.Id}",
            TestContext.Current.CancellationToken);
        DbContext.ChangeTracker.Clear();

        // Act
        var loaded = await DbContext.Set<ExportMessagesJob>()
            .SingleAsync(x => x.Id == job.Id, TestContext.Current.CancellationToken);

        // Assert
        loaded.Input.ShouldBeNull();
    }

    [Fact]
    public async Task PersistReplayJobWithThousandsOfSequenceNumbers()
    {
        // Arrange
        var sequenceNumbers = Enumerable.Range(1, 5_000).Select(i => 1_000_000_000L + i).ToArray();
        var job = new Messentra.Features.Jobs.ReplayMessages.ReplayMessagesJob
        {
            Label = "replay",
            CreatedAt = DateTime.UtcNow,
            Input = new Messentra.Features.Jobs.ReplayMessages.ReplayMessagesJobRequest(
                ConnectionConfig.CreateConnectionString(ConnectionString),
                new ResourceTarget.Queue("queue1", SubQueue.DeadLetter),
                sequenceNumbers,
                5_500,
                "row",
                TimeSpan.FromSeconds(60))
        };
        await DbContext.Set<Job>().AddAsync(job, TestContext.Current.CancellationToken);
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        DbContext.ChangeTracker.Clear();

        // Act
        var loaded = await DbContext.Set<Messentra.Features.Jobs.ReplayMessages.ReplayMessagesJob>()
            .SingleAsync(x => x.Id == job.Id, TestContext.Current.CancellationToken);

        // Assert
        loaded.Input!.SequenceNumbers.ShouldBe(sequenceNumbers);
    }

    private async Task<string?> ReadRawInput(long jobId) =>
        await DbContext.Database
            .SqlQuery<string?>($"SELECT InputRaw AS Value FROM Jobs WHERE Id = {jobId}")
            .SingleAsync(TestContext.Current.CancellationToken);
}
