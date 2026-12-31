using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace RecoveryDrill;

internal static class RecoveryPoints
{
    private sealed record Reference(string Id, DateTimeOffset AsOf, long[] JobIds, long[] BatchIds);
    private sealed record Snapshot(string Id, DateTimeOffset CapturedAt, string Sql, bool Damage = false);
    private sealed record Gap(long[] PresentIds, long[] MissingIds, long[] UnexpectedIds)
    {
        public int PresentCount => PresentIds.Length;
        public int MissingCount => MissingIds.Length;
    }
    private sealed record Candidate(string Id, DateTimeOffset CapturedAt, string ProfileOutcome,
        string IntegrityStatus, string Reason, int ProfileExitCode, bool ProfileComplete, string InputSha256,
        Gap? Jobs, Gap? Batches, bool Eligible);
    private sealed record Report(string Schema, string ToolVersion, string Scope, Reference Reference,
        Candidate[] Candidates, bool Complete, string? SelectedCandidate, string SelectionPolicy,
        string Freshness, string ExternalCompleteness);

    private const string OlderRows = """
        INSERT INTO batches VALUES(10,2);
        INSERT INTO jobs VALUES(101,10,'done',1),(103,10,'queued',0);
        """;
    private const string NewerRows = OlderRows + """

        INSERT INTO batches VALUES(20,2);
        INSERT INTO jobs VALUES(108,20,'done',1),(109,20,'running',1);
        """;

    internal static async Task<int> RunAsync(string directory)
    {
        string root = Drill.LocalPath(directory);
        Drill.NoLinks(root);
        if (Directory.Exists(root) || File.Exists(root))
            throw new DrillFailure("OUTPUT_EXISTS");
        Directory.CreateDirectory(root);
        using (File.Open(Path.Combine(root, ".recovery-points-owned"), FileMode.CreateNew)) { }

        using var referenceStream = typeof(RecoveryPoints).Assembly.GetManifestResourceStream("recovery-reference.json")!;
        Reference reference = JsonSerializer.Deserialize<Reference>(referenceStream, Results.Json)!;
        Snapshot[] snapshots =
        [
            new("older", new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero), OlderRows),
            new("newer", new DateTimeOffset(2026, 1, 1, 9, 15, 0, TimeSpan.Zero), NewerRows),
            new("corrupt-newest", new DateTimeOffset(2026, 1, 1, 9, 17, 0, TimeSpan.Zero), NewerRows, Damage: true)
        ];

        var candidates = new List<Candidate>();
        foreach (Snapshot snapshot in snapshots)
        {
            string source = Path.Combine(root, snapshot.Id + ".sqlite");
            Demo.CreateSnapshot(source, snapshot.Sql, snapshot.Damage);
            Gap? jobs = null, batches = null;
            RunReport health = await Drill.CheckAsync(source, Path.Combine(root, snapshot.Id + "-health"),
                readPassingTrial: trial =>
                {
                    try
                    {
                        using var connection = Inspector.OpenTrial(trial);
                        jobs = Compare(reference.JobIds, ReadIds(connection, "SELECT id FROM jobs ORDER BY id;"));
                        batches = Compare(reference.BatchIds, ReadIds(connection, "SELECT id FROM batches ORDER BY id;"));
                    }
                    catch (SqliteException)
                    {
                        throw new DrillFailure("REFERENCE_COMPARISON_FAILED");
                    }
                });

            bool compared = health is { Complete: true, ExitCode: 0 } && jobs is not null && batches is not null;
            candidates.Add(new(snapshot.Id, snapshot.CapturedAt, health.Outcome, health.Checks[0].Status,
                health.Reason, health.ExitCode, health.Complete, health.InputSha256,
                compared ? jobs : null, compared ? batches : null,
                compared && jobs!.UnexpectedIds.Length == 0 && batches!.UnexpectedIds.Length == 0));
        }

        bool complete = candidates.All(c => c.ProfileComplete && (c.ProfileExitCode != 0 || c.Jobs is not null));
        Candidate? selected = complete ? candidates.Where(c => c.Eligible)
            .OrderBy(c => c.Jobs!.MissingCount).ThenBy(c => c.Batches!.MissingCount)
            .ThenByDescending(c => c.CapturedAt).ThenBy(c => c.Id, StringComparer.Ordinal).FirstOrDefault() : null;
        var report = new Report("recovery-points-report-v1", Results.Version, "synthetic-id-inventory-only",
            reference, candidates.ToArray(), complete, selected?.Id,
            "Require a passing profile and no unexpected IDs. Minimize missing jobs, then missing batches; prefer the later capture on ties.",
            "NOT_CHECKED", "NOT_CHECKED");
        string pending = Path.Combine(root, "recovery-summary.json.pending");
        using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            output.Write(Encoding.UTF8.GetBytes(Results.Serialize(report) + "\n"));
            output.Flush(flushToDisk: true);
        }
        File.Move(pending, Path.Combine(root, "recovery-summary.json"));

        Console.WriteLine($"Reference {reference.Id}: {reference.JobIds.Length} jobs and {reference.BatchIds.Length} batches.");
        foreach (Candidate candidate in candidates)
        {
            string captured = candidate.CapturedAt.ToString("HH:mm 'UTC'", CultureInfo.InvariantCulture);
            string comparison = candidate.Jobs is null
                ? "loss not measured"
                : $"{candidate.Jobs.MissingCount} missing jobs, {candidate.Batches!.MissingCount} missing batches";
            Console.WriteLine($"{candidate.Id} ({captured}): profile {candidate.ProfileOutcome}, integrity {candidate.IntegrityStatus}; {comparison}.");
        }
        Console.WriteLine($"Selected recovery point: {selected?.Id ?? "none"}. See recovery-summary.json.");
        return selected is null ? 1 : 0;
    }

    private static long[] ReadIds(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var ids = new List<long>();
        while (reader.Read())
            ids.Add(reader.GetInt64(0));
        return ids.ToArray();
    }

    private static Gap Compare(long[] expected, long[] observed) =>
        new(observed, expected.Except(observed).Order().ToArray(), observed.Except(expected).Order().ToArray());
}
