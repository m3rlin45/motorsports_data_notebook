namespace InfernoCloud.Data;

/// <summary>
/// How the instance's connections are shared out (#434 B10), so that every pool's size is set
/// and every login has a limit (the roles script writes the limits).
/// <para>
/// As measured on staging's instance, the smallest size (2026-12-10): 25 connections, of which
/// PostgreSQL keeps 3 for superusers, and Cloud SQL's own agent holds 2 to 3 of the remaining 22
/// all the time. So 19 are ours. The four logins there are so far can hold 18: 8 and 8 for the
/// two services, 1 and 1 for the run's two steps.
/// </para>
/// <para>
/// The logins still to come (the job runner, a command, the master tool, the support reader)
/// do not fit beside these on that size: 22 of 19. Staging stays on that size and the pools here
/// get smaller as each login arrives (#433, ruling 78); the next size is not bought for it.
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

    /// <summary>A pipeline step holds one connection, and no two steps run at once.</summary>
    public const int Step = 1;
}
