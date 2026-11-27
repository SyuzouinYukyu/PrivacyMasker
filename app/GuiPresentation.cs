using System.Runtime.InteropServices;

namespace PrivacyMasker;

internal static class GuiFont
{
    internal const int DefaultSize = 9;
    internal const int MaximumSize = 14;

    internal static int? Shortcut(Keys keys, int current, Func<Keys, char> shiftedCharacter)
    {
        var modifiers = keys & Keys.Modifiers;
        if (modifiers is not (Keys.Control or (Keys.Control | Keys.Shift))) return null;
        bool shift = modifiers == (Keys.Control | Keys.Shift);
        return (keys & Keys.KeyCode) switch
        {
            Keys.Add or Keys.Oemplus => Math.Min(current + 1, MaximumSize),
            Keys.Subtract => Math.Max(current - 1, DefaultSize),
            Keys.OemMinus when !shift => Math.Max(current - 1, DefaultSize),
            Keys.Oem1 or Keys.OemMinus when shift && shiftedCharacter(keys & Keys.KeyCode) is '+' or '=' =>
                Math.Min(current + 1, MaximumSize),
            Keys.D0 or Keys.NumPad0 when !shift => DefaultSize,
            _ => null
        };
    }

    internal static char ShiftedCharacter(Keys key)
    {
        var state = new byte[256];
        state[(int)Keys.ShiftKey] = 0x80;
        var buffer = new char[4];
        // Flag 4 reads the active layout without modifying its dead-key state.
        return ToUnicodeEx((uint)key, 0, state, buffer, buffer.Length, 4, GetKeyboardLayout(0)) == 1 ? buffer[0] : '\0';
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint threadId);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(uint key, uint scanCode, byte[] state, [Out] char[] text,
        int textLength, uint flags, IntPtr layout);
}

internal sealed partial class MainForm
{
    private readonly Dictionary<int, Font> guiFonts = [];
    private int guiFontSize;
    private int? pendingGuiFontSize;
    private bool editingGuiFontInPreferences;
    private event Action? GuiFontSizeChanged;
    private string statusMessage = "";
    private Bitmap? colorSwatch;
    private int swatchArgb;

    private bool CanPickColor => image is not null && !busy && !preview && templateOverlay is null && !canvas.HasGesture;

    private void ToggleEyedropper()
    {
        if (canvas.PickingColor) CancelEyedropper();
        else if (CanPickColor) SetEyedropper(true);
    }

    private void CancelEyedropper()
    {
        if (canvas.PickingColor) SetEyedropper(false);
    }

    private void SetEyedropper(bool active)
    {
        // Keep the editing tool and selection intact while the canvas routes the next click to sampling.
        canvas.PickingColor = active;
        var button = (ToolStripButton)toolbar["eyedropper"];
        button.Checked = active;
        button.ForeColor = active ? Accent : ink;
        UpdateNotice();
    }

    private void PickFillColor(Color color)
    {
        if (!canvas.PickingColor || !CanPickColor) return;
        settings.Argb = color.ToArgb();
        CancelEyedropper();
        UpdateFillColor();
        SetStatus(L("塗りつぶし色を取得しました。", "Fill color sampled."));
        if (!loadFailed) SaveSettings();
    }

    private void UpdateNotice()
    {
        notice.Text = notice.ToolTipText = canvas.PickingColor
            ? L("原画像をクリックして色を取得。Esc で中止。", "Click the source image to sample a color. Esc to cancel.")
            : statusMessage;
    }

    private void UpdateFillColor()
    {
        var color = Color.FromArgb(settings.Argb | unchecked((int)0xff000000));
        if (colorSwatch is not null && color.ToArgb() == swatchArgb) return;
        var swatch = new Bitmap(16, 16);
        using (var graphics = Graphics.FromImage(swatch))
        {
            graphics.Clear(color);
            graphics.DrawRectangle(SystemPens.ControlDark, 0, 0, 15, 15);
        }
        var button = toolbar["color"];
        button.Image = swatch;
        button.ToolTipText = button.AccessibleDescription = fillColor.Text = $"RGB({color.R}, {color.G}, {color.B}) / #{color.ToArgb() & 0xffffff:X6}";
        colorSwatch?.Dispose();
        colorSwatch = swatch;
        swatchArgb = color.ToArgb();
    }

    private Font GetGuiFont(int points)
    {
        if (!guiFonts.TryGetValue(points, out var font)) guiFonts.Add(points, font = new Font("Segoe UI", points));
        return font;
    }

    private bool HandleGuiFontShortcut(Message message, Keys keyData)
    {
        if (GuiFont.Shortcut(keyData, pendingGuiFontSize ?? guiFontSize, GuiFont.ShiftedCharacter) is not int points) return false;
        if ((message.LParam.ToInt64() & (1L << 30)) == 0) ChangeGuiFontSize(points);
        return true;
    }

    private void ChangeGuiFontSize(int points)
    {
        if (canvas.HasGesture) { pendingGuiFontSize = points; return; }
        if (guiFontSize == points) return;
        guiFontSize = points;
        if (!editingGuiFontInPreferences) settings.GuiFontSize = points;
        ApplyGuiFont();
        GuiFontSizeChanged?.Invoke();
    }

    private void ApplyGuiFont()
    {
        Font = GetGuiFont(guiFontSize);
        top.Font = bottom.Font = status.Font = Font;
        ResizeCandidateColumns();
    }

    private void ResizeCandidateColumns()
    {
        if (!candidateList.IsHandleCreated) return;
        for (int i = 0; i < candidateList.Columns.Count; i++)
        {
            candidateList.AutoResizeColumn(i, ColumnHeaderAutoResizeStyle.ColumnContent);
            var column = candidateList.Columns[i];
            int heading = TextRenderer.MeasureText(column.Text, candidateList.Font).Width + LogicalToDeviceUnits(14);
            column.Width = Math.Max(column.Width, Math.Max(heading, LogicalToDeviceUnits(i == 0 ? 135 : 100)));
        }
    }

    private DialogFrame CreateDialog(string title, int width)
    {
        var dialog = new DialogFrame(title, GetGuiFont(guiFontSize), width, HandleGuiFontShortcut);
        void UpdateFont() => dialog.Font = GetGuiFont(guiFontSize);
        GuiFontSizeChanged += UpdateFont;
        dialog.Disposed += (_, _) => GuiFontSizeChanged -= UpdateFont;
        return dialog;
    }

    private void FitWindowToScreen()
    {
        var area = Screen.FromControl(this).WorkingArea;
        MinimumSize = new Size(Math.Min(area.Width, LogicalToDeviceUnits(755)), Math.Min(area.Height, LogicalToDeviceUnits(500)));
        if (WindowState == FormWindowState.Normal && (Width > area.Width || Height > area.Height))
            Bounds = Rectangle.FromLTRB(area.Left, area.Top, area.Left + Math.Min(Width, area.Width), area.Top + Math.Min(Height, area.Height));
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (IsHandleCreated) BeginInvoke(() =>
        {
            FitWindowToScreen();
            ApplyGuiFont();
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        colorSwatch?.Dispose();
        colorSwatch = null;
        foreach (var font in guiFonts.Values) font.Dispose();
        guiFonts.Clear();
    }
}
