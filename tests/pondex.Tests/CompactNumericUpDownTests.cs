using System.Globalization;
using pondex.UI;

namespace pondex.Tests;

[Collection(WinFormsTestGroup.Name)]
public sealed class CompactNumericUpDownTests
{
    [Theory]
    [InlineData("100.00000", "100")]
    [InlineData("18.00000", "18")]
    [InlineData("12.50000", "12.5")]
    [InlineData("0.06310", "0.06")]
    [InlineData("0.00001", "0.00001")]
    public void Volume_DisplayAndFocusPreserveTheExactValue(string raw, string displayed) => WinFormsTest.Run(() =>
    {
        var value = decimal.Parse(raw, CultureInfo.InvariantCulture);
        using var form = new Form { ShowInTaskbar = false, Opacity = 0 };
        using var number = new CompactNumericUpDown { IsVolumePercent = true, DecimalPlaces = 5, Value = value };
        using var next = new Button { Top = 40 };
        form.Controls.AddRange([number, next]);
        form.Show();
        form.ActiveControl = number;
        Application.DoEvents();
        Assert.True(number.ContainsFocus);
        var changes = 0;
        number.ValueChanged += (_, _) => changes++;
        var editor = Assert.Single(number.Controls.OfType<TextBoxBase>());
        var expected = displayed.Replace(".", CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator, StringComparison.Ordinal);

        var shown = editor.Text;
        editor.Text = string.Empty;
        editor.Text = shown;
        form.ActiveControl = next;
        UiTheme.Apply(form, true);

        Assert.Equal(expected, number.Text);
        Assert.Equal(value, number.Value);
        Assert.Equal(0, changes);
    });

    [Fact]
    public void SpinnerAndTypedInputUseCurrentCultureAndKeepInputPrecision() => WinFormsTest.Run(() =>
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        using var number = new CompactNumericUpDown { IsVolumePercent = true, DecimalPlaces = 5, Value = 0.06310m };

        Assert.Equal("0,06", number.Text);
        number.UpButton();
        Assert.Equal(1.06310m, number.Value);
        number.DownButton();
        Assert.Equal(0.06310m, number.Value);

        var editor = Assert.Single(number.Controls.OfType<TextBoxBase>());
        editor.Text = "12,54321";
        Assert.Equal(12.54321m, number.Value);
        Assert.Equal("12,54", number.Text);
        editor.Text = "invalide";
        Assert.Equal(12.54321m, number.Value);
        Assert.Equal("12,54", number.Text);
    });
}
