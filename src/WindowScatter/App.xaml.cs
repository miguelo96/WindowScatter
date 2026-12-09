using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace WindowScatter
{
    /// <summary>
    /// Single-instance tray app. Command line:
    ///   (none)            start, or open the overview if already running
    ///   --toggle / -t     open/close the overview (bind it to a mouse button, Stream Deck...)
    ///   --quit            exit the running instance
    /// </summary>
    public partial class App : Application
    {
        private const string MutexName = @"Local\WindowScatter.SingleInstance";
        private const string ToggleEventName = @"Local\WindowScatter.Toggle";
        private const string QuitEventName = @"Local\WindowScatter.Quit";
        private const string SettingsEventName = @"Local\WindowScatter.Settings";

        private Mutex? instanceMutex;
        private EventWaitHandle? toggleEvent;
        private EventWaitHandle? quitEvent;
        private EventWaitHandle? settingsEvent;
        private RegisteredWaitHandle? toggleWait;
        private RegisteredWaitHandle? quitWait;
        private RegisteredWaitHandle? settingsWait;
        private MainWindow? overlay;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            var args = e.Args.Select(a => a.Trim().ToLowerInvariant()).ToArray();
            bool quit = args.Contains("--quit") || args.Contains("--exit");
            bool toggle = args.Contains("--toggle") || args.Contains("-t") || args.Contains("--scatter");
            bool showSettings = args.Contains("--settings");

            instanceMutex = new Mutex(true, MutexName, out bool firstInstance);
            toggleEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ToggleEventName);
            quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
            settingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, SettingsEventName);

            if (!firstInstance)
            {
                // Already running: forward the request instead of starting a second
                // copy with its own hook and tray icon.
                if (quit) quitEvent.Set();
                else if (showSettings) settingsEvent.Set();
                else toggleEvent.Set();
                instanceMutex.Dispose();
                instanceMutex = null;
                Shutdown();
                return;
            }

            if (quit)
            {
                Shutdown();
                return;
            }

            DispatcherUnhandledException += (_, ex) =>
            {
                Log.Error("Unhandled UI exception", ex.Exception);
                ex.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
                Log.Error("Unhandled exception", (ex.ExceptionObject as Exception) ?? new Exception(ex.ExceptionObject?.ToString()));
            TaskScheduler.UnobservedTaskException += (_, ex) =>
            {
                Log.Error("Unobserved task exception", ex.Exception);
                ex.SetObserved();
            };

            overlay = new MainWindow();
            overlay.Initialize();

            toggleWait = ThreadPool.RegisterWaitForSingleObject(toggleEvent,
                (_, _) => Dispatcher.BeginInvoke(new Action(() => overlay?.Toggle())), null, Timeout.Infinite, false);
            quitWait = ThreadPool.RegisterWaitForSingleObject(quitEvent,
                (_, _) => Dispatcher.BeginInvoke(new Action(Shutdown)), null, Timeout.Infinite, false);
            settingsWait = ThreadPool.RegisterWaitForSingleObject(settingsEvent,
                (_, _) => Dispatcher.BeginInvoke(new Action(() => overlay?.ShowSettings())), null, Timeout.Infinite, false);

            if (showSettings)
                Dispatcher.BeginInvoke(new Action(() => overlay.ShowSettings()), DispatcherPriority.ApplicationIdle);

            if (toggle)
                Dispatcher.BeginInvoke(new Action(() => overlay.Toggle()), DispatcherPriority.ApplicationIdle);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            toggleWait?.Unregister(null);
            quitWait?.Unregister(null);
            settingsWait?.Unregister(null);
            try { overlay?.Shutdown(); } catch (Exception ex) { Log.Error("Shutdown", ex); }
            toggleEvent?.Dispose();
            quitEvent?.Dispose();
            settingsEvent?.Dispose();
            if (instanceMutex != null)
            {
                try { instanceMutex.ReleaseMutex(); }
                catch (ApplicationException) { } // not owned by this thread: nothing to release
                instanceMutex.Dispose();
            }
            base.OnExit(e);
        }
    }
}
