using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using ShackCat.Spectrum;

namespace ShackCat.Client;

/// <summary>Draws one receiver's trace and waterfall, of the band or of its audio. The library makes the picture.</summary>
internal sealed class SpectrumView : Control
{
    private const float TraceShare = 0.45f;
    private const int WmMouseActivate = 0x21;
    private const int WmMouseWheel = 0x20A;
    private const int ShiftHeld = 0x4;
    private const int ControlHeld = 0x8;
    private const int WheelNotch = 120;

    private static readonly Color _soft = Color.FromArgb(163, 176, 186);
    private static readonly Color _card = Color.FromArgb(28, 34, 39);
    private static readonly Color _traceBack = Color.FromArgb(12, 15, 18);

    private readonly string _name;
    private readonly bool _isAudio;
    private readonly Pen _levelPen = new(Color.FromArgb(35, 43, 50));
    private readonly Pen _markPen = new(Color.FromArgb(50, 59, 67));
    private readonly Pen _vfoPen = new(Color.FromArgb(255, 90, 80), 2);
    private readonly Pen _tracePen = new(Color.FromArgb(127, 208, 255));
    private readonly Pen _pointerPen = new(Color.FromArgb(96, 255, 255, 255));
    private readonly SolidBrush _fill = new(Color.FromArgb(64, 45, 108, 181));
    private readonly SolidBrush _back = new(_traceBack);
    private Bitmap? _waterfall;
    private int? _pointer;
    private bool _onlyActivates;
    private int _turned;

    public SpectrumView(string name, bool isAudio = false)
    {
        _name = isAudio ? $"{name} audio" : name;
        _isAudio = isAudio;
        Picture = isAudio ? SpectrumPicture.ForAudio() : new SpectrumPicture();
        AccessibleName = $"{name} receiver{(isAudio ? "'s audio" : "")}: spectrum above, waterfall below";
        AccessibleRole = AccessibleRole.Graphic;
        BackColor = _card;
        ForeColor = Color.FromArgb(232, 236, 239);
        DoubleBuffered = true;
        ResizeRedraw = true;
        TabStop = false;
        Cursor = isAudio ? Cursors.Default : Cursors.Cross;
    }

    /// <summary>The user clicked at this frequency, in hertz.</summary>
    public event Action<long>? TuneAsked;

    /// <summary>The user turned the mouse wheel to go up or down by this many hertz.</summary>
    public event Action<long>? StepAsked;

    public SpectrumPicture Picture { get; private set; }

    /// <summary>Starts again with an empty picture.</summary>
    public void Clear()
    {
        SpectrumPicture old = Picture;
        Picture = _isAudio ? SpectrumPicture.ForAudio() : new SpectrumPicture();
        Picture.Automatic = old.Automatic;
        Picture.Floor = old.Floor;
        Picture.Range = old.Range;
        Picture.Smooth = old.Smooth;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        _pointer = e.X;
        Invalidate();
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _pointer = null;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        // The click that brings the window to the front shouldn't also lose the frequency.
        bool onlyActivates = _onlyActivates;
        _onlyActivates = false;
        if (!_isAudio && !onlyActivates && e.Button == MouseButtons.Left && e.Y >= HeadingHeight && Picture.Latest is SpectrumRow { HasTuning: true } row)
        {
            TuneAsked?.Invoke(FrequencyAt(row, e.X));
        }

        base.OnMouseDown(e);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        // Windows can be set to send the wheel to the control in focus, not the one under the pointer.
        if (!_isAudio && Form.ActiveForm == FindForm())
        {
            Focus();
        }

        base.OnMouseEnter(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmMouseActivate)
        {
            _onlyActivates = Form.ActiveForm != FindForm();
        }
        else if (m.Msg == WmMouseWheel && !_isAudio)
        {
            // The message says which keys are held even when another program has the keyboard.
            int value = (int)(m.WParam.ToInt64() & 0xFFFFFFFF);
            TurnWheel((short)(value >> 16), value & 0xFFFF);
            return;
        }

        base.WndProc(ref m);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics graphics = e.Graphics;
        int line = HeadingHeight;
        Rectangle heading = new(8, 0, Width - 16, line);
        if (Picture.Latest is not SpectrumRow row)
        {
            Write(graphics, _isAudio ? $"{_name}: none from the Pi" : _name, heading, _soft, TextFormatFlags.Left);
            return;
        }

        int traceHeight = (int)((Height - (2 * line)) * TraceShare);
        Rectangle trace = new(0, line, Width, traceHeight);
        Rectangle fall = new(0, trace.Bottom + line, Width, Height - trace.Bottom - line);
        if (traceHeight < 2 || fall.Height < 1 || Width < 2)
        {
            return;
        }

        WriteHeading(graphics, row, heading);
        graphics.FillRectangle(_back, trace);
        DrawGrid(graphics, row, trace, line);
        DrawTrace(graphics, trace);
        DrawWaterfall(graphics, fall);
        if (_pointer is int pointer)
        {
            graphics.DrawLine(_pointerPen, pointer, trace.Top, pointer, Height);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _waterfall?.Dispose();
            foreach (IDisposable item in (IDisposable[])[_levelPen, _markPen, _vfoPen, _tracePen, _pointerPen, _fill, _back])
            {
                item.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    private int HeadingHeight => Font.Height + 6;

    private void TurnWheel(int turned, int held)
    {
        // Fine wheels and touchpads send parts of a notch.
        _turned = Math.Sign(turned) == -Math.Sign(_turned) ? turned : _turned + turned;
        int notches = _turned / WheelNotch;
        _turned %= WheelNotch;
        if (notches != 0)
        {
            int step = (held & ControlHeld) != 0 ? 10_000 : (held & ShiftHeld) != 0 ? 1_000 : 100;
            StepAsked?.Invoke(notches * step);
        }
    }

    /// <summary>The frequency at a column, to the nearest hertz. Not rounded further: a click means exactly where it lands.</summary>
    private long FrequencyAt(SpectrumRow row, int x)
    {
        return (long)Math.Round(row.FrequencyOf(Math.Clamp((double)x / Width, 0, 1) * (row.Levels.Length - 1)));
    }

    private static string Megahertz(double hertz)
    {
        return (hertz / 1e6).ToString("F6", CultureInfo.CurrentCulture) + " MHz";
    }

    private void Write(Graphics graphics, string text, Rectangle where, Color colour, TextFormatFlags side)
    {
        TextRenderer.DrawText(graphics, text, Font, where, colour, side | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }

    private void WriteHeading(Graphics graphics, SpectrumRow row, Rectangle heading)
    {
        if (_isAudio)
        {
            Write(graphics, _name, heading, ForeColor, TextFormatFlags.Left);
            if (_pointer is int at)
            {
                double hertz = row.FrequencyOf(Math.Clamp((double)at / Width, 0, 1) * (row.Levels.Length - 1));
                Write(graphics, $"{hertz:F0} Hz", heading, _soft, TextFormatFlags.Right);
            }

            return;
        }

        if (!row.HasTuning)
        {
            Write(graphics, $"{_name}: no frequencies from the radio", heading, _soft, TextFormatFlags.Left);
            return;
        }

        string span = row.SpanHz >= 1_000_000 ? $"{row.SpanHz / 1e6} MHz" : $"{row.SpanHz / 1e3} kHz";
        string placement = row.Placement == SpectrumPlacement.Unknown ? "unknown placement" : row.Placement.ToString();
        Write(graphics, $"{_name}   {Megahertz(row.VfoHz)}   Span {span}, {placement}", heading, ForeColor, TextFormatFlags.Left);
        if (_pointer is int pointer)
        {
            Write(graphics, Megahertz(FrequencyAt(row, pointer)), heading, _soft, TextFormatFlags.Right);
        }
    }

    private void DrawGrid(Graphics graphics, SpectrumRow row, Rectangle trace, int line)
    {
        // A line every 10 dB. The radio gives no absolute zero, so they have no numbers.
        for (double level = 0; level < Picture.Range; level += 10 / SpectrumPicture.DecibelsPerStep)
        {
            float y = trace.Bottom - (float)(level / Picture.Range * trace.Height);
            graphics.DrawLine(_levelPen, 0, y, Width, y);
        }

        if (!row.HasTuning)
        {
            return;
        }

        int labelWidth = LogicalToDeviceUnits(_isAudio ? 50 : 80);
        IReadOnlyList<long> marks = Picture.Marks(Math.Clamp(Width / LogicalToDeviceUnits(_isAudio ? 60 : 110), 2, 10));
        long gap = marks.Count > 1 ? marks[1] - marks[0] : 1;
        string format = "F" + Math.Clamp(6 - (int)Math.Log10(gap), 3, 6).ToString(CultureInfo.InvariantCulture);
        foreach (long mark in marks)
        {
            float x = ColumnOf(row, mark);
            graphics.DrawLine(_markPen, x, trace.Top, x, trace.Bottom);
            if (x > labelWidth / 2 && x < Width - (labelWidth / 2))
            {
                Rectangle label = new((int)x - (labelWidth / 2), trace.Bottom, labelWidth, line);
                string text = _isAudio ? $"{mark / 1e3} kHz" : (mark / 1e6).ToString(format, CultureInfo.CurrentCulture);
                Write(graphics, text, label, _soft, TextFormatFlags.HorizontalCenter);
            }
        }

        float vfo = ColumnOf(row, row.VfoHz);
        if (!_isAudio && vfo >= 0 && vfo <= Width)
        {
            graphics.DrawLine(_vfoPen, vfo, trace.Top, vfo, trace.Bottom);
        }
    }

    private float ColumnOf(SpectrumRow row, double hertz)
    {
        return (float)(row.PointOf(hertz) / (row.Levels.Length - 1) * Width);
    }

    private void DrawTrace(Graphics graphics, Rectangle area)
    {
        ReadOnlySpan<float> levels = Picture.Trace;
        PointF[] outline = new PointF[levels.Length + 2];
        for (int i = 0; i < levels.Length; i++)
        {
            outline[i] = new PointF((float)i / (levels.Length - 1) * Width,
                area.Bottom - (float)(Picture.HeightOf(levels[i]) * area.Height));
        }

        outline[^2] = new PointF(Width, area.Bottom);
        outline[^1] = new PointF(0, area.Bottom);
        graphics.FillPolygon(_fill, outline);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.DrawLines(_tracePen, outline[..^2]);
        graphics.SmoothingMode = SmoothingMode.None;
    }

    private void DrawWaterfall(Graphics graphics, Rectangle area)
    {
        int width = Picture.Width;
        if (_waterfall is null || _waterfall.Width != width || _waterfall.Height != Picture.Rows)
        {
            _waterfall?.Dispose();
            _waterfall = new Bitmap(width, Picture.Rows, PixelFormat.Format32bppPArgb);
        }

        BitmapData data = _waterfall.LockBits(new Rectangle(0, 0, width, Picture.Rows), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            Marshal.Copy(Picture.Pixels, 0, data.Scan0, Picture.Pixels.Length);
        }
        finally
        {
            _waterfall.UnlockBits(data);
        }

        // One screen line or more for each row, so that the waterfall always fills the space.
        int tall = Math.Max(LogicalToDeviceUnits(1), (int)Math.Ceiling((double)area.Height / Picture.Rows));
        int rows = Math.Min(Picture.Rows, (area.Height + tall - 1) / tall);
        graphics.SetClip(area);
        graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        graphics.DrawImage(_waterfall, new Rectangle(area.X, area.Y, area.Width, rows * tall), new Rectangle(0, 0, width, rows), GraphicsUnit.Pixel);
        graphics.PixelOffsetMode = PixelOffsetMode.Default;
        graphics.ResetClip();
    }
}
