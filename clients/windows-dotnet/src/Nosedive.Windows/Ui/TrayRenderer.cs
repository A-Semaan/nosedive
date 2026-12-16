using System.Drawing;
using Forms = System.Windows.Forms;

namespace Nosedive.Windows.Ui;

/// <summary>Dark, teal-accented colours for the tray menu, to match the window.</summary>
internal sealed class TrayRenderer : Forms.ToolStripProfessionalRenderer
{
    private static readonly Color Text = Color.FromArgb(0xE7, 0xF2, 0xF1);

    public TrayRenderer()
        : base(new Palette())
    {
        RoundedEdges = true;
    }

    protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Text : Color.FromArgb(0x6F, 0x85, 0x84);
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(Forms.ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Text;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e)
    {
        using var brush = new SolidBrush(Color.FromArgb(0x2D, 0xD4, 0xBF));
        var r = e.ImageRectangle;
        var size = Math.Min(r.Width, r.Height) / 2;
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        e.Graphics.FillEllipse(brush, r.X + ((r.Width - size) / 2), r.Y + ((r.Height - size) / 2), size, size);
    }

    private sealed class Palette : Forms.ProfessionalColorTable
    {
        private static readonly Color Bg = Color.FromArgb(0x0F, 0x18, 0x19);
        private static readonly Color Hover = Color.FromArgb(0x1A, 0x29, 0x2B);
        private static readonly Color Line = Color.FromArgb(0x1F, 0x2E, 0x30);

        public override Color ToolStripDropDownBackground => Bg;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color MenuBorder => Line;
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color MenuItemPressedGradientBegin => Hover;
        public override Color MenuItemPressedGradientEnd => Hover;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Line;
        public override Color CheckBackground => Bg;
        public override Color CheckSelectedBackground => Hover;
        public override Color CheckPressedBackground => Hover;
    }
}
