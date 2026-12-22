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
        select id, sha256, size, name, modified_ms, person_id as person, created_at, expires_at, state,
            case when person_id = @Person and expires_at > clock_timestamp() then session_url end as session_url, stored_at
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
        from team.raw_file where team_id = @team and (state = 'stored' or (state = 'uploading' and expires_at > clock_timestamp()))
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
        select id, sha256, size, name, modified_ms, person_id as person, created_at, expires_at, state, session_url, stored_at from team.raw_file where team_id = @team and id = @Id
         and (state = 'stored' or (state = 'uploading' and person_id = @Person and expires_at > clock_timestamp()))
        """
    );

    // Fetch one extra visible file to determine whether the next page exists.
    public static readonly Statement<RawPageAt, RawFileSummary> ListRawFiles = Statement<RawPageAt, RawFileSummary>.Of(
        """
        select f.id, f.name, f.size, f.state as status, p.name as uploader, f.created_at, f.stored_at
        from team.raw_file f
        join team.person p on p.team_id = @team and p.id = f.person_id
        where f.team_id = @team
          and (f.state = 'stored' or (f.state = 'uploading' and f.person_id = @Person and f.expires_at > clock_timestamp()))
          and (@Before is null or f.id < @Before)
        order by f.id desc
        limit 26
        """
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
public sealed record RawPageAt(Guid Person, Guid? Before);
public sealed record RawSession(Guid Id, Guid Person, string SessionUrl);
