using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace StandaloneZkAttendance.Ui
{
    internal enum ConnectionState
    {
        Disconnected,
        Connecting,
        Connected,
        Error
    }

    internal sealed class StatusPill : Control
    {
        private ConnectionState _state = ConnectionState.Disconnected;
        private string _caption = "সংযোগ হয়নি / Not connected";

        public StatusPill()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = 28;
            Width = 280;
            Font = OfficeTheme.BodyBold;
            TabStop = false;
        }

        public ConnectionState State
        {
            get { return _state; }
        }

        public void SetState(ConnectionState state, string caption)
        {
            _state = state;
            _caption = caption ?? "";
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var fill = FillFor(_state);
            var text = TextFor(_state);
            using (var path = RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), 14))
            using (var brush = new SolidBrush(fill))
            using (var textBrush = new SolidBrush(text))
            using (var dotBrush = new SolidBrush(text))
            {
                e.Graphics.FillPath(brush, path);
                e.Graphics.FillEllipse(dotBrush, 10, (Height - 8) / 2, 8, 8);
                var textRect = new Rectangle(24, 0, Width - 32, Height);
                TextRenderer.DrawText(
                    e.Graphics,
                    _caption,
                    Font,
                    textRect,
                    text,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
        }

        private static Color FillFor(ConnectionState state)
        {
            switch (state)
            {
                case ConnectionState.Connected: return OfficeTheme.ForestTint;
                case ConnectionState.Connecting: return Color.FromArgb(244, 232, 204);
                case ConnectionState.Error: return OfficeTheme.ErrorWash;
                default: return Color.FromArgb(236, 230, 216);
            }
        }

        private static Color TextFor(ConnectionState state)
        {
            switch (state)
            {
                case ConnectionState.Connected: return OfficeTheme.Connected;
                case ConnectionState.Connecting: return OfficeTheme.Connecting;
                case ConnectionState.Error: return OfficeTheme.Error;
                default: return OfficeTheme.Disconnected;
            }
        }

        private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            var path = new GraphicsPath();
            var d = radius * 2;
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
