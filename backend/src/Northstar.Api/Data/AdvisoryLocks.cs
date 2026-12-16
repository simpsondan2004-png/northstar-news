namespace Northstar.Api.Data;

/// <summary>
/// Every Postgres advisory-lock key used by the app. Single-bigint keys and two-int (namespace, hash) keys live in
/// separate lock spaces in Postgres; the namespaces below keep the hashed per-user / per-overview locks from
/// colliding with each other.
/// </summary>
public static class AdvisoryLocks
{
    /// <summary>Serialises concurrent seeders (pg_advisory_xact_lock(bigint)).</summary>
    public const long Seeder = 7_296_410_001L;
    /// <summary>Ingest cycle / importer session lock (pg_try_advisory_lock(bigint)).</summary>
    public const long Ingest = 7_296_410_002L;
    /// <summary>Serialises the overview hourly-limit check across instances ("NORTH"; pg_advisory_xact_lock(bigint)).</summary>
    public const long OverviewLimit = 0x4E4F525448L;

    /// <summary>Namespace (first int) for per-user cap locks: pg_advisory_xact_lock(1, hashtext(userId)).</summary>
    public const int UserCapNamespace = 1;
    /// <summary>Namespace (first int) for per-overview-key locks: pg_advisory_lock(2, hashtext(name)).</summary>
    public const int OverviewKeyNamespace = 2;
}
