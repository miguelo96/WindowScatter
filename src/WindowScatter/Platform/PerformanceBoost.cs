using System;
using System.Diagnostics;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    /// <summary>
    /// Process-wide tweaks that keep the overlay responsive while it is open and
    /// are fully undone when it closes:
    ///  - AboveNormal priority: an idle, power-throttled process otherwise finishes
    ///    a 250ms animation before the CPU ramps up.
    ///  - 1ms timer resolution and "display required" execution state.
    ///  - A (soft) working-set floor: while the overlay sits idle Windows trims our pages,
    ///    and faulting them back in stalls the first frames of the return animation.
    /// </summary>
    internal sealed class PerformanceBoost
    {
        private readonly ProcessPriorityClass normalPriority;
        private bool active;
        private bool wsApplied;
        private UIntPtr origWsMin, origWsMax;

        public PerformanceBoost()
        {
            try { normalPriority = Process.GetCurrentProcess().PriorityClass; }
            catch { normalPriority = ProcessPriorityClass.Normal; }
        }

        public void Enter()
        {
            if (active) return;
            active = true;
            try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.AboveNormal; }
            catch (Exception ex) { Log.Error("Raising process priority", ex); }
            timeBeginPeriod(1);
            SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED);
            ApplyWorkingSetFloor();
        }

        public void Exit()
        {
            if (!active) return;
            active = false;
            RestoreWorkingSet();
            timeEndPeriod(1);
            SetThreadExecutionState(ES_CONTINUOUS);
            try { Process.GetCurrentProcess().PriorityClass = normalPriority; }
            catch (Exception ex) { Log.Error("Restoring process priority", ex); }
        }

        private void ApplyWorkingSetFloor()
        {
            try
            {
                using var proc = Process.GetCurrentProcess();
                if (!GetProcessWorkingSetSize(proc.Handle, out origWsMin, out origWsMax))
                    return;

                const ulong margin = 128UL * 1024 * 1024;
                const ulong cap = 1024UL * 1024 * 1024;
                ulong desired = Math.Min((ulong)proc.WorkingSet64 + margin, cap);
                ulong max = Math.Max(origWsMax.ToUInt64(), desired + margin);

                wsApplied = SetProcessWorkingSetSizeEx(proc.Handle, (UIntPtr)desired, (UIntPtr)max, QUOTA_LIMITS_HARDWS_MIN_DISABLE);
            }
            catch (Exception ex)
            {
                Log.Error("Reserving working set", ex);
            }
        }

        private void RestoreWorkingSet()
        {
            if (!wsApplied) return;
            wsApplied = false;
            try
            {
                using var proc = Process.GetCurrentProcess();
                SetProcessWorkingSetSizeEx(proc.Handle, origWsMin, origWsMax, QUOTA_LIMITS_HARDWS_MIN_DISABLE);
            }
            catch (Exception ex)
            {
                Log.Error("Restoring working set", ex);
            }
        }
    }
}
