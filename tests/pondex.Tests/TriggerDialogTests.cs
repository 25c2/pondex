using pondex.Project;
using pondex.UI;

namespace pondex.Tests;

public sealed class TriggerDialogTests
{
    [Fact]
    public void Constructor_WithNewTrigger_DoesNotThrow()
    {
        var sound = new SoundDefinition { Id = Guid.NewGuid(), Name = "効果音" };

        using var dialog = new TriggerDialog(
            new TriggerDefinition { TargetSoundId = sound.Id },
            [sound]);

        Assert.Equal("イベントトリガ", dialog.Text);
    }

    [Fact]
    public void Constructor_WithInvalidPersistedEnumsRequiresExplicitSelection()
    {
        var sound = new SoundDefinition { Id = Guid.NewGuid(), Name = "効果音" };
        var trigger = new TriggerDefinition
        {
            TargetSoundId = sound.Id,
            TriggerType = (TriggerType)999,
            Action = (TriggerAction)999
        };

        using var dialog = new TriggerDialog(trigger, [sound]);

        Assert.Equal("イベントトリガ", dialog.Text);
        Assert.False(Assert.IsType<Button>(dialog.AcceptButton).Enabled);
        Assert.Equal((TriggerAction)999, trigger.Action);
    }

    [Fact]
    public void Constructor_OffersDistinctGroupsAsActionTargets()
    {
        var sound = new SoundDefinition { Id = Guid.NewGuid(), Name = "効果音", Group = "SE" };
        var trigger = new TriggerDefinition
        {
            TargetGroup = "SE",
            Action = TriggerAction.Stop
        };

        using var dialog = new TriggerDialog(trigger, [sound]);

        var targetCombo = Descendants(dialog)
            .OfType<ComboBox>()
            .Single(combo => combo.GetItemText(combo.SelectedItem) == "グループ: SE");
        Assert.Equal("グループ: SE", targetCombo.GetItemText(targetCombo.SelectedItem));
    }

    [Fact]
    public void MissingReferences_AreDisplayedWithoutSelectingAnotherSound()
    {
        var missingSource = Guid.NewGuid();
        var missingTarget = Guid.NewGuid();
        var trigger = new TriggerDefinition
        {
            TargetSoundId = missingTarget,
            TriggerType = TriggerType.SoundElapsed,
            Parameters = new TriggerParameters { SourceSoundId = missingSource }
        };
        using var dialog = new TriggerDialog(trigger, [new SoundDefinition { Name = "別の音源" }]);
        var combos = Descendants(dialog).OfType<ComboBox>().ToArray();
        Assert.Equal(2, combos.Count(combo => combo.GetItemText(combo.SelectedItem)?.Contains("不明な音源", StringComparison.Ordinal) == true));
        Assert.Equal(missingTarget, trigger.TargetSoundId);
        Assert.Equal(missingSource, trigger.Parameters.SourceSoundId);
    }

    [Fact]
    public void MissingGroup_IsDisplayedWithoutSelectingAnotherTarget()
    {
        var trigger = new TriggerDefinition { TargetGroup = "消えたグループ" };
        using var dialog = new TriggerDialog(trigger, [new SoundDefinition { Group = "別グループ" }]);
        Assert.Contains(Descendants(dialog).OfType<ComboBox>(), combo =>
            combo.GetItemText(combo.SelectedItem) == "不明なグループ: 消えたグループ");
    }

    [Fact]
    public void ChangingConditionKeepsElapsedPrecisionAndUnitWithinItsRow() => WinFormsTest.Run(() =>
    {
        var source = new SoundDefinition { Name = "音源1" };
        var target = new SoundDefinition { Name = "音源2" };
        var elapsed = TimeSpan.FromTicks(1_234_567);
        var trigger = new TriggerDefinition
        {
            TriggerType = TriggerType.SoundElapsed,
            TargetSoundId = target.Id,
            Action = TriggerAction.Stop,
            Parameters = new TriggerParameters { Elapsed = elapsed, SourceSoundId = source.Id }
        };
        using var dialog = new TriggerDialog(trigger, [source, target]) { ShowInTaskbar = false, Opacity = 0 };
        dialog.Show();
        Application.DoEvents();
        var input = Descendants(dialog).OfType<NumericUpDown>().Single();
        var unit = Assert.Single(input.Parent!.Controls.OfType<Label>());
        Assert.Equal("秒", unit.Text);
        Assert.True(unit.Left >= input.Right);
        Assert.Equal(0.1234567m, input.Value);
        var type = Descendants(dialog).OfType<ComboBox>().Single(combo => combo.SelectedItem is TriggerType);
        var soundElapsedHeight = dialog.ClientSize.Height;

        type.SelectedItem = TriggerType.ClockTime;
        Assert.False(input.Visible);
        Assert.False(unit.Visible);
        Assert.True(dialog.ClientSize.Height < soundElapsedHeight);
        type.SelectedItem = TriggerType.SoundElapsed;
        Assert.True(unit.Visible);
        Assert.Equal(soundElapsedHeight, dialog.ClientSize.Height);
        ((Button)dialog.AcceptButton!).PerformClick();
        Assert.Equal(elapsed, trigger.Parameters.Elapsed);
        Assert.False(dialog.HasChanges);
    });

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }
}
