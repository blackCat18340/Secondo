using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace Secondo.App;

/// <summary>
/// The editor's drawing of one monitor widget. It mirrors MediaWidgetPainter
/// in mobile/lib/ui/media_widget.dart line for line, so what the editor shows
/// is what the panel shows; change both together.
/// </summary>
internal sealed class MediaWidgetPreview : FrameworkElement
{
    private const string Mono = "Cascadia Mono, Consolas";
    private readonly MediaWidget _widget;
    private readonly IReadOnlyDictionary<string, double> _metrics;
    private readonly double[] _history;
    private Color _ink, _muted, _track;
    private double _scale, _dpi = 1;
    private string _label = string.Empty;
    private Reading _main = Reading.Empty, _inner = Reading.Empty, _center = Reading.Empty;
    private MediaWidgetStyle WidgetStyle => _widget.Style;

    /// <summary>How tall figures stand against the font size in the faces a panel uses.</summary>
    private const double FigureHeight = .71;
    private string Kind => _widget.Kind;

    /// <summary>The line thickness a new widget of each kind starts with.</summary>
    internal static double DefaultStroke(string kind) => kind switch
    {
        "dual-ring" or "arc" => .04, "bar" => .10, "chart" => 3.0 / 180, _ => .06,
    };

    internal const double DefaultInnerStroke = 5.0 / 150;

    /// <summary>
    /// The line-thickness settings against their defaults: at the default a
    /// look draws exactly as designed, and the sliders thicken or thin its
    /// main line from there. The receiver reads them the same way.
    /// </summary>
    private double Thick => _widget.StrokeWidth / DefaultStroke(Kind);
    private double InnerThick => _widget.InnerStrokeWidth / DefaultInnerStroke;
    private bool Round => Kind is "ring" or "dual-ring";
    private bool Gauge => Round || Kind == "arc";

    internal MediaWidgetPreview(MediaWidget widget,
        IReadOnlyDictionary<string, double> metrics, double[] history)
    {
        _widget = widget;
        _metrics = metrics;
        _history = history;
        // The glow is drawn as a picture scaled up from its grid, smoothly.
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
    }

    private sealed record Reading(string Number, string Unit, double Fraction, Color Color)
    {
        internal static readonly Reading Empty = new("—", string.Empty, 0, Colors.White);
        internal string Text => Number + Unit;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        double width = ActualWidth, height = ActualHeight;
        if (width <= 0 || height <= 0) return;
        _dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        _ink = Parse(_widget.TextColor, Colors.White);
        _muted = WithAlpha(_ink, 140);
        _track = TrackColor(_widget.TrackColor);
        _scale = WidgetStyle.FontSize / MediaWidgetStyle.DefaultFontSize(Kind);
        _label = _widget.ShowTitle ? _widget.Title : string.Empty;
        double value = Metric(_widget.Metric);
        _main = Read(_widget.Metric, value, Fraction(value), ColorFor(value));
        double secondary = Metric(_widget.SecondaryMetric);
        _inner = Read(_widget.SecondaryMetric, secondary,
            double.IsFinite(secondary) ? Math.Clamp(secondary / WidgetStyle.InnerMaximum, 0, 1) : 0,
            Parse(WidgetStyle.InnerColorFor(secondary, _widget.SecondaryColor), Colors.White));
        string centerKey = string.IsNullOrEmpty(WidgetStyle.CenterMetric) ? _widget.Metric : WidgetStyle.CenterMetric;
        double center = Metric(centerKey);
        _center = Read(centerKey, center, Fraction(center),
            Parse(WidgetStyle.CenterColorFor(center, _widget.TextColor), _ink));

        // One colour: the reading's own, so a temperature that turns red
        // glows red; a text widget glows in its ink.
        if (WidgetStyle.Glow > 0) DrawGlow(drawing, Kind == "text" ? _ink : _main.Color, width, height);
        Paint(drawing, width, height);
    }

    /// <summary>
    /// The glow from <see cref="MediaGlow"/>: the drawing's coverage on the
    /// glow grid, blurred there, tinted, and laid under the drawing. Sized
    /// against the panel's short edge, so a thin bar glows as far as a ring.
    /// </summary>
    private void DrawGlow(DrawingContext drawing, Color tint, double width, double height)
    {
        double shortEdge = width / Math.Max(0.01, _widget.Width);
        double cell = shortEdge / MediaGlow.Cells, reach = shortEdge * MediaGlow.Reach;
        int columns = (int)Math.Ceiling((width + reach * 2) / cell);
        int rows = (int)Math.Ceiling((height + reach * 2) / cell);
        var visual = new DrawingVisual();
        using (DrawingContext mask = visual.RenderOpen())
        {
            mask.PushTransform(new TranslateTransform(reach, reach));
            Paint(mask, width, height);
        }
        var coverage = new RenderTargetBitmap(columns, rows, 96 / cell, 96 / cell, PixelFormats.Pbgra32);
        coverage.Render(visual);
        var pixels = new byte[columns * rows * 4];
        coverage.CopyPixels(pixels, columns * 4, 0);
        var alpha = new byte[columns * rows];
        for (int i = 0; i < alpha.Length; i++) alpha[i] = pixels[i * 4 + 3];
        byte[] glow = MediaGlow.Alpha(alpha, columns, rows, WidgetStyle.Glow);
        for (int i = 0; i < glow.Length; i++)
        {
            int a = glow[i];
            pixels[i * 4] = (byte)((tint.B * a + 127) / 255);
            pixels[i * 4 + 1] = (byte)((tint.G * a + 127) / 255);
            pixels[i * 4 + 2] = (byte)((tint.R * a + 127) / 255);
            pixels[i * 4 + 3] = (byte)a;
        }
        var image = BitmapSource.Create(columns, rows, 96, 96, PixelFormats.Pbgra32, null, pixels, columns * 4);
        image.Freeze();
        drawing.DrawImage(image, new Rect(-reach, -reach, columns * cell, rows * cell));
    }

    private void Paint(DrawingContext drawing, double width, double height)
    {
        var frame = new Rect(0, 0, width, height);
        if (Kind == "text")
        {
            TextWidget(drawing, width, height);
            return;
        }
        if (_widget.ShowBorder && !Gauge && WidgetStyle.Look != "terminal")
        {
            Rect inset = frame;
            inset.Inflate(-WidgetStyle.BorderWidth / 2, -WidgetStyle.BorderWidth / 2);
            drawing.DrawRoundedRectangle(null, new Pen(B(Parse(WidgetStyle.BorderColor, _ink)), WidgetStyle.BorderWidth),
                inset, WidgetStyle.BorderRadius, WidgetStyle.BorderRadius);
        }
        Rect box = MediaWidgetGeometry.GraphicBox(_widget, width, height);
        switch (Kind)
        {
            case "ring":
            case "dual-ring":
                RoundGauge(drawing, box, Kind == "dual-ring");
                break;
            case "arc":
                ArcGauge(drawing, box);
                break;
            case "bar":
                Bar(drawing, frame);
                break;
            case "chart":
                Chart(drawing, frame);
                break;
            default:
                Value(drawing, frame);
                break;
        }
        if (!string.IsNullOrEmpty(WidgetStyle.Caption))
        {
            FormattedText caption = Tp(WidgetStyle.Caption, (Gauge ? box.Width * .055 : height * .14) * _scale, _muted);
            Put(drawing, caption, Gauge ? box.Left + box.Width / 2 : AlignX(frame),
                Gauge ? box.Bottom + caption.Height : height - caption.Height * .2,
                Gauge ? "center" : WidgetStyle.Alignment);
        }
    }

    // ------------------------------------------------------------------ state
    private double Metric(string key) => string.IsNullOrEmpty(key)
        ? double.NaN : _metrics.GetValueOrDefault(key, double.NaN);

    private static Reading Read(string key, double value, double fraction, Color color)
    {
        (string number, string unit) = Split(Format(key, value));
        return new Reading(number, unit, fraction, color);
    }

    internal static (string Number, string Unit) Split(string formatted)
    {
        Match match = Regex.Match(formatted, @"^([-\d.,]+)\s*(.*)$");
        return match.Success ? (match.Groups[1].Value, match.Groups[2].Value) : (formatted, string.Empty);
    }

    /// <summary>The old teal-grey track defaults read as a stain on a photo; those and an unset track become a faint white.</summary>
    private static Color TrackColor(string value)
    {
        string raw = (value ?? string.Empty).ToLowerInvariant();
        return raw.Length == 0 || raw is "#334147" or "#2a2a2d" or "#2b393f"
            ? Color.FromArgb(0x1f, 0xff, 0xff, 0xff) : Parse(raw, Colors.White);
    }

    private double AlignX(Rect frame) => WidgetStyle.Alignment switch
    {
        "center" => frame.Left + frame.Width / 2, "right" => frame.Right, _ => frame.Left,
    };

    // ----------------------------------------------------------------- gauges
    private void RoundGauge(DrawingContext d, Rect box, bool dual)
    {
        double s = box.Width, k = _scale;
        var c = new Point(box.Left + s / 2, box.Top + s / 2);
        Reading reading = dual ? _center : _main;
        string centerName = dual ? WidgetStyle.CenterLabel : _label;
        switch (WidgetStyle.Look)
        {
            case "minimal":
            {
                double st = s * (dual ? .07 : .045) * Thick;
                double r = s / 2 - st / 2 - s * (dual ? .02 : .03);
                StrokeArc(d, c, r, -90, 360, st, dual ? WithAlpha(_main.Color, 41) : _track);
                StrokeArc(d, c, r, -90, 360 * _main.Fraction, st, _main.Color, true);
                if (dual)
                {
                    double st2 = s * .07 * InnerThick, r2 = r - (st + st2) / 2 - s * .025;
                    StrokeArc(d, c, r2, -90, 360, st2, WithAlpha(_ink, 31));
                    StrokeArc(d, c, r2, -90, 360 * _inner.Fraction, st2, _inner.Color, true);
                }
                ReadingAt(d, reading, c.X, c.Y, s * (dual ? .17 : .22) * k, "center", 500, max: s * .6, hang: true, middle: true);
                LabelAt(d, centerName, c.X, c.Y + s * (dual ? .15 : .18), s * (dual ? .05 : .06) * k);
                break;
            }
            case "matrix":
            {
                double th = s * (dual ? .06 : .075) * Thick;
                double r = s / 2 - th / 2 - s * .02;
                Segments(d, c, r, th, 36, 135, 270, _main.Fraction, _main.Color, 2.2);
                if (dual) Segments(d, c, r - s * .1, s * .045 * InnerThick, 28, 135, 270, _inner.Fraction, _inner.Color, 3);
                LabelAt(d, centerName, c.X, c.Y - s * (dual ? .13 : .15), s * (dual ? .06 : .065) * k);
                Matrix(d, reading, c.X, c.Y + s * .02, s * (dual ? .024 : .034) * k, "center", s * (dual ? .62 : .7));
                if (dual) Legend(d, c, s);
                break;
            }
            case "analog":
            {
                double r = s * .45;
                Dial(d, c, r, 135, 270, 6, 5, s);
                if (dual) Needle(d, c, _inner.Fraction, 135, 270, _inner.Color, s * .012 * InnerThick, r * .62, s * .05);
                Needle(d, c, _main.Fraction, 135, 270, _main.Color, s * .018 * Thick, r * .9, s * .06);
                Hub(d, c, s);
                LabelAt(d, centerName, c.X, c.Y - s * .16, s * .06 * k);
                ReadingAt(d, reading, c.X, c.Y + s * .3, s * .12 * k, "center", 400, max: s * .5, hang: true);
                break;
            }
            case "segment":
                RadialBars(d, c, s * .47, s * (dual ? .08 : .1) * Thick, 44, 135, 270, _main.Fraction, _main.Color, s * .014);
                if (dual) RadialBars(d, c, s * .36, s * .05 * InnerThick, 34, 135, 270, _inner.Fraction, _inner.Color, s * .012);
                LabelAt(d, centerName, c.X, c.Y - s * (dual ? .13 : .16), s * (dual ? .055 : .06) * k);
                Seven(d, reading.Text, c.X, c.Y + s * (dual ? .03 : .04), s * (dual ? .13 : .18) * k,
                    reading.Color, "center", s * (dual ? .55 : .66));
                if (dual) Legend(d, c, s);
                break;
            case "terminal":
            {
                string title = dual ? (WidgetStyle.CenterLabel.Length == 0 ? _label : WidgetStyle.CenterLabel) : _label;
                Frame(d, box, title, s * .07 * k);
                ReadingAt(d, reading, c.X, box.Top + s * (dual ? .42 : .5), s * (dual ? .24 : .3) * k, "center",
                    500, Mono, s * .84, hang: true);
                double left = box.Left + s * .08, right = box.Right - s * .08;
                if (dual)
                {
                    foreach ((double row, bool outer) in new[] { (.66, true), (.82, false) })
                    {
                        Reading entry = outer ? _main : _inner;
                        double y = box.Top + s * row, size = s * .06;
                        Put(d, Tp(ShortName(outer), size, _muted, 400, Mono), left, y, "left");
                        FormattedText text = Tp(entry.Text, size, _ink, 500, Mono);
                        Put(d, text, right, y, "right");
                        Meter(d, left + s * .14, right - text.Width - s * .04, y, s * .05 * (outer ? Thick : InnerThick),
                            entry.Fraction, entry.Color);
                    }
                }
                else
                {
                    Meter(d, left, right, box.Top + s * .74, s * .075 * Thick, _main.Fraction, _main.Color);
                    ScaleEnds(d, new Point(left, box.Top + s * .86), right - left, s * .05);
                }
                break;
            }
            default:
            {
                double st = s * (dual ? .045 : .055) * Thick;
                double r = s / 2 - st / 2 - s * .02;
                StrokeArc(d, c, r, 135, 270, st, _track);
                StrokeArc(d, c, r, 135, 270 * _main.Fraction, st, _main.Color);
                if (dual)
                {
                    double st2 = s * .032 * InnerThick, r2 = r - s * .1;
                    StrokeArc(d, c, r2, 135, 270, st2, _track);
                    StrokeArc(d, c, r2, 135, 270 * _inner.Fraction, st2, _inner.Color);
                }
                else
                {
                    Ticks(d, c, r - st / 2 - s * .03, 135, 270, 50, 5, s * .02, s * .045, _main.Fraction, _main.Color);
                    Point from = At(c, r, 135), to = At(c, r, 45);
                    ScaleEnds(d, new Point(from.X + s * .06, from.Y + s * .02), to.X - from.X - s * .12, s * .042);
                }
                Marker(d, c, r, st, 135 + 270 * _main.Fraction);
                LabelAt(d, centerName, c.X, c.Y - s * (dual ? .1 : .12), s * (dual ? .065 : .07) * k);
                ReadingAt(d, reading, c.X, c.Y + s * .1, s * (dual ? .23 : .25) * k, "center", max: s * .62, hang: true);
                if (dual) Legend(d, c, s);
                break;
            }
        }
    }

    private void ArcGauge(DrawingContext d, Rect box)
    {
        double w = box.Width, k = _scale, cx = box.Left + w / 2;
        switch (WidgetStyle.Look)
        {
            case "minimal":
            {
                double st = w * .05 * Thick, r = Math.Min(w * .36, box.Height * .5);
                var c = new Point(cx, box.Top + st / 2 + r + w * .02);
                StrokeArc(d, c, r, 150, 240, st, _track, true);
                StrokeArc(d, c, r, 150, 240 * _main.Fraction, st, _main.Color, true);
                ReadingAt(d, _main, cx, c.Y + w * .05, w * .15 * k, "center", 500, max: r * 1.4, hang: true);
                LabelAt(d, _label, cx, c.Y + w * .13, w * .045 * k);
                break;
            }
            case "matrix":
            {
                double r = Math.Min(w * .4, box.Height * .78);
                var c = new Point(cx, box.Top + box.Height * .92);
                Segments(d, c, r, w * .09 * Thick, 20, 180, 180, _main.Fraction, _main.Color, 2.6);
                LabelAt(d, _label, cx, c.Y - r * .52, w * .045 * k);
                Matrix(d, _main, cx, c.Y - r * .18, w * .022 * k, "center", r * 1.2);
                break;
            }
            case "analog":
            {
                double r = Math.Min(w * .42, box.Height * .66);
                var c = new Point(cx, box.Top + box.Height * .74);
                Dial(d, c, r, 200, 140, 5, 4, w);
                Needle(d, c, _main.Fraction, 200, 140, _main.Color, w * .018 * Thick, r * .92, w * .05);
                Hub(d, c, w);
                LabelAt(d, _label, box.Left, box.Top + w * .05, w * .045 * k, "left");
                ReadingAt(d, _main, cx, box.Bottom - w * .005, w * .09 * k, "center", 400, max: r, hang: true);
                break;
            }
            case "segment":
            {
                var c = new Point(cx, box.Top + box.Height * .92);
                double r = Math.Min(w * .44, box.Height * .86);
                RadialBars(d, c, r, w * .12 * Thick, 30, 180, 180, _main.Fraction, _main.Color, w * .016);
                LabelAt(d, _label, cx, c.Y - r * .5, w * .045 * k);
                Seven(d, _main.Text, cx, c.Y - r * .22, w * .1 * k, _main.Color, "center", r * 1.1);
                break;
            }
            case "terminal":
                Frame(d, box, _label, w * .05 * k);
                ReadingAt(d, _main, cx, box.Top + box.Height * .56, w * .19 * k, "center", 500, Mono, w * .84, hang: true);
                Meter(d, box.Left + w * .06, box.Right - w * .06, box.Top + box.Height * .84, w * .06 * Thick,
                    _main.Fraction, _main.Color);
                break;
            default:
            {
                double st = w * .045 * Thick, r = Math.Min(w * .4, box.Height * .82);
                var c = new Point(cx, box.Top + box.Height * .9);
                StrokeArc(d, c, r, 180, 180, st, _track);
                StrokeArc(d, c, r, 180, 180 * _main.Fraction, st, _main.Color);
                Ticks(d, c, r - st / 2 - w * .025, 180, 180, 20, 5, w * .018, w * .04, _main.Fraction, _main.Color);
                Marker(d, c, r, st, 180 + 180 * _main.Fraction);
                LabelAt(d, _label, cx, c.Y - r * .5, w * .045 * k);
                ReadingAt(d, _main, cx, c.Y - r * .06, w * .15 * k, "center", max: r * 1.3, hang: true);
                break;
            }
        }
    }

    // ------------------------------------------------------------- flat kinds
    /// <summary>
    /// A single reading. The editor sizes a value widget's box to its widest
    /// reading (<see cref="ValueWidthRatio"/>), so the figure fills the box.
    /// </summary>
    private void Value(DrawingContext d, Rect outer)
    {
        // Content hugs the widest reading, set against the alignment, as on
        // the panel; the editor fits the box to this same width anyway.
        double h = outer.Height, k = _scale;
        double w = Math.Min(outer.Width, ValueContentWidth(h));
        string align = WidgetStyle.Alignment;
        var frame = new Rect(align == "center" ? outer.Left + (outer.Width - w) / 2
            : align == "right" ? outer.Right - w : outer.Left, outer.Top, w, h);
        bool labelled = _label.Length > 0;
        double x = AlignX(frame);
        // Centred, the figure sits on the centre and the unit hangs off it,
        // as on a ring, so a value under a ring lines up with its figure.
        bool hang = align == "center";
        switch (WidgetStyle.Look)
        {
            case "minimal":
                ReadingAt(d, _main, x, h * (labelled ? .66 : .78), h * (labelled ? .62 : .78) * k, align, 500, max: w, hang: hang);
                if (labelled) LabelAt(d, _label, x, h * .95, h * .2 * k, align);
                break;
            case "matrix":
                if (labelled) LabelAt(d, _label, x, h * .2, h * .18 * k, align);
                Matrix(d, _main, x, h * (labelled ? .64 : .5), h * (labelled ? .085 : .11) * k, align, w);
                break;
            case "segment":
                if (labelled) LabelAt(d, _label, x, h * .2, h * .18 * k, align);
                Seven(d, _main.Text, x, h * (labelled ? .63 : .5), h * (labelled ? .54 : .7) * k, _main.Color, align, w);
                break;
            case "terminal":
            {
                Frame(d, frame, _label, h * .17 * k);
                double inset = w * .05;
                ReadingAt(d, _main, align == "center" ? frame.Left + w / 2 : align == "right" ? frame.Right - inset : frame.Left + inset,
                    h * .78, h * .52 * k, align, 500, Mono, w - inset * 2, hang);
                break;
            }
            case "analog":
                if (labelled) LabelAt(d, _label, x, h * .2, h * .17 * k, align);
                ReadingAt(d, _main, x, h * .66, h * .44 * k, align, 400, max: w, hang: hang);
                Ruler(d, frame, h * .84, _main.Fraction, h);
                break;
            default:
                if (labelled) LabelAt(d, _label, x, h * .22, h * .17 * k, align);
                ReadingAt(d, _main, x, h * (labelled ? .95 : .82), h * (labelled ? .66 : .82) * k, align, max: w, hang: hang);
                break;
        }
    }

    /// <summary>
    /// How wide a value widget's box must be for its height: the widest of
    /// its range's two ends and its label, at the sizes <see cref="Value"/>
    /// draws them in this look. Text scales with height, so one ratio holds.
    /// </summary>
    internal static double ValueWidthRatio(MediaWidget widget)
    {
        var preview = new MediaWidgetPreview(widget, new Dictionary<string, double>(), []);
        preview._scale = widget.Style.FontSize / MediaWidgetStyle.DefaultFontSize(widget.Kind);
        preview._label = widget.ShowTitle ? widget.Title : string.Empty;
        preview._ink = preview._muted = Colors.White;
        return preview.ValueContentWidth(100) / 100;
    }

    /// <summary>The same sum as _valueWidth in media_widget.dart: widest range end or label, at the drawn sizes.</summary>
    private double ValueContentWidth(double h)
    {
        double k = _scale;
        bool labelled = _label.Length > 0;
        Reading[] ends = [Read(_widget.Metric, _widget.Maximum, 1, Colors.White),
            Read(_widget.Metric, _widget.Minimum, 0, Colors.White)];
        double Widest(Func<Reading, double> width) => ends.Max(width);
        // A centred reading hangs its unit off a centred figure, so it needs
        // the unit's room on both sides.
        double ReadingWidth(Reading r, double size, int weight, string? family) =>
            Tp(r.Number, size, _ink, weight, family).Width
            + (r.Unit.Length == 0 ? 0 : size * .04 + Tp(r.Unit, size * .36, _muted, 400, family).Width)
            * (WidgetStyle.Alignment == "center" ? 2 : 1);
        double Label(double size, string? family = null) => labelled ? Tp(_label, size, _muted, 500, family).Width : 0;
        double content = WidgetStyle.Look switch
        {
            "minimal" => Math.Max(Widest(r => ReadingWidth(r, h * (labelled ? .62 : .78) * k, 500, null)), Label(h * .2 * k)),
            "matrix" => Math.Max(Widest(r => MatrixWidth(r, h * (labelled ? .085 : .11) * k)), Label(h * .18 * k)),
            "segment" => Math.Max(Widest(r => SevenWidth(r.Text, h * (labelled ? .54 : .7) * k)), Label(h * .18 * k)),
            "terminal" => Math.Max(Widest(r => ReadingWidth(r, h * .52 * k, 500, Mono)) / .9,
                labelled ? Label(h * .17 * k, Mono) + h * .17 * k * 3.7 : 0),
            "analog" => Math.Max(Widest(r => ReadingWidth(r, h * .44 * k, 400, null)), Label(h * .17 * k)),
            _ => Math.Max(Widest(r => ReadingWidth(r, h * (labelled ? .66 : .82) * k, 300, null)), Label(h * .17 * k)),
        };
        return content + h * .06;
    }

    /// <summary>The look's own range meter across a box: what a bar draws, and what fills a value widget's far side.</summary>
    private void Strip(DrawingContext d, Rect r, double f, Color color)
    {
        switch (WidgetStyle.Look)
        {
            case "minimal":
            {
                double t = Math.Max(2, r.Height * .26), y = r.Top + r.Height / 2;
                Line(d, new Point(r.Left + t / 2, y), new Point(r.Right - t / 2, y), t, _track);
                if (f > 0) Line(d, new Point(r.Left + t / 2, y), new Point(r.Left + t / 2 + (r.Width - t) * f, y), t, color);
                break;
            }
            case "matrix":
            {
                double p = r.Height / 2;
                int n = Math.Max(4, (int)Math.Floor(r.Width / p));
                double pitch = r.Width / n;
                for (int row = 0; row < 2; row++)
                    for (int i = 0; i < n; i++)
                        Dot(d, new Point(r.Left + i * pitch + pitch / 2, r.Top + p * (row + .5)),
                            Math.Min(pitch, p) * .36, (i + .5) / n <= f ? color : _track);
                break;
            }
            case "segment":
            {
                int n = Math.Max(6, (int)Math.Round(r.Width / 8));
                for (int i = 0; i < n; i++)
                {
                    double x = r.Left + 1.5 + (r.Width - 3) * i / (n - 1);
                    Line(d, new Point(x, r.Top), new Point(x, r.Bottom), 3, (double)i / (n - 1) <= f ? color : _track);
                }
                break;
            }
            case "terminal":
                Meter(d, r.Left, r.Right, r.Bottom, r.Height, f, color);
                break;
            case "analog":
            {
                const int n = 40;
                for (int i = 0; i <= n; i++)
                {
                    double x = r.Left + (r.Width - 2) * i / n + 1;
                    bool major = i % 10 == 0;
                    Line(d, new Point(x, r.Top), new Point(x, r.Top + r.Height * (major ? .45 : .22)), 1,
                        WithAlpha(_ink, (byte)(major ? 178 : 77)), false);
                }
                d.DrawRectangle(B(_track), null, new Rect(r.Left, r.Bottom - 3, r.Width, 3));
                d.DrawRectangle(B(color), null, new Rect(r.Left, r.Bottom - 3, r.Width * f, 3));
                Pointer(d, new Point(r.Left + r.Width * f, r.Bottom - 5), r.Height * .32, false);
                break;
            }
            default:
            {
                double gap = Math.Max(2, r.Height * .14);
                int n = Math.Max(6, (int)Math.Round((r.Width + gap) / (r.Height * .55 + gap)));
                double sw = (r.Width - gap * (n - 1)) / n;
                for (int i = 0; i < n; i++)
                    d.DrawRoundedRectangle(B((i + .5) / n <= f ? color : _track), null,
                        new Rect(r.Left + i * (sw + gap), r.Top, Math.Max(0, sw), r.Height), 2, 2);
                break;
            }
        }
    }

    private void Bar(DrawingContext d, Rect frame)
    {
        double w = frame.Width, h = frame.Height, k = _scale, head = h * .3;
        if (WidgetStyle.Look == "terminal")
        {
            Frame(d, frame, _label, w * .05 * k);
            FormattedText value = Tp(_main.Text, w * .07 * k, _ink, 500, Mono);
            Put(d, value, frame.Right - w * .05, h * .72, "right");
            Meter(d, frame.Left + w * .05, frame.Right - w * .09 - value.Width, h * .72, h * .26, _main.Fraction, _main.Color);
            return;
        }
        LabelAt(d, _label, frame.Left, head, w * .05 * k, "left");
        switch (WidgetStyle.Look)
        {
            case "matrix":
                Matrix(d, _main, frame.Right, h * .19, h * .045 * k, "right", w * .5, false);
                break;
            case "segment":
                Seven(d, _main.Text, frame.Right, h * .19, h * .26 * k, _main.Color, "right", w * .5);
                break;
            default:
                ReadingAt(d, _main, frame.Right, head, w * .075 * k, "right",
                    WidgetStyle.Look == "minimal" ? 500 : WidgetStyle.Look == "analog" ? 400 : 300, max: w * .4);
                break;
        }
        (double top, double bottom) = WidgetStyle.Look switch
        {
            "minimal" => (.6, .84), "matrix" => (.5, .94), "segment" => (.52, .94), "analog" => (.5, .8), _ => (.62, .86),
        };
        Strip(d, new Rect(frame.Left, frame.Top + h * top, w, h * (bottom - top)), _main.Fraction, _main.Color);
    }

    private void Chart(DrawingContext d, Rect frame)
    {
        double w = frame.Width, h = frame.Height, k = _scale;
        double Share(double v) => double.IsFinite(v) ? Fraction(v) : double.NaN;
        switch (WidgetStyle.Look)
        {
            case "minimal":
                ReadingAt(d, _main, frame.Left, h * .24, w * .1 * k, "left", 500, max: w * .6);
                LabelAt(d, _label, frame.Right, h * .2, w * .05 * k, "right");
                Curve(d, new Rect(0, h * .38, w, h * .57), Share, _main.Color, 2.5 * Thick, false, true, true);
                break;
            case "matrix":
                LabelAt(d, _label, frame.Left, h * .14, w * .05 * k, "left");
                Matrix(d, _main, frame.Right, h * .11, w * .012 * k, "right", w * .5, false);
                DotColumns(d, new Rect(0, h * .3, w, h * .7), Share, 8);
                break;
            case "segment":
            {
                LabelAt(d, _label, frame.Left, h * .14, w * .05 * k, "left");
                Seven(d, _main.Text, frame.Right, h * .12, h * .2 * k, _main.Color, "right", w * .5);
                int n = _history.Length;
                double top = h * .36, bottom = h - 2;
                for (int i = 0; i < n; i++)
                {
                    double v = Share(_history[i]);
                    if (!double.IsFinite(v)) continue;
                    double x = n == 1 ? w / 2 : (w - 4) * i / (n - 1) + 2;
                    Line(d, new Point(x, bottom), new Point(x, bottom - (bottom - top) * v), Math.Max(2, w * .024) * Thick,
                        i == n - 1 ? _main.Color : WithAlpha(_main.Color, 153));
                }
                break;
            }
            case "terminal":
                Frame(d, frame, _label, w * .05 * k);
                ReadingAt(d, _main, frame.Right - w * .06, h * .26, w * .07 * k, "right", 500, Mono, w * .4);
                Braille(d, new Rect(w * .06, h * .34, w * .88, h * .58), Share);
                break;
            case "analog":
            {
                LabelAt(d, _label, frame.Left, h * .14, w * .05 * k, "left");
                ReadingAt(d, _main, frame.Right, h * .2, w * .08 * k, "right", 400, max: w * .4);
                var plot = new Rect(0, h * .3, w, h * .7);
                for (int i = 0; i <= 8; i++)
                {
                    double x = plot.Left + plot.Width * i / 8;
                    Line(d, new Point(x, plot.Top), new Point(x, plot.Bottom), 1, WithAlpha(_ink, (byte)(i % 2 == 0 ? 31 : 13)));
                }
                for (int i = 0; i <= 4; i++)
                {
                    double y = plot.Top + plot.Height * i / 4;
                    Line(d, new Point(plot.Left, y), new Point(plot.Right, y), 1, WithAlpha(_ink, (byte)(i % 2 == 0 ? 31 : 13)));
                }
                Curve(d, plot, Share, _main.Color, 1.6 * Thick, false, false, false);
                break;
            }
            default:
            {
                LabelAt(d, _label, frame.Left, h * .14, w * .05 * k, "left");
                ReadingAt(d, _main, frame.Right, h * .24, w * .1 * k, "right", max: w * .5);
                var plot = new Rect(0, h * .36, w, h * .6);
                foreach (double f in new[] { .25, .5, .75 }) Dashed(d, plot.Bottom - plot.Height * f, w);
                Curve(d, plot, Share, _main.Color, 2 * Thick, true, true, true);
                break;
            }
        }
    }

    private void TextWidget(DrawingContext d, double width, double height)
    {
        double font = Math.Min(width, height) * WidgetStyle.FontSize;
        if (MediaWidgetGeometry.Rule(_widget))
        {
            d.DrawLine(new Pen(B(_ink), MediaWidgetGeometry.RuleBox(_widget, width, height).Height),
                new Point(0, height / 2), new Point(width, height / 2));
            return;
        }
        bool mono = WidgetStyle.Look is "terminal" or "segment" or "matrix";
        FormattedText text = Tp(_widget.Text, font, _ink, WidgetStyle.FontWeight, mono ? Mono : null);
        text.MaxTextWidth = Math.Max(1, width);
        text.TextAlignment = WidgetStyle.Alignment switch
        {
            "center" => TextAlignment.Center, "right" => TextAlignment.Right, _ => TextAlignment.Left,
        };
        d.DrawText(text, new Point(0, (height - text.Height) / 2));
    }

    // ----------------------------------------------------------------- pieces
    private static Point At(Point c, double r, double degrees) =>
        new(c.X + r * Math.Cos(degrees * Math.PI / 180), c.Y + r * Math.Sin(degrees * Math.PI / 180));

    private static void StrokeArc(DrawingContext d, Point c, double r, double start, double sweep,
        double width, Color color, bool cap = false)
    {
        if (sweep <= 0 || r <= 0) return;
        PenLineCap end = cap ? PenLineCap.Round : PenLineCap.Flat;
        var pen = new Pen(B(color), Math.Max(1, width)) { StartLineCap = end, EndLineCap = end };
        if (sweep >= 359.999) { d.DrawEllipse(null, pen, c, r, r); return; }
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(At(c, r, start), false, false);
            path.ArcTo(At(c, r, start + sweep), new Size(r, r), 0, sweep > 180, SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        d.DrawGeometry(null, pen, geometry);
    }

    private static void Line(DrawingContext d, Point a, Point b, double width, Color color, bool round = true)
    {
        PenLineCap cap = round ? PenLineCap.Round : PenLineCap.Flat;
        d.DrawLine(new Pen(B(color), Math.Max(1, width)) { StartLineCap = cap, EndLineCap = cap }, a, b);
    }

    private static void Dot(DrawingContext d, Point c, double r, Color color) => d.DrawEllipse(B(color), null, c, r, r);

    private static void Ticks(DrawingContext d, Point c, double r, double a0, double sweep, int count,
        int majorEvery, double minor, double major, double lit, Color color)
    {
        for (int i = 0; i <= count; i++)
        {
            double t = (double)i / count, a = a0 + sweep * t;
            bool big = i % majorEvery == 0;
            Line(d, At(c, r - (big ? major : minor), a), At(c, r, a), big ? 1.6 : 1,
                t <= lit ? color : Color.FromArgb((byte)(big ? 77 : 33), 255, 255, 255), false);
        }
    }

    private static void Marker(DrawingContext d, Point c, double r, double st, double angle) =>
        Line(d, At(c, r - st / 2 - 2, angle), At(c, r + st / 2 + 2, angle), 2, Colors.White, false);

    private static string End(double value) =>
        value == Math.Round(value) ? value.ToString("0", CultureInfo.InvariantCulture)
            : value.ToString("0.0", CultureInfo.InvariantCulture);

    private void ScaleEnds(DrawingContext d, Point start, double width, double size)
    {
        Put(d, Tp(End(_widget.Minimum), size, _muted, 400, Mono), start.X, start.Y, "left");
        Put(d, Tp(End(_widget.Maximum), size, _muted, 400, Mono), start.X + width, start.Y, "right");
    }

    private void Segments(DrawingContext d, Point c, double r, double thick, int n, double a0, double sweep,
        double lit, Color color, double gap)
    {
        double step = sweep / n;
        for (int i = 0; i < n; i++)
            StrokeArc(d, c, r, a0 + i * step + gap / 2, step - gap, thick, (i + .5) / n <= lit ? color : _track);
    }

    private static void RadialBars(DrawingContext d, Point c, double r, double length, int n, double a0,
        double sweep, double lit, Color color, double width)
    {
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / (n - 1), a = a0 + sweep * t;
            Line(d, At(c, r - length, a), At(c, r, a), width, t <= lit ? color : Color.FromArgb(18, 255, 255, 255));
        }
    }

    private void Dial(DrawingContext d, Point c, double r, double a0, double sweep, int majors, int minorPer, double s)
    {
        StrokeArc(d, c, r, a0, sweep, 1.2, WithAlpha(_ink, 89));
        StrokeArc(d, c, r + s * .014, a0, sweep * _main.Fraction, s * .02, _main.Color);
        StrokeArc(d, c, r + s * .014, a0 + sweep * .8, sweep * .2, s * .02, Color.FromArgb(0x99, 0xe5, 0x48, 0x4d));
        int total = (majors - 1) * minorPer;
        for (int i = 0; i <= total; i++)
        {
            bool big = i % minorPer == 0;
            double a = a0 + sweep * i / total;
            Line(d, At(c, r - s * (big ? .07 : .035), a), At(c, r, a), big ? 1.6 : 1, WithAlpha(_ink, (byte)(big ? 217 : 102)), false);
            if (!big) continue;
            double value = _widget.Minimum + (_widget.Maximum - _widget.Minimum) * i / total;
            FormattedText label = Tp(End(value), s * .05, WithAlpha(_ink, 191));
            Point at = At(c, r - s * .13, a);
            d.DrawText(label, new Point(at.X - label.Width / 2, at.Y - label.Height / 2));
        }
    }

    private static void Needle(DrawingContext d, Point c, double f, double a0, double sweep, Color color,
        double width, double length, double tail)
    {
        double a = a0 + sweep * f;
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(At(c, width, a + 90), true, true);
            path.LineTo(At(c, length, a), true, false);
            path.LineTo(At(c, width, a - 90), true, false);
            path.LineTo(At(c, tail, a + 180), true, false);
        }
        geometry.Freeze();
        d.DrawGeometry(B(color), null, geometry);
    }

    private void Hub(DrawingContext d, Point c, double s) =>
        d.DrawEllipse(B(Color.FromRgb(0x1a, 0x1a, 0x1c)), new Pen(B(WithAlpha(_ink, 128)), 1.2), c, s * .04, s * .04);

    private void Pointer(DrawingContext d, Point tip, double size, bool up = true)
    {
        double dy = up ? size : -size;
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(tip, true, true);
            path.LineTo(new Point(tip.X - size * .6, tip.Y + dy), true, false);
            path.LineTo(new Point(tip.X + size * .6, tip.Y + dy), true, false);
        }
        geometry.Freeze();
        d.DrawGeometry(B(_main.Color), null, geometry);
    }

    private void Ruler(DrawingContext d, Rect frame, double y, double f, double h)
    {
        double w = frame.Width;
        for (int i = 0; i <= 20; i++)
        {
            double x = frame.Left + w * .02 + w * .96 * i / 20;
            bool big = i % 5 == 0;
            Line(d, new Point(x, y - h * (big ? .12 : .06)), new Point(x, y), 1, WithAlpha(_ink, (byte)(big ? 178 : 89)), false);
        }
        Pointer(d, new Point(frame.Left + w * .02 + w * .96 * f, y + 2), h * .12);
    }

    private string SeriesName(bool outer) => outer
        ? (WidgetStyle.OuterLabel.Length == 0 ? _widget.Title : WidgetStyle.OuterLabel)
        : _widget.SecondaryTitle;

    private string ShortName(bool outer) => SeriesName(outer).ToLowerInvariant();

    private void Legend(DrawingContext d, Point c, double s)
    {
        if (!_widget.ShowLegend) return;
        double size = s * .05 * _scale;
        for (int i = 0; i < 2; i++)
        {
            Reading reading = i == 0 ? _main : _inner;
            FormattedText dot = Tp("● ", size, reading.Color, 500);
            FormattedText body = Tp($"{SeriesName(i == 0)} {reading.Text}", size, _ink, 500);
            double y = c.Y + s * (i == 0 ? .36 : .43);
            double left = c.X - (dot.WidthIncludingTrailingWhitespace + body.Width) / 2;
            Put(d, dot, left, y, "left");
            Put(d, body, left + dot.WidthIncludingTrailingWhitespace, y, "left");
        }
    }

    private void Frame(DrawingContext d, Rect box, string title, double size)
    {
        var pen = new Pen(B(WithAlpha(_ink, 89)), 1);
        var r = new Rect(box.Left + .5, box.Top + .5, Math.Max(0, box.Width - 1), Math.Max(0, box.Height - 1));
        double gap0 = r.Left + size * .8;
        FormattedText? label = title.Length == 0 ? null : Tp(title, size, _main.Color, 500, Mono);
        double gap1 = label == null ? gap0 : gap0 + label.Width + size * .9;
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(new Point(gap1, r.Top), false, false);
            path.LineTo(new Point(r.Right - 4, r.Top), true, false);
            path.QuadraticBezierTo(new Point(r.Right, r.Top), new Point(r.Right, r.Top + 4), true, false);
            path.LineTo(new Point(r.Right, r.Bottom - 4), true, false);
            path.QuadraticBezierTo(new Point(r.Right, r.Bottom), new Point(r.Right - 4, r.Bottom), true, false);
            path.LineTo(new Point(r.Left + 4, r.Bottom), true, false);
            path.QuadraticBezierTo(new Point(r.Left, r.Bottom), new Point(r.Left, r.Bottom - 4), true, false);
            path.LineTo(new Point(r.Left, r.Top + 4), true, false);
            path.QuadraticBezierTo(new Point(r.Left, r.Top), new Point(r.Left + 4, r.Top), true, false);
            path.LineTo(new Point(gap0, r.Top), true, false);
        }
        geometry.Freeze();
        d.DrawGeometry(null, pen, geometry);
        if (label != null) d.DrawText(label, new Point(gap0 + size * .45, r.Top - label.Height / 2));
    }

    /// <summary>A block meter filling left..right: thin cells, as many as fit at the height, lit up to the reading.</summary>
    private void Meter(DrawingContext d, double left, double right, double baseline, double height, double f, Color color)
    {
        double gap = Math.Max(1, height * .18);
        int n = Math.Max(4, (int)Math.Floor((right - left + gap) / (height * .45 + gap)));
        double cell = (right - left - gap * (n - 1)) / n;
        int lit = (int)Math.Round(n * f);
        for (int i = 0; i < n; i++)
            d.DrawRectangle(B(i < lit ? color : WithAlpha(_ink, 36)), null,
                new Rect(left + i * (cell + gap), baseline - height, Math.Max(0, cell), height));
    }

    private static void Dashed(DrawingContext d, double y, double w)
    {
        var pen = new Pen(B(Color.FromArgb(15, 255, 255, 255)), 1);
        for (double x = 0; x < w; x += 6) d.DrawLine(pen, new Point(x, y), new Point(Math.Min(w, x + 2), y));
    }

    private void Curve(DrawingContext d, Rect plot, Func<double, double> share, Color color, double width,
        bool area, bool dot, bool smooth)
    {
        if (_history.Length < 2) return;
        var points = new Point?[_history.Length];
        for (int i = 0; i < _history.Length; i++)
        {
            double v = share(_history[i]);
            points[i] = double.IsFinite(v)
                ? new Point(plot.Left + plot.Width * i / (_history.Length - 1), plot.Bottom - plot.Height * v) : null;
        }
        var line = new StreamGeometry();
        var fill = new StreamGeometry();
        using (StreamGeometryContext path = line.Open())
        using (StreamGeometryContext body = fill.Open())
        {
            Point? previous = null, first = null;
            void Close()
            {
                if (first is Point a && previous is Point b && area)
                {
                    body.LineTo(new Point(b.X, plot.Bottom), false, false);
                    body.LineTo(new Point(a.X, plot.Bottom), false, false);
                }
                previous = first = null;
            }
            foreach (Point? point in points)
            {
                if (point is not Point p) { Close(); continue; }
                if (previous is not Point q)
                {
                    path.BeginFigure(p, false, false);
                    if (area) body.BeginFigure(p, true, true);
                    first = p;
                }
                else if (smooth)
                {
                    double dx = (p.X - q.X) / 3;
                    path.BezierTo(new Point(q.X + dx, q.Y), new Point(p.X - dx, p.Y), p, true, true);
                    if (area) body.BezierTo(new Point(q.X + dx, q.Y), new Point(p.X - dx, p.Y), p, false, true);
                }
                else
                {
                    path.LineTo(p, true, true);
                    if (area) body.LineTo(p, false, true);
                }
                previous = p;
            }
            Close();
        }
        line.Freeze();
        fill.Freeze();
        if (area)
        {
            var gradient = new LinearGradientBrush(WithAlpha(color, 82), WithAlpha(color, 0),
                new Point(0, plot.Top), new Point(0, plot.Bottom)) { MappingMode = BrushMappingMode.Absolute };
            gradient.Freeze();
            d.DrawGeometry(gradient, null, fill);
        }
        d.DrawGeometry(null, new Pen(B(color), width)
        {
            StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round,
        }, line);
        if (dot && points[^1] is Point last)
        {
            Dot(d, last, width * 3.5, WithAlpha(color, 64));
            Dot(d, last, width * 1.75, color);
        }
    }

    private void DotColumns(DrawingContext d, Rect plot, Func<double, double> share, int rows)
    {
        if (_history.Length == 0) return;
        double[] shown = _history.Length > 24 ? _history[^24..] : _history;
        double p = plot.Width / shown.Length, rowH = plot.Height / rows;
        for (int i = 0; i < shown.Length; i++)
        {
            double v = share(shown[i]);
            int lit = double.IsFinite(v) ? (int)Math.Round(v * rows) : 0;
            for (int r = 0; r < rows; r++)
                Dot(d, new Point(plot.Left + i * p + p / 2, plot.Bottom - (r + .5) * rowH), Math.Min(p, rowH) * Math.Min(.5, .32 * Thick),
                    r < lit ? (i == shown.Length - 1 ? _main.Color : WithAlpha(_main.Color, 191)) : Color.FromArgb(13, 255, 255, 255));
        }
    }

    private void Braille(DrawingContext d, Rect plot, Func<double, double> share)
    {
        if (_history.Length == 0) return;
        const int rows = 12;
        int cols = _history.Length * 2;
        for (int i = 0; i < cols; i++)
        {
            double v = share(_history[Math.Min(_history.Length - 1, i / 2)]);
            if (!double.IsFinite(v)) continue;
            int lit = (int)Math.Round(v * rows);
            for (int r = 0; r < lit; r++)
            {
                bool edge = r >= lit - 2;
                if (!edge && (i + r) % 2 == 1) continue;
                Dot(d, new Point(plot.Left + plot.Width * i / Math.Max(1, cols - 1), plot.Bottom - plot.Height * (r + .5) / rows),
                    plot.Height / rows * Math.Min(.5, (edge ? .28 : .24) * Thick), edge ? _main.Color : WithAlpha(_main.Color, 77));
            }
        }
    }

    // -------------------------------------------------------------- lettering
    private string Family => WidgetStyle.FontFamily switch { "mono" => Mono, "serif" => "Georgia", _ => "Segoe UI" };

    private FormattedText Tp(string text, double size, Color color, int weight = 400, string? family = null) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(Face(family), FontStyles.Normal,
                FontWeight.FromOpenTypeWeight(Math.Clamp(weight, 1, 999)), FontStretches.Normal),
            Math.Max(1, size), B(color), _dpi);

    /// <summary>A chosen font file wins over a look's own monospace, as on the receiver.</summary>
    private FontFamily Face(string? family) =>
        MediaFonts.Find(WidgetStyle.FontFamily)?.Face ?? new FontFamily(family ?? Family);

    /// <summary>Draws a run with its baseline on the given line.</summary>
    private static void Put(DrawingContext d, FormattedText text, double x, double baseline, string align)
    {
        double left = align == "center" ? x - text.Width / 2 : align == "right" ? x - text.Width : x;
        d.DrawText(text, new Point(left, baseline - text.Baseline));
    }

    private void LabelAt(DrawingContext d, string value, double x, double baseline, double size, string align = "center")
    {
        if (value.Length == 0) return;
        Put(d, Tp(value, size, _muted, 500), x, baseline, align);
    }

    /// <summary>A number with its unit small and raised beside it, shrunk to fit rather than clipped.</summary>
    /// <remarks>
    /// <paramref name="hang"/> centres the number itself and hangs the unit
    /// off it, as a gauge does, so its figure sits in the middle of the ring.
    /// <paramref name="middle"/> takes <paramref name="baseline"/> as where the
    /// figure's middle goes instead, so it stays there at any font size.
    /// </remarks>
    private void ReadingAt(DrawingContext d, Reading reading, double x, double baseline, double size, string align,
        int weight = 300, string? family = null, double max = double.PositiveInfinity, bool hang = false,
        bool middle = false)
    {
        double Width(double s) => Tp(reading.Number, s, _ink, weight, family).Width
            + (reading.Unit.Length == 0 ? 0 : s * .04 + Tp(reading.Unit, s * .36, _muted, 400, family).Width) * (hang ? 2 : 1);
        double s = size, width = Width(s);
        if (width > max) s *= max / width;
        FormattedText number = Tp(reading.Number, s, _ink, weight, family);
        FormattedText? unit = reading.Unit.Length == 0 ? null : Tp(reading.Unit, s * .36, _muted, 400, family);
        double total = hang ? number.Width : number.Width + (unit == null ? 0 : s * .04 + unit.Width);
        double left = align == "center" ? x - total / 2 : align == "right" ? x - total : x;
        // Placements are made for the default font size. At any other size, or
        // shrunk to fit, the figure keeps its middle where it was meant to be
        // instead of growing up off its baseline.
        baseline += FigureHeight / 2 * (middle ? s : s - size / _scale);
        Put(d, number, left, baseline, "left");
        if (unit != null) Put(d, unit, left + number.Width + s * .04, baseline - s * .42, "left");
    }

    private static readonly Dictionary<char, string> Glyphs = new()
    {
        ['0'] = "01110 10001 10011 10101 11001 10001 01110", ['1'] = "00100 01100 00100 00100 00100 00100 01110",
        ['2'] = "01110 10001 00001 00010 00100 01000 11111", ['3'] = "11111 00010 00100 00010 00001 10001 01110",
        ['4'] = "00010 00110 01010 10010 11111 00010 00010", ['5'] = "11111 10000 11110 00001 00001 10001 01110",
        ['6'] = "00110 01000 10000 11110 10001 10001 01110", ['7'] = "11111 00001 00010 00100 01000 01000 01000",
        ['8'] = "01110 10001 10001 01110 10001 10001 01110", ['9'] = "01110 10001 10001 01111 00001 00010 01100",
        ['%'] = "11000 11001 00010 00100 01000 10011 00011", ['°'] = "0110 1001 1001 0110 0000 0000 0000",
        ['C'] = "01110 10001 10000 10000 10000 10001 01110", ['.'] = "0 0 0 0 0 0 1",
        ['-'] = "000 000 000 111 000 000 000", ['—'] = "00000 00000 00000 11111 00000 00000 00000",
    };

    private double MatrixWidth(Reading reading, double pitch)
    {
        string text = reading.Text.Replace(" ", string.Empty, StringComparison.Ordinal);
        int count = 0;
        while (count < text.Length && Glyphs.ContainsKey(text[count])) count++;
        double width = text[..count].Sum(ch => (Glyphs[ch].Split(' ')[0].Length + 1) * pitch) - pitch;
        string rest = text[count..];
        return rest.Length == 0 ? width : width + pitch + Tp(rest, pitch * 3, _muted, 500).Width;
    }

    private static double SevenWidth(string value, double size) =>
        value.Replace(" ", string.Empty, StringComparison.Ordinal)
            .Sum(ch => SegmentsOf.ContainsKey(ch) ? size * .82 : ch == '.' ? size * .2 : size * .48);

    /// <summary>Dot-matrix digits with the unlit dots faintly showing; units without glyphs follow in small type.</summary>
    private void Matrix(DrawingContext d, Reading reading, double x, double centerY, double pitch, string align,
        double max, bool ghost = true)
    {
        string text = reading.Text.Replace(" ", string.Empty, StringComparison.Ordinal);
        int count = 0;
        while (count < text.Length && Glyphs.ContainsKey(text[count])) count++;
        string lit = text[..count], rest = text[count..];
        double WidthAt(double p) => lit.Sum(ch => (Glyphs[ch].Split(' ')[0].Length + 1) * p) - p;
        double p = pitch;
        FormattedText? tail = rest.Length == 0 ? null : Tp(rest, p * 3, _muted, 500);
        double total = WidthAt(p) + (tail == null ? 0 : p + tail.Width);
        if (total > max) { p *= max / total; total = max; }
        double left = align == "center" ? x - total / 2 : align == "right" ? x - total : x;
        double top = centerY - p * 3.5;
        Color off = Color.FromArgb(13, 255, 255, 255);
        foreach (char ch in lit)
        {
            string[] rows = Glyphs[ch].Split(' ');
            for (int ry = 0; ry < rows.Length; ry++)
                for (int rx = 0; rx < rows[ry].Length; rx++)
                {
                    bool on = rows[ry][rx] == '1';
                    if (!on && !ghost) continue;
                    Dot(d, new Point(left + rx * p + p / 2, top + ry * p + p / 2), p * .38, on ? _ink : off);
                }
            left += (rows[0].Length + 1) * p;
        }
        if (rest.Length > 0) Put(d, Tp(rest, p * 3, _muted, 500), left, top + p * 7, "left");
    }

    private static readonly Dictionary<char, string> SegmentsOf = new()
    {
        ['0'] = "abcdef", ['1'] = "bc", ['2'] = "abged", ['3'] = "abgcd", ['4'] = "fgbc", ['5'] = "afgcd",
        ['6'] = "afgedc", ['7'] = "abc", ['8'] = "abcdefg", ['9'] = "abcdfg", ['-'] = "g", ['—'] = "g",
    };

    /// <summary>Seven-segment digits, leaning slightly like a VFD, unlit segments faint.</summary>
    private void Seven(DrawingContext d, string value, double x, double centerY, double h, Color color,
        string align, double max)
    {
        string chars = value.Replace(" ", string.Empty, StringComparison.Ordinal);
        double WidthAt(double size) => chars.Sum(ch => SegmentsOf.ContainsKey(ch) ? size * .82 : ch == '.' ? size * .2 : size * .48);
        double size = h;
        if (WidthAt(size) > max) size *= max / WidthAt(size);
        double total = WidthAt(size);
        double left = align == "center" ? x - total / 2 : align == "right" ? x - total : x;
        double top = centerY - size / 2, w = size * .52, t = size * .11, k = .1;
        var ends = new (char Name, double X0, double Y0, double X1, double Y1)[]
        {
            ('a', t * .7, 0, w - t * .7, 0), ('b', w, t * .7, w, size / 2 - t * .7),
            ('c', w, size / 2 + t * .7, w, size - t * .7), ('d', t * .7, size, w - t * .7, size),
            ('e', 0, size / 2 + t * .7, 0, size - t * .7), ('f', 0, t * .7, 0, size / 2 - t * .7),
            ('g', t * .7, size / 2, w - t * .7, size / 2),
        };
        Color ghost = WithAlpha(color, 20);
        foreach (char ch in chars)
        {
            if (SegmentsOf.TryGetValue(ch, out string? on))
            {
                foreach (var (name, x0, y0, x1, y1) in ends)
                    Line(d, new Point(left + x0 + (size - y0) * k, top + y0), new Point(left + x1 + (size - y1) * k, top + y1),
                        t, on.Contains(name, StringComparison.Ordinal) ? color : ghost);
                left += size * .82;
            }
            else if (ch == '.')
            {
                Dot(d, new Point(left + size * .08, top + size - t / 2), t * .6, color);
                left += size * .2;
            }
            else
            {
                Put(d, Tp(ch.ToString(), size * .42, color, 500), left + size * .08, top + size * .42, "left");
                left += size * .48;
            }
        }
    }

    // ----------------------------------------------------------------- colour
    private double Fraction(double value) => double.IsFinite(value) && _widget.Maximum > _widget.Minimum
        ? Math.Clamp((value - _widget.Minimum) / (_widget.Maximum - _widget.Minimum), 0, 1) : 0;

    private Color ColorFor(double value)
    {
        string color = _widget.Color;
        if (WidgetStyle.ColorMode == "threshold" && double.IsFinite(value))
            foreach (MediaWidgetThreshold threshold in _widget.Thresholds.OrderBy(entry => entry.Value))
                if (value >= threshold.Value) color = threshold.Color;
        return Parse(color, Color.FromRgb(0x2f, 0x92, 0x71));
    }

    private static Color Parse(string? value, Color fallback)
    {
        try { return string.IsNullOrWhiteSpace(value) ? fallback : (Color)ColorConverter.ConvertFromString(value); }
        catch (FormatException) { return fallback; }
    }

    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    private static SolidColorBrush B(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    internal static string Format(string metric, double value)
    {
        if (!double.IsFinite(value)) return "—";
        string unit = metric.EndsWith("temperature", StringComparison.Ordinal) ? " °C"
            : metric.EndsWith("usage", StringComparison.Ordinal) ? "%"
            : metric.EndsWith("power", StringComparison.Ordinal) ? " W"
            : metric.EndsWith("clock", StringComparison.Ordinal) ? " MHz"
            : metric.StartsWith("memory.", StringComparison.Ordinal) ? " GB"
            : metric.StartsWith("network.", StringComparison.Ordinal) ? " Mbps" : string.Empty;
        string format = metric.StartsWith("network.", StringComparison.Ordinal)
            || metric.StartsWith("memory.", StringComparison.Ordinal)
                && !metric.EndsWith("usage", StringComparison.Ordinal) ? "F1" : "F0";
        return value.ToString(format, CultureInfo.InvariantCulture) + unit;
    }
}
