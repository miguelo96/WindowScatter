using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    /// <summary>
    /// Rounded thumbnails. A plain DWM thumbnail (DwmRegisterThumbnail) is drawn by
    /// DWM straight onto the overlay and can't be clipped, so its corners are always
    /// square. dwmapi.dll has an undocumented export, DwmpCreateSharedThumbnailVisual
    /// (ordinal 147, unchanged since Windows 10), that hands out the same live
    /// thumbnail as a DirectComposition visual instead; a visual can be clipped to a
    /// rounded rectangle.
    ///
    /// What DWM accepts (found by trying, on Windows 11 24H2): the destination and
    /// source rects must be given at creation and the destination must start at 0,0;
    /// afterwards DwmUpdateThumbnailProperties rejects the returned id. So each
    /// thumbnail is created once at its window's real size, and everything after that
    /// is DirectComposition: a transform places and scales it, an effect fades it and
    /// a rounded clip cuts its corners. All of a frame's changes go out in one commit,
    /// so clip and thumbnail can't get out of step. Scaled down this way it looks the
    /// same as a DWM thumbnail drawn at that size.
    ///
    /// The visuals hang off a "topmost" composition target on the overlay, drawn
    /// above the overlay's own WPF content but below any plain DWM thumbnail on it;
    /// so with rounded corners the desktop background is one of these visuals too
    /// (the bottom one). If any of this is unavailable, <see cref="TryCreate"/> or
    /// <see cref="Add"/> return null and the app uses plain DWM thumbnails.
    ///
    /// Called from the UI thread and the animation thread: every call takes the lock.
    /// COM objects are used through raw vtable pointers (no RCWs, so no apartment
    /// marshaling between those threads).
    /// </summary>
    internal sealed unsafe class ThumbnailCompositor
    {
        /// <summary>One window's thumbnail: DWM's shared visual inside a container we transform, fade and clip.</summary>
        internal sealed class Entry
        {
            public IntPtr Thumbnail;  // DWM's id for it; only used as "registered" (not a DWM thumbnail handle)
            public IntPtr Shared;     // IDCompositionVisual2 from DWM
            public IntPtr Container;  // IDCompositionVisual2: placed in overlay pixels; clip and fade
            public IntPtr Scaler;     // IDCompositionVisual2: scales the window-sized thumbnail down
            public IntPtr Clip;       // IDCompositionRectangleClip
            public IntPtr Effect;     // IDCompositionEffectGroup (opacity)
            public float Width, Height; // the size it was created at (the window's)
        }

        // Thumbnail flag used by every known caller (ADeltaX's research, VLC, ...).
        private const uint SharedThumbnailFlags = 2;

        private static readonly Guid IID_IDCompositionDesktopDevice = new("5F4633FE-1E08-4CB8-8C75-CE24333F5602");

        // While set on the animation thread, changes wait for CommitFrame.
        [ThreadStatic] private static bool deferCommit;

        private readonly object gate = new();
        private readonly delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, ThumbProps*, IntPtr, IntPtr*, IntPtr*, int> createShared;
        private readonly IntPtr device; // IDCompositionDesktopDevice
        private readonly IntPtr root;   // IDCompositionVisual2
        private readonly IntPtr ownerHwnd;
        private readonly List<Entry> stack = new(); // bottom to top
        private bool dirty;

        public static ThumbnailCompositor? Instance { get; private set; }

        private ThumbnailCompositor(IntPtr ownerHwnd, IntPtr createShared, IntPtr device, IntPtr root)
        {
            this.ownerHwnd = ownerHwnd;
            this.createShared = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, ThumbProps*, IntPtr, IntPtr*, IntPtr*, int>)createShared;
            this.device = device;
            this.root = root;
        }

        /// <summary>Sets up composition on the overlay window; null if this Windows can't.</summary>
        public static ThumbnailCompositor? TryCreate(IntPtr ownerHwnd)
        {
            IntPtr device = IntPtr.Zero, target = IntPtr.Zero, root = IntPtr.Zero;
            try
            {
                IntPtr dwmapi = NativeLibrary.Load("dwmapi.dll");
                IntPtr fn = GetProcAddress(dwmapi, (IntPtr)147);
                if (fn == IntPtr.Zero)
                {
                    Log.Info("Rounded corners: DwmpCreateSharedThumbnailVisual not found; using square thumbnails");
                    return null;
                }

                Guid iid = IID_IDCompositionDesktopDevice;
                int hr = DCompositionCreateDevice3(IntPtr.Zero, ref iid, out device);
                if (hr < 0 || device == IntPtr.Zero) { Fail("DCompositionCreateDevice3", hr); return null; }

                hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr*, int>)Vtbl(device, 24))(device, ownerHwnd, 1, &target);
                if (hr < 0) { Fail("CreateTargetForHwnd", hr); Release(device); return null; }

                hr = CreateObject(device, 6, out root); // CreateVisual
                if (hr >= 0) hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Vtbl(target, 3))(target, root); // SetRoot
                if (hr >= 0) hr = Commit(device);
                if (hr < 0) { Fail("root visual", hr); Release(root); Release(target); Release(device); return null; }

                // The target lives as long as the overlay window (the whole run): its
                // reference is deliberately kept.
                Instance = new ThumbnailCompositor(ownerHwnd, fn, device, root);
                return Instance;
            }
            catch (Exception ex)
            {
                Log.Error("Rounded corners unavailable", ex);
                Release(root); Release(target); Release(device);
                return null;
            }
        }

        /// <summary>
        /// A live thumbnail of the <paramref name="sourceRect"/> part of
        /// <paramref name="source"/>, on top of the others; null if DWM refused (the
        /// caller then uses a plain DWM thumbnail). Not shown until the first
        /// <see cref="Update"/>.
        /// </summary>
        public Entry? Add(IntPtr source, RECT sourceRect)
        {
            int w = Math.Max(1, sourceRect.Right - sourceRect.Left), h = Math.Max(1, sourceRect.Bottom - sourceRect.Top);
            lock (gate)
            {
                var props = new ThumbProps
                {
                    dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_RECTSOURCE | DWM_TNP_VISIBLE | DWM_TNP_OPACITY | DWM_TNP_SOURCECLIENTAREAONLY,
                    rcDestination = new RECT { Left = 0, Top = 0, Right = w, Bottom = h },
                    rcSource = sourceRect,
                    opacity = 255,
                    fVisible = 1,
                    fSourceClientAreaOnly = 0,
                };
                IntPtr shared = IntPtr.Zero, thumbnail = IntPtr.Zero;
                int hr = createShared(ownerHwnd, source, SharedThumbnailFlags, &props, device, &shared, &thumbnail);
                if (hr < 0 || shared == IntPtr.Zero)
                {
                    Fail("DwmpCreateSharedThumbnailVisual", hr);
                    Release(shared);
                    return null;
                }

                var e = new Entry { Thumbnail = thumbnail != IntPtr.Zero ? thumbnail : (IntPtr)(-1), Shared = shared, Width = w, Height = h };
                hr = CreateObject(device, 6, out e.Container);                   // CreateVisual
                if (hr >= 0) hr = CreateObject(device, 6, out e.Scaler);         // CreateVisual
                if (hr >= 0) hr = CreateObject(device, 22, out e.Clip);          // CreateRectangleClip
                if (hr >= 0) hr = CreateObject(device, 21, out e.Effect);        // CreateEffectGroup
                if (hr >= 0) hr = SetFloat(e.Effect, 4, 0f);                     // SetOpacity: hidden until placed
                if (hr >= 0) hr = VisualCall(e.Container, 10, e.Effect);         // SetEffect
                if (hr >= 0) hr = VisualCall(e.Container, 13, e.Clip);           // SetClip
                if (hr >= 0) hr = ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Vtbl(e.Container, 12))(e.Container, 0); // SetBorderMode(SOFT): smooth corners
                if (hr >= 0) hr = AddVisual(e.Scaler, e.Shared, null);
                if (hr >= 0) hr = AddVisual(e.Container, e.Scaler, null);
                if (hr >= 0) hr = AddVisual(root, e.Container, stack.Count > 0 ? stack[^1] : null);
                if (hr < 0)
                {
                    Fail("thumbnail visual", hr);
                    Destroy(e, attached: false);
                    return null;
                }
                stack.Add(e);
                dirty = true; // committed with its first Update
                return e;
            }
        }

        /// <summary>Places a thumbnail at <paramref name="r"/> (overlay px) with rounded corners.</summary>
        public void Update(Entry e, ThumbRect r, byte opacity, float radius)
        {
            lock (gate)
            {
                if (e.Container == IntPtr.Zero) return; // removed meanwhile
                // Whole pixels, like DWM thumbnails, so a thumbnail at rest is crisp.
                double x = Math.Round(r.X), y = Math.Round(r.Y);
                double w = Math.Max(1, Math.Round(r.X + r.W) - x), h = Math.Max(1, Math.Round(r.Y + r.H) - y);
                float* m = stackalloc float[6] { (float)(w / e.Width), 0, 0, (float)(h / e.Height), 0, 0 };
                ((delegate* unmanaged[Stdcall]<IntPtr, float*, int>)Vtbl(e.Scaler, 8))(e.Scaler, m); // SetTransform(matrix)
                SetFloat(e.Container, 4, (float)x); // SetOffsetX
                SetFloat(e.Container, 6, (float)y); // SetOffsetY

                // The clip is in the container's space: overlay pixels, relative to the thumbnail.
                float rad = (float)Math.Max(0, Math.Min(radius, Math.Min(w, h) / 2));
                IntPtr c = e.Clip;
                SetFloat(c, 4, 0);
                SetFloat(c, 6, 0);
                SetFloat(c, 8, (float)w);
                SetFloat(c, 10, (float)h);
                for (int slot = 12; slot <= 26; slot += 2) SetFloat(c, slot, rad); // the four corners' x and y radii
                SetFloat(e.Effect, 4, opacity / 255f);
                dirty = true;
                CommitUnlessDeferred();
            }
        }

        /// <summary>Moves a thumbnail to the top of the stack.</summary>
        public void BringToFront(Entry e)
        {
            lock (gate)
            {
                int i = stack.IndexOf(e);
                if (i < 0 || i == stack.Count - 1) return;
                VisualCall(root, 17, e.Container); // RemoveVisual
                stack.RemoveAt(i);
                AddVisual(root, e.Container, stack.Count > 0 ? stack[^1] : null);
                stack.Add(e);
                dirty = true;
                CommitUnlessDeferred();
            }
        }

        public void Remove(Entry e)
        {
            lock (gate)
            {
                bool attached = stack.Remove(e);
                Destroy(e, attached);
                dirty = true;
                CommitUnlessDeferred();
            }
        }

        /// <summary>The animation thread: hold commits until the whole frame is set.</summary>
        public static void BeginFrame() => deferCommit = true;

        /// <summary>The animation thread: send the frame to DWM in one batch.</summary>
        public static void CommitFrame()
        {
            deferCommit = false;
            var c = Instance;
            if (c == null) return;
            lock (c.gate)
                c.CommitUnlessDeferred();
        }

        private void CommitUnlessDeferred()
        {
            if (deferCommit || !dirty) return;
            dirty = false;
            Commit(device);
        }

        /// <summary>Releasing DWM's visual ends the thumbnail (its id isn't a DWM thumbnail handle).</summary>
        private void Destroy(Entry e, bool attached)
        {
            if (attached) VisualCall(root, 17, e.Container); // RemoveVisual
            Release(e.Effect);
            Release(e.Clip);
            Release(e.Container);
            Release(e.Scaler);
            Release(e.Shared);
            e.Thumbnail = e.Shared = e.Container = e.Scaler = e.Clip = e.Effect = IntPtr.Zero;
        }

        private static void Fail(string what, int hr) => Log.Info($"Rounded corners: {what} failed (0x{hr:X8})");

        // --- Raw COM calls. Slots count from the vtable start (0-2: IUnknown); for
        // overloaded methods MSVC puts the later-declared overload first, so each float
        // setter follows its IDCompositionAnimation* twin. ---

        private static IntPtr Vtbl(IntPtr obj, int slot) => (*(IntPtr**)obj)[slot];

        private static int Commit(IntPtr device) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, int>)Vtbl(device, 3))(device);

        /// <summary>A device factory method that takes only the out pointer (CreateVisual, CreateRectangleClip, ...).</summary>
        private static int CreateObject(IntPtr device, int slot, out IntPtr obj)
        {
            IntPtr o = IntPtr.Zero;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(device, slot))(device, &o);
            obj = hr >= 0 ? o : IntPtr.Zero;
            return hr;
        }

        /// <summary>Adds <paramref name="child"/> right above <paramref name="below"/> (or as the only child).</summary>
        private static int AddVisual(IntPtr parent, IntPtr child, Entry? below) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr, int>)Vtbl(parent, 16))(
                parent, child, 1, below?.Container ?? IntPtr.Zero);

        private static int VisualCall(IntPtr visual, int slot, IntPtr arg) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Vtbl(visual, slot))(visual, arg);

        private static int SetFloat(IntPtr obj, int slot, float value) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, float, int>)Vtbl(obj, slot))(obj, value);

        private static void Release(IntPtr obj)
        {
            if (obj != IntPtr.Zero) Marshal.Release(obj);
        }

        /// <summary>DWM_THUMBNAIL_PROPERTIES with its BOOLs as ints, so it can be passed by pointer.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct ThumbProps
        {
            public int dwFlags;
            public RECT rcDestination;
            public RECT rcSource;
            public byte opacity;
            public int fVisible;
            public int fSourceClientAreaOnly;
        }

        [DllImport("dcomp.dll")]
        private static extern int DCompositionCreateDevice3(IntPtr renderingDevice, ref Guid iid, out IntPtr device);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetProcAddress(IntPtr module, IntPtr ordinal);
    }
}
