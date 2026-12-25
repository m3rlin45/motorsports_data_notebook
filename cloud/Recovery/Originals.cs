using System.Text.RegularExpressions;
using Npgsql;

namespace InfernoCloud.Recovery;

/// <summary>
/// After a restore, makes the database's files agree with the originals that survived (#1121). They are never of
/// the same moment: the copy of the originals is newer than the database's backup, and holds no purged file.
/// Offline and by the operator alone, as <see cref="Replay"/> is.
/// </summary>
public static partial class Originals
{
    /// <param name="Kept">Files with their original.</param>
    /// <param name="Gone">Files without one: purged after the backup, or not copied yet. They stay purged.</param>
    /// <param name="Found">Originals without a file: uploaded after the backup. Their team's owner has them now.</param>
    /// <param name="Unknown">Originals without a file whose team has no owner here, so that nobody can have them.</param>
    /// <param name="Interrupted">Uploads that were under way.</param>
    /// <param name="Imports">Files the worker is to import again.</param>
    public sealed record Result(long Kept, long Gone, long Found, long Unknown, long Interrupted, long Imports);

    /// <param name="listing">A line for each original: its size in bytes, a tab, and its name.</param>
    /// <param name="apply">False rolls everything back, to see first what would change.</param>
    public static async Task<Result> ReconcileAsync(NpgsqlDataSource target, TextReader listing, bool apply, CancellationToken cancel)
    {
        var (teams, hashes, sizes) = (new List<Guid>(), new List<string>(), new List<long>());
        while (await listing.ReadLineAsync(cancel) is { } line)
        {
            if (Line().Match(line) is not { Success: true } read)
                throw new RecoveryRefused("The listing has a line that is no original's size and name.");
            sizes.Add(long.Parse(read.Groups[1].ValueSpan, System.Globalization.CultureInfo.InvariantCulture));
            teams.Add(Guid.ParseExact(read.Groups[2].ValueSpan, "D"));
            hashes.Add(read.Groups[3].Value);
        }

        if (teams.Count == 0)
            throw new RecoveryRefused("The listing is empty. Every file would be taken for a purged one.");

        await using var connection = await target.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);
        await Replay.PrepareAsync(connection, cancel);

        async Task<long> CountAsync(NpgsqlCommand command)
        {
            await using var owned = command;
            command.Parameters.AddWithValue("teams", teams.ToArray());
            command.Parameters.AddWithValue("hashes", hashes.ToArray());
            command.Parameters.AddWithValue("sizes", sizes.ToArray());
            return (long)(await command.ExecuteScalarAsync(cancel))!;
        }

        var interrupted = await CountAsync(new NpgsqlCommand("""
            with f as (update team.raw_file set state = 'closed' where state = 'uploading' returning 1),
                d as (update team.device_upload set state = 'closed' where state = 'uploading' returning 1)
            select (select count(*) from f) + (select count(*) from d)
            """, connection));
        var kept = await CountAsync(new NpgsqlCommand("""
            select count(*) from team.raw_file f
                join unnest(@teams, @hashes, @sizes) as o(team_id, sha256, size) using (team_id, sha256, size)
            where f.state = 'stored'
            """, connection));
        // Recorded as purged, so that no uploader sends it again by itself. A person still can. A refused file's
        // original goes after a day, and its row stays.
        var gone = await CountAsync(new NpgsqlCommand("""
            with f as (delete from team.raw_file f where f.state = 'stored'
                    and (f.import_state = 'rejected' and f.import_at <= now() - interval '24 hours') is not true
                    and (f.team_id, f.sha256, f.size) not in (select * from unnest(@teams, @hashes, @sizes))
                    returning f.team_id, f.sha256),
                p as (insert into team.raw_purge (team_id, sha256) select team_id, sha256 from f on conflict do nothing)
            select count(*) from f
            """, connection));
        if (gone > kept)
            throw new RecoveryRefused($"{gone} files have no original and only {kept} have one. This is not the listing of this database's originals.");

        var found = await CountAsync(new NpgsqlCommand("""
            with f as (insert into team.raw_file (team_id, id, sha256, size, name, person_id, created_at, expires_at, state, stored_at)
                select o.team_id, uuidv7(), o.sha256, o.size, 'recovered-' || left(o.sha256, 12) || '.xrk', m.person_id,
                    now(), now() + interval '24 hours', 'stored', now()
                from unnest(@teams, @hashes, @sizes) as o(team_id, sha256, size)
                    join team.membership m on m.team_id = o.team_id and m.role = 'owner'
                where not exists (select from team.raw_file f where f.team_id = o.team_id and f.sha256 = o.sha256 and f.state = 'stored')
                    and not exists (select from team.raw_purge p where p.team_id = o.team_id and p.sha256 = o.sha256)
                returning 1)
            select count(*) from f
            """, connection));
        var unknown = await CountAsync(new NpgsqlCommand("""
            select count(*) from unnest(@teams, @hashes, @sizes) as o(team_id, sha256, size)
            where not exists (select from team.membership m where m.team_id = o.team_id and m.role = 'owner')
                and not exists (select from team.raw_file f where f.team_id = o.team_id and f.sha256 = o.sha256 and f.state = 'stored')
            """, connection));
        // The hourly job queues every file with no state. A recording it finds again keeps its id.
        var imports = await CountAsync(new NpgsqlCommand("""
            with f as (update team.raw_file set import_state = null, import_reason = null, import_at = null
                where state = 'stored' and import_state is distinct from 'rejected' returning deleted_at)
            select count(*) from f where deleted_at is null
            """, connection));
        if (apply)
            await transaction.CommitAsync(cancel);
        return new Result(kept, gone, found, unknown, interrupted, imports);
    }

    [GeneratedRegex(@"^([1-9][0-9]{0,17})\tt/([0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})/raw/([0-9a-f]{64})$")]
    private static partial Regex Line();
}
