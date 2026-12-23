namespace InfernoCloud.Data;

public static class TeamSql
{

    public static readonly Statement<PersonAt, Named> PersonName = Statement<PersonAt, Named>.Read(
        "select p.name from team.person p where p.team_id = @team and p.id = @Person"
    );

    public static readonly Statement<None, UploadLock> LockUploads = Statement<None, UploadLock>.Read(
        "select t.team_id from team.team t where t.team_id = @team for no key update"
    );

    public static readonly Statement<RawHash, None> ExpireRawUpload = Statement<RawHash, None>.Write(
        Security.Ordinary,
        "update team.raw_file set state = 'closed' where team_id = @team and sha256 = @Sha256 and state = 'uploading' and (@Stored or expires_at <= clock_timestamp())"
    );

    public static readonly Statement<RawAccess, None> RetireRawUpload = Statement<RawAccess, None>.Write(
        Security.Ordinary,
        """
        update team.raw_file set state = 'closed' where team_id = @team and id = @Id and person_id = @Person
        and state = 'uploading'
        """
    );

    public static readonly Statement<RawHashForPerson, RawUpload> RawUploadByHash = Statement<RawHashForPerson, RawUpload>.Read(
        """
        select id, sha256, size, name, modified_ms, person_id as person, created_at, expires_at,
            case when deleted_at is null then state else 'deleted' end as state,
            case when person_id = @Person and expires_at > clock_timestamp() then session_url end as session_url, stored_at
        from team.raw_file where team_id = @team and sha256 = @Sha256
          and (state = 'stored' or (state = 'uploading' and person_id = @Person))
        """
    );

    public static readonly Statement<RawQuotaRequest, RawQuota> RawQuota = Statement<RawQuotaRequest, RawQuota>.Read(
        """
        select coalesce(sum(size), 0) + @Size + (
            select coalesce(sum(d.size), 0) from team.device_upload d
            where d.team_id = @team and d.state = 'uploading' and d.expires_at > clock_timestamp()
        ) <= @QuotaBytes as allowed
        from team.raw_file where team_id = @team and (state = 'stored' or (state = 'uploading' and expires_at > clock_timestamp()))
        """
    );

    public static readonly Statement<RawReservation, None> ReserveRawUpload = Statement<RawReservation, None>.Write(
        Security.Ordinary,
        """
        insert into team.raw_file (team_id, id, sha256, size, name, modified_ms, person_id, created_at, expires_at, state)
        values (@team, @Id, @Sha256, @Size, @Name, @ModifiedMs, @Person, @CreatedAt, @ExpiresAt, 'uploading')
        """
    );

    public static readonly Statement<RawAccess, RawUpload> ReadRawUpload = Statement<RawAccess, RawUpload>.Read(
        """
        select id, sha256, size, name, modified_ms, person_id as person, created_at, expires_at, state, session_url, stored_at from team.raw_file where team_id = @team and id = @Id
         and deleted_at is null and (state = 'stored' or (state = 'uploading' and person_id = @Person and expires_at > clock_timestamp()))
        """
    );

    // Fetch one extra visible file to determine whether the next page exists.
    public static readonly Statement<RawPageAt, RawFileSummary> ListRawFiles = Statement<RawPageAt, RawFileSummary>.Read(
        """
        select f.id, f.name, f.size, case when f.deleted_at is null then f.state else 'deleted' end as status, p.name as uploader, f.created_at, f.stored_at, f.deleted_at
        from team.raw_file f
        join team.person p on p.team_id = @team and p.id = f.person_id
        where f.team_id = @team
          and ((not @Deleted and f.deleted_at is null and (f.state = 'stored' or (f.state = 'uploading' and f.person_id = @Person and f.expires_at > clock_timestamp())))
            or (@Deleted and f.state = 'stored' and clock_timestamp() - f.deleted_at < interval '336 hours'))
          and (@Before is null or f.id < @Before)
        order by f.id desc
        limit 26
        """
    );

    public static readonly Statement<RawHash, RawPurged> WasPurged = Statement<RawHash, RawPurged>.Read(
        "select exists (select 1 from team.raw_purge where team_id = @team and sha256 = @Sha256) as purged"
    );

    public static readonly Statement<RawHash, None> ForgetPurge = Statement<RawHash, None>.Write(
        Security.Ordinary,
        "delete from team.raw_purge where team_id = @team and sha256 = @Sha256"
    );

    public static readonly Statement<RawFileAt, RawDigest> LifecycleFile = Statement<RawFileAt, RawDigest>.Read(
        "select sha256 from team.raw_file where team_id = @team and id = @Id and state = 'stored'"
    );

    public static readonly Statement<RawFileAt, None> DeleteRawFile = Statement<RawFileAt, None>.Write(
        Security.Ordinary,
        """
        update team.raw_file set deleted_at = clock_timestamp()
        where team_id = @team and id = @Id and state = 'stored' and deleted_at is null
        """
    );

    public static readonly Statement<RawFileAt, None> RestoreRawFile = Statement<RawFileAt, None>.Write(
        Security.Ordinary,
        """
        update team.raw_file set deleted_at = null
        where team_id = @team and id = @Id and state = 'stored'
          and clock_timestamp() - deleted_at < interval '336 hours'
        """
    );

    public static readonly Statement<RawPurge, None> RememberPurge = Statement<RawPurge, None>.Write(
        Security.Ordinary,
        "insert into team.raw_purge (team_id, id, sha256) values (@team, @Id, @Sha256)"
    );

    public static readonly Statement<RawFileAt, None> PurgeRawFile = Statement<RawFileAt, None>.Write(
        Security.Ordinary,
        "delete from team.raw_file where team_id = @team and id = @Id and state = 'stored'"
    );

    public static readonly Statement<RawSession, None> AttachRawSession = Statement<RawSession, None>.Write(
        Security.Ordinary,
        """
        update team.raw_file set session_url = @SessionUrl
        where team_id = @team and id = @Id and person_id = @Person
        and state = 'uploading' and session_url is null and expires_at > clock_timestamp()
        """
    );

    public static readonly Statement<RawAccess, None> StoreRawUpload = Statement<RawAccess, None>.Write(
        Security.Ordinary,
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
public sealed record RawSession(Guid Id, Guid Person, string SessionUrl);
