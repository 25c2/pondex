using pondex.Project;
using pondex.UI;

namespace pondex.Tests;

[Collection(WinFormsTestGroup.Name)]
public sealed class PlaybackSettingsDialogTests
{
    private static readonly int[] StandardPositions = [100, 100, 0];
    [Fact]
    public void SlidersReflectInitialValuesAndUpdateNumericInputs()
    {
        using var dialog = new PlaybackSettingsDialog(new SoundDefinition { Speed = 1.17F, Pitch = 0.89F, Pan = -0.43F });
        var sliders = Descendants(dialog).OfType<TrackBar>().ToArray();
        Assert.Equal(new[] { 117, 89, -43 }, sliders.Select(slider => slider.Value));
        var changes = 0;
        dialog.SettingsChanged += (_, _) => changes++;

        sliders[0].Value = 137;
        Assert.Equal(1.37F, dialog.Speed);
        sliders[1].Value = 175;
        Assert.Equal(1.75F, dialog.Pitch);
        sliders[2].Value = 62;
        Assert.Equal(0.62F, dialog.Pan);
        Assert.Equal(3, changes);
    }

    [Fact]
    public void NumericInputsUpdateSlidersAndResetUpdatesEverythingOnce()
    {
        using var dialog = new PlaybackSettingsDialog(new SoundDefinition());
        var numeric = Descendants(dialog).OfType<NumericUpDown>().ToArray();
        var sliders = Descendants(dialog).OfType<TrackBar>().ToArray();
        numeric[0].Value = 0.51m;
        numeric[1].Value = 1.99m;
        numeric[2].Value = -100;
        Assert.Equal(new[] { 51, 199, -100 }, sliders.Select(slider => slider.Value));
        var changes = 0;
        dialog.SettingsChanged += (_, _) => changes++;

        dialog.ShowInTaskbar = false;
        dialog.Opacity = 0;
        dialog.Show();
        Descendants(dialog).OfType<Button>().Single(button => button.Text == "標準に戻す").PerformClick();

        Assert.Equal(1F, dialog.Speed);
        Assert.Equal(1F, dialog.Pitch);
        Assert.Equal(0F, dialog.Pan);
        Assert.Equal(StandardPositions, sliders.Select(slider => slider.Value));
        Assert.Equal(1, changes);
    }

    [Fact]
    public void BoostPermission_DefaultsOffSynchronizesAndResetsWithOneNotification() => WinFormsTest.Run(() =>
    {
        using var dialog = new PlaybackSettingsDialog(new SoundDefinition()) { ShowInTaskbar = false, Opacity = 0 };
        var permission = Descendants(dialog).OfType<CheckBox>().Single();
        Assert.False(permission.Checked);
        Assert.False(dialog.AllowVolumeBoost);
        var changes = 0;
        dialog.SettingsChanged += (_, _) => changes++;
        permission.Checked = true;
        Assert.True(dialog.AllowVolumeBoost);
        Assert.Equal(1, changes);
        dialog.UpdateValues(new SoundDefinition { AllowVolumeBoost = false });
        Assert.False(permission.Checked);
        dialog.UpdateValues(new SoundDefinition { AllowVolumeBoost = true });
        Assert.True(permission.Checked);
        Assert.Equal(1, changes);
        dialog.Show();
        Descendants(dialog).OfType<Button>().Single(button => button.Text == "標準に戻す").PerformClick();
        Assert.False(dialog.AllowVolumeBoost);
        Assert.Equal(2, changes);
    });

    [Fact]
    public void RoundedSlidersDoNotOverwriteHigherPrecisionValues()
    {
        var sound = new SoundDefinition { Speed = 1.12345f, Pitch = 0.87654f, Pan = 0.06321f };
        using var dialog = new PlaybackSettingsDialog(sound);
        Assert.Equal(sound.Speed, dialog.Speed);
        Assert.Equal(sound.Pitch, dialog.Pitch);
        Assert.Equal(sound.Pan, dialog.Pan);

        var input = Descendants(dialog).OfType<NumericUpDown>().First();
        input.Value = 1.23456m;
        Assert.Equal(1.23456m, input.Value);
        Assert.Equal(123, Descendants(dialog).OfType<TrackBar>().First().Value);
        Assert.Equal(sound.Pitch, dialog.Pitch);
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var descendant in Descendants(child)) { yield return descendant; }
        }
    }
}
