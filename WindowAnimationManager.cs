using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    /// <summary>
    /// Drives DWM thumbnail positions from a dedicated thread paced by DwmFlush,
    /// so frames follow the display's real refresh rate (60/120/144Hz) rather
    /// than the ~64Hz dispatcher timer.
    ///
    /// Every animation starts from each thumbnail's *current* rect, so an
    /// animation can be interrupted and reversed (Esc during the scatter) without
    /// a jump. The threads only ever see an immutable snapshot array: the old code
    /// called List.ToArray() on the live list from the worker thread while the UI
    /// thread was adding/removing items, which can throw and kill the process.
    /// </summary>
    internal sealed class WindowAnimationManager
    {
        private readonly Dispatcher uiDispatcher;

        private Thread? animThread;
        private volatile bool animRunning;
        private int animGen;

        private Thread? keepAliveThread;
        private volatile bool keepAliveRunning;

        // Set WINDOWSCATTER_FRAMELOG=1 to dump per-frame timing CSVs to %TEMP%\WindowScatter
        // (used by scripts/monitor-lag.ps1).
        private static readonly bool FrameLogEnabled =
            Environment.GetEnvironmentVariable("WINDOWSCATTER_FRAMELOG") == "1";
        // Diagnostics only: WINDOWSCATTER_NOWARMUP=1 skips the pre-roll for A/B comparisons.
        private static readonly bool WarmUpDisabled =
            Environment.GetEnvironmentVariable("WINDOWSCATTER_NOWARMUP") == "1";

        // Pre-roll limits: stop once two consecutive frames arrive at a steady
        // pace, or after this long at most.
        private const double WarmUpSteadyFrameMs = 22;
        private const double WarmUpMaxMs = 160;
        private const int WarmUpMaxFrames = 12;

        public bool IsAnimating => animRunning;

        public WindowAnimationManager(Dispatcher uiDispatcher)
        {
            this.uiDispatcher = uiDispatcher;
        }

        /// <summary>
        /// Animates every thumbnail from its current rect to <paramref name="target"/>.
        /// <paramref name="onFrame"/> runs on the animation thread with the eased
        /// progress; <paramref name="onComplete"/> runs on the UI thread unless the
        /// animation was superseded or stopped.
        ///
        /// With <paramref name="warmUp"/> the animation clock only starts once DWM
        /// is presenting at a steady pace. When the overlay first appears after the
        /// system has been idle, the first composition (desktop + every new
        /// thumbnail) is expensive and the GPU/CPU are still clocked down; without
        /// the pre-roll those slow frames land at the start of a 250ms animation and
        /// show up as a choppy opening. The pre-roll frames are invisible: the
        /// thumbnails sit exactly over the real windows. <paramref name="warmUp"/>
        /// gets an alternating flag and must make a tiny invisible change so DWM
        /// actually composes each frame.
        /// </summary>
        /// <param name="refreshPeriodMs">The display's refresh interval; the animation
        /// clock advances in whole refreshes (see AnimLoop).</param>
        public void Animate(WindowThumb[] thumbs, Func<WindowThumb, ThumbRect> target, double durationSec,
            double refreshPeriodMs, Action<double>? onFrame, Action onComplete, string phase, Action<bool>? warmUp = null,
            Func<WindowThumb, bool>? pop = null, Func<WindowThumb, ThumbFade>? fade = null)
        {
            Stop();

            foreach (var t in thumbs)
            {
                t.AnimFrom = t.Current;
                t.AnimTo = target(t);
                t.AnimPop = pop?.Invoke(t) ?? false;
                t.AnimFade = fade?.Invoke(t) ?? ThumbFade.None;
                t.AnimFromOpacity = t.ShownOpacity;
            }

            int gen = ++animGen;
            animRunning = true;
            var preRoll = WarmUpDisabled ? null : warmUp;
            double period = refreshPeriodMs is > 2 and < 100 ? refreshPeriodMs / 1000.0 : 1.0 / 60;
            animThread = new Thread(() => AnimLoop(thumbs, durationSec, period, onFrame, onComplete, gen, phase, preRoll))
            {
                IsBackground = true,
                Name = "WindowScatterAnim",
                Priority = ThreadPriority.Highest
            };
            animThread.Start();
        }

        /// <summary>Stops any running animation and the keep-alive. Safe to call any time.</summary>
        public void Stop()
        {
            StopKeepAlive();
            animGen++;
            animRunning = false;
            var t = animThread;
            animThread = null;
            if (t != null && t != Thread.CurrentThread && t.IsAlive)
                t.Join(500);
        }

        /// <summary>How much longer than the rest windows leaving the overview take.</summary>
        private const double LeaveStretch = 1.8;

        /// <summary>How far into their shrink the leaving windows are fully faded out.</summary>
        private const double LeaveFadeEnd = 0.5;

        /// <summary>
        /// The animation clock is the number of display refreshes that have gone by,
        /// not the wall-clock time this thread happens to wake up at. DwmFlush wake-ups
        /// jitter (often alternating ~23ms / ~10ms while still presenting one frame per
        /// refresh); sampling positions at those uneven times and showing them at even
        /// refresh intervals made the motion step big-small-big-small, which looks like
        /// a dropped-frame stutter. Advancing by whole refresh periods gives evenly
        /// spaced frames; a genuinely missed refresh still advances by two.
        /// </summary>
        private void AnimLoop(WindowThumb[] thumbs, double duration, double period, Action<double>? onFrame,
            Action onComplete, int gen, string phase, Action<bool>? warmUp)
        {
            var frames = FrameLogEnabled ? new List<double>(256) : null;
            var work = FrameLogEnabled ? new List<double>(256) : null;
            int warmFrames = 0, missed = 0;
            double warmMs = 0;
            try
            {
                long freq = Stopwatch.Frequency;

                if (warmUp != null)
                {
                    long warmStart = Stopwatch.GetTimestamp();
                    long prev = warmStart;
                    int steady = 0;
                    bool toggle = false;
                    while (warmFrames < WarmUpMaxFrames)
                    {
                        if (!animRunning || gen != animGen) return;
                        toggle = !toggle;
                        warmUp(toggle);
                        DwmFlush();
                        long now = Stopwatch.GetTimestamp();
                        double ms = (now - prev) * 1000.0 / freq;
                        prev = now;
                        warmFrames++;
                        // The first flush includes the overlay's initial composition; judge pace after it.
                        steady = warmFrames > 1 && ms < WarmUpSteadyFrameMs ? steady + 1 : 0;
                        if (steady >= 2) break;
                        if ((now - warmStart) * 1000.0 / freq > WarmUpMaxMs) break;
                    }
                    warmMs = (Stopwatch.GetTimestamp() - warmStart) * 1000.0 / freq;
                    warmUp(false); // leave the surface at its exact value
                }

                long refreshIndex = 0;       // refreshes the animation clock has advanced
                // Windows leaving the overview (current-app mode) take their time: done
                // within the others' timeline they just seemed to vanish.
                double leaveDuration = thumbs.Any(t => t.AnimFade == ThumbFade.Out) ? duration * LeaveStretch : duration;
                long clockStart = 0;         // when the first frame was presented
                long lastFlush = Stopwatch.GetTimestamp();

                while (true)
                {
                    long frameStart = Stopwatch.GetTimestamp();
                    double progress = duration <= 0 ? 1.0 : Math.Min(refreshIndex * period / duration, 1.0);
                    double eased = 1 - Math.Pow(1 - progress, 3); // ease-out cubic
                    double leave = leaveDuration <= 0 ? 1.0 : Math.Min(refreshIndex * period / leaveDuration, 1.0);

                    ThumbnailCompositor.BeginFrame(); // with rounded thumbnails, the whole frame goes out in one commit
                    foreach (var t in thumbs)
                    {
                        if (t.AnimFade == ThumbFade.Out)
                        {
                            // Leaving: shrinks into the middle, slowing down as it goes, and
                            // fades out steadily from the start, gone halfway through the shrink.
                            t.Current = ThumbRect.Lerp(t.AnimFrom, t.AnimTo, 1 - Math.Pow(1 - leave, 2));
                            ThumbnailManager.PushToDwm(t, (byte)Math.Round(t.Opacity * (1 - Math.Min(1.0, leave / LeaveFadeEnd))));
                        }
                        else if (t.AnimFade == ThumbFade.In)
                        {
                            // Coming back: visible early, landing with the others. From the
                            // opacity it has now: closed mid-scatter, it was still fading out.
                            t.Current = ThumbRect.Lerp(t.AnimFrom, t.AnimTo, eased);
                            double shown = Math.Min(1.0, progress / 0.5);
                            ThumbnailManager.PushToDwm(t, (byte)Math.Round(t.AnimFromOpacity + (t.Opacity - t.AnimFromOpacity) * shown));
                        }
                        else if (t.AnimPop)
                        {
                            // Appearing in place: grows with a slight overshoot while fading in.
                            t.Current = ThumbRect.Lerp(t.AnimFrom, t.AnimTo, EaseOutBack(progress));
                            ThumbnailManager.PushToDwm(t, (byte)Math.Round(t.Opacity * Math.Min(1.0, progress / 0.45)));
                        }
                        else
                        {
                            t.Current = ThumbRect.Lerp(t.AnimFrom, t.AnimTo, eased);
                            ThumbnailManager.PushToDwm(t);
                        }
                    }
                    onFrame?.Invoke(eased);
                    ThumbnailCompositor.CommitFrame();
                    work?.Add((Stopwatch.GetTimestamp() - frameStart) * 1000.0 / freq);

                    // Blocks until DWM presents this frame.
                    DwmFlush();

                    long now = Stopwatch.GetTimestamp();
                    double dt = (now - lastFlush) / (double)freq;
                    lastFlush = now;
                    frames?.Add(dt * 1000.0);

                    if (progress >= 1.0 && leave >= LeaveFadeEnd) break; // no need to finish shrinking unseen
                    if (!animRunning || gen != animGen) return;

                    // One refresh per presented frame. Only skip ahead when the total time
                    // since the first frame shows refreshes were really lost: a late wake-up
                    // followed by an early one (25ms + 9ms) is two normal frames, not a miss.
                    if (clockStart == 0) clockStart = now;
                    long expected = (long)Math.Floor((now - clockStart) / (double)freq / period + 0.25) + 1;
                    long steps = Math.Max(1, expected - refreshIndex);
                    missed += (int)(steps - 1);
                    refreshIndex += steps;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Animation thread", ex);
            }
            finally
            {
                if (frames != null)
                {
                    string extra = $"# thumbs={thumbs.Length} refresh_ms={period * 1000:F2} missed_refreshes={missed} warmup_frames={warmFrames} warmup_ms={warmMs:F1}";
                    if (work != null && work.Count > 0)
                        extra += $" update_avg_ms={work.Average():F2} update_max_ms={work.Max():F2}";
                    WriteFrameLog(phase, frames, extra);
                }
            }

            uiDispatcher.BeginInvoke(new Action(() =>
            {
                if (gen != animGen) return;
                animRunning = false;
                onComplete();
            }));
        }

        /// <summary>
        /// Keeps DWM composing at vsync while the overlay sits idle (otherwise the
        /// GPU/CPU clock down and the first frames of the return animation stutter).
        /// <paramref name="pulse"/> is called once per frame with an alternating
        /// flag and should make one tiny, invisible change (e.g. opacity 255/254).
        /// </summary>
        public void StartKeepAlive(Action<bool> pulse)
        {
            StopKeepAlive();
            keepAliveRunning = true;
            var thread = new Thread(() =>
            {
                bool toggle = false;
                try
                {
                    while (keepAliveRunning)
                    {
                        toggle = !toggle;
                        pulse(toggle);
                        DwmFlush();
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("Keep-alive thread", ex);
                }
            })
            {
                IsBackground = true,
                Name = "WindowScatterDwmKeepAlive",
            };
            keepAliveThread = thread;
            thread.Start();
        }

        public void StopKeepAlive()
        {
            keepAliveRunning = false;
            var t = keepAliveThread;
            keepAliveThread = null;
            if (t != null && t != Thread.CurrentThread && t.IsAlive)
                t.Join(200);
        }

        private static double EaseOutBack(double t)
        {
            const double c1 = 1.70158, c3 = c1 + 1;
            double u = t - 1;
            return 1 + c3 * u * u * u + c1 * u * u;
        }

        private static void WriteFrameLog(string phase, List<double> frames, string extra)
        {
            try
            {
                if (frames.Count == 0) return;
                string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "WindowScatter");
                System.IO.Directory.CreateDirectory(dir);
                var sb = new System.Text.StringBuilder("frame,delta_ms\n");
                double sum = 0, max = 0;
                int over33 = 0;
                for (int i = 0; i < frames.Count; i++)
                {
                    double d = frames[i];
                    sb.Append(i).Append(',').AppendLine(d.ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
                    sum += d; max = Math.Max(max, d);
                    if (d > 33) over33++;
                }
                sb.AppendLine($"# frames={frames.Count} avg_ms={sum / frames.Count:F2} max_ms={max:F2} frames_over_33ms={over33}");
                sb.AppendLine(extra);
                System.IO.File.WriteAllText(System.IO.Path.Combine(dir, $"frames-{phase}-{DateTime.Now:HHmmss-fff}.csv"), sb.ToString());
            }
            catch (Exception ex)
            {
                Log.Error("Writing frame log", ex);
            }
        }
    }
}
