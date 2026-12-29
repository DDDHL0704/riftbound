using Riftbound.ConformanceTests;

// Supply a range, or --seeds followed by just the series to reproduce.
var seeds = args.FirstOrDefault() == "--seeds"
    ? args.Skip(1).Select(int.Parse)
    : Enumerable.Range(args.Length > 0 ? int.Parse(args[0]) : 612438, args.Length > 1 ? int.Parse(args[1]) : 60);
var failed = 0;
await Parallel.ForEachAsync(seeds, new ParallelOptions { MaxDegreeOfParallelism = 2 }, async (seed, _) =>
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
