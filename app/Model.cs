using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;

namespace PrivacyMasker;

internal enum MaskKind { Solid, Mosaic }
internal enum RuleAction { Match, Right, Below, Line }
internal enum MatchKind { Exact, Contains, Regex }
internal enum Category
{
    IPv4, IPv6, Cidr, Mac, Email, Url, Phone, Card, ProfilePath, FilePath,
    Unc, ApiKey, AccessToken, Jwt, Password, Account
}

internal sealed record Mask(Rectangle Area, int Argb, int Padding, MaskKind Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RightPaddingLimit = null)
{
    internal int RightPadding => Math.Min(Padding, RightPaddingLimit ?? Padding);

    public Rectangle Padded(Size image)
    {
        var expanded = Rectangle.FromLTRB(Area.Left - Padding, Area.Top - Padding,
            Area.Right + RightPadding, Area.Bottom + Padding);
        return Rectangle.Intersect(expanded, new Rectangle(Point.Empty, image));
    }

    public Mask WithArea(Rectangle area) => area == Area ? this : this with { Area = area, RightPaddingLimit = null };

    // Equal source rectangles have the same anchor. Preserve the greatest coverage on each side.
    public Mask IncludePadding(Mask other)
    {
        int padding = Math.Max(Padding, other.Padding);
        int right = Math.Max(RightPadding, other.RightPadding);
        int? limit = right < padding ? right :
            RightPaddingLimit is { } first && other.RightPaddingLimit is { } second ? Math.Max(first, second) : null;
        return this with { Padding = padding, RightPaddingLimit = limit };
    }
}

internal sealed record Rule(string Name, string Pattern, RuleAction Action, MatchKind Match, bool CaseSensitive, bool Enabled);
internal sealed record Template(string Name, Size Reference, Mask[] Masks)
{
    public Mask[] Scale(Size target) => Masks.Select(mask =>
    {
        double x = (double)target.Width / Reference.Width, y = (double)target.Height / Reference.Height;
        var r = mask.Area;
        return target == Reference ? mask : mask with
        {
            Area = Rectangle.FromLTRB((int)Math.Floor(r.Left * x), (int)Math.Floor(r.Top * y),
                (int)Math.Ceiling(r.Right * x), (int)Math.Ceiling(r.Bottom * y)),
            RightPaddingLimit = null
        };
    }).ToArray();
}
internal sealed record Candidate(string Label, Rectangle[] Areas, bool Ambiguous = false,
    bool Incomplete = false, int? NextFieldLeft = null, Rectangle[]? PossibleTail = null, bool CanConfirmExtent = false)
{
    public Mask MaskFor(Rectangle area, int argb, int padding) => new(area, argb, padding, MaskKind.Solid,
        NextFieldLeft is { } edge ? Math.Clamp(edge - area.Right, 0, 64) : null);

    public bool LimitsRightPadding(int padding) =>
        NextFieldLeft is { } edge && Areas.Any(area => edge - area.Right < padding);

    public bool NeedsPositionCheck(int padding) => Ambiguous || LimitsRightPadding(padding);

    public bool ExtentCovered(Size image, int padding, IReadOnlyList<Mask> masks)
    {
        if (!CanConfirmExtent || PossibleTail is not { Length: > 0 } tail) return false;
        var solids = masks.Where(mask => mask.Kind == MaskKind.Solid).Select(mask => mask.Padded(image)).ToArray();
        return Areas.Concat(tail).All(area => Covered(new Mask(area, 0, padding, MaskKind.Solid).Padded(image), solids));
    }

    private static bool Covered(Rectangle area, Rectangle[] solids)
    {
        var remaining = new List<Rectangle> { area };
        foreach (var solid in solids)
        {
            for (int i = remaining.Count - 1; i >= 0; i--)
            {
                var part = remaining[i];
                var overlap = Rectangle.Intersect(part, solid);
                if (overlap.Width <= 0 || overlap.Height <= 0) continue;
                remaining.RemoveAt(i);
                Add(part.Left, part.Top, part.Right, overlap.Top);
                Add(part.Left, overlap.Bottom, part.Right, part.Bottom);
                Add(part.Left, overlap.Top, overlap.Left, overlap.Bottom);
                Add(overlap.Right, overlap.Top, part.Right, overlap.Bottom);
            }
            if (remaining.Count == 0) return true;
            if (remaining.Count > 4096) return false;
        }
        return false;

        void Add(int left, int top, int right, int bottom)
        {
            if (right > left && bottom > top) remaining.Add(Rectangle.FromLTRB(left, top, right, bottom));
        }
    }
}

internal sealed class Preferences
{
    public int Schema { get; set; } = 1;
    public string Language { get; set; } = "ja";
    public Rectangle Window { get; set; }
    public int Argb { get; set; } = Color.Black.ToArgb();
    [System.Text.Json.Serialization.JsonConverter(typeof(GuiFontSizeConverter))]
    public int GuiFontSize { get; set; } = GuiFont.DefaultSize;
    public int Padding { get; set; } = 4;
    public OcrMode Ocr { get; set; }
    public HashSet<Category> Disabled { get; set; } = [];
    public List<Rule> Rules { get; set; } = [];
    public List<Template> Templates { get; set; } = [];
    internal IReadOnlyList<Rule> InvalidRules { get; private set; } = [];

    public void Validate()
    {
        if (Schema != 1 || !Enum.IsDefined(Ocr) || Language is not ("ja" or "en") || Padding is < 0 or > 64 ||
            Disabled is null || Disabled.Any(x => !Enum.IsDefined(x)) || Rules is null || Templates is null ||
            Rules.Count > 100 || Templates.Count > 100 ||
            Rules.Any(x => x is null || string.IsNullOrWhiteSpace(x.Name) || x.Name.Length > 120 ||
                string.IsNullOrWhiteSpace(x.Pattern) || x.Pattern.Length > 500 ||
                !Enum.IsDefined(x.Action) || !Enum.IsDefined(x.Match)) ||
            Templates.Any(x => x is null || string.IsNullOrWhiteSpace(x.Name) || x.Name.Length > 120 ||
                x.Reference.Width is < 1 or > Images.MaxSide || x.Reference.Height is < 1 or > Images.MaxSide ||
                x.Masks is null || x.Masks.Length is < 1 or > 10000 ||
                x.Masks.Any(m => m is null || m.Padding is < 0 or > 64 || m.RightPaddingLimit is < 0 or > 64 || !Enum.IsDefined(m.Kind) ||
                    m.Area.Width <= 0 || m.Area.Height <= 0 || m.Area.X < 0 || m.Area.Y < 0 ||
                    (long)m.Area.X + m.Area.Width > x.Reference.Width ||
                    (long)m.Area.Y + m.Area.Height > x.Reference.Height)))
            throw new InvalidDataException();
        InvalidRules = Rules.Where(rule => !Detection.TryCompile(rule, out _)).ToArray();
    }
}

internal sealed class GuiFontSizeConverter : JsonConverter<int>
{
    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int points) &&
            points is >= GuiFont.DefaultSize and <= GuiFont.MaximumSize) return points;
        reader.Skip();
        return GuiFont.DefaultSize;
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}

internal sealed class PreferenceStore(string directory)
{
    private readonly string path = Path.Combine(directory, "settings.json");
    private string? revision;
    private bool protectedFile;
    private static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions { WriteIndented = true, IgnoreReadOnlyProperties = true };
        options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        return options;
    }

    public Preferences Load()
    {
        try
        {
            Images.CheckLocal(path);
            var bytes = Read();
            if (bytes is null) return new Preferences();
            revision = Fingerprint(bytes);
            using var document = JsonDocument.Parse(bytes);
            if (!document.RootElement.TryGetProperty("Schema", out _)) throw new InvalidDataException();
            var preferences = JsonSerializer.Deserialize<Preferences>(bytes, Options) ?? throw new InvalidDataException();
            preferences.Validate();
            return preferences;
        }
        catch
        {
            protectedFile = true;
            throw;
        }
    }

    public void Save(Preferences preferences)
    {
        if (protectedFile) throw new InvalidDataException();
        preferences.Validate();
        Images.CheckLocal(path);
        Directory.CreateDirectory(directory);
        string lockPath = Path.Combine(directory, "settings.lock");
        Images.CheckLocal(lockPath);
        using var settingsLock = new FileStream(lockPath,
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (Fingerprint(Read()) != revision) throw new IOException();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(preferences, Options);
        Images.AtomicWrite(path, revision is not null, stream => stream.Write(bytes));
        revision = Fingerprint(bytes);
    }

    private byte[]? Read()
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > 16_000_000) throw new InvalidDataException();
            var bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static string? Fingerprint(byte[]? bytes) => bytes is null ? null : Convert.ToHexString(SHA256.HashData(bytes));
}

internal sealed record CandidateReview(int Index, bool Accepted, bool ExtentConfirmed = false, int ConfirmedPadding = 0);
internal sealed record EditState(Mask[] Masks, CandidateReview[] Reviewed);

internal sealed class EditHistory
{
    private readonly List<EditState> steps = [new([], [])];
    private int index;
    public EditState Current => steps[index];
    public bool CanUndo => index > 0;
    public bool CanRedo => index + 1 < steps.Count;

    public void Reset(EditState state)
    {
        steps.Clear();
        steps.Add(state);
        index = 0;
    }

    public void Commit(EditState state)
    {
        if (CanRedo) steps.RemoveRange(index + 1, steps.Count - index - 1);
        steps.Add(state);
        if (steps.Count > 101) steps.RemoveAt(0);
        index = steps.Count - 1;
    }

    public void ReplaceReviews()
    {
        for (int i = 0; i < steps.Count; i++)
            steps[i] = steps[i] with { Reviewed = [] };
    }

    public void Undo() { if (CanUndo) index--; }
    public void Redo() { if (CanRedo) index++; }
}

internal sealed class Viewport
{
    public double Scale { get; private set; } = 1;
    public PointF Origin { get; private set; }
    public Size Image { get; set; }
    public Size Window { get; set; }

    public void Fit() => Center(Image.IsEmpty ? 1 :
        Math.Min((double)Math.Max(1, Window.Width - 24) / Image.Width,
            (double)Math.Max(1, Window.Height - 24) / Image.Height));

    public void Center(double scale)
    {
        Scale = scale;
        Origin = new PointF((float)((Window.Width - Image.Width * scale) / 2),
            (float)((Window.Height - Image.Height * scale) / 2));
    }

    public void Pan(float x, float y) => Origin = new PointF(Origin.X + x, Origin.Y + y);

    public void Zoom(double factor, Point anchor)
    {
        var newScale = Math.Clamp(Scale * factor, .01, 32);
        var ratio = newScale / Scale;
        Origin = new PointF((float)(anchor.X - (anchor.X - Origin.X) * ratio),
            (float)(anchor.Y - (anchor.Y - Origin.Y) * ratio));
        Scale = newScale;
    }

    private (double X, double Y) Inverse(Point point) =>
        ((point.X - Origin.X) / Scale, (point.Y - Origin.Y) / Scale);

    public PointF ImagePoint(Point point)
    {
        var (x, y) = Inverse(point);
        return new PointF((float)x, (float)y);
    }

    public bool TryImagePixel(Point point, out Point pixel)
    {
        var (x, y) = Inverse(point);
        if (x >= 0 && y >= 0 && x < Image.Width && y < Image.Height)
        {
            pixel = new Point((int)x, (int)y);
            return true;
        }
        pixel = default;
        return false;
    }
    public RectangleF ScreenRect(Rectangle rect) => new((float)(Origin.X + rect.X * Scale),
        (float)(Origin.Y + rect.Y * Scale), (float)(rect.Width * Scale), (float)(rect.Height * Scale));
    public Rectangle ImageRect(Point a, Point b)
    {
        var start = ImagePoint(a);
        var end = ImagePoint(b);
        return Rectangle.Intersect(new Rectangle(Point.Empty, Image), Rectangle.FromLTRB(
            (int)Math.Floor(Math.Min(start.X, end.X)), (int)Math.Floor(Math.Min(start.Y, end.Y)),
            (int)Math.Ceiling(Math.Max(start.X, end.X)), (int)Math.Ceiling(Math.Max(start.Y, end.Y))));
    }
}

