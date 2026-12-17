using DumpAnalysisPoC;

if (args.Length != 2 || args[0] is "--help" or "-h")
{
    await Console.Error.WriteLineAsync("Usage: DumpAnalysisPoC <absolute-cdb-path> <absolute-dump-path>").ConfigureAwait(false);
    return args.Length == 1 && args[0] is "--help" or "-h" ? 0 : 2;
}

var result = await DumpAnalyzer.AnalyzeAsync(args[0], args[1]).ConfigureAwait(false);
await Console.Out.WriteLineAsync($"Analysis status: {result.Status}\n{result.Message}").ConfigureAwait(false);
if (result.Output.Length > 0) { await Console.Out.WriteLineAsync(result.Output).ConfigureAwait(false); }
if (result.ErrorOutput.Length > 0) { await Console.Error.WriteLineAsync(result.ErrorOutput).ConfigureAwait(false); }
return result.Status == AnalysisStatus.Completed ? 0 : 1;
