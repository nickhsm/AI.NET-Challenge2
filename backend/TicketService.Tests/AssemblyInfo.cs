using Xunit;

// Test classes share one migrated test database, so they must not truncate it in parallel.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
