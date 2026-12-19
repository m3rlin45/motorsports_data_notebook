namespace InfernoCloud.Data;

/// <summary>
/// How the instance's connections are shared out (#434 B10), so that every pool's size is set
/// and every login has a limit (the roles script writes the limits).
/// <para>
/// The limits are ceilings per login, not connections held: a pool opens a connection when a
/// request needs one and closes it once idle. A limit keeps one runaway login from taking every
/// connection. Their sum is not held to what the instance has (#433, ruling 82): with no traffic
/// the instance is overcommitted on purpose, and a shortage is put right when use shows one.
/// </para>
/// <para>
/// As measured on staging's instance, the smallest size (2026-12-10): 25 connections, 3 kept for
/// superusers and 2 to 3 held by Cloud SQL's own agent, so 19 are ours; the seven limits add up to
/// 22 (<see cref="Job"/>, <see cref="MasterLogin"/>).
/// </para>
/// </summary>
public static class ConnectionBudget
{
    /// <summary>The connections one instance of a service may hold.</summary>
    public const int ServicePool = 2;

    /// <summary>
    /// The most a service's login may hold: two revisions side by side during a rollout, two
    /// instances of each (the service's <c>max_instance_count</c> in OpenTofu), a pool in each.
    /// </summary>
    public const int ServiceLogin = 2 * 2 * ServicePool;

    /// <summary>
    /// One of the operator's commands (#434 B9), a job of a service's code under that service's
    /// login: one connection, beside the service's. The login's limit is not raised for it: a
    /// command started while the service holds all of its connections is refused, which is put
    /// right when use shows it happens (#433, ruling 82).
    /// </summary>
    public const int Command = 1;

    /// <summary>A pipeline step holds one connection, and no two steps run at once.</summary>
    public const int Step = 1;

    /// <summary>The support reader signs in by hand, one session at a time (#434 B9).</summary>
    public const int SupportReader = 1;

    /// <summary>
    /// The job runner (#434 B8): one run at a time, hourly or by hand, one transaction at a time.
    /// With it the limits add up to 20 against the 19 that are ours, over by one, which ruling 82
    /// allows: a second run started while one holds its connection is refused, and the next hour
    /// takes it.
    /// </summary>
    public const int Job = 1;

    /// <summary>
    /// The connections one instance of the master tool may hold (#434 B9; slice 8): one operator,
    /// one request at a time.
    /// </summary>
    public const int MasterPool = 1;

    /// <summary>
    /// The most the master tool's login may hold: two revisions side by side during a rollout, one
    /// instance of each (the service's <c>max_instance_count</c>, master.tf), a pool in each. Its
    /// master-enrol command takes one more (<see cref="Command"/>), which is not added: a command
    /// started while the service holds both is refused (ruling 82). With it the limits add up to
    /// 22 against the 19 that are ours.
    /// </summary>
    public const int MasterLogin = 2 * 1 * MasterPool;
}
