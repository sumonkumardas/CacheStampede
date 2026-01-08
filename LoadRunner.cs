using System.Diagnostics;

namespace CacheStampede;

/// <summary>
/// Simulates concurrent load hitting our resource service.
/// Think of this as 50 users all clicking "refresh" at the exact same moment.
/// </summary>
public class LoadRunner
{
    private readonly ResourceService _service;

    public LoadRunner(ResourceService service)
    {
        _service = service;
    }

    /// <summary>
    /// Fires 50 concurrent requests for the same tenant's resources.
    /// This is the scenario that breaks naive implementations and creates stampedes.
    /// </summary>
    public async Task<LoadTestResult> RunBaselineTestAsync(string tenantId)
    {
        const int concurrentRequests = 50;
        
        Console.WriteLine();
        Console.WriteLine(new string('═', 80));
        Console.WriteLine($"🏃 BASELINE LOAD TEST: No Cache");
        Console.WriteLine($"   Tenant: '{tenantId}' | Firing {concurrentRequests} concurrent requests");
        Console.WriteLine($"   Started at: {DateTime.Now:HH:mm:ss.fff}");
        Console.WriteLine(new string('═', 80));

        _service.ClearCache();
        
        var stopwatch = Stopwatch.StartNew();
        var tasks = new List<Task<List<Resource>>>();

        // Fire all 50 requests at once - every single one will hit the database!
        Console.WriteLine($"\n  [{DateTime.Now:HH:mm:ss.fff}] 🚀 Launching {concurrentRequests} concurrent requests...\n");
        
        for (int i = 0; i < concurrentRequests; i++)
        {
            tasks.Add(_service.GetResources_NoCacheAsync(tenantId));
        }

        var results = await Task.WhenAll(tasks);
        stopwatch.Stop();

        var result = new LoadTestResult
        {
            StrategyName = "Baseline (No Cache)",
            TotalRequests = concurrentRequests,
            DbCalls = ResourceService.DbCallCount,
            ElapsedMs = stopwatch.ElapsedMilliseconds,
            AllResultsValid = results.All(r => r.Count > 0)
        };

        Console.WriteLine();
        Console.WriteLine(new string('-', 80));
        Console.WriteLine($"📊 BASELINE RESULTS:");
        Console.WriteLine($"   Completed at:       {DateTime.Now:HH:mm:ss.fff}");
        Console.WriteLine($"   Total requests:     {result.TotalRequests}");
        Console.WriteLine($"   Database calls:     {result.DbCalls} ← Every request hit the DB!");
        Console.WriteLine($"   Time elapsed:       {result.ElapsedMs:N0}ms ({result.ElapsedMs / 1000.0:F1}s)");
        Console.WriteLine($"   All results valid:  {(result.AllResultsValid ? "✅ Yes" : "❌ No")}");
        Console.WriteLine(new string('═', 80));
        Console.WriteLine();

        return result;
    }

    /// <summary>
    /// Fires 50 concurrent requests using the naive cache implementation.
    /// Watch the stampede happen despite having a "cache"!
    /// </summary>
    public async Task<LoadTestResult> RunNaiveCacheTestAsync(string tenantId)
    {
        const int concurrentRequests = 50;
        
        Console.WriteLine();
        Console.WriteLine(new string('═', 80));
        Console.WriteLine($"🏃 NAIVE CACHE TEST: ConcurrentDictionary Cache");
        Console.WriteLine($"   Tenant: '{tenantId}' | Firing {concurrentRequests} concurrent requests");
        Console.WriteLine($"   Cache key: 'resource-list:v1:{tenantId}'");
        Console.WriteLine($"   Started at: {DateTime.Now:HH:mm:ss.fff}");
        Console.WriteLine(new string('═', 80));

        _service.ClearCache();
        
        var stopwatch = Stopwatch.StartNew();
        var tasks = new List<Task<List<Resource>>>();

        Console.WriteLine($"\n  [{DateTime.Now:HH:mm:ss.fff}] 🚀 Launching {concurrentRequests} concurrent requests...\n");
        
        // Fire all 50 requests at once - watch the stampede!
        for (int i = 0; i < concurrentRequests; i++)
        {
            tasks.Add(_service.GetResources_NaiveCacheAsync(tenantId));
        }

        var results = await Task.WhenAll(tasks);
        stopwatch.Stop();

        var result = new LoadTestResult
        {
            StrategyName = "Naive Cache (ConcurrentDictionary)",
            TotalRequests = concurrentRequests,
            DbCalls = ResourceService.DbCallCount,
            ElapsedMs = stopwatch.ElapsedMilliseconds,
            AllResultsValid = results.All(r => r.Count > 0)
        };

        Console.WriteLine();
        Console.WriteLine(new string('-', 80));
        Console.WriteLine($"📊 NAIVE CACHE RESULTS:");
        Console.WriteLine($"   Completed at:       {DateTime.Now:HH:mm:ss.fff}");
        Console.WriteLine($"   Total requests:     {result.TotalRequests}");
        Console.WriteLine($"   Database calls:     {result.DbCalls} ← {(result.DbCalls > 1 ? "STAMPEDE! 🦬" : "Perfect! 🎯")}");
        Console.WriteLine($"   Time elapsed:       {result.ElapsedMs:N0}ms ({result.ElapsedMs / 1000.0:F1}s)");
        Console.WriteLine($"   All results valid:  {(result.AllResultsValid ? "✅ Yes" : "❌ No")}");
        
        if (result.DbCalls > 1)
        {
            Console.WriteLine();
            Console.WriteLine($"   💡 Expected 1 DB call, got {result.DbCalls}!");
            Console.WriteLine($"   💡 The cache didn't prevent {result.DbCalls - 1} redundant queries!");
        }
        
        Console.WriteLine(new string('═', 80));
        Console.WriteLine();

        return result;
    }

    /// <summary>
    /// Fires multiple concurrent requests for the same resource.
    /// This is the scenario that breaks naive caching implementations.
    /// </summary>
    public async Task<LoadTestResult> RunConcurrentRequestsAsync(
        string tenantId,
        int concurrentRequests,
        Func<string, Task<List<Resource>>> fetchMethod,
        string strategyName)
    {
        Console.WriteLine();
        Console.WriteLine(new string('═', 80));
        Console.WriteLine($"🏃 LOAD TEST: {strategyName}");
        Console.WriteLine($"   Tenant: '{tenantId}' | Concurrent requests: {concurrentRequests}");
        Console.WriteLine($"   Started at: {DateTime.Now:HH:mm:ss.fff}");
        Console.WriteLine(new string('═', 80));

        _service.ClearCache();
        
        var stopwatch = Stopwatch.StartNew();
        var tasks = new List<Task<List<Resource>>>();

        Console.WriteLine($"\n  [{DateTime.Now:HH:mm:ss.fff}] 🚀 Launching {concurrentRequests} concurrent requests...\n");

        // Fire all requests at once - this is where stampedes happen
        for (int i = 0; i < concurrentRequests; i++)
        {
            tasks.Add(fetchMethod(tenantId));
        }

        var results = await Task.WhenAll(tasks);
        stopwatch.Stop();

        var result = new LoadTestResult
        {
            StrategyName = strategyName,
            TotalRequests = concurrentRequests,
            DbCalls = ResourceService.DbCallCount,
            ElapsedMs = stopwatch.ElapsedMilliseconds,
            AllResultsValid = results.All(r => r.Count > 0)
        };

        Console.WriteLine();
        Console.WriteLine(new string('-', 80));
        Console.WriteLine($"📊 Results for {strategyName}:");
        Console.WriteLine($"   Completed at:       {DateTime.Now:HH:mm:ss.fff}");
        Console.WriteLine($"   Total requests:     {result.TotalRequests}");
        Console.WriteLine($"   Database calls:     {result.DbCalls}");
        Console.WriteLine($"   Time elapsed:       {result.ElapsedMs:N0}ms ({result.ElapsedMs / 1000.0:F1}s)");
        Console.WriteLine($"   All results valid:  {(result.AllResultsValid ? "✅ Yes" : "❌ No")}");
        Console.WriteLine(new string('═', 80));
        Console.WriteLine();

        return result;
    }

    /// <summary>
    /// Demonstrates the global lock bottleneck with multiple different keys.
    /// Watch how requests for different tenants get blocked unnecessarily.
    /// </summary>
    public async Task RunMultiKeyTestAsync(
        string[] tenantIds,
        Func<string, Task<List<Resource>>> fetchMethod,
        string strategyName)
    {
        Console.WriteLine();
        Console.WriteLine(new string('═', 80));
        Console.WriteLine($"🔑 MULTI-TENANT TEST: {strategyName}");
        Console.WriteLine($"   Tenants: {string.Join(", ", tenantIds)}");
        Console.WriteLine($"   Started at: {DateTime.Now:HH:mm:ss.fff}");
        Console.WriteLine(new string('═', 80));

        _service.ClearCache();
        
        var stopwatch = Stopwatch.StartNew();
        var tasks = tenantIds.Select(id => fetchMethod(id)).ToList();

        await Task.WhenAll(tasks);
        stopwatch.Stop();

        Console.WriteLine();
        Console.WriteLine(new string('-', 80));
        Console.WriteLine($"📊 Multi-tenant results for {strategyName}:");
        Console.WriteLine($"   Completed at:       {DateTime.Now:HH:mm:ss.fff}");
        Console.WriteLine($"   Total tenants:      {tenantIds.Length}");
        Console.WriteLine($"   Database calls:     {ResourceService.DbCallCount}");
        Console.WriteLine($"   Time elapsed:       {stopwatch.ElapsedMilliseconds:N0}ms ({stopwatch.ElapsedMilliseconds / 1000.0:F1}s)");
        Console.WriteLine(new string('═', 80));
        Console.WriteLine();
    }

    /// <summary>
    /// Demonstrates the global lock bottleneck with TWO DIFFERENT cache keys.
    /// Proves that page1 and page2 block each other even though they're unrelated!
    /// </summary>
    public async Task RunGlobalLockContentionTestAsync()
    {
        Console.WriteLine();
        Console.WriteLine(new string('═', 80));
        Console.WriteLine($"🚧 GLOBAL LOCK CONTENTION TEST");
        Console.WriteLine($"   Testing: 'page1' and 'page2' (completely unrelated cache keys!)");
        Console.WriteLine($"   Expected: Both should fetch in PARALLEL (120s with per-key lock)");
        Console.WriteLine($"   Reality:  They run SEQUENTIALLY because of global lock (60s + 60s = 120s)");
        Console.WriteLine($"   Started at: {DateTime.Now:HH:mm:ss.fff}");
        Console.WriteLine(new string('═', 80));

        _service.ClearCache();
        
        var stopwatch = Stopwatch.StartNew();

        Console.WriteLine($"\n  [{DateTime.Now:HH:mm:ss.fff}] 🚀 Launching requests for page1 and page2 simultaneously...\n");

        // Fire requests for two DIFFERENT keys at the same time
        var task1 = _service.GetResources_GlobalAsyncLockAsync("page1");
        var task2 = _service.GetResources_GlobalAsyncLockAsync("page2");

        await Task.WhenAll(task1, task2);
        stopwatch.Stop();

        var expectedParallelSeconds = 60; // If truly parallel, ~60 seconds
        var actualMs = stopwatch.ElapsedMilliseconds;
        var wasSequential = actualMs > 100000; // More than 100 seconds = sequential

        Console.WriteLine();
        Console.WriteLine(new string('-', 80));
        Console.WriteLine($"📊 GLOBAL LOCK CONTENTION RESULTS:");
        Console.WriteLine($"   Completed at:       {DateTime.Now:HH:mm:ss.fff}");
        Console.WriteLine($"   Cache keys tested:  page1, page2");
        Console.WriteLine($"   Database calls:     {ResourceService.DbCallCount}");
        Console.WriteLine($"   Time elapsed:       {actualMs:N0}ms ({actualMs / 1000.0:F1}s)");
        Console.WriteLine();
        
        if (wasSequential)
        {
            Console.WriteLine($"   ❌ PROBLEM DETECTED!");
            Console.WriteLine($"   ❌ Expected ~{expectedParallelSeconds}s (parallel), got ~{actualMs / 1000}s (sequential)");
            Console.WriteLine($"   ❌ page2 had to WAIT for page1 to finish, even though they're unrelated!");
            Console.WriteLine($"   ❌ Global lock is causing unnecessary contention!");
        }
        else
        {
            Console.WriteLine($"   ✅ Requests ran in parallel (~{actualMs / 1000}s)");
        }
        
        Console.WriteLine(new string('═', 80));
        Console.WriteLine();
    }

    /// <summary>
    /// Demonstrates per-key locking with TWO DIFFERENT cache keys.
    /// Watch how page1 and page2 now run IN PARALLEL!
    /// </summary>
    public async Task RunPerKeyLockTestAsync()
    {
        Console.WriteLine();
        Console.WriteLine(new string('═', 80));
        Console.WriteLine($"🔐 PER-KEY LOCK TEST");
        Console.WriteLine($"   Testing: 'page1' and 'page2' (separate locks for each key!)");
        Console.WriteLine($"   Expected: Both fetch in PARALLEL (~60s total)");
        Console.WriteLine($"   Reason:   Each key has its OWN lock - no contention!");
        Console.WriteLine($"   Started at: {DateTime.Now:HH:mm:ss.fff}");
        Console.WriteLine(new string('═', 80));

        _service.ClearCache();
        
        var stopwatch = Stopwatch.StartNew();

        Console.WriteLine($"\n  [{DateTime.Now:HH:mm:ss.fff}] 🚀 Launching requests for page1 and page2 simultaneously...\n");

        // Fire requests for two DIFFERENT keys at the same time
        var task1 = _service.GetResources_PerKeyAsyncLockAsync("page1");
        var task2 = _service.GetResources_PerKeyAsyncLockAsync("page2");

        await Task.WhenAll(task1, task2);
        stopwatch.Stop();

        var actualMs = stopwatch.ElapsedMilliseconds;
        var wasParallel = actualMs < 100000; // Less than 100 seconds = parallel

        Console.WriteLine();
        Console.WriteLine(new string('-', 80));
        Console.WriteLine($"📊 PER-KEY LOCK RESULTS:");
        Console.WriteLine($"   Completed at:       {DateTime.Now:HH:mm:ss.fff}");
        Console.WriteLine($"   Cache keys tested:  page1, page2");
        Console.WriteLine($"   Database calls:     {ResourceService.DbCallCount}");
        Console.WriteLine($"   Time elapsed:       {actualMs:N0}ms ({actualMs / 1000.0:F1}s)");
        Console.WriteLine();
        
        if (wasParallel)
        {
            Console.WriteLine($"   ✅ SUCCESS! Both requests ran in PARALLEL!");
            Console.WriteLine($"   ✅ ~60s instead of ~120s - that's 2x faster!");
            Console.WriteLine($"   ✅ page1's lock didn't block page2 (different lock objects)");
        }
        else
        {
            Console.WriteLine($"   ❌ Requests still ran sequentially");
        }
        
        Console.WriteLine(new string('═', 80));
        Console.WriteLine();
    }

    /// <summary>
    /// Side-by-side comparison: Global Lock vs Per-Key Lock for multiple tenants.
    /// </summary>
    public async Task RunLockComparisonTestAsync(string[] tenantIds)
    {
        Console.WriteLine();
        Console.WriteLine(new string('═', 80));
        Console.WriteLine($"⚖️  LOCK COMPARISON: Global vs Per-Key");
        Console.WriteLine($"   Testing with {tenantIds.Length} tenants: {string.Join(", ", tenantIds)}");
        Console.WriteLine(new string('═', 80));
        Console.WriteLine();

        // First: Global Lock (sequential)
        Console.WriteLine(">>> PHASE 1: Global Lock (watch them wait in line...)\n");
        _service.ClearCache();
        
        var stopwatch1 = Stopwatch.StartNew();
        var globalTasks = tenantIds.Select(id => _service.GetResources_GlobalAsyncLockAsync(id)).ToList();
        await Task.WhenAll(globalTasks);
        stopwatch1.Stop();
        var globalTime = stopwatch1.ElapsedMilliseconds;
        var globalDbCalls = ResourceService.DbCallCount;

        Console.WriteLine();
        Console.WriteLine($"   Global Lock: {globalTime:N0}ms ({globalTime / 1000.0:F1}s), {globalDbCalls} DB calls");
        Console.WriteLine();

        // Wait a moment for visual separation
        await Task.Delay(1000);

        // Second: Per-Key Lock (parallel)
        Console.WriteLine(">>> PHASE 2: Per-Key Lock (watch them run in parallel!)\n");
        _service.ClearCache();
        
        var stopwatch2 = Stopwatch.StartNew();
        var perKeyTasks = tenantIds.Select(id => _service.GetResources_PerKeyAsyncLockAsync(id)).ToList();
        await Task.WhenAll(perKeyTasks);
        stopwatch2.Stop();
        var perKeyTime = stopwatch2.ElapsedMilliseconds;
        var perKeyDbCalls = ResourceService.DbCallCount;

        Console.WriteLine();
        Console.WriteLine(new string('-', 80));
        Console.WriteLine($"📊 COMPARISON RESULTS:");
        Console.WriteLine($"   ┌───────────────────┬────────────────┬───────────┐");
        Console.WriteLine($"   │ Strategy          │ Time           │ DB Calls  │");
        Console.WriteLine($"   ├───────────────────┼────────────────┼───────────┤");
        Console.WriteLine($"   │ Global Lock       │ {globalTime / 1000.0,8:F1}s      │ {globalDbCalls,5}     │");
        Console.WriteLine($"   │ Per-Key Lock      │ {perKeyTime / 1000.0,8:F1}s      │ {perKeyDbCalls,5}     │");
        Console.WriteLine($"   └───────────────────┴────────────────┴───────────┘");
        Console.WriteLine();
        
        var speedup = (double)globalTime / perKeyTime;
        Console.WriteLine($"   ⚡ Per-Key Lock was {speedup:F1}x faster!");
        Console.WriteLine($"   💡 With {tenantIds.Length} tenants, expected speedup: ~{tenantIds.Length}x");
        Console.WriteLine(new string('═', 80));
        Console.WriteLine();
    }
}

public record LoadTestResult
{
    public required string StrategyName { get; init; }
    public int TotalRequests { get; init; }
    public int DbCalls { get; init; }
    public long ElapsedMs { get; init; }
    public bool AllResultsValid { get; init; }
}
