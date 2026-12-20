// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Architecture.Tests;

/// <summary>
/// The runtime keeps no database. D-4.
/// </summary>
/// <remarks>
/// Address book, call history and anything else durable belong to whoever consumes the runtime,
/// not to the runtime. The event stream is the source of truth a consumer builds from, and it is
/// complete enough to do so.
///
/// This is guarded rather than merely documented because the erosion is predictable: someone needs
/// "just a small cache", and a year later the phone owns a schema, a migration story and a backup
/// problem nobody agreed to.
/// </remarks>
public sealed class NoPersistenceTests
{
    private static readonly string[] ForbiddenPackagePrefixes =
    [
        "Microsoft.EntityFrameworkCore",
        "Microsoft.Data.Sqlite",
        "System.Data.SQLite",
        "Dapper",
        "MongoDB",
        "Npgsql",
        "LiteDB",
        "RavenDB",
        "StackExchange.Redis",
        "Microsoft.Data.SqlClient",
        "MySql",
        "NHibernate",
    ];

    [Fact]
    public void No_runtime_project_takes_a_dependency_on_a_database()
    {
        var offenders = new List<string>();

        foreach (var project in ProjectGraph.RuntimeProjects)
        {
            var packages = ProjectGraph.PackageReferences.GetValueOrDefault(project) ?? [];

            offenders.AddRange(
                from package in packages
                where ForbiddenPackagePrefixes.Any(prefix =>
                    package.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                select $"{project} -> {package}");
        }

        offenders.ShouldBeEmpty(
            "the runtime is stateless on disk; durable storage belongs to the consumer (D-4)");
    }

    [Fact]
    public void The_public_snapshot_carries_the_account_so_a_consumer_can_attribute_a_call()
    {
        // A consumer keeping history needs to know which identity took the call. With one account
        // it is redundant today; without it, a history built now is missing the column the moment
        // a second identity exists.
        var property = typeof(PhoneCallSnapshot).GetProperty(nameof(PhoneCallSnapshot.AccountId));

        property.ShouldNotBeNull();
        property.PropertyType.ShouldBe(typeof(AccountId));
    }

    [Fact]
    public void The_terminal_call_event_carries_everything_a_history_row_needs()
    {
        // The contract that replaces persistence: a consumer that sees only the terminal event can
        // still write a complete record. If a field is reachable only from a snapshot, a consumer
        // that was disconnected during the call would lose it forever.
        var properties = typeof(PhoneCallSnapshot)
            .GetProperties()
            .Select(p => p.Name)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var required in new[]
        {
            nameof(PhoneCallSnapshot.Id),
            nameof(PhoneCallSnapshot.AccountId),
            nameof(PhoneCallSnapshot.Direction),
            nameof(PhoneCallSnapshot.RemoteParty),
            nameof(PhoneCallSnapshot.StartedAt),
            nameof(PhoneCallSnapshot.ConnectedAt),
            nameof(PhoneCallSnapshot.EndedAt),
            nameof(PhoneCallSnapshot.Disposition),
            nameof(PhoneCallSnapshot.Failure),
            nameof(PhoneCallSnapshot.LineNumber),
        })
        {
            properties.ShouldContain(required);
        }

        typeof(CallEndedEvent).GetProperty(nameof(CallEndedEvent.Call))!
            .PropertyType.ShouldBe(typeof(PhoneCallSnapshot));
    }
}
