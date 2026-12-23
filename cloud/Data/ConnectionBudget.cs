namespace InfernoCloud.Data;

public static class ConnectionBudget
{
    public const int ServicePool = 2;

    public const int ServiceLogin = 2 * 2 * ServicePool;

    public const int Command = 1;

    public const int Step = 1;

    public const int SupportReader = 1;

    public const int Job = 1;

    public const int MasterPool = 1;

    public const int MasterLogin = 2 * 1 * MasterPool;

    public const int WorkerPool = 1;

    public const int WorkerLogin = 2 * 1 * WorkerPool;
}
