using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Blast.API.Search;
using Blast.Core;
using Blast.Core.Interfaces;
using Blast.Core.Objects;
using Blast.Core.Results;

namespace ProcessKill.Fluent.Plugin
{
    public class ProcessKillSearchApp : ISearchApplication
    {
        private readonly SearchApplicationInfo _applicationInfo;

        public ProcessKillSearchApp()
        {
            _applicationInfo = new SearchApplicationInfo("Kill process",
                "Kill processes (yes without mercy)", ProcessKillSearchResult.KillSupportedOperations)
            {
                SearchTagName = ProcessKillSearchResult.KillTag,
                MinimumSearchLength = 1,
                SearchTagOnly = true,
                IsProcessSearchEnabled = false,
                IsProcessSearchOffline = false,
                ApplicationIconGlyph = ProcessKillSearchOperation.KillIconGlyph,
                SearchAllTime = ApplicationSearchTime.Moderate,
                DefaultSearchTags = new List<SearchTag>
                {
                    new() { Name = ProcessKillSearchResult.KillTag, IconGlyph = ProcessKillSearchOperation.KillIconGlyph },
                    new() { Name = ProcessKillSearchResult.KillAllTag, IconGlyph = ProcessKillSearchOperation.KillIconGlyph }
                }
            };
        }

        public SearchApplicationInfo GetApplicationInfo() => _applicationInfo;

        public IAsyncEnumerable<ISearchResult> SearchAsync(SearchRequest searchRequest, CancellationToken cancellationToken)
        {
            string searchedText = searchRequest.SearchedText;
            string searchedTag = searchRequest.SearchedTag;

            if (string.IsNullOrWhiteSpace(searchedText) || string.IsNullOrWhiteSpace(searchedTag) ||
                !searchedTag.Equals(ProcessKillSearchResult.KillTag, StringComparison.OrdinalIgnoreCase) &&
                !searchedTag.Equals(ProcessKillSearchResult.KillAllTag, StringComparison.OrdinalIgnoreCase))
                return SynchronousAsyncEnumerable.Empty;

            return new SynchronousAsyncEnumerable(SearchProcesses(searchedText, searchedTag));
        }

        private static IEnumerable<ISearchResult> SearchProcesses(string searchedText, string searchedTag)
        {
            var killOperationType = searchedTag.Equals(ProcessKillSearchResult.KillAllTag, StringComparison.OrdinalIgnoreCase)
                ? KillOperationType.All
                : KillOperationType.Single;

            if (int.TryParse(searchedText, out int processId))
            {
                Process? exactProcess = null;
                try
                {
                    exactProcess = Process.GetProcessById(processId);
                }
                catch
                {
                    exactProcess?.Dispose();
                }

                if (exactProcess != null)
                {
                    yield return new ProcessKillSearchResult(exactProcess.ProcessName, searchedText, 1.0, exactProcess, killOperationType);
                    exactProcess.Dispose();
                }

                var matchingProcesses = new List<(Process Process, double Score)>();
                foreach (var process in Process.GetProcesses())
                {
                    try
                    {
                        if (process.Id.ToString().Contains(searchedText))
                        {
                            matchingProcesses.Add((process, process.Id == processId ? 1.0 : 0.8));
                        }
                        else
                        {
                            process.Dispose();
                        }
                    }
                    catch
                    {
                        process.Dispose();
                    }
                }

                foreach (var (process, score) in matchingProcesses.OrderByDescending(x => x.Score))
                {
                    yield return new ProcessKillSearchResult(process.ProcessName, searchedText, score, process, killOperationType);
                    process.Dispose();
                }
                yield break;
            }

            var processNames = new HashSet<string>();
            var processes = Process.GetProcesses();
            foreach (var process in processes)
            {
                string? processName = null;
                double score = 0;
                bool shouldDispose = true;

                try
                {
                    processName = process.ProcessName;
                    if (killOperationType == KillOperationType.All && processNames.Contains(processName))
                    {
                        continue;
                    }

                    processNames.Add(processName);
                    score = processName.SearchTokens(searchedText);
                    if (score > 0)
                    {
                        shouldDispose = false;
                    }
                }
                catch
                {
                    process.Dispose();
                    continue;
                }

                if (score > 0 && processName != null)
                {
                    yield return new ProcessKillSearchResult(processName, searchedText, score, process, killOperationType);
                    process.Dispose();
                }
                else if (shouldDispose)
                {
                    process.Dispose();
                }
            }
        }

        public ValueTask<IHandleResult> HandleSearchResult(ISearchResult searchResult)
        {
            if (searchResult is not ProcessKillSearchResult processKillSearchResult)
                throw new InvalidCastException(nameof(processKillSearchResult));
            
            if (processKillSearchResult.SelectedOperation is not ProcessKillSearchOperation processKillSearchOperation)
                throw new InvalidCastException(nameof(processKillSearchOperation));

            int processId = processKillSearchResult.ProcessId;
            Process processById;
            try
            {
                processById = Process.GetProcessById(processId);
            }
            catch
            {
                return new ValueTask<IHandleResult>(new HandleResult(true, true));
            }
            
            string processName = processKillSearchResult.ProcessName + ".exe";
            string args = processKillSearchResult.KillOperationType switch
            {
                KillOperationType.All => $"/im \"{processName}\"",
                KillOperationType.Single => $"/pid {processId}",
                _ => throw new ArgumentOutOfRangeException()
            };

            Process.Start(new ProcessStartInfo
            {
                FileName = "taskkill",
                Arguments = "/f " + args,
                Verb = processKillSearchOperation.RunAsAdmin ? "runas" : string.Empty,
                CreateNoWindow = !processKillSearchOperation.RunAsAdmin,
                UseShellExecute = processKillSearchOperation.RunAsAdmin
            })?.Dispose();

            bool removeResult = false;
            try
            {
                removeResult = processById.WaitForExit(5000);
            }
            catch
            {
                // process did not close
            }
            
            processById.Dispose();

            processKillSearchResult.RemoveResult = removeResult;
            return new ValueTask<IHandleResult>(new HandleResult(true, false));
        }
    }
}