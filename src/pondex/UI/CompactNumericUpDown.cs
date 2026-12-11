using System.ComponentModel;
using System.Globalization;

namespace pondex.UI;

internal sealed class CompactNumericUpDown : NumericUpDown
{
    private string? _displayText;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsVolumePercent { get; init; }

    internal bool HasUncommittedText => UserEdit && Text != _displayText;

    protected override void UpdateEditText()
    {
        CommitUserEdit();
        var places = IsVolumePercent ? 2 : DecimalPlaces;
        var value = Value;
        if (IsVolumePercent && value > 0)
        {
            while (places < DecimalPlaces && decimal.Round(value, places, MidpointRounding.AwayFromZero) == 0)
            {
                places++;
            }
        }

        var format = places == 0 ? "0" : "0." + new string('#', places);
        _displayText = value.ToString(format, CultureInfo.CurrentCulture);
        if (Text != _displayText)
        {
            ChangingText = true;
            Text = _displayText;
        }
    }

    protected override void ValidateEditText() => UpdateEditText();

    public override void UpButton()
    {
        ValidateEditText();
        base.UpButton();
    }

    public override void DownButton()
    {
        ValidateEditText();
        base.DownButton();
    }

    private void CommitUserEdit()
    {
        if (!UserEdit) { return; }

        // The displayed text may represent a rounded value. Only parse edits to that text.
        UserEdit = false;
        if (Text != _displayText)
        {
            ParseEditText();
        }
    }
}
