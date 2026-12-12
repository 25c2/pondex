namespace pondex.UI;

internal sealed class HoverStatusStrip : StatusStrip
{
    private readonly ToolTip _tip = new();
    private readonly System.Windows.Forms.Timer _delay = new() { Interval = SystemInformation.MouseHoverTime };
    private ToolStripItem? _hoveredItem;
    private Point _hoverLocation;

    public HoverStatusStrip()
    {
        ShowItemToolTips = false;
        _delay.Tick += (_, _) => ShowHoveredTip();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _hoverLocation = e.Location;
        var item = GetItemAt(_hoverLocation);
        if (ReferenceEquals(item, _hoveredItem)) { return; }

        ClearHover();
        if (item is not ToolStripStatusLabel || string.IsNullOrWhiteSpace(item.ToolTipText)) { return; }
        _hoveredItem = item;
        _delay.Start();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        ClearHover();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        ClearHover();
        base.OnMouseDown(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _delay.Dispose();
            _tip.Dispose();
        }

        base.Dispose(disposing);
    }

    private void ShowHoveredTip()
    {
        _delay.Stop();
        if (_hoveredItem is not { Available: true } item || !Visible || !ClientRectangle.Contains(_hoverLocation)
            || GetItemAt(_hoverLocation) != item || item is ToolStripDropDownItem { DropDown.Visible: true })
        {
            return;
        }

        var text = item.ToolTipText;
        if (string.IsNullOrWhiteSpace(text)) { return; }

        if (text == item.Text && TextRenderer.MeasureText(text, item.Font).Width <= item.ContentRectangle.Width) { return; }

        var tipSize = TextRenderer.MeasureText(text, SystemFonts.StatusFont ?? Font);
        var x = Math.Clamp(item.Bounds.Right - tipSize.Width, 0, Math.Max(0, ClientSize.Width - tipSize.Width));
        _tip.Show(text, this, new Point(x, -tipSize.Height - LogicalToDeviceUnits(10)));
    }

    private void ClearHover()
    {
        if (_hoveredItem is null) { return; }
        _hoveredItem = null;
        _delay.Stop();
        _tip.Hide(this);
    }
}
