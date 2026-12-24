using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// Records the SQL EF Core sends, so a test can ask SQLite how it would run it (EXPLAIN QUERY PLAN).
/// </summary>
internal sealed class SqlCommandCapture : DbCommandInterceptor
{
    public List<CapturedCommand> Commands { get; } = [];

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Commands.Add(new CapturedCommand(
            command.CommandText,
            command.Parameters.Cast<DbParameter>().Select(p => (p.ParameterName, p.Value)).ToList()));
        return result;
    }

    /// <summary>
    /// The detail column of SQLite's EXPLAIN QUERY PLAN for a captured command, one line per plan step.
    /// </summary>
    /// <param name="connection">An open connection to the same database.</param>
    /// <param name="command">The captured command.</param>
    /// <returns>The plan's lines, e.g. "SCAN b" or "CO-ROUTINE b1".</returns>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Test-only: replays SQL that EF Core generated, with its parameters bound; no user input")]
    public static List<string> ExplainQueryPlan(DbConnection connection, CapturedCommand command)
    {
        using var explain = connection.CreateCommand();
        explain.CommandText = "EXPLAIN QUERY PLAN " + command.Text;
        foreach (var (name, value) in command.Parameters)
        {
            var parameter = explain.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            explain.Parameters.Add(parameter);
        }

        var details = new List<string>();
        using var reader = explain.ExecuteReader();
        while (reader.Read())
        {
            details.Add(reader.GetString(3));
        }

        return details;
    }
}
