using System;
using System.Drawing;
using System.Windows.Forms;

namespace StandaloneZkAttendance.Ui
{
    internal static class OfficeTheme
    {
        public static readonly Color Paper = Color.FromArgb(232, 238, 236);
        public static readonly Color Surface = Color.FromArgb(248, 251, 250);
        public static readonly Color Ink = Color.FromArgb(22, 36, 32);
        public static readonly Color InkSoft = Color.FromArgb(46, 68, 62);
        public static readonly Color Forest = Color.FromArgb(27, 92, 72);
        public static readonly Color ForestDeep = Color.FromArgb(18, 64, 50);
        public static readonly Color ForestTint = Color.FromArgb(214, 230, 222);
        public static readonly Color Line = Color.FromArgb(188, 204, 198);
        public static readonly Color Connected = Color.FromArgb(22, 110, 78);
        public static readonly Color Connecting = Color.FromArgb(138, 98, 18);
        public static readonly Color Disconnected = Color.FromArgb(92, 78, 52);
        public static readonly Color Error = Color.FromArgb(140, 36, 36);
        public static readonly Color ErrorWash = Color.FromArgb(246, 228, 226);
        public static readonly Color HeaderInk = Color.FromArgb(236, 244, 240);
        public static readonly Color RowAlt = Color.FromArgb(240, 246, 243);
        public static readonly Color Selection = Color.FromArgb(196, 220, 210);

        private static readonly Font BodyFont = CreateFont(10F, FontStyle.Regular);
        private static readonly Font BodyBoldFont = CreateFont(10F, FontStyle.Bold);
        private static readonly Font TitleFont = CreateFont(16F, FontStyle.Bold);
        private static readonly Font SmallFont = CreateFont(9F, FontStyle.Regular);

        public static Font Body
        {
            get { return BodyFont; }
        }

        public static Font BodyBold
        {
            get { return BodyBoldFont; }
        }

        public static Font Title
        {
            get { return TitleFont; }
        }

        public static Font Small
        {
            get { return SmallFont; }
        }

        private static Font CreateFont(float size, FontStyle style)
        {
            foreach (var family in new[] { "Nirmala UI", "Nirmala Text", "Noto Sans Bengali", "Vrinda" })
            {
                try
                {
                    var font = new Font(family, size, style);
                    if (string.Equals(font.FontFamily.Name, family, StringComparison.OrdinalIgnoreCase) ||
                        font.FontFamily.Name.IndexOf("Nirmala", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        font.FontFamily.Name.IndexOf("Bengali", StringComparison.OrdinalIgnoreCase) >= 0)
                        return font;
                    font.Dispose();
                }
                catch
                {
                }
            }

            return new Font(FontFamily.GenericSansSerif, size, style);
        }

        public static Button PrimaryButton(string text)
        {
            var button = BaseButton(text);
            button.BackColor = Forest;
            button.ForeColor = HeaderInk;
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = ForestDeep;
            button.FlatAppearance.MouseDownBackColor = ForestDeep;
            return button;
        }

        public static Button SecondaryButton(string text)
        {
            var button = BaseButton(text);
            button.BackColor = Surface;
            button.ForeColor = Ink;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = Line;
            button.FlatAppearance.MouseOverBackColor = ForestTint;
            button.FlatAppearance.MouseDownBackColor = ForestTint;
            return button;
        }

        public static TextBox Field(int width)
        {
            return new TextBox
            {
                Width = width,
                Height = 28,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Surface,
                ForeColor = Ink,
                Font = Body
            };
        }

        public static Label Caption(string text)
        {
            return new Label
            {
                AutoSize = true,
                Text = text,
                ForeColor = InkSoft,
                Font = Small,
                Margin = new Padding(0, 0, 0, 4)
            };
        }

        private static Button BaseButton(string text)
        {
            return new Button
            {
                Text = text,
                Height = 32,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(12, 0, 12, 0),
                FlatStyle = FlatStyle.Flat,
                Font = BodyBold,
                Cursor = Cursors.Hand,
                Margin = new Padding(8, 18, 0, 0),
                UseVisualStyleBackColor = false
            };
        }
    }
}
