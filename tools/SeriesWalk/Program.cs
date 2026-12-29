using Riftbound.ConformanceTests;

var start = args.Length > 0 ? int.Parse(args[0]) : 612291;
var count = args.Length > 1 ? int.Parse(args[1]) : 60;
var failed = 0;
await Parallel.ForEachAsync(Enumerable.Range(start, count), new ParallelOptions { MaxDegreeOfParallelism = 2 }, async (seed, _) =>
{
    var walk = new SeriesWalk(seed);
    try
    {
        await walk.Play();
        Console.WriteLine($"PASS {seed} {walk.Summary()}");
    }
    catch (Exception error)
    {
        Interlocked.Increment(ref failed);
        Console.WriteLine($"FAIL {seed} {walk.Summary()} {error}");
    }
});
return failed == 0 ? 0 : 1;
