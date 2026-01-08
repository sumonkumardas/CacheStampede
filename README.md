# How We Fixed Our Cache Stampede Problem

*From 50 database calls to 1—a practical guide to caching in .NET*

---

We had a slow API endpoint. To speed it up, we added a cache. Simple, right?

Except 50 users hitting the endpoint at the same time still triggered 50 database queries—even with caching enabled. This is what we learned fixing it.

## The Setup

We had a simple API: "Get resources for this tenant." The catch? Our data lived in Cosmos DB with Gremlin API. Graph traversals. Permission hierarchies. The whole nine yards.

Each query took **60 seconds**.

```csharp
// Simulating our painfully slow Gremlin query
await Task.Delay(60000);
```

Locally, this felt fine. One request, one minute, done. We shipped it.

But what if fifty users open their dashboards at the same time?

```mermaid
sequenceDiagram
    participant U as 50 Users
    participant API
    participant DB as Cosmos DB

    U->>API: GET /resources (x50)
    API->>DB: Query #1
    API->>DB: Query #2
    API->>DB: ...
    API->>DB: Query #50
    Note over DB: 50 identical queries running
```

Fifty identical queries. Fifty times the cost. Our finance team had questions.

---

## "Just Add a Cache"

The fix seemed obvious:

```csharp
private readonly ConcurrentDictionary<string, CacheEntry> _cache = new();

public async Task<List<Resource>> GetResourcesAsync(string tenantId)
{
    if (_cache.TryGetValue(tenantId, out var cached))
        return cached.Resources;  // Cache hit!

    var resources = await SlowGremlinQuery(tenantId);  // 60 seconds...
    
    _cache.TryAdd(tenantId, new CacheEntry(resources));
    return resources;
}
```

Tested locally. First request: cache miss. Second request: instant hit. **Perfect.** Ship it.

We were so confident. `ConcurrentDictionary` is thread-safe! What could go wrong?

---

## The Stampede

Monday morning again. Fifty users. Same tenant.

```
09:00:00.003  Cache MISS
09:00:00.003  Cache MISS  
09:00:00.004  Cache MISS
... (47 more)
09:00:00.005  DB call #1 STARTED
09:00:00.006  DB call #2 STARTED
... (48 more)
```

**Still 50 database calls.** The cache didn't help at all.

Here's why: all 50 requests check the cache *before* anyone stores a result. During the 60-second query, the cache is empty. Everyone sees a miss. Everyone calls the database.

```mermaid
flowchart LR
    R1[Request 1] --> C{Cache}
    R2[Request 2] --> C
    R50[Request 50] --> C
    C -->|All MISS| DB[(Database)]
    
    style C fill:#ff6b6b
```

This is called a **cache stampede**—also known as thundering herd or dog-piling. It happens on cold starts, deployments, TTL expiry. Anywhere multiple requests hit an empty cache simultaneously.

The cruel irony? All 50 queries return *identical data*. The database doesn't care. It does the work 50 times anyway.

---

## The Lock

We needed requests to *wait* for the first one to finish. The solution: use a lock so only one thread fetches while others wait.

For async code, `SemaphoreSlim` is the right tool:

```csharp
private readonly SemaphoreSlim _lock = new(1, 1);

public async Task<List<Resource>> GetResourcesAsync(string tenantId)
{
    // Fast path: check cache without lock
    if (_cache.TryGetValue(tenantId, out var cached))
        return cached.Resources;

    await _lock.WaitAsync();
    try
    {
        // Double-check: someone else might have populated it
        if (_cache.TryGetValue(tenantId, out cached))
            return cached.Resources;

        var resources = await SlowGremlinQuery(tenantId);
        _cache.TryAdd(tenantId, new CacheEntry(resources));
        return resources;
    }
    finally
    {
        _lock.Release();
    }
}
```

The double-check is crucial. Without it, waiting requests would still call the database after acquiring the lock.

Now: **1 database call instead of 50.**

---

## The Traffic Jam

We celebrated. Then we noticed something weird.

The *resources* page was fast. But now the *projects* page was slow. Different endpoints. Different cache keys. Why would fixing one break the other?

Because: **one lock for everything**.

```
page1 and page2 request simultaneously:

10:00:00  page1 acquires global lock
10:00:00  page2 waits...
10:01:00  page1 releases lock
10:01:00  page2 finally acquires lock
10:02:00  page2 releases lock

Total: 120 seconds instead of 60
```

Two unrelated cache keys, forced to run sequentially.

| Keys | With Global Lock | Optimal |
|------|------------------|---------|
| 2 | 120s | 60s |
| 10 | 600s (10 min!) | 60s |

We traded a stampede for a traffic jam.

---

## Per-Key Locks

The fix: a lock *per cache key*.

```csharp
private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

public async Task<List<Resource>> GetResourcesAsync(string tenantId)
{
    if (_cache.TryGetValue(tenantId, out var cached))
        return cached.Resources;

    // Each key gets its own lock
    var keyLock = _locks.GetOrAdd(tenantId, _ => new SemaphoreSlim(1, 1));
    
    await keyLock.WaitAsync();
    try
    {
        if (_cache.TryGetValue(tenantId, out cached))
            return cached.Resources;

        var resources = await SlowGremlinQuery(tenantId);
        _cache.TryAdd(tenantId, new CacheEntry(resources));
        return resources;
    }
    finally
    {
        keyLock.Release();
    }
}
```

`GetOrAdd` is atomic—50 threads get the *same* `SemaphoreSlim` for the same key. Different keys get different locks.

Now page1 and page2 run in parallel. Same-key requests still coordinate. **Best of both worlds.**

```mermaid
flowchart LR
    subgraph "Different keys = parallel"
        P1[page1] --> L1{Lock 1}
        P2[page2] --> L2{Lock 2}
        L1 --> DB[(DB)]
        L2 --> DB
    end
    
    style L1 fill:#6bcb77
    style L2 fill:#4ecdc4
```

---

## The Distributed Problem

We deployed. Life was good. For about a week.

Then DevOps scaled us to three instances behind a load balancer. And our logs showed 3 database calls per cache miss instead of 1.

The problem: **locks live in memory**. Each instance has its own `SemaphoreSlim`. They don't talk to each other.

```mermaid
flowchart TB
    LB{Load Balancer} --> A[Instance A]
    LB --> B[Instance B]
    LB --> C[Instance C]
    
    A --> DB[(Database)]
    B --> DB
    C --> DB
```

Three instances. Three independent stampedes. Our in-memory solution couldn't cross the process boundary.

---

## HybridCache: The Grown-Up Solution

Enter `Microsoft.Extensions.Caching.Hybrid`. Shipped with .NET 9, battle-tested in .NET 10.

```csharp
// Registration
builder.Services.AddHybridCache();
builder.Services.AddStackExchangeRedisCache(o => 
    o.Configuration = "localhost:6379");

// Usage
public async Task<List<Resource>> GetResourcesAsync(string tenantId)
{
    return await _cache.GetOrCreateAsync(
        $"resources:{tenantId}",
        async ct => await SlowGremlinQuery(tenantId, ct)
    );
}
```

That's it. No locks. No double-check. One method call.

```mermaid
flowchart LR
    R[Request] --> L1{L1: Memory}
    L1 -->|Miss| L2{L2: Redis}
    L2 -->|Miss| DB[(Database)]
    
    style L1 fill:#6bcb77
    style L2 fill:#4ecdc4
    style DB fill:#ff6b6b
```

HybridCache gives you:

- **L1 (memory)**: Nanosecond access, per-instance
- **L2 (Redis)**: Millisecond access, shared across instances
- **Stampede protection**: Built-in, even across instances
- **Stale-while-revalidate**: Serve old data while refreshing

All instances share L2. Only one calls the database.

---

## What We Ship Today

```csharp
builder.Services.AddHybridCache(options =>
{
    options.DefaultEntryOptions = new HybridCacheEntryOptions
    {
        Expiration = TimeSpan.FromMinutes(30),
        LocalCacheExpiration = TimeSpan.FromMinutes(5)
    };
});
```

| Metric | Before | After |
|--------|--------|-------|
| Cold start (50 requests) | 50 DB calls | 1 DB call |
| 10 instances, same request | 10 DB calls | 1 DB call |
| Average latency | 60,000ms | 5ms |

---

## Lessons Learned

**1. Thread-safe does not mean stampede-safe**

`ConcurrentDictionary` handles concurrent access. It doesn't make check-then-store atomic.

**2. Locks are local**

`SemaphoreSlim` works within a process. Scale to multiple instances? You need distributed coordination.

**3. Don't roll your own**

We spent weeks on race conditions, lock timeouts, and distributed stampedes. HybridCache does it all.

**4. The cache hierarchy matters**

```
L1 (Memory)  ->  Fast, per-instance
L2 (Redis)   ->  Shared, slight latency
Origin (DB)  ->  Slow, authoritative
```

Skip L2? Every instance hammers your database. Skip L1? Every request hits Redis.

---

## The Journey

```mermaid
graph LR
    A[No Cache] --> B[Naive Cache]
    B -->|Stampede| C[Global Lock]
    C -->|Traffic Jam| D[Per-Key Lock]
    D -->|Scale Out| E[Distributed Stampede]
    E -->|HybridCache| F[Done]
    
    style A fill:#ff6b6b
    style B fill:#ff6b6b
    style C fill:#ffd93d
    style D fill:#ffd93d
    style E fill:#ff6b6b
    style F fill:#6bcb77
```

---

## Try It Yourself

This repo includes a working demo:

```bash
cd CacheStampede
dotnet run
```

Each test has 60-second delays to simulate real queries.

---

*Have you dealt with cache stampedes? Drop a comment below.*

**Tags**: #dotnet #caching #performance #redis #hybridcache
