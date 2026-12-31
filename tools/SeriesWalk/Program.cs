using Riftbound.ConformanceTests;

// Supply a range, or --seeds followed by just the series to reproduce.
if (args is ["battlefields", var startSeed, var size])
{
    var failures = 0;
    await Parallel.ForEachAsync(Enumerable.Range(int.Parse(startSeed), int.Parse(size)),
        new ParallelOptions { MaxDegreeOfParallelism = 2 }, async (seed, _) =>
    {
        var checks = new BattlefieldWalkChecks();
        var series = seed % 2 != 0;
        try
        {
            await new SeriesWalk(seed).PlayStandard(series, checks.Step);
            Console.WriteLine($"PASS {seed} {(series ? "series" : "single")} {checks.Games} {checks.Steps} {checks.OpenChecks} {checks.Duels}");
        }
        catch (Exception error)
        {
            Interlocked.Increment(ref failures);
            Console.WriteLine($"FAIL {seed} game {checks.Games} step {checks.Steps} {error}");
        }
    });
    return failures == 0 ? 0 : 1;
}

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
