namespace InfernoCloud.Data;

public static class TeamSql
{
    public static readonly Statement<PersonAt, Named> PersonName = Statement<PersonAt, Named>.Of(
        "select p.name from team.person p where p.team_id = @team and p.id = @Person"
    );

    public static readonly Statement<None, UploadLock> LockUploads = Statement<None, UploadLock>.Of(
        "select t.team_id from team.team t where t.team_id = @team for no key update"
    );

    public static readonly Statement<RawHash, None> ExpireRawUpload = Statement<RawHash, None>.Of(
        "update team.raw_file set state = 'closed' where team_id = @team and sha256 = @Sha256 and state = 'uploading' and (@Stored or expires_at <= clock_timestamp())"
    );

    public static readonly Statement<RawAccess, None> RetireRawUpload = Statement<RawAccess, None>.Of(
        """
        update team.raw_file set state = 'closed' where team_id = @team and id = @Id and person_id = @Person
        and state = 'uploading'
        """
    );

    public static readonly Statement<RawHashForPerson, RawUpload> RawUploadByHash = Statement<RawHashForPerson, RawUpload>.Of(
        """
        select id, sha256, size, name, modified_ms, person_id as person, created_at, expires_at,
            case when deleted_at is not null then 'deleted' when import_state = 'rejected' then 'refused' else state end as state,
            case when person_id = @Person and expires_at > clock_timestamp() then session_url end as session_url, stored_at, import_reason as reason
        from team.raw_file where team_id = @team and sha256 = @Sha256
          and (state = 'stored' or (state = 'uploading' and person_id = @Person))
        """
    );

    public static readonly Statement<RawQuotaRequest, RawQuota> RawQuota = Statement<RawQuotaRequest, RawQuota>.Of(
        """
        select coalesce(sum(size), 0) + @Size + (
            select coalesce(sum(d.size), 0) from team.device_upload d
            where d.team_id = @team and d.state = 'uploading' and d.expires_at > clock_timestamp()
        ) <= @QuotaBytes as allowed
        from team.raw_file where team_id = @team and (state = 'uploading' and expires_at > clock_timestamp()
            or state = 'stored' and (import_state = 'rejected' and clock_timestamp() - import_at >= interval '24 hours') is not true)
        """
    );

    public static readonly Statement<RawReservation, None> ReserveRawUpload = Statement<RawReservation, None>.Of(
        """
        insert into team.raw_file (team_id, id, sha256, size, name, modified_ms, person_id, created_at, expires_at, state)
        values (@team, @Id, @Sha256, @Size, @Name, @ModifiedMs, @Person, @CreatedAt, @ExpiresAt, 'uploading')
        """
    );

    public static readonly Statement<RawAccess, RawUpload> ReadRawUpload = Statement<RawAccess, RawUpload>.Of(
        """
        select id, sha256, size, name, modified_ms, person_id as person, created_at, expires_at, state, session_url, stored_at, import_reason as reason from team.raw_file where team_id = @team and id = @Id
         and deleted_at is null and (state = 'stored' or (state = 'uploading' and person_id = @Person and expires_at > clock_timestamp()))
        """
    );

    // Fetch one extra visible file to determine whether the next page exists.
    public static readonly Statement<RawPageAt, RawFileSummary> ListRawFiles = Statement<RawPageAt, RawFileSummary>.Of(
        """
        select f.id, f.name, f.size, case when f.deleted_at is null then f.state else 'deleted' end as status, p.name as uploader, f.created_at, f.stored_at, f.deleted_at, f.import_state as import,
            f.import_reason as reason, r.t0_utc as recorded_at, r.duration_ms, s.venue, s.vehicle
        from team.raw_file f
        join team.person p on p.team_id = @team and p.id = f.person_id
        left join team.recording_source s on s.team_id = @team and s.raw_file_id = f.id and s.ord = 0
        left join team.recording r on r.team_id = @team and r.id = s.recording_id
        where f.team_id = @team
          and ((not @Deleted and f.deleted_at is null and (f.state = 'stored' or (f.state = 'uploading' and f.person_id = @Person and f.expires_at > clock_timestamp())))
            or (@Deleted and f.state = 'stored' and clock_timestamp() - f.deleted_at < interval '336 hours'))
          and (@Before is null or f.id < @Before)
        order by f.id desc
        limit 26
        """
    );

    public static readonly Statement<RawHash, RawPurged> WasPurged = Statement<RawHash, RawPurged>.Of(
        "select exists (select 1 from team.raw_purge where team_id = @team and sha256 = @Sha256) as purged"
    );

    public static readonly Statement<RawHash, None> ForgetPurge = Statement<RawHash, None>.Of(
        "delete from team.raw_purge where team_id = @team and sha256 = @Sha256"
    );

    public static readonly Statement<RawFileAt, RawDigest> LifecycleFile = Statement<RawFileAt, RawDigest>.Of(
        "select sha256 from team.raw_file where team_id = @team and id = @Id and state = 'stored'"
    );

    public static readonly Statement<RawFileAt, RawDigest> FailedImport = Statement<RawFileAt, RawDigest>.Of(
        "select sha256 from team.raw_file where team_id = @team and id = @Id and state = 'stored' and deleted_at is null and import_state = 'failed'"
    );

    public static readonly Statement<RawFileAt, None> DeleteRawFile = Statement<RawFileAt, None>.Of(
        """
        update team.raw_file set deleted_at = clock_timestamp()
        where team_id = @team and id = @Id and state = 'stored' and deleted_at is null
        """
    );

    // By the name the uploader had when it sent them: the web server may not read the uploaders themselves.
    public static readonly Statement<None, SendingUploader> UploadersWithFiles = Statement<None, SendingUploader>.Of(
        """
        select f.device_id as id, coalesce(f.uploader, 'Uploader') as name, p.name as person, count(*) as files, min(f.stored_at) as first, max(f.stored_at) as last
        from team.raw_file f
        join team.person p on p.team_id = @team and p.id = f.person_id
        where f.team_id = @team and f.state = 'stored' and f.deleted_at is null and f.device_id is not null
        group by f.device_id, f.uploader, p.name
        order by last desc, id
        """
    );

    public static readonly Statement<SentSince, SentCount> CountSent = Statement<SentSince, SentCount>.Of(
        """
        select count(*) as files from team.raw_file
        where team_id = @team and device_id = @Uploader and state = 'stored' and deleted_at is null and stored_at >= @Since
        """
    );

    public static readonly Statement<SentSince, None> DeleteSent = Statement<SentSince, None>.Of(
        """
        update team.raw_file set deleted_at = clock_timestamp()
        where team_id = @team and device_id = @Uploader and state = 'stored' and deleted_at is null and stored_at >= @Since
        """
    );

    public static readonly Statement<RawFileAt, None> RestoreRawFile = Statement<RawFileAt, None>.Of(
        """
        update team.raw_file set deleted_at = null
        where team_id = @team and id = @Id and state = 'stored'
          and clock_timestamp() - deleted_at < interval '336 hours'
        """
    );

    public static readonly Statement<RawPurge, None> RememberPurge = Statement<RawPurge, None>.Of(
        "insert into team.raw_purge (team_id, id, sha256) values (@team, @Id, @Sha256)"
    );

    public static readonly Statement<RawFileAt, None> PurgeRawFile = Statement<RawFileAt, None>.Of(
        "delete from team.raw_file where team_id = @team and id = @Id and state = 'stored'"
    );

    public static readonly Statement<RawSession, None> AttachRawSession = Statement<RawSession, None>.Of(
        """
        update team.raw_file set session_url = @SessionUrl
        where team_id = @team and id = @Id and person_id = @Person
        and state = 'uploading' and session_url is null and expires_at > clock_timestamp()
        """
    );

    public static readonly Statement<RawAccess, None> StoreRawUpload = Statement<RawAccess, None>.Of(
        """
        update team.raw_file set state = 'stored', stored_at = clock_timestamp(), session_url = null
        where team_id = @team and id = @Id and person_id = @Person
        and state = 'uploading' and expires_at > clock_timestamp()
        """
    );
}

public sealed record PersonAt(Guid Person);

public sealed record Named(string Name);

public sealed record UploadLock(Guid TeamId);
public sealed record RawHash(string Sha256, bool Stored = false);
public sealed record RawHashForPerson(string Sha256, Guid Person);
public sealed record RawQuotaRequest(long Size, long QuotaBytes);
public sealed record RawQuota(bool Allowed);
public sealed record RawReservation(Guid Id, string Sha256, long Size, string Name, long? ModifiedMs, Guid Person, DateTime CreatedAt, DateTime ExpiresAt);
public sealed record RawAccess(Guid Id, Guid Person);
public sealed record RawPageAt(Guid Person, Guid? Before, bool Deleted = false);
public sealed record RawPurge(Guid Id, string Sha256);
public sealed record RawPurged(bool Purged);
public sealed record RawFileAt(Guid Id);
public sealed record RawDigest(string Sha256);
public sealed record SendingUploader(Guid Id, string Name, string Person, long Files, DateTime First, DateTime Last);
public sealed record SentSince(Guid Uploader, DateTime Since);
public sealed record SentCount(long Files);
public sealed record RawSession(Guid Id, Guid Person, string SessionUrl);
