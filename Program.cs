namespace CacheStampede;

class Program
{
    static async Task Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        
        Console.WriteLine("CACHE STAMPEDE DEMO");
        Console.WriteLine("Exploring Caching Strategies for Slow Gremlin APIs");
        Console.WriteLine();
        Console.WriteLine("This demo simulates a slow Gremlin graph database query (60 seconds).");
        Console.WriteLine("We'll explore different caching strategies and their trade-offs.");
        Console.WriteLine();
        Console.WriteLine("Note: Each test involves 60-second delays.");
        Console.WriteLine();

        var service = new ResourceService();
        var runner = new LoadRunner(service);

        // Menu-driven demo for easier testing
        while (true)
        {
            Console.WriteLine();
            Console.WriteLine("Choose a demo to run:");
            Console.WriteLine("  [0] BASELINE - No Cache (50 concurrent requests) ← Start here!");
            Console.WriteLine("  [1] NAIVE CACHE - ConcurrentDictionary (50 concurrent) ← Watch the stampede!");
            Console.WriteLine("  [2] GLOBAL LOCK - SemaphoreSlim (50 concurrent)");
            Console.WriteLine("  [3] GLOBAL LOCK CONTENTION - page1 vs page2 ← See the problem!");
            Console.WriteLine("  [4] PER-KEY LOCK - page1 vs page2 ← Watch them run in parallel!");
            Console.WriteLine("  [5] SIDE-BY-SIDE - Global vs Per-Key Lock comparison");
            Console.WriteLine("  [6] Quick comparison (5 concurrent, faster demo)");
            Console.WriteLine("  [Q] Quit");
            Console.WriteLine();
            Console.Write("Your choice: ");

            var choice = Console.ReadLine()?.ToUpper();

            switch (choice)
            {
                case "0":
                    await runner.RunBaselineTestAsync("tenant-acme-corp");
                    break;

                case "1":
                    await runner.RunNaiveCacheTestAsync("tenant-acme-corp");
                    break;

                case "2":
                    await runner.RunConcurrentRequestsAsync(
                        "tenant-beta",
                        50,
                        service.GetResources_GlobalAsyncLockAsync,
                        "Global Async Lock (SemaphoreSlim)");
                    break;

                case "3":
                    await runner.RunGlobalLockContentionTestAsync();
                    break;

                case "4":
                    await runner.RunPerKeyLockTestAsync();
                    break;

                case "5":
                    await runner.RunLockComparisonTestAsync(["tenant-A", "tenant-B", "tenant-C"]);
                    break;

                case "6":
                    Console.WriteLine("\nRunning quick comparison with 5 concurrent requests...\n");
                    
                    var baselineResult = await runner.RunConcurrentRequestsAsync(
                        "quick-baseline",
                        5,
                        service.GetResources_NoCacheAsync,
                        "Baseline (No Cache)");

                    var naiveResult = await runner.RunConcurrentRequestsAsync(
                        "quick-naive",
                        5,
                        service.GetResources_NaiveCacheAsync,
                        "Naive Cache");

                    var globalResult = await runner.RunConcurrentRequestsAsync(
                        "quick-global",
                        5,
                        service.GetResources_GlobalAsyncLockAsync,
                        "Global Async Lock");

                    var perKeyResult = await runner.RunConcurrentRequestsAsync(
                        "quick-perkey",
                        5,
                        service.GetResources_PerKeyLockAsync,
                        "Per-Key Lock");

                    PrintComparisonTable(baselineResult, naiveResult, globalResult, perKeyResult);
                    break;

                case "Q":
                    Console.WriteLine("\nThanks for exploring cache stampedes with us!");
                    return;

                default:
                    Console.WriteLine("Invalid choice. Please try again.");
                    break;
            }
        }
    }

    static void PrintComparisonTable(params LoadTestResult[] results)
    {
        Console.WriteLine();
        Console.WriteLine(new string('-', 80));
        Console.WriteLine("COMPARISON SUMMARY");
        Console.WriteLine(new string('-', 80));
        Console.WriteLine($"{"Strategy",-35} {"Requests",-12} {"DB Calls",-12} {"Time (ms)",-12}");
        Console.WriteLine(new string('-', 80));
        
        foreach (var result in results)
        {
            Console.WriteLine($"{result.StrategyName,-35} {result.TotalRequests,-12} {result.DbCalls,-12} {result.ElapsedMs,-12:N0}");
        }
        
        Console.WriteLine(new string('-', 80));
        Console.WriteLine();
        Console.WriteLine("Key Insights:");
        Console.WriteLine("   - Baseline:     Every request = 1 DB call (wasteful!)");
        Console.WriteLine("   - Naive Cache:  STAMPEDE! Multiple concurrent DB calls despite cache");
        Console.WriteLine("   - Global Lock:  1 DB call, but blocks ALL tenants");
        Console.WriteLine("   - Per-Key Lock: 1 DB call per tenant, parallel for different tenants");
        Console.WriteLine();
    }
}
