using System.Collections.Concurrent;

namespace CacheStampede;

/// <summary>
/// Simulates a resource that we fetch from a slow Gremlin graph database.
/// </summary>
public record Resource(string Id, string Name, DateTime FetchedAt);

/// <summary>
/// Cache entry wrapper that stores the resource list along with metadata.
/// </summary>
public record CacheEntry(List<Resource> Resources, DateTime CachedAt);

/// <summary>
/// Contains all caching strategy variants - from no cache to per-key locking.
/// Each method demonstrates a different approach to handling concurrent access.
/// </summary>
public class ResourceService
{
    // Naive cache using ConcurrentDictionary
    private readonly ConcurrentDictionary<string, CacheEntry> _naiveCache = new();
    
    // Simple cache (stores single resource as marker)
    private readonly ConcurrentDictionary<string, Resource> _cache = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _keyLocks = new();
    private readonly SemaphoreSlim _globalLock = new(1, 1);
    
    private static int _dbCallCount = 0;
    public static int DbCallCount => _dbCallCount;
    public static void ResetDbCallCount() => Interlocked.Exchange(ref _dbCallCount, 0);

    /// <summary>
    /// Simulates a painfully slow Gremlin query against Cosmos DB.
    /// In real life, this traverses graph relationships and can take 30-60+ seconds.
    /// Increments the DB call counter for tracking how many times we hit the database.
    /// </summary>
    private async Task<List<Resource>> SimulateGremlinQueryAsync(string tenantId)
    {
        var callNumber = Interlocked.Increment(ref _dbCallCount);
        var timestamp = DateTime.Now.ToString("HH:mm:ss.fff");
        Console.WriteLine($"  [{timestamp}] 🐢 DB call #{callNumber} STARTED - Gremlin query for tenant '{tenantId}'");
        
        // Simulating that agonizing 60-second Gremlin query
        // g.V().hasLabel('resource').has('tenantId', tenantId).out('belongsTo').out('hasPermission')...
        await Task.Delay(60000);
        
        timestamp = DateTime.Now.ToString("HH:mm:ss.fff");
        Console.WriteLine($"  [{timestamp}] ✅ DB call #{callNumber} COMPLETED - Gremlin query for tenant '{tenantId}'");
        
        // Return some fake resources
        return
        [
            new Resource($"{tenantId}-res-1", $"Resource 1 for {tenantId}", DateTime.UtcNow),
            new Resource($"{tenantId}-res-2", $"Resource 2 for {tenantId}", DateTime.UtcNow),
            new Resource($"{tenantId}-res-3", $"Resource 3 for {tenantId}", DateTime.UtcNow)
        ];
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // VARIANT 1: BASELINE - NO CACHE
    // Every single request hits the database. Simple, but brutal at scale.
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// BASELINE: No cache at all.
    /// Every single request triggers a full Gremlin traversal.
    /// Works fine when you're the only developer testing locally...
    /// </summary>
    public async Task<List<Resource>> GetResources_NoCacheAsync(string tenantId)
    {
        // Every. Single. Request. Hits. The. Database.
        return await SimulateGremlinQueryAsync(tenantId);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // VARIANT 2: NAIVE CACHE (ConcurrentDictionary)
    // "Just add a cache" - the classic first attempt that seems bulletproof.
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// NAIVE CACHE: Simple check-then-fetch-then-store pattern.
    /// Uses ConcurrentDictionary which is thread-safe... but is that enough?
    /// Cache key format: "resource-list:v1:{tenantId}"
    /// </summary>
    public async Task<List<Resource>> GetResources_NaiveCacheAsync(string tenantId)
    {
        // Build our cache key
        var cacheKey = $"resource-list:v1:{tenantId}";
        
        // Step 1: Check the cache
        if (_naiveCache.TryGetValue(cacheKey, out var cacheEntry))
        {
            Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] 💨 Cache HIT for key '{cacheKey}'");
            return cacheEntry.Resources;
        }

        // Step 2: Cache miss - we need to fetch from DB
        Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] ❌ Cache MISS for key '{cacheKey}'");
        
        // Step 3: Call the slow database
        var resources = await SimulateGremlinQueryAsync(tenantId);
        
        // Step 4: Store in cache for next time
        var newEntry = new CacheEntry(resources, DateTime.UtcNow);
        _naiveCache.TryAdd(cacheKey, newEntry);
        Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] 📥 Cached result for key '{cacheKey}'");
        
        return resources;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // VARIANT 3: SIMPLE CACHE (same issue, different structure)
    // Looks innocent enough... but has a nasty race condition.
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Simple ConcurrentDictionary cache.
    /// The check-then-fetch pattern creates a race condition window.
    /// </summary>
    public async Task<List<Resource>> GetResources_SimpleCacheAsync(string tenantId)
    {
        if (_cache.TryGetValue(tenantId, out var cached))
        {
            Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] 💨 Cache HIT for tenant '{tenantId}'");
            // Return the cached list (we store first resource as marker)
            return [cached];
        }

        Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] ❌ Cache MISS for tenant '{tenantId}'");
        
        // Here's the problem: multiple threads can reach this point simultaneously
        var resources = await SimulateGremlinQueryAsync(tenantId);
        
        // Store first resource as cache marker
        if (resources.Count > 0)
            _cache.TryAdd(tenantId, resources[0]);
        
        return resources;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // VARIANT 4: GLOBAL ASYNC LOCK (SemaphoreSlim)
    // Solves the stampede... but creates a traffic jam for ALL keys.
    // Why SemaphoreSlim? Because C#'s `lock` keyword cannot be used with `await`!
    // ═══════════════════════════════════════════════════════════════════════════

    // Global async lock - only one thread can hold this at a time
    private readonly SemaphoreSlim _globalAsyncLock = new(1, 1);
    
    // Timeout to prevent indefinite waiting (90 seconds > our 60-second query)
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(90);

    /// <summary>
    /// Global async lock with SemaphoreSlim.
    /// Pattern:
    ///   1. Fast cache check (no lock needed for reads)
    ///   2. WaitAsync with timeout (async-friendly!)
    ///   3. Double-check cache inside lock
    ///   4. Fetch from DB once
    ///   5. Release lock in finally block
    /// </summary>
    public async Task<List<Resource>> GetResources_GlobalAsyncLockAsync(string tenantId)
    {
        var cacheKey = $"resource-list:v1:{tenantId}";
        
        // ══════════════════════════════════════════════════════════════════════
        // STEP 1: Fast cache check (no lock needed - ConcurrentDictionary is safe)
        // ══════════════════════════════════════════════════════════════════════
        if (_naiveCache.TryGetValue(cacheKey, out var cached))
        {
            Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] 💨 Cache HIT for tenant '{tenantId}'");
            return cached.Resources;
        }

        Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] ❌ Cache MISS for tenant '{tenantId}' - acquiring lock...");

        // ══════════════════════════════════════════════════════════════════════
        // STEP 2: Acquire lock with timeout (async-friendly!)
        // ══════════════════════════════════════════════════════════════════════
        var acquired = await _globalAsyncLock.WaitAsync(LockTimeout);
        
        if (!acquired)
        {
            Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] ⏰ TIMEOUT waiting for lock - falling back to direct DB call");
            // Timeout: fall back to direct call (better than hanging forever)
            return await SimulateGremlinQueryAsync(tenantId);
        }

        try
        {
            // ══════════════════════════════════════════════════════════════════
            // STEP 3: Double-check cache (another thread may have populated it)
            // ══════════════════════════════════════════════════════════════════
            if (_naiveCache.TryGetValue(cacheKey, out cached))
            {
                Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] 💨 Cache HIT (after lock) for tenant '{tenantId}'");
                return cached.Resources;
            }

            Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] 🔒 Acquired GLOBAL lock for tenant '{tenantId}'");
            
            // ══════════════════════════════════════════════════════════════════
            // STEP 4: Fetch from database (only ONE thread does this)
            // ══════════════════════════════════════════════════════════════════
            var resources = await SimulateGremlinQueryAsync(tenantId);
            
            // Store in cache
            var entry = new CacheEntry(resources, DateTime.UtcNow);
            _naiveCache.TryAdd(cacheKey, entry);
            Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] 📥 Cached result for tenant '{tenantId}'");
            
            return resources;
        }
        finally
        {
            // ══════════════════════════════════════════════════════════════════
            // STEP 5: Always release the lock (even if exception thrown)
            // ══════════════════════════════════════════════════════════════════
            _globalAsyncLock.Release();
            Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] 🔓 Released GLOBAL lock for tenant '{tenantId}'");
        }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // VARIANT 5: PER-KEY ASYNC LOCK (SemaphoreSlim per cache key)
    // The sweet spot - prevents stampedes while allowing parallelism for different keys.
    // Each cache key gets its own lock! page1 and page2 can run in parallel!
    // ═══════════════════════════════════════════════════════════════════════════

    // Per-key locks - each cache key gets its own SemaphoreSlim
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _perKeyLocks = new();

    /// <summary>
    /// Per-key async lock with SemaphoreSlim.
    /// Key insight: ConcurrentDictionary.GetOrAdd is atomic - we'll never create duplicate locks!
    /// 
    /// Benefits:
    ///   - page1 and page2 can fetch IN PARALLEL (different locks)
    ///   - Multiple requests for page1 still coordinate (same lock)
    ///   - Best of both worlds!
    /// </summary>
    public async Task<List<Resource>> GetResources_PerKeyAsyncLockAsync(string key)
    {
        var cacheKey = $"resource-list:v1:{key}";
        
        // ══════════════════════════════════════════════════════════════════════
        // STEP 1: Fast cache check (no lock needed)
        // ══════════════════════════════════════════════════════════════════════
        if (_naiveCache.TryGetValue(cacheKey, out var cached))
        {
            Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] 💨 Cache HIT for key '{key}'");
            return cached.Resources;
        }

        Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] ❌ Cache MISS for key '{key}' - acquiring per-key lock...");

        // ══════════════════════════════════════════════════════════════════════
        // STEP 2: Get or create a lock SPECIFIC TO THIS KEY
        // GetOrAdd is atomic - even if 50 threads call this simultaneously,
        // they all get the SAME SemaphoreSlim instance for the same key!
        // ══════════════════════════════════════════════════════════════════════
        var keyLock = _perKeyLocks.GetOrAdd(cacheKey, _ => new SemaphoreSlim(1, 1));
        
        var acquired = await keyLock.WaitAsync(LockTimeout);
        
        if (!acquired)
        {
            Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] ⏰ TIMEOUT waiting for per-key lock - falling back to direct DB call");
            return await SimulateGremlinQueryAsync(key);
        }

        try
        {
            // ══════════════════════════════════════════════════════════════════
            // STEP 3: Double-check cache (another thread may have populated it)
            // ══════════════════════════════════════════════════════════════════
            if (_naiveCache.TryGetValue(cacheKey, out cached))
            {
                Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] 💨 Cache HIT (after lock) for key '{key}'");
                return cached.Resources;
            }

            Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] 🔐 Acquired PER-KEY lock for key '{key}'");
            
            // ══════════════════════════════════════════════════════════════════
            // STEP 4: Fetch from database
            // ══════════════════════════════════════════════════════════════════
            var resources = await SimulateGremlinQueryAsync(key);
            
            // Store in cache
            var entry = new CacheEntry(resources, DateTime.UtcNow);
            _naiveCache.TryAdd(cacheKey, entry);
            Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] 📥 Cached result for key '{key}'");
            
            return resources;
        }
        finally
        {
            // ══════════════════════════════════════════════════════════════════
            // STEP 5: Release THIS KEY's lock (other keys are unaffected!)
            // ══════════════════════════════════════════════════════════════════
            keyLock.Release();
            Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] 🔓 Released PER-KEY lock for key '{key}'");
        }
    }

    /// <summary>
    /// Legacy per-key lock (for backwards compatibility).
    /// </summary>
    public async Task<List<Resource>> GetResources_PerKeyLockAsync(string tenantId)
    {
        return await GetResources_PerKeyAsyncLockAsync(tenantId);
    }

    /// <summary>
    /// Clears all caches between demo runs.
    /// </summary>
    public void ClearCache()
    {
        _naiveCache.Clear();
        _cache.Clear();
        ResetDbCallCount();
    }
}
