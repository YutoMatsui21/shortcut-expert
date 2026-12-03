using System.Runtime.InteropServices;
using static NativeMethods;
using Point = NativeMethods.Point;

internal static class WindowCaption
{
    // A validated root button/resize/unknown result wins. Only an explicit child caption can refine HTCLIENT.
    internal static int ResolveChildCaption(
        (int Root, int Child) hit,
        (bool SameRoot, bool SameProcess) identity
    ) => hit is (1, HTCAPTION) && identity is (true, true) ? HTCAPTION : hit.Root;

    internal static bool CloseButton(
        WindowCaptionGeometry geometry,
        Action<CloseReason>? diagnostic = null,
        bool rootCloseConfirmed = false
    )
    {
        string? source = geometry.Source;
        diagnostic?.Invoke(
            source == "title-rect" ? CloseReason.GeometryValid
            : source == "hit-fallback" ? CloseReason.GeometryFallback
            : CloseReason.GeometryInvalid
        );
        if (source != "title-rect")
        {
            diagnostic?.Invoke(
                rootCloseConfirmed ? CloseReason.RootHitConfirmed : CloseReason.RootHitRejected
            );
            return rootCloseConfirmed;
        }
        if (geometry.ButtonDisabled(CaptionButton.Close))
        {
            diagnostic?.Invoke(CloseReason.GeometryDisabled);
            return false;
        }
        if (!geometry.ContainsButton(CaptionButton.Close))
        {
            diagnostic?.Invoke(CloseReason.GeometryOutside);
            return false;
        }
        return true;
    }

    internal static bool VerifiedRootClose(
        int hit,
        bool sameRoot,
        bool sameProcess,
        bool sameThread
    ) => hit == HTCLOSE && sameRoot && sameProcess && sameThread;

    internal static int QueryRootHit(nint window, Point point) => ReadRootHit(window, point) ?? -1;

    internal static int? ReadRootHit(nint window, Point point)
    {
        long packed = (uint)((point.Y & 0xffff) << 16) | (uint)(point.X & 0xffff);
        return
            SendMessageTimeoutW(
                window,
                WM_NCHITTEST,
                0,
                (nint)packed,
                SMTO_ABORTIFHUNG,
                10,
                out nuint hit
            ) != 0
            ? unchecked((int)hit)
            : null;
    }

    internal static bool Read(nint window, out TitleInfo info)
    {
        info = new()
        {
            Size = (uint)Marshal.SizeOf<TitleInfo>(),
            State = new uint[6],
            Bounds = new Rect[6],
        };
        nint buffer = Marshal.AllocHGlobal((int)info.Size);
        try
        {
            Marshal.StructureToPtr(info, buffer, false);
            if (SendMessageTimeoutW(window, 0x33f, 0, buffer, SMTO_ABORTIFHUNG, 30, out _) == 0)
                return false;
            info = Marshal.PtrToStructure<TitleInfo>(buffer);
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    internal static int Hit(
        WindowCaptionGeometry geometry,
        int fallback,
        Action<WindowDiagnosticReason>? diagnostic = null
    )
    {
        string? source = geometry.Source;
        diagnostic?.Invoke(
            source == "title-rect" ? WindowDiagnosticReason.TitleGeometryValid
            : source == "hit-fallback" ? WindowDiagnosticReason.TitleGeometryFallback
            : WindowDiagnosticReason.TitleGeometryInvalid
        );
        if (source == "hit-fallback")
            return fallback;
        // Malformed custom-title rectangles cannot invalidate an explicit root hit.
        // Client, resize and unknown hits still provide no operation evidence.
        if (source is null)
            return fallback is HTCAPTION or HTMINBUTTON or HTMAXBUTTON or HTCLOSE ? fallback : -1;
        return ResolveTitleButtons(geometry, fallback, diagnostic);
    }

    private static int ResolveTitleButtons(
        WindowCaptionGeometry geometry,
        int fallback,
        Action<WindowDiagnosticReason>? diagnostic
    )
    {
        foreach (
            var (button, hit) in new[]
            {
                (CaptionButton.Minimize, HTMINBUTTON),
                (CaptionButton.Maximize, HTMAXBUTTON),
                (CaptionButton.Close, HTCLOSE),
            }
        )
        {
            if (!geometry.ContainsButton(button))
                continue;
            if (geometry.ButtonDisabled(button))
                diagnostic?.Invoke(WindowDiagnosticReason.TitleButtonDisabled);
            return geometry.ButtonDisabled(button) ? -1 : hit;
        }
        if (fallback is not (HTMINBUTTON or HTMAXBUTTON or HTCLOSE))
            return fallback;
        diagnostic?.Invoke(WindowDiagnosticReason.TitleButtonMismatch);
        return -1;
    }

    internal readonly struct WindowCaptionGeometry
    {
        private readonly TitleInfo info;
        private readonly Rect window;
        private readonly Point point;

        internal WindowCaptionGeometry(TitleInfo info, Rect window, Point point)
        {
            this.info = info;
            this.window = window;
            this.point = point;
        }

        internal string? Source =>
            SnapGeometry.Source(info.Bounds[2], info.Bounds[3], info.Bounds[5], window);

        internal Rect Window => window;
        internal Point Point => point;

        internal bool ContainsButton(CaptionButton button) =>
            SnapGeometry.Contains(info.Bounds[(int)button], point);

        internal bool ButtonDisabled(CaptionButton button) =>
            (info.State[(int)button] & 0x18001) != 0;
    }

    internal enum CaptionButton
    {
        Minimize = 2,
        Maximize = 3,
        Close = 5,
    }
}
