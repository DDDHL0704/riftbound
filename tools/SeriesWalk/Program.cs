using Riftbound.ConformanceTests;
using Riftbound.CardCatalog;

if (args is ["ward"])
{
    var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
    foreach (var source in ActivatedWardWalk.Sources)
    {
        var audit = new RuleAudit(catalog);
        await ActivatedWardWalk.Play(source, audit.Step);
        Console.WriteLine($"WARD {source} {audit.Report(424242, null)}");
        if (!audit.Passed || audit.SkillShields != 1) return 1;
    }
    return 0;
}

// Residues 0/1/2 select standard single, standard series and sealed series.
if (args.FirstOrDefault() == "prompts")
{
    if (args is not ["prompts", var first, var count] || !int.TryParse(first, out var start)
        || !int.TryParse(count, out var size) || start < 0 || size < 1 || (long)start + size > int.MaxValue)
        return 2;
    var errors = 0;
    await Parallel.ForEachAsync(Enumerable.Range(start, size),
        new ParallelOptions { MaxDegreeOfParallelism = 2 }, async (seed, _) =>
    {
        var audit = new PromptCommandAuditTests.Walk(seed);
        try
        {
            await audit.Run();
            Console.WriteLine($"DONE {audit.Report()}");
            if (!audit.Passed) Interlocked.Increment(ref errors);
        }
        catch (Exception error)
        {
            Interlocked.Increment(ref errors);
            var frame = error.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("ConformanceTests"));
            Console.WriteLine($"STOP {audit.Report()} {error.GetType().Name} {frame?.Trim()}");
        }
    });
    return errors == 0 ? 0 : 1;
}

// rules single|series|sealed|draft firstSeed count [preferredCardNosFile]
if (args.FirstOrDefault() == "rules")
{
    var limited = args.Length >= 2 && args[1] is "sealed" or "draft";
    if (args is not ["rules", "single" or "series" or "sealed" or "draft", var first, var count, ..]
        || args.Length > (limited || args[1] == "single" ? 5 : 4)
        || !int.TryParse(first, out var start) || !int.TryParse(count, out var seriesCount)
        || start < 0 || seriesCount < 1 || (long)start + seriesCount > int.MaxValue)
    {
        Console.Error.WriteLine("Usage: SeriesWalk rules single|series|sealed|draft firstSeed count [preferredCardNosFile]");
        return 2;
    }
    var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
    if (!limited)
    {
        // Public catalog only. No decklists, hands or hidden placements in the log.
        var pool = catalog.Cards.Where(c => !c.CardCategoryName.Contains("指示物")
            && Riftbound.Engine.ChinaStandardBanList.IsAllowed(c, Riftbound.Engine.OfficialDeckFormat.ChinaStandard20260724));
        Console.WriteLine("POOL " + System.Text.Json.JsonSerializer.Serialize(pool.Select(c => c.CardNo)));
    }
    var errors = 0;
    var targets = args.Length == 5 ? File.ReadLines(args[4]).Select(s => s.Trim()).Where(s => s.Length > 0).ToHashSet()
        : new HashSet<string>();
    var plan = !limited && targets.Count > 0 ? new ConstructedTargets(catalog, targets) : null;
    if (plan != null)
    {
        var (games, included) = plan.Coverage(start);
        Console.WriteLine($"PLAN first={start} games={games} included={included}/{targets.Count}");
    }
    if (limited) LimitedCoverage.Catalog(catalog);
    // A one-series run must reproduce the reported seed with the same preferences.
    var batch = seriesCount > 1 && targets.Count > 0 && args[1] == "sealed"
        ? await LimitedCoverage.Seeds(start, seriesCount, catalog, targets) : Enumerable.Range(start, seriesCount);
    // Pool all seats and seeds in this shard. Do not print decklists or private object IDs.
    var coverage = new Dictionary<string, Dictionary<string, int>>();
    await Parallel.ForEachAsync(batch,
        new ParallelOptions { MaxDegreeOfParallelism = 2 }, async (seed, _) =>
    {
        var audit = new RuleAudit(catalog, coverage);
        var walk = new SeriesWalk(seed) { InspectPayment = audit.InspectPayment };
        try
        {
            if (limited) await walk.PlayLimited(args[1], targets, audit.PaymentStep);
            else if (plan != null) await walk.PlayPreferred(plan, audit.PaymentStep);
            else await walk.PlayStandard(args[1] == "series", audit.PaymentStep);
            Console.WriteLine($"DONE {audit.Report(seed, limited ? walk.LimitedSummary() : null)}");
            if (!audit.Passed || walk.HasPromptMismatch) Interlocked.Increment(ref errors);
        }
        catch (Exception error)
        {
            Interlocked.Increment(ref errors);
            var frame = error.StackTrace?.Split('\n').FirstOrDefault(line =>
                line.Contains("SeriesWalk.") || line.Contains("RuleAudit.") || line.Contains("PaymentAudit."));
            Console.WriteLine($"STOP {audit.Report(seed, limited || plan != null ? walk.LimitedSummary() : null)} {error.GetType().Name} {frame?.Trim()}");
        }
    });
    Console.WriteLine("COVERAGE " + System.Text.Json.JsonSerializer.Serialize(coverage));
    return errors == 0 ? 0 : 1;
}

if (args.FirstOrDefault() == "pairs") return await PairedWalk.Run(args);

// Rotate single, constructed best-of-three and sealed best-of-three.
if (args.FirstOrDefault() == "resume")
{
    if (args is not ["resume", var firstText, var countText] || !int.TryParse(firstText, out var firstSeed)
        || !int.TryParse(countText, out var total) || firstSeed < 0 || total < 1 || (long)firstSeed + total > int.MaxValue)
    {
        Console.Error.WriteLine("Usage: SeriesWalk resume firstSeed count");
        return 2;
    }
    var differences = 0;
    await Parallel.ForEachAsync(Enumerable.Range(firstSeed, total),
        new ParallelOptions { MaxDegreeOfParallelism = 2 }, async (seed, _) =>
    {
        var audit = new SeriesResumeWalk(seed);
        if (!await audit.Play()) Interlocked.Increment(ref differences);
    });
    return differences == 0 ? 0 : 1;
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
