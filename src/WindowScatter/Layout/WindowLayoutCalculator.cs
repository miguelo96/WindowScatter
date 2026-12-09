using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace WindowScatter
{
    /// <summary>
    /// Scatter layout (physical px, monitor-relative), Mission Control style:
    /// randomly varied sizes, positions balanced across quadrants and pulled
    /// toward corners/edges, then each window assigned to the slot nearest its
    /// real position.
    ///
    /// Compared to the original version, only robustness changed: room is left
    /// under each thumbnail for its title, size limits follow the monitor's DPI,
    /// and when a window can't be placed the whole layout is retried smaller
    /// instead of stacking the leftover windows in the screen center.
    /// </summary>
    internal static class WindowLayoutCalculator
    {
        private static readonly Random rng = new Random();
        private const int MaxAttempts = 6;

        /// <param name="area">Where thumbnails may go, relative to the monitor: its work
        /// area, so they stay clear of a docked taskbar.</param>
        /// <param name="centerOn">The window to put in the middle of the screen (the one
        /// you were using), or null.</param>
        public static List<WindowLayout> Calculate(List<WindowInfo> windows, ThumbRect area,
            double dpiScale, bool reserveLabelSpace, WindowInfo? centerOn = null)
        {
            if (windows.Count == 0) return new List<WindowLayout>();

            var ctx = MakeContext(area, dpiScale, reserveLabelSpace);

            double totalOriginalArea = windows.Sum(w => (double)w.Width * w.Height);
            double targetTotalArea = ctx.AvailableW * ctx.AvailableH * 0.65;
            double scaleFactor = Math.Sqrt(targetTotalArea / Math.Max(1, totalOriginalArea));
            scaleFactor = Math.Max(0.15, Math.Min(0.6, scaleFactor));

            // The scatter is random, and some draws grow much better than others (three
            // windows that land in one column cap everyone's size at a third of the
            // screen height, leaving the rest empty). So draw several and keep the one
            // with the biggest thumbnails that also stays closest to where the windows
            // really are, so a window in the middle of the screen stays in the middle.
            var timer = System.Diagnostics.Stopwatch.StartNew();
            int n = windows.Count;
            int draws = n <= 8 ? 24 : n <= 16 ? 12 : 6;
            double diag = Dist(ctx.ScreenW, ctx.ScreenH);
            List<WindowLayout> result = null!;
            double bestScore = double.MinValue;
            for (int draw = 0; draw < draws; draw++)
            {
                var candidate = Scatter(windows, scaleFactor, ctx);
                var pinned = centerOn == null ? null : candidate.Find(l => l.Window == centerOn);
                if (pinned != null) SwapIntoCenter(candidate, pinned, ctx);
                double g = Fill(candidate, ctx, pinned == null ? -1 : candidate.IndexOf(pinned));

                double off = 0;
                foreach (var l in candidate)
                {
                    double wx = (l.Window.FrameRect.Left + l.Window.FrameRect.Right) / 2.0 - ctx.OriginX;
                    double wy = (l.Window.FrameRect.Top + l.Window.FrameRect.Bottom) / 2.0 - ctx.OriginY;
                    off += Dist(l.X + l.Width / 2 - wx, l.Y + l.Height / 2 - wy) / diag;
                }
                off /= n;

                // Size counts most; each 10% of the screen diagonal a thumbnail ends up
                // away from its window costs about as much as 10% of size. The pinned
                // window being off center costs much more.
                double score = (g > 0 ? g : 0.01) * (1 - off);
                if (pinned != null)
                    score *= Math.Max(0.05, 1 - 6 * Dist(pinned.X + pinned.Width / 2 - ctx.ScreenW / 2,
                                                         pinned.Y + pinned.Height / 2 - ctx.ScreenH / 2) / diag);
                if (score > bestScore) { bestScore = score; result = candidate; }
                if (n == 1) break; // nothing to choose between
            }

            if (timer.ElapsedMilliseconds > 40)
                Log.Info($"Layout of {n} windows took {timer.ElapsedMilliseconds} ms");

            foreach (var l in result)
            {
                l.X += ctx.OriginX;
                l.Y += ctx.OriginY;
            }
            return result;
        }

        /// <summary>Trades places (by center) between the pinned window and whichever is nearest the screen center.</summary>
        private static void SwapIntoCenter(List<WindowLayout> layouts, WindowLayout pinned, Context ctx)
        {
            double cx = ctx.ScreenW / 2, cy = ctx.ScreenH / 2;
            var central = layouts.MinBy(l => Dist(l.X + l.Width / 2 - cx, l.Y + l.Height / 2 - cy))!;
            if (ReferenceEquals(central, pinned)) return;
            double pcx = pinned.X + pinned.Width / 2, pcy = pinned.Y + pinned.Height / 2;
            double ccx = central.X + central.Width / 2, ccy = central.Y + central.Height / 2;
            pinned.X = ccx - pinned.Width / 2; pinned.Y = ccy - pinned.Height / 2;
            central.X = pcx - central.Width / 2; central.Y = pcy - central.Height / 2;
        }

        /// <summary>One random scatter: slots placed one by one, then each window given the slot nearest its real position.</summary>
        private static List<WindowLayout> Scatter(List<WindowInfo> windows, double scaleFactor, Context ctx)
        {
            List<WindowLayout> layouts = null!;
            for (int attempt = 0; attempt < MaxAttempts; attempt++)
            {
                layouts = CreateScaledLayouts(windows, scaleFactor, ctx)
                    .OrderByDescending(l => l.Width * l.Height)
                    .ToList();

                bool allPlaced = layouts.Count == 2
                    ? PositionTwoWindows(layouts, ctx)
                    : PositionMultipleWindows(layouts, ctx, allowFallback: attempt == MaxAttempts - 1);

                if (allPlaced) break;
                scaleFactor *= 0.85;
            }
            return AssignWindowsToLayouts(windows, layouts, ctx);
        }

        private static Context MakeContext(ThumbRect area, double dpiScale, bool reserveLabelSpace)
        {
            double dpi = dpiScale <= 0 ? 1.0 : dpiScale;
            var ctx = new Context
            {
                OriginX = area.X,
                OriginY = area.Y,
                ScreenW = area.W,
                ScreenH = area.H,
                Dpi = dpi,
                Padding = 50 * dpi,
                LabelSpace = reserveLabelSpace ? 30 * dpi : 0,
                FillGap = 28 * dpi,
            };
            ctx.AvailableW = ctx.ScreenW - 2 * ctx.Padding;
            ctx.AvailableH = ctx.ScreenH - 2 * ctx.Padding;
            return ctx;
        }

        /// <summary>
        /// Turns the scattered arrangement into the final one, macOS style: every
        /// thumbnail gets its own window's shape, sizes are evened out (a maximized
        /// window isn't shown much bigger than a small one: areas are compressed to
        /// the square root of their ratio), and then all of them grow together until
        /// they nearly touch, keeping the scattered arrangement but filling the screen.
        ///
        /// The scatter step only supplies where each window goes; its slot sizes
        /// belonged to whichever window was placed there first, which used to give a
        /// maximized window a tiny slot and a small one a huge slot.
        /// </summary>
        /// <returns>The common scale reached (0 if the scatter layout had to be kept as is).</returns>
        private static double Fill(List<WindowLayout> layouts, Context ctx, int pinned = -1)
        {
            const double MaxOfRealSize = 0.8;
            int n = layouts.Count;
            if (n == 0) return 0;

            double meanArea = layouts.Average(l => Math.Max(1.0, l.Window.Width) * Math.Max(1.0, l.Window.Height));
            var cx = new double[n];
            var cy = new double[n];
            var bw = new double[n];
            var bh = new double[n];
            double gMax = double.MaxValue;
            for (int i = 0; i < n; i++)
            {
                var l = layouts[i];
                cx[i] = l.X + l.Width / 2;
                cy[i] = l.Y + l.Height / 2;
                double ww = Math.Max(1, l.Window.Width), wh = Math.Max(1, l.Window.Height);
                double f = Math.Pow(meanArea / (ww * wh), 0.25);
                bw[i] = ww * f;
                bh[i] = wh * f;
                gMax = Math.Min(gMax, MaxOfRealSize * ww / bw[i]);
                gMax = Math.Min(gMax, ctx.AvailableW / bw[i]);
                gMax = Math.Min(gMax, (ctx.AvailableH - ctx.LabelSpace) / bh[i]);
            }

            ThumbRect[]? TryScale(double g)
            {
                var r = new ThumbRect[n];
                for (int i = 0; i < n; i++)
                {
                    double w = bw[i] * g, h = bh[i] * g;
                    r[i] = new ThumbRect(
                        Math.Max(ctx.Padding, Math.Min(ctx.ScreenW - ctx.Padding - w, cx[i] - w / 2)),
                        Math.Max(ctx.Padding, Math.Min(ctx.ScreenH - ctx.Padding - h - ctx.LabelSpace, cy[i] - h / 2)),
                        w, h);
                }
                return Relax(r, pinned, ctx, ctx.FillGap) ? r : null;
            }

            // Largest common scale at which everything still fits without overlapping,
            // then a little less, so there's air between the thumbnails.
            double scale = gMax;
            ThumbRect[]? best = TryScale(gMax);
            if (best == null)
            {
                double lo = 0, hi = gMax;
                for (int k = 0; k < 12; k++)
                {
                    double mid = (lo + hi) / 2;
                    var r = TryScale(mid);
                    if (r != null) { lo = mid; best = r; }
                    else hi = mid;
                }
                if (best == null) return 0; // keep the scatter layout as it is
                scale = lo;
                var air = TryScale(lo * 0.94);
                if (air != null) { best = air; scale = lo * 0.94; }
            }

            // Center the result.
            double minX = best.Min(r => r.X), maxX = best.Max(r => r.X + r.W);
            double minY = best.Min(r => r.Y), maxY = best.Max(r => r.Y + r.H + ctx.LabelSpace);
            double dx = ctx.Padding + (ctx.AvailableW - (maxX - minX)) / 2 - minX;
            double dy = ctx.Padding + (ctx.AvailableH - (maxY - minY)) / 2 - minY;
            if (pinned >= 0)
            {
                // Rather center the pinned window, as far as the screen edges allow.
                dx = Math.Clamp(ctx.ScreenW / 2 - best[pinned].CenterX, ctx.Padding - minX, ctx.ScreenW - ctx.Padding - maxX);
                dy = Math.Clamp(ctx.ScreenH / 2 - best[pinned].CenterY, ctx.Padding - minY, ctx.ScreenH - ctx.Padding - maxY);
            }
            for (int i = 0; i < n; i++)
            {
                layouts[i].X = best[i].X + dx;
                layouts[i].Y = best[i].Y + dy;
                layouts[i].Width = best[i].W;
                layouts[i].Height = best[i].H;
            }
            return scale;
        }

        /// <summary>
        /// After windows have closed while the overlay is up: keeps the remaining
        /// thumbnails' arrangement but lets them grow together into the freed space
        /// (the same fill step as a fresh layout), then lets each one spread on its own
        /// into any hole still left beside it, and centers them again. So closing all
        /// but two of thirty windows leaves two big thumbnails, not two tiny ones far
        /// apart, and closing one window of a row lets its neighbours take its place.
        /// </summary>
        /// <returns>New monitor-relative rects in the same order, or null if nothing fits.</returns>
        public static ThumbRect[]? Regrow(IReadOnlyList<(WindowInfo window, ThumbRect slot)> current,
            ThumbRect area, double dpiScale, bool reserveLabelSpace)
        {
            if (current.Count == 0) return null;
            var ctx = MakeContext(area, dpiScale, reserveLabelSpace);
            var layouts = current.Select(c => new WindowLayout
            {
                Window = c.window,
                X = c.slot.X - ctx.OriginX,
                Y = c.slot.Y - ctx.OriginY,
                Width = c.slot.W,
                Height = c.slot.H,
            }).ToList();
            if (Fill(layouts, ctx) <= 0) return null;
            var r = layouts.Select(l => new ThumbRect(l.X, l.Y, l.Width, l.Height)).ToArray();
            Inflate(r, current.Select(c => c.window).ToList(), ctx);
            CenterAll(r, ctx);
            return r.Select(x => new ThumbRect(x.X + ctx.OriginX, x.Y + ctx.OriginY, x.W, x.H)).ToArray();
        }

        /// <summary>
        /// Growing everyone by the same factor stops as soon as one row or column is
        /// full, so a hole left by a closed window usually stays a hole. Here each
        /// thumbnail grows on its own, a little at a time (the smallest-grown first, so
        /// they share), into whatever space is free next to it, nudging neighbours aside
        /// the way a new window does. None may end up more than twice its size, past 80%
        /// of its real window, or far from where it was.
        /// </summary>
        private static void Inflate(ThumbRect[] r, List<WindowInfo> windows, Context ctx)
        {
            const double MaxGrow = 2.0;
            int n = r.Length;
            if (n == 0) return;
            var home = r.Select(x => (x: x.CenterX, y: x.CenterY)).ToArray();
            double maxShift = 0.3 * Math.Min(ctx.ScreenW, ctx.ScreenH);
            var grown = Enumerable.Repeat(1.0, n).ToArray();
            var cap = new double[n];
            for (int i = 0; i < n; i++)
            {
                double c = MaxGrow;
                c = Math.Min(c, 0.8 * Math.Max(1, windows[i].Width) / r[i].W);
                c = Math.Min(c, ctx.AvailableW / r[i].W);
                c = Math.Min(c, (ctx.AvailableH - ctx.LabelSpace) / r[i].H);
                cap[i] = c;
            }
            var stuck = new bool[n];
            var trial = new ThumbRect[n];
            var best = new ThumbRect[n];

            // Runs on the UI thread while the overlay is up: with many windows, stop
            // early rather than stall (whatever has grown by then is kept).
            var timer = System.Diagnostics.Stopwatch.StartNew();
            bool progress = true;
            while (progress && timer.ElapsedMilliseconds < 80)
            {
                progress = false;
                foreach (int i in Enumerable.Range(0, n).OrderBy(k => grown[k]))
                {
                    if (stuck[i]) continue;
                    if (grown[i] >= cap[i] - 1e-6) { stuck[i] = true; continue; }
                    bool ok = false;
                    foreach (double step in new[] { 1.06, 1.015 })
                    {
                        double s = Math.Min(step, cap[i] / grown[i]);
                        double w = r[i].W * s, h = r[i].H * s;
                        // Grow from a corner, an edge or the center: whichever pushes the
                        // others least, so a thumbnail spreads into the free side.
                        double bestMoved = double.MaxValue;
                        foreach (var (ax, ay) in Anchors)
                        {
                            Array.Copy(r, trial, n);
                            trial[i] = new ThumbRect(
                                Math.Clamp(r[i].X + (r[i].W - w) * ax, ctx.Padding, ctx.ScreenW - ctx.Padding - w),
                                Math.Clamp(r[i].Y + (r[i].H - h) * ay, ctx.Padding, ctx.ScreenH - ctx.Padding - h - ctx.LabelSpace),
                                w, h);
                            if (!Relax(trial, i, ctx, ctx.FillGap, 60)) continue;
                            double moved = 0;
                            bool near = true;
                            for (int k = 0; k < n && near; k++)
                            {
                                near = Dist(trial[k].CenterX - home[k].x, trial[k].CenterY - home[k].y) <= maxShift;
                                if (k != i) moved += Dist(trial[k].CenterX - r[k].CenterX, trial[k].CenterY - r[k].CenterY);
                            }
                            if (!near || moved >= bestMoved) continue;
                            bestMoved = moved;
                            Array.Copy(trial, best, n);
                            if (moved < 0.5) break; // grew into free space; can't do better
                        }
                        if (bestMoved == double.MaxValue) continue;
                        Array.Copy(best, r, n);
                        grown[i] *= s;
                        ok = true;
                        break;
                    }
                    if (ok) progress = true;
                    else stuck[i] = true;
                }
            }
        }

        /// <summary>Which point of a thumbnail stays put as it grows (0 = left/top, 1 = right/bottom).</summary>
        private static readonly (double x, double y)[] Anchors =
        {
            (0.5, 0.5), (0, 0.5), (1, 0.5), (0.5, 0), (0.5, 1), (0, 0), (1, 0), (0, 1), (1, 1),
        };

        /// <summary>Moves the whole arrangement to the middle of the area.</summary>
        private static void CenterAll(ThumbRect[] r, Context ctx)
        {
            if (r.Length == 0) return;
            double minX = r.Min(x => x.X), maxX = r.Max(x => x.X + x.W);
            double minY = r.Min(x => x.Y), maxY = r.Max(x => x.Y + x.H + ctx.LabelSpace);
            double dx = ctx.Padding + (ctx.AvailableW - (maxX - minX)) / 2 - minX;
            double dy = ctx.Padding + (ctx.AvailableH - (maxY - minY)) / 2 - minY;
            for (int i = 0; i < r.Length; i++) { r[i].X += dx; r[i].Y += dy; }
        }

        /// <summary>
        /// Makes room for one more window (opened while the overlay is up). The new
        /// thumbnail gets the same scale as the others and goes near where the window
        /// really is; thumbnails in the way are nudged aside rather than the new one
        /// being sent to whatever gap is left. Candidate spots are tried, each settled
        /// by pushing overlapping thumbnails apart, and the one that moves things the
        /// least (and sits closest to the window) wins. If nothing fits, everything is
        /// shrunk a little and tried again.
        /// </summary>
        /// <returns>New rects for <paramref name="existing"/> (same order) followed by the
        /// new window's rect, monitor-relative; null if there is no room at all.</returns>
        public static ThumbRect[]? Insert(IReadOnlyList<ThumbRect> existing, WindowInfo win, double scale,
            ThumbRect area, double dpiScale, bool reserveLabelSpace)
        {
            var ctx = MakeContext(area, dpiScale, reserveLabelSpace);

            // Same size rules as the full layout, keeping the window's aspect ratio.
            double w = Math.Max(1, win.Width * scale), h = Math.Max(1, win.Height * scale);
            double maxW = Math.Max(600 * ctx.Dpi, ctx.AvailableW * 0.42), maxH = Math.Max(450 * ctx.Dpi, ctx.AvailableH * 0.5);
            double down = Math.Min(1, Math.Min(maxW / w, maxH / h));
            w *= down; h *= down;
            if (w < 180 * ctx.Dpi && h < 120 * ctx.Dpi)
            {
                double up = Math.Min(180 * ctx.Dpi / w, 120 * ctx.Dpi / h);
                w *= up; h *= up;
            }

            var start = existing.Select(r => new ThumbRect(r.X - ctx.OriginX, r.Y - ctx.OriginY, r.W, r.H)).ToArray();
            double wantX = (win.FrameRect.Left + win.FrameRect.Right) / 2.0 - ctx.OriginX;
            double wantY = (win.FrameRect.Top + win.FrameRect.Bottom) / 2.0 - ctx.OriginY;
            double diag = Dist(ctx.ScreenW, ctx.ScreenH);
            // "Nudge", not "rearrange": no thumbnail may be pushed further than this.
            double maxShift = 0.22 * Math.Min(ctx.ScreenW, ctx.ScreenH);

            foreach (double shrink in new[] { 1.0, 0.9, 0.8, 0.7, 0.6 })
            {
                double nw = w * shrink, nh = h * shrink;
                if (nw > ctx.AvailableW || nh + ctx.LabelSpace > ctx.AvailableH) continue;
                var baseRects = shrink < 1 ? start.Select(r => r.Scaled(shrink)).ToArray() : start;

                // Candidate spots: free ones, and ones closer to the window that need the
                // neighbours to move over a bit.
                const int steps = 24;
                var candidates = new List<(double free, double near, ThumbRect rect)>();
                for (int ix = 0; ix <= steps; ix++)
                {
                    for (int iy = 0; iy <= steps; iy++)
                    {
                        double x = ctx.Padding + ix * (ctx.AvailableW - nw) / steps;
                        double y = ctx.Padding + iy * (ctx.AvailableH - nh - ctx.LabelSpace) / steps;
                        var r = new ThumbRect(x, y, nw, nh);
                        double overlap = 0;
                        foreach (var o in baseRects) overlap += OverlapArea(r, o, ctx);
                        double d = Dist(r.CenterX - wantX, r.CenterY - wantY) / diag;
                        double frac = overlap / (nw * nh);
                        candidates.Add((frac + d * 0.6, frac * 0.35 + d * 2, r));
                    }
                }

                ThumbRect[]? best = null;
                double bestScore = double.MaxValue;
                var tries = candidates.OrderBy(c => c.free).Take(10)
                    .Concat(candidates.OrderBy(c => c.near).Take(30))
                    .Select(c => c.rect).Distinct();
                foreach (var cand in tries)
                {
                    var trial = new ThumbRect[baseRects.Length + 1];
                    Array.Copy(baseRects, trial, baseRects.Length);
                    trial[^1] = cand;
                    if (!Relax(trial, trial.Length - 1, ctx, ctx.FillGap)) continue;

                    double moved = 0, worst = 0;
                    for (int i = 0; i < baseRects.Length; i++)
                    {
                        double d = Dist(trial[i].CenterX - baseRects[i].CenterX, trial[i].CenterY - baseRects[i].CenterY);
                        moved += d;
                        worst = Math.Max(worst, d);
                    }
                    if (worst > maxShift) continue;
                    var placed = trial[^1];
                    // Moving the others a little is worth it to sit nearer the real window.
                    double score = 0.6 * moved + Dist(placed.CenterX - wantX, placed.CenterY - wantY);
                    if (score < bestScore) { bestScore = score; best = trial; }
                }

                if (best != null)
                {
                    for (int i = 0; i < best.Length; i++)
                        best[i] = new ThumbRect(best[i].X + ctx.OriginX, best[i].Y + ctx.OriginY, best[i].W, best[i].H);
                    return best;
                }
            }
            return null;
        }

        /// <summary>
        /// Pushes overlapping thumbnails apart (along the axis that needs the smaller
        /// push) until none overlap, keeping them on screen. The new thumbnail
        /// (<paramref name="anchor"/>) mostly stays put; the others make way.
        /// </summary>
        private static bool Relax(ThumbRect[] r, int anchor, Context ctx, double gap, int maxIter = 400)
        {
            double m = gap, L = ctx.LabelSpace, P = ctx.Padding;
            for (int iter = 0; iter < maxIter; iter++)
            {
                bool overlapping = false;
                for (int i = 0; i < r.Length; i++)
                {
                    for (int j = i + 1; j < r.Length; j++)
                    {
                        var a = r[i];
                        var b = r[j];
                        double ox = Math.Min(a.X + a.W + m - b.X, b.X + b.W + m - a.X);
                        if (ox <= 0) continue;
                        double oy = Math.Min(a.Y + a.H + L + m - b.Y, b.Y + b.H + L + m - a.Y);
                        if (oy <= 0) continue;

                        overlapping = true;
                        double shareA = i == anchor ? 0.15 : j == anchor ? 0.85 : 0.5;
                        if (ox <= oy)
                        {
                            double d = ox + 0.5;
                            double dir = a.CenterX <= b.CenterX ? -1 : 1;
                            a.X += dir * d * shareA;
                            b.X -= dir * d * (1 - shareA);
                        }
                        else
                        {
                            double d = oy + 0.5;
                            double dir = a.CenterY <= b.CenterY ? -1 : 1;
                            a.Y += dir * d * shareA;
                            b.Y -= dir * d * (1 - shareA);
                        }
                        r[i] = a;
                        r[j] = b;
                    }
                }
                if (!overlapping) return true;

                for (int i = 0; i < r.Length; i++)
                {
                    r[i].X = Math.Max(P, Math.Min(ctx.ScreenW - P - r[i].W, r[i].X));
                    r[i].Y = Math.Max(P, Math.Min(ctx.ScreenH - P - r[i].H - L, r[i].Y));
                }
            }
            return false;
        }

        /// <summary>Overlap of <paramref name="a"/> with <paramref name="b"/> grown by the gap and its title strip.</summary>
        private static double OverlapArea(ThumbRect a, ThumbRect b, Context ctx)
        {
            double m = 15 * ctx.Dpi;
            double w = Math.Min(a.X + a.W, b.X + b.W + m) - Math.Max(a.X, b.X - m);
            double h = Math.Min(a.Y + a.H + ctx.LabelSpace, b.Y + b.H + ctx.LabelSpace + m) - Math.Max(a.Y, b.Y - m);
            return w > 0 && h > 0 ? w * h : 0;
        }

        private sealed class Context
        {
            public double OriginX, OriginY; // work area offset within the monitor
            public double ScreenW, ScreenH, Dpi, Padding, LabelSpace, AvailableW, AvailableH;
            public double FillGap; // space kept between thumbnails in the final layout
        }

        private static List<WindowLayout> CreateScaledLayouts(List<WindowInfo> windows, double scaleFactor, Context ctx)
        {
            var layouts = new List<WindowLayout>();
            foreach (var win in windows)
            {
                double sizeVariance = 0.85 + rng.NextDouble() * 0.3;
                double w = win.Width * scaleFactor * sizeVariance;
                double h = win.Height * scaleFactor * sizeVariance;

                // Upper caps follow the screen size so few windows get big thumbnails.
                double maxW = Math.Max(600 * ctx.Dpi, ctx.AvailableW * 0.42);
                double maxH = Math.Max(450 * ctx.Dpi, ctx.AvailableH * 0.5);
                w = Math.Max(180 * ctx.Dpi, Math.Min(maxW, w));
                h = Math.Max(120 * ctx.Dpi, Math.Min(maxH, h));

                layouts.Add(new WindowLayout { Window = win, Width = w, Height = h });
            }
            return layouts;
        }

        private static bool PositionTwoWindows(List<WindowLayout> layouts, Context ctx)
        {
            double gap = 40 * ctx.Dpi;
            double totalWidth = layouts[0].Width + layouts[1].Width + gap;
            double maxHeight = Math.Max(layouts[0].Height, layouts[1].Height);

            double startX = (ctx.ScreenW - totalWidth) / 2;
            double startY = (ctx.ScreenH - maxHeight - ctx.LabelSpace) / 2;

            layouts[0].X = startX;
            layouts[0].Y = startY + (maxHeight - layouts[0].Height) / 2;
            layouts[1].X = startX + layouts[0].Width + gap;
            layouts[1].Y = startY + (maxHeight - layouts[1].Height) / 2;

            return totalWidth <= ctx.ScreenW - 2 * ctx.Padding;
        }

        /// <returns>False if some window found no free spot (unless <paramref name="allowFallback"/>).</returns>
        private static bool PositionMultipleWindows(List<WindowLayout> layouts, Context ctx, bool allowFallback)
        {
            var placed = new List<Rect>();

            foreach (var layout in layouts)
            {
                if (placed.Count == 0)
                {
                    var first = PositionFirstWindow(layout, ctx);
                    layout.X = first.X;
                    layout.Y = first.Y;
                    placed.Add(first);
                    continue;
                }

                Rect bestRect = Rect.Empty;
                double bestScore = double.MaxValue;
                bool found = false;
                double originalWidth = layout.Width;
                double originalHeight = layout.Height;

                for (int resizeAttempt = 0; resizeAttempt < 5 && !found; resizeAttempt++)
                {
                    if (resizeAttempt > 0)
                    {
                        double shrink = 1.0 - resizeAttempt * 0.1;
                        layout.Width = Math.Max(120 * ctx.Dpi, originalWidth * shrink);
                        layout.Height = Math.Max(80 * ctx.Dpi, originalHeight * shrink);
                    }

                    const int gridSteps = 20;
                    double stepX = Math.Max(1, (ctx.AvailableW - layout.Width) / gridSteps);
                    double stepY = Math.Max(1, (ctx.AvailableH - layout.Height - ctx.LabelSpace) / gridSteps);

                    for (int ix = 0; ix <= gridSteps; ix++)
                    {
                        for (int iy = 0; iy <= gridSteps; iy++)
                        {
                            double x = ctx.Padding + ix * stepX;
                            double y = ctx.Padding + iy * stepY;

                            if (x + layout.Width > ctx.ScreenW - ctx.Padding ||
                                y + layout.Height + ctx.LabelSpace > ctx.ScreenH - ctx.Padding)
                                continue;

                            var candidate = new Rect(x, y, layout.Width, layout.Height);
                            if (HasOverlap(candidate, placed, ctx))
                                continue;

                            double score = CalculatePositionScore(x, y, layout, ctx, placed);
                            if (score < bestScore)
                            {
                                bestScore = score;
                                bestRect = candidate;
                                found = true;
                            }
                        }
                    }
                }

                if (!found)
                {
                    if (!allowFallback) return false;
                    bestRect = new Rect((ctx.ScreenW - layout.Width) / 2, (ctx.ScreenH - layout.Height) / 2, layout.Width, layout.Height);
                }

                layout.X = bestRect.X;
                layout.Y = bestRect.Y;
                placed.Add(bestRect);
            }
            return true;
        }

        private static Rect PositionFirstWindow(WindowLayout layout, Context ctx)
        {
            double x = (ctx.ScreenW - layout.Width) / 2 + (rng.NextDouble() - 0.3) * 150 * ctx.Dpi;
            double y = (ctx.ScreenH - layout.Height) / 2 + (rng.NextDouble() - 0.5) * 100 * ctx.Dpi;

            x = Math.Max(ctx.Padding, Math.Min(ctx.ScreenW - ctx.Padding - layout.Width, x));
            y = Math.Max(ctx.Padding, Math.Min(ctx.ScreenH - ctx.Padding - layout.Height - ctx.LabelSpace, y));

            return new Rect(x, y, layout.Width, layout.Height);
        }

        private static bool HasOverlap(Rect candidate, List<Rect> placed, Context ctx)
        {
            double margin = 15 * ctx.Dpi;
            foreach (var p in placed)
            {
                // The title label hangs below each thumbnail, so keep that strip free too.
                var expanded = new Rect(
                    p.X - margin,
                    p.Y - margin - ctx.LabelSpace,
                    p.Width + 2 * margin,
                    p.Height + 2 * margin + 2 * ctx.LabelSpace);

                var intersection = Rect.Intersect(candidate, expanded);
                if (!intersection.IsEmpty && intersection.Width > 0.1 && intersection.Height > 0.1)
                    return true;
            }
            return false;
        }

        private static double CalculatePositionScore(double x, double y, WindowLayout layout, Context ctx, List<Rect> placed)
        {
            double score = 0;
            double centerX = ctx.ScreenW / 2, centerY = ctx.ScreenH / 2;
            double currentX = x + layout.Width / 2, currentY = y + layout.Height / 2;

            int leftCount = placed.Count(p => p.X + p.Width / 2 < centerX);
            int rightCount = placed.Count - leftCount;
            int topCount = placed.Count(p => p.Y + p.Height / 2 < centerY);
            int bottomCount = placed.Count - topCount;

            if (leftCount > rightCount && currentX >= centerX)
                score -= 600 * (leftCount - rightCount);
            else if (rightCount > leftCount && currentX < centerX)
                score -= 600 * (rightCount - leftCount);

            if (topCount > bottomCount && currentY >= centerY)
                score -= 400 * (topCount - bottomCount);
            else if (bottomCount > topCount && currentY < centerY)
                score -= 400 * (bottomCount - topCount);

            score += CalculateQuadrantScore(currentX, currentY, centerX, centerY, placed);

            double pad = ctx.Padding;
            double right = ctx.ScreenW - pad, bottom = ctx.ScreenH - pad;
            double nearestCorner = Math.Min(
                Math.Min(Dist(x - pad, y - pad), Dist(x + layout.Width - right, y - pad)),
                Math.Min(Dist(x - pad, y + layout.Height - bottom), Dist(x + layout.Width - right, y + layout.Height - bottom)));
            score += nearestCorner * 0.5;

            double nearestEdge = Math.Min(
                Math.Min(Math.Abs(x - pad), Math.Abs(x + layout.Width - right)),
                Math.Min(Math.Abs(y - pad), Math.Abs(y + layout.Height - bottom)));
            score += nearestEdge * 0.05;

            score += Dist(currentX - centerX, currentY - centerY) * 0.20;

            double minDistToPlaced = double.MaxValue;
            foreach (var p in placed)
            {
                double dx = Math.Max(0, Math.Max(p.X - (x + layout.Width), x - (p.X + p.Width)));
                double dy = Math.Max(0, Math.Max(p.Y - (y + layout.Height), y - (p.Y + p.Height)));
                minDistToPlaced = Math.Min(minDistToPlaced, Dist(dx, dy));
            }
            score += minDistToPlaced * 0.05;

            score += rng.NextDouble() * 3;
            return score;
        }

        private static double CalculateQuadrantScore(double currentX, double currentY, double centerX, double centerY, List<Rect> placed)
        {
            int tl = 0, tr = 0, bl = 0, br = 0;
            foreach (var p in placed)
            {
                bool left = p.X + p.Width / 2 < centerX, top = p.Y + p.Height / 2 < centerY;
                if (left && top) tl++; else if (!left && top) tr++; else if (left) bl++; else br++;
            }
            int min = Math.Min(Math.Min(tl, tr), Math.Min(bl, br));

            bool isLeft = currentX < centerX, isTop = currentY < centerY;
            int mine = isLeft ? (isTop ? tl : bl) : (isTop ? tr : br);
            return mine == min ? -1000 : 0;
        }

        /// <summary>
        /// Gives each window the slot closest to its real position, fitted to the
        /// window's aspect ratio. Returned in the input (Z) order.
        /// </summary>
        private static List<WindowLayout> AssignWindowsToLayouts(List<WindowInfo> windows, List<WindowLayout> layouts, Context ctx)
        {
            var assigned = new Dictionary<WindowInfo, WindowLayout>();
            var available = new List<WindowLayout>(layouts);

            foreach (var win in windows)
            {
                double wx = (win.FrameRect.Left + win.FrameRect.Right) / 2.0 - ctx.OriginX;
                double wy = (win.FrameRect.Top + win.FrameRect.Bottom) / 2.0 - ctx.OriginY;

                var closest = available
                    .OrderBy(l => Dist(l.X + l.Width / 2 - wx, l.Y + l.Height / 2 - wy))
                    .FirstOrDefault();
                if (closest == null) continue;

                assigned[win] = closest;
                available.Remove(closest);
            }

            var result = new List<WindowLayout>();
            foreach (var win in windows)
            {
                if (!assigned.TryGetValue(win, out var slot)) continue;

                double windowAspect = (double)win.Width / Math.Max(1, win.Height);
                double slotAspect = slot.Width / Math.Max(1, slot.Height);
                double w, h;
                if (windowAspect > slotAspect) { w = slot.Width; h = w / windowAspect; }
                else { h = slot.Height; w = h * windowAspect; }

                result.Add(new WindowLayout { Window = win, X = slot.X, Y = slot.Y, Width = w, Height = h });
            }
            return result;
        }

        private static double Dist(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);
    }
}
