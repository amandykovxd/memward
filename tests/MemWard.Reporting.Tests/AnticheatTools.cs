using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace MemWard.Reporting.Tests
{
    /// <summary>
    /// A test that runs anticheat's own Python tools. It is skipped unless MEMWARD_ANTICHEAT_DIR points to a
    /// checkout of github.com/amandykovxd/anticheat and Python 3.9 or newer is found; with
    /// MEMWARD_REQUIRE_ANTICHEAT=1 (as in CI) a missing prerequisite fails the test instead.
    /// </summary>
    public sealed class AnticheatToolsFactAttribute : FactAttribute
    {
        public AnticheatToolsFactAttribute()
        {
            Skip = AnticheatTools.SkipReason;
        }
    }

    internal sealed record ProcessResult(int ExitCode, string Output, string Error)
    {
        public override string ToString() =>
            "exit code " + ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\nstdout:\n" + Output + "\nstderr:\n" + Error;
    }

    internal static class AnticheatTools
    {
        internal const string DirectoryVariable = "MEMWARD_ANTICHEAT_DIR";
        internal const string PythonVariable = "MEMWARD_PYTHON";
        internal const string RequireVariable = "MEMWARD_REQUIRE_ANTICHEAT";

        private static readonly Lazy<Setup> Discovered = new Lazy<Setup>(Discover);

        /// <summary>Why the tests are skipped, or <c>null</c> when they run.</summary>
        internal static string? SkipReason =>
            Discovered.Value.Problem is null || Environment.GetEnvironmentVariable(RequireVariable) == "1"
                ? null
                : Discovered.Value.Problem;

        internal static string Script(string name) => Path.Combine(Require().Directory!, "tools", name);

        internal static IReadOnlyList<string> Python => Require().Python!;

        /// <summary>Starts Python with <paramref name="arguments"/>.</summary>
        internal static ProcessStartInfo PythonStartInfo(IEnumerable<string> arguments, IDictionary<string, string>? environment)
        {
            var command = new List<string>(Python);
            command.AddRange(arguments);
            return CommandStartInfo(command, environment);
        }

        /// <summary>Runs one of anticheat's tools to completion.</summary>
        internal static async Task<ProcessResult> RunAsync(string script, IEnumerable<string> arguments, IDictionary<string, string>? environment = null)
        {
            var all = new List<string> { Script(script) };
            all.AddRange(arguments);
            using var process = new Process { StartInfo = PythonStartInfo(all, environment) };
            process.Start();
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException(script + " did not finish within two minutes.");
            }

            return new ProcessResult(process.ExitCode, await output, await error);
        }

        private static Setup Require()
        {
            Setup setup = Discovered.Value;
            if (setup.Problem != null)
            {
                throw new InvalidOperationException(setup.Problem + " (" + RequireVariable + "=1 turns this skip into a failure.)");
            }

            return setup;
        }

        private static ProcessStartInfo CommandStartInfo(List<string> command, IDictionary<string, string>? environment)
        {
            var info = new ProcessStartInfo(command[0])
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetTempPath(),
            };
            for (int i = 1; i < command.Count; i++)
            {
                info.ArgumentList.Add(command[i]);
            }

            // Keep the anticheat checkout clean and the tools' output UTF-8 on every platform.
            info.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
            info.Environment["PYTHONUTF8"] = "1";
            info.Environment["PYTHONIOENCODING"] = "utf-8";
            if (environment != null)
            {
                foreach (KeyValuePair<string, string> pair in environment)
                {
                    info.Environment[pair.Key] = pair.Value;
                }
            }

            return info;
        }

        private static Setup Discover()
        {
            string? directory = Environment.GetEnvironmentVariable(DirectoryVariable);
            if (string.IsNullOrEmpty(directory))
            {
                return new Setup(null, null, "Set " + DirectoryVariable + " to a checkout of github.com/amandykovxd/anticheat to run these tests.");
            }

            foreach (string script in new[] { "reference_receiver.py", "telemetry_shipper.py", "verify_log.py" })
            {
                if (!File.Exists(Path.Combine(directory, "tools", script)))
                {
                    return new Setup(null, null, DirectoryVariable + " (" + directory + ") has no tools/" + script + ".");
                }
            }

            var candidates = new List<string[]>();
            string? configured = Environment.GetEnvironmentVariable(PythonVariable);
            if (!string.IsNullOrEmpty(configured))
            {
                candidates.Add(new[] { configured });
            }

            candidates.Add(new[] { "python3" });
            candidates.Add(new[] { "python" });
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                candidates.Add(new[] { "py", "-3" });
            }

            foreach (string[] candidate in candidates)
            {
                if (IsPython39OrNewer(candidate))
                {
                    return new Setup(Path.GetFullPath(directory), candidate, null);
                }
            }

            return new Setup(null, null, "Python 3.9 or newer was not found (set " + PythonVariable + " to its path).");
        }

        private static bool IsPython39OrNewer(string[] command)
        {
            var arguments = new List<string>(command) { "-c", "import sys; print(sys.version_info >= (3, 9))" };
            try
            {
                using var process = new Process { StartInfo = CommandStartInfo(arguments, null) };
                process.Start();
                Task<string> output = process.StandardOutput.ReadToEndAsync();
                Task<string> error = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(30_000))
                {
                    process.Kill(entireProcessTree: true);
                    return false;
                }

                process.WaitForExit();
                string answer = output.GetAwaiter().GetResult().Trim();
                error.GetAwaiter().GetResult();
                return process.ExitCode == 0 && answer == "True";
            }
            catch (Win32Exception)
            {
                return false;
            }
        }

        private sealed record Setup(string? Directory, string[]? Python, string? Problem);
    }

    /// <summary>anticheat's tools/reference_receiver.py, listening on a free loopback port over plain HTTP.</summary>
    internal sealed class ReferenceReceiver : IAsyncDisposable
    {
        private static readonly Regex Listening = new Regex(@"receiver listening on (http://127\.0\.0\.1:\d+)");

        private readonly Process _process;
        private readonly StringBuilder _log;

        private ReferenceReceiver(Process process, StringBuilder log, Uri endpoint, string token)
        {
            _process = process;
            _log = log;
            Endpoint = endpoint;
            Token = token;
        }

        internal Uri Endpoint { get; }

        internal string Token { get; }

        internal string Log
        {
            get
            {
                lock (_log)
                {
                    return _log.ToString();
                }
            }
        }

        internal static async Task<ReferenceReceiver> StartAsync(string workDirectory)
        {
            string token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            var arguments = new[]
            {
                AnticheatTools.Script("reference_receiver.py"),
                "--listen", "127.0.0.1",
                "--port", "0",
                "--database", Path.Combine(workDirectory, "receiver.sqlite3"),
                "--allow-insecure-http",
            };
            var log = new StringBuilder();
            var ready = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
            var process = new Process
            {
                StartInfo = AnticheatTools.PythonStartInfo(arguments, new Dictionary<string, string> { ["AC_RECEIVER_TOKEN"] = token }),
                EnableRaisingEvents = true,
            };
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null)
                {
                    return;
                }

                lock (log)
                {
                    log.AppendLine(e.Data);
                }

                Match match = Listening.Match(e.Data);
                if (match.Success)
                {
                    ready.TrySetResult(new Uri(match.Groups[1].Value));
                }
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null)
                {
                    lock (log)
                    {
                        log.AppendLine(e.Data);
                    }
                }
            };
            process.Exited += (_, _) => ready.TrySetException(new InvalidOperationException("The reference receiver exited early."));

            try
            {
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                Uri endpoint = await ready.Task.WaitAsync(TimeSpan.FromSeconds(60));
                return new ReferenceReceiver(process, log, endpoint, token);
            }
            catch (Exception ex)
            {
                Stop(process);
                process.Dispose();
                string output;
                lock (log)
                {
                    output = log.ToString();
                }

                throw new InvalidOperationException("The reference receiver did not start:\n" + output, ex);
            }
        }

        public async ValueTask DisposeAsync()
        {
            Stop(_process);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                await _process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                // Nothing more to do; the process was told to stop.
            }

            _process.Dispose();
        }

        private static void Stop(Process process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
                // Never started, or already gone.
            }
        }
    }
}
