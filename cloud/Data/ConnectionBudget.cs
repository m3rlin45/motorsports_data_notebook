namespace InfernoCloud.Data;

/// <summary>
/// How the instance's connections are shared out (#434 B10). The smallest instance has about 25,
/// of which about 22 are ours to use, so every pool's size is set and every login has a limit
/// (the roles script writes the limits). At the worst moment, just after a rollout: two revisions
/// of each service side by side (8 and 8), a pipeline step, the job runner, a command, the master
/// tool and the support reader: 21.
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
