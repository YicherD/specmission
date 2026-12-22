using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SpecMission.Core.Agent
{
    /// <summary>转入后台的 shell 命令：进程仍在运行，输出落到文件，完成时可通知 agent。</summary>
    public class BackgroundShellJob
    {
        public string Id { get; }
        public string Command { get; }
        public DateTime StartedAtUtc { get; }
        public string OutputPath { get; }
        /// <summary>输出文件在实际 shell 中的路径形式（WSL=/mnt/c/...，Git Bash=/c/...）。</summary>
        public string ShellOutputPath { get; internal set; } = "";
        public int? Pid { get; }
        public bool IsRunning { get; private set; } = true;
        public DateTime? FinishedAtUtc { get; private set; }

        private readonly Process _process;

        internal BackgroundShellJob(string id, string command, Process process, string outputPath)
        {
            Id = id;
            Command = command;
            StartedAtUtc = DateTime.UtcNow;
            OutputPath = outputPath;
            _process = process;
            try { Pid = process.Id; } catch { }
        }

        public double WallSeconds => Math.Max(0, (DateTime.UtcNow - StartedAtUtc).TotalSeconds);

        public string Summary
        {
            get
            {
                var line = Command.Replace('\r', ' ').Replace('\n', ' ').Trim();
                return line.Length <= 48 ? line : line.Substring(0, 48) + "…";
            }
        }

        internal void Stop()
        {
            if (!IsRunning) return;
            try
            {
                if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            }
            catch { }
        }

        internal void MarkFinished()
        {
            IsRunning = false;
            FinishedAtUtc = DateTime.UtcNow;
        }

        internal async Task WaitForExitAsync()
        {
            try { await _process.WaitForExitAsync().ConfigureAwait(false); }
            catch { }
            MarkFinished();
        }
    }

    /// <summary>后台 shell 任务注册表（每个 MissionTools 实例一份）。</summary>
    public class BackgroundShellRegistry
    {
        private readonly ConcurrentDictionary<string, BackgroundShellJob> _jobs = new();
        private readonly string _outputDir;

        public BackgroundShellRegistry(string outputDir)
        {
            _outputDir = outputDir;
            Directory.CreateDirectory(_outputDir);
        }

        public event Action<BackgroundShellJob>? JobStarted;
        public event Action<BackgroundShellJob>? JobFinished;

        public string OutputDir => _outputDir;

        public string NewId() => "sh-" + DateTime.UtcNow.ToString("HHmmss-fff");

        public IReadOnlyList<BackgroundShellJob> Jobs =>
            _jobs.Values.OrderByDescending(j => j.StartedAtUtc).ToList();

        public BackgroundShellJob? Get(string id) =>
            _jobs.TryGetValue(id, out var job) ? job : null;

        internal BackgroundShellJob Add(string id, string command, Process process)
        {
            var job = new BackgroundShellJob(id, command, process,
                Path.Combine(_outputDir, id + ".log"));
            _jobs[id] = job;
            return job;
        }

        internal void NotifyStarted(BackgroundShellJob job) => JobStarted?.Invoke(job);
        internal void NotifyFinished(BackgroundShellJob job) => JobFinished?.Invoke(job);

        public void Stop(string id)
        {
            if (!_jobs.TryGetValue(id, out var job)) return;
            job.Stop();
        }

        /// <summary>停止所有仍在运行的后台 shell（关闭任务/应用时调用，避免遗留子进程）。</summary>
        public void StopAll()
        {
            foreach (var job in _jobs.Values)
                job.Stop();
        }

        internal void Discard(string id) => _jobs.TryRemove(id, out _);

        public void Prune()
        {
            var finished = _jobs.Values.Where(j => !j.IsRunning)
                .OrderByDescending(j => j.StartedAtUtc).Skip(20).ToList();
            foreach (var job in finished)
            {
                _jobs.TryRemove(job.Id, out _);
                try
                {
                    foreach (var file in Directory.EnumerateFiles(_outputDir, job.Id + "*"))
                        File.Delete(file);
                }
                catch { }
            }
        }
    }
}
