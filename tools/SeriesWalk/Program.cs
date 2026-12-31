using Riftbound.ConformanceTests;
using Riftbound.CardCatalog;

// rules single|series firstSeed count
if (args.FirstOrDefault() == "rules")
{
    if (args is not ["rules", "single" or "series", var first, var count]
        || !int.TryParse(first, out var start) || !int.TryParse(count, out var size)
        || start < 0 || size < 1 || (long)start + size > int.MaxValue)
    {
        Console.Error.WriteLine("Usage: SeriesWalk rules single|series firstSeed count");
        return 2;
    }
    var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
    // Public catalog only. No decklists, hands or hidden placements in the log.
    var pool = catalog.Cards.Where(c => !c.CardCategoryName.Contains("指示物")
        && Riftbound.Engine.ChinaStandardBanList.IsAllowed(c, Riftbound.Engine.OfficialDeckFormat.ChinaStandard20260724));
    Console.WriteLine("POOL " + System.Text.Json.JsonSerializer.Serialize(pool.Select(c => c.CardNo)));
    var errors = 0;
    await Parallel.ForEachAsync(Enumerable.Range(start, size),
        new ParallelOptions { MaxDegreeOfParallelism = 2 }, async (seed, _) =>
    {
        var audit = new RuleAudit(catalog);
        var walk = new SeriesWalk(seed);
        try
        {
            await walk.PlayStandard(args[1] == "series", audit.Step);
            Console.WriteLine($"DONE {audit.Report(seed)}");
            if (!audit.Passed) Interlocked.Increment(ref errors);
        }
        catch (Exception error)
        {
            Interlocked.Increment(ref errors);
            var frame = error.StackTrace?.Split('\n').FirstOrDefault(line =>
                line.Contains("SeriesWalk.") || line.Contains("RuleAudit."));
            Console.WriteLine($"STOP {audit.Report(seed)} {error.GetType().Name} {frame?.Trim()}");
        }
    });
    return errors == 0 ? 0 : 1;
}

// Supply a range, or --seeds followed by just the series to reproduce.
if (args is ["battlefields", var startSeed, var seedCount])
{
    var failures = 0;
    await Parallel.ForEachAsync(Enumerable.Range(int.Parse(startSeed), int.Parse(seedCount)),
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
