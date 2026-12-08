using System.Data;
using System.Data.Common;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace AlphaMode.Application.Tests.FootballRankings;

public sealed class FootballRatingSequenceSqlServerTests
{
    [Fact]
    public async Task SequenceUsesOneTopLevelSqlServerSelect()
    {
        // Capture the command from the real SQL Server provider without opening a connection.
        var interceptor = new SequenceCommand();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=localhost;Database=OfflineSequenceTest;Integrated Security=true")
            .AddInterceptors(new OfflineConnection(), interceptor)
            .Options;
        await using var db = new ApplicationDbContext(options);
        using var cancellation = new CancellationTokenSource();

        var sequence = await db.GetNextFootballRatingSequenceAsync(cancellation.Token);

        Assert.Equal(42L, sequence);
        Assert.Equal("SELECT NEXT VALUE FOR dbo.FootballRatingSequence AS [Value]", interceptor.CommandText?.Trim());
        Assert.Equal(cancellation.Token, interceptor.CommandCancellation);
    }

    private sealed class SequenceCommand : DbCommandInterceptor
    {
        public string? CommandText { get; private set; }
        public CancellationToken CommandCancellation { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            CommandText = command.CommandText;
            CommandCancellation = cancellationToken;
            var table = new DataTable();
            table.Columns.Add("Value", typeof(long));
            table.Rows.Add(42L);
            return ValueTask.FromResult(InterceptionResult<DbDataReader>.SuppressWithResult(table.CreateDataReader()));
        }
    }

    private sealed class OfflineConnection : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(InterceptionResult.Suppress());
    }
}
