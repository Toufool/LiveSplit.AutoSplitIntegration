using System;
using System.Diagnostics;
using System.IO;
using LiveSplit.Model;

namespace LiveSplit.UI.Components
{
    class AutoSplitProcess
    {
        private const string notAvailable = "N/A";

        private readonly AutoSplitIntegrationComponent component;
        private readonly AutoSplitIntegrationComponentSettings settings;
        private readonly LiveSplitState state;
        private readonly TimerModel timer;

        private int legacyHandshakeLine = 0;
        private bool keyedHandshakeReceived = false;

        internal Process StartupProcess { get; }
        internal Process MainProcess { get; private set; }
        /// <summary>AutoSplit's own process, or the one we started if its process ID never came.</summary>
        internal Process TargetProcess => MainProcess ?? StartupProcess;

        private bool isRunning = false;
        internal bool IsRunning
        {
            get => isRunning;
            set
            {
                component.ContextMenuControls.Clear();

                if (value || string.IsNullOrEmpty(component.AutoSplitPath) || !File.Exists(component.AutoSplitPath))
                    settings.ButtonStartAutoSplit_Enabled = false;
                else
                {
                    settings.ButtonStartAutoSplit_Enabled = true;
                    component.ContextMenuControls.Add("Start AutoSplit", component.StartAutoSplit);
                }

                settings.ButtonKillAutoSplit_Enabled = isRunning = value;

                if (value)
                    component.ContextMenuControls.Add("Kill AutoSplit", component.KillAutoSplit);
            }
        }

        private string version = notAvailable;
        internal string Version
        {
            get => version;
            set => version = settings.LabelAutoSplitVersion_Text = value;
        }

        public AutoSplitProcess(AutoSplitIntegrationComponent component)
        {
            this.component = component;
            settings = component.Settings;
            state = component.State;
            timer = component.Timer;

            try
            {
                StartupProcess = new Process()
                {
                    StartInfo = new ProcessStartInfo()
                    {
                        FileName = component.AutoSplitPath,
                        Arguments = "--auto-controlled --keyed-handshake" + (component.StartMinimized ? " --minimized" : ""),
                        UseShellExecute = false,
                        RedirectStandardInput = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }
                };

                StartupProcess.OutputDataReceived += StartupProcess_OutputDataReceived;
                StartupProcess.ErrorDataReceived += StartupProcess_ErrorDataReceived;
                // Fallback in case AutoSplit's process ID is never received
                StartupProcess.EnableRaisingEvents = true;
                StartupProcess.Exited += MainProcess_Exited;

                StartupProcess.Start();
                StartupProcess.BeginOutputReadLine();
                StartupProcess.BeginErrorReadLine();
                IsRunning = true;
            }
            catch (Exception e)
            {
                Console.Write("Error while starting AutoSplit: ");
                Console.WriteLine(e.Message);
            }
        }

        private void StartupProcess_OutputDataReceived(object sender, DataReceivedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Data))
                return;

            if (e.Data.StartsWith(Commands.VersionPrefix, StringComparison.Ordinal))
            {
                keyedHandshakeReceived = true;
                Version = e.Data.Substring(Commands.VersionPrefix.Length);
                return;
            }
            if (e.Data.StartsWith(Commands.PidPrefix, StringComparison.Ordinal))
            {
                keyedHandshakeReceived = true;
                AttachMainProcess(e.Data.Substring(Commands.PidPrefix.Length));
                return;
            }

            // Legacy handshake: older AutoSplit versions ignore --keyed-handshake,
            // and send the version then the process ID as their first two lines.
            if (!keyedHandshakeReceived && legacyHandshakeLine <= 1)
            {
                if (legacyHandshakeLine == 0)
                    Version = e.Data;
                else
                    AttachMainProcess(e.Data);
                legacyHandshakeLine++;
                return;
            }

            switch (e.Data)
            {
                case Commands.KillMe:
                    Send(Commands.Kill);
                    return;
                case Commands.Start:
                    component.IgnoreNext(Commands.Start);
                    timer.Start();
                    if (component.GameTimePausing)
                        timer.InitializeGameTime();

                    settings.OnStart();
                    return;
                case Commands.Split:
                    component.IgnoreNext(Commands.Split);
                    timer.Split();
                    return;
                case Commands.Reset:
                    component.IgnoreNext(Commands.Reset);
                    timer.Reset();
                    settings.OnReset();
                    return;
                case Commands.Pause:
                    if (component.GameTimePausing)
                        state.IsGameTimePaused ^= true;
                    else
                        timer.Pause();
                    return;
            }
        }

        private void AttachMainProcess(string pidText)
        {
            if (!int.TryParse(pidText, out int pid))
            {
                Console.WriteLine($"[AutoSplit] Expected a process ID, got: {pidText}");
                return;
            }

            Process process;
            try
            {
                process = Process.GetProcessById(pid);
            }
            catch (ArgumentException)
            {
                // Not running anymore. StartupProcess.Exited takes care of it.
                Console.WriteLine($"[AutoSplit] No running process with ID {pid}");
                return;
            }

            MainProcess?.Exited -= MainProcess_Exited;
            process.Exited += MainProcess_Exited;
            process.EnableRaisingEvents = true;
            MainProcess = process;
        }

        private void StartupProcess_ErrorDataReceived(object sender, DataReceivedEventArgs e)
        {
            if (!string.IsNullOrEmpty(e.Data))
            {
                Console.Write("[AutoSplit] Error: ");
                Console.WriteLine(e.Data);
            }
        }

        private void MainProcess_Exited(object sender, EventArgs e)
        {
            IsRunning = false;
            Version = notAvailable;
        }

        internal void Send(string command)
        {
            if (!IsRunning)
                return;

            StartupProcess.StandardInput.WriteLine(command);
            StartupProcess.StandardInput.Flush();
        }

        internal void Close()
        {
            if (!IsRunning)
                return;

            Send(Commands.Kill);

            try
            {
                TargetProcess.CloseMainWindow();
                TargetProcess.CloseMainWindow();
            }

            catch { }
        }
    }
}
