using System.Drawing.Drawing2D;
using System.ComponentModel;

namespace PrivacyMasker;

internal enum Tool { Solid, Mosaic, Select, OcrRange, Pan }

internal sealed class Canvas : Control
{
    private readonly Viewport view = new();
    private Bitmap? image;
    private Mask[] masks = [];
    private Candidate[] candidates = [];
    private HashSet<int> reviewed = [], confirmedExtents = [];
    private int candidatePadding;
    private int highlighted = -1;
    private Mask[] template = [];
    private bool preview;
    private bool fit = true;
    private Point start, last;
    private Rectangle transient;
    private int selected = -1;
    private int handles;
    private bool active, pan, committing;
    private bool pickingColor;
    private Tool gesture;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Tool Mode { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Editable { get; set; }
    public int Selected => selected;
    public bool IsEditing => committing || active && !pan;
    public bool HasGesture => committing || active;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool PickingColor
    {
        get => pickingColor;
        set
        {
            pickingColor = value;
            if (!active) Cursor = value ? Cursors.Cross : Cursors.Default;
        }
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal string EmptyText { get; set; } = "";
    public event Action<Rectangle, Tool>? Drawn;
    public event Action<int, Rectangle>? Changed;
    public event Action? SelectionChanged;
    public event Action? ViewChanged;
    public event Action? EditingChanged;
    public event Action<Color>? ColorPicked;
    public double ZoomValue => view.Scale;

    public Canvas()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
        BackColor = Color.FromArgb(23, 33, 42);
    }

    public void UseImage(Bitmap newImage)
    {
        image = newImage;
        view.Image = newImage.Size;
        ClearSelection();
        Fit();
    }

    public void RefreshContent(Mask[] newMasks, Candidate[] newCandidates, HashSet<int> newReviewed,
        HashSet<int> newConfirmedExtents, int padding, int focus, bool resultOnly, Mask[]? overlay)
    {
        masks = newMasks;
        candidates = newCandidates;
        reviewed = newReviewed;
        confirmedExtents = newConfirmedExtents;
        candidatePadding = padding;
        highlighted = focus;
        preview = resultOnly;
        template = overlay ?? [];
        if (selected >= masks.Length) selected = -1;
        Invalidate();
    }

    public void Fit() { fit = true; view.Fit(); UpdateView(); }
    public void Actual() { fit = false; view.Center(1); UpdateView(); }
    public void Zoom(double factor, Point? anchor = null)
    {
        if (image is null) return;
        fit = false;
        view.Zoom(factor, anchor ?? new Point(Width / 2, Height / 2));
        UpdateView();
    }

    public void ClearSelection()
    {
        CancelGesture();
        SelectMask(-1);
    }

    public void FocusCandidate(Candidate candidate)
    {
        var areas = candidate.Areas.Concat(candidate.PossibleTail ?? []).ToArray();
        if (areas.Length == 0) return;
        var bounds = areas.Aggregate(Rectangle.Union);
        var screen = view.ScreenRect(bounds);
        if (screen.Left < 0 || screen.Right > Width || screen.Top < 0 || screen.Bottom > Height)
        {
            fit = false;
            view.Pan(Width / 2f - (screen.Left + screen.Right) / 2, Height / 2f - (screen.Top + screen.Bottom) / 2);
            UpdateView();
        }
    }

    private void UpdateView()
    {
        Invalidate();
        ViewChanged?.Invoke();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        view.Window = ClientSize;
        if (fit) Fit();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        if (fit) Fit();
        else Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        if (image is null)
        {
            TextRenderer.DrawText(g, EmptyText, Font, ClientRectangle, Color.FromArgb(221, 235, 240),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            return;
        }
        var state = g.Save();
        g.TranslateTransform(view.Origin.X, view.Origin.Y);
        g.ScaleTransform((float)view.Scale, (float)view.Scale);
        g.InterpolationMode = view.Scale >= 1 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(image, new Rectangle(Point.Empty, image.Size), 0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
        var displayMasks = masks.Select((mask, index) => active && !pan && gesture == Tool.Select && index == selected
            ? mask.WithArea(transient) : mask).ToArray();
        foreach (var mask in displayMasks.Where(x => x.Kind == MaskKind.Mosaic))
            Images.DrawMosaic(g, image, mask.Padded(image.Size));
        foreach (var mask in displayMasks.Where(x => x.Kind == MaskKind.Solid))
        {
            using var brush = new SolidBrush(Color.FromArgb(mask.Argb | unchecked((int)0xff000000)));
            g.FillRectangle(brush, mask.Padded(image.Size));
        }
        g.Restore(state);
        if (!preview)
        {
            for (int i = 0; i < candidates.Length; i++)
            {
                var candidate = candidates[i];
                if (candidate.Incomplete ? confirmedExtents.Contains(i) : reviewed.Contains(i)) continue;
                foreach (var area in candidate.Areas)
                    Outline(g, view.ScreenRect(candidate.MaskFor(area, 0, candidatePadding).Padded(image.Size)),
                        i == highlighted ? Color.Cyan : Color.Orange, i == highlighted ? 3 : 1, true);
                foreach (var area in candidate.PossibleTail ?? [])
                    Outline(g, view.ScreenRect(new Mask(area, 0, candidatePadding, MaskKind.Solid).Padded(image.Size)),
                        Color.MediumOrchid, i == highlighted ? 3 : 1, true);
            }
            if (selected >= 0 && selected < displayMasks.Length)
            {
                var bounds = view.ScreenRect(displayMasks[selected].Area);
                Outline(g, bounds, Color.DeepSkyBlue, 2, false);
                foreach (var point in Corners(bounds))
                    g.FillRectangle(Brushes.White, point.X - 3, point.Y - 3, 7, 7);
            }
        }
        foreach (var mask in template)
            Outline(g, view.ScreenRect(mask.Padded(image.Size)), Color.MediumSpringGreen, 3, true);
        if (active && !pan && gesture != Tool.Select && transient.Width > 0 && transient.Height > 0)
            Outline(g, view.ScreenRect(transient), gesture == Tool.OcrRange ? Color.Violet : Color.DeepSkyBlue, 2, true);
    }

    private static PointF[] Corners(RectangleF r) => [new(r.Left, r.Top), new(r.Right, r.Top),
        new(r.Left, r.Bottom), new(r.Right, r.Bottom)];

    private static void Outline(Graphics g, RectangleF r, Color color, int width, bool dashed)
    {
        using var under = new Pen(Color.FromArgb(195, 9, 18, 21), width + 2);
        using var pen = new Pen(color, width);
        if (dashed) pen.DashStyle = DashStyle.Dash;
        g.DrawRectangle(under, r.X, r.Y, r.Width, r.Height);
        g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (image is null || active || committing ||
            e.Button is not (MouseButtons.Left or MouseButtons.Middle or MouseButtons.Right)) return;
        Focus();
        start = last = e.Location;
        gesture = Mode;
        pan = e.Button != MouseButtons.Left || Mode == Tool.Pan || ModifierKeys.HasFlag(Keys.Control);
        if (PickingColor && e.Button == MouseButtons.Left && !ModifierKeys.HasFlag(Keys.Control))
        {
            if (Editable && !preview && ClientRectangle.Contains(e.Location) && view.TryImagePixel(e.Location, out var pixel))
            {
                var color = image.GetPixel(pixel.X, pixel.Y);
                ColorPicked?.Invoke(Color.FromArgb(255, color));
            }
            return;
        }
        if (!pan && (!Editable || preview)) return;
        if (!pan && gesture == Tool.Select)
        {
            handles = 0;
            if (selected >= 0)
            {
                var corners = Corners(view.ScreenRect(masks[selected].Area));
                for (int i = 0; i < corners.Length; i++)
                    if (Math.Abs(corners[i].X - e.X) <= 7 && Math.Abs(corners[i].Y - e.Y) <= 7) { handles = i + 1; break; }
            }
            if (handles == 0)
            {
                int hit = Array.FindLastIndex(masks, mask => view.ScreenRect(mask.Padded(image.Size)).Contains(e.Location));
                SelectMask(hit);
            }
            if (selected < 0) return;
            transient = masks[selected].Area;
        }
        else transient = Rectangle.Empty;
        active = true;
        Capture = true;
        Cursor = pan ? Cursors.SizeAll : Cursors.Cross;
        EditingChanged?.Invoke();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!active || image is null) return;
        if (pan)
        {
            fit = false;
            view.Pan(e.X - last.X, e.Y - last.Y);
            last = e.Location;
        }
        else if (gesture != Tool.Select)
            transient = view.ImageRect(start, e.Location);
        else if (selected >= 0)
        {
            var original = masks[selected].Area;
            int dx = (int)Math.Round((e.X - start.X) / view.Scale);
            int dy = (int)Math.Round((e.Y - start.Y) / view.Scale);
            transient = handles == 0 ? new Rectangle(
                Math.Clamp(original.X + dx, 0, image.Width - original.Width),
                Math.Clamp(original.Y + dy, 0, image.Height - original.Height), original.Width, original.Height)
                : Rectangle.FromLTRB(
                    handles is 1 or 3 ? Math.Clamp(original.Left + dx, 0, original.Right - 1) : original.Left,
                    handles is 1 or 2 ? Math.Clamp(original.Top + dy, 0, original.Bottom - 1) : original.Top,
                    handles is 2 or 4 ? Math.Clamp(original.Right + dx, original.Left + 1, image.Width) : original.Right,
                    handles is 3 or 4 ? Math.Clamp(original.Bottom + dy, original.Top + 1, image.Height) : original.Bottom);
        }
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!active) return;
        OnMouseMove(e);
        var bounds = transient;
        bool commit = !pan && bounds.Width > 0 && bounds.Height > 0 && (e.Location != start || gesture == Tool.Select);
        committing = IsEditing;
        try
        {
            CancelGesture();
            if (!commit) return;
            if (gesture == Tool.Select)
            {
                if (selected >= 0 && masks[selected].Area != bounds) Changed?.Invoke(selected, bounds);
            }
            else Drawn?.Invoke(bounds, gesture);
        }
        finally
        {
            if (committing)
            {
                committing = false;
                EditingChanged?.Invoke();
            }
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && active) CancelGesture();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        Zoom(Math.Pow(1.2, e.Delta / 120d), e.Location);
    }

    public void CancelGesture()
    {
        bool wasActive = active;
        active = false;
        Capture = false;
        Cursor = PickingColor ? Cursors.Cross : Cursors.Default;
        Invalidate();
        if (wasActive && !committing) EditingChanged?.Invoke();
    }

    private void SelectMask(int index)
    {
        if (selected == index) return;
        selected = index;
        SelectionChanged?.Invoke();
        Invalidate();
    }
}

