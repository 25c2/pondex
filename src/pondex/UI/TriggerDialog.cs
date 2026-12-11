using pondex.Project;
using pondex.Utility;

namespace pondex.UI;

public sealed class TriggerDialog : Form
{
    private readonly TextBox _memoText;
    private readonly ComboBox _typeCombo;
    private readonly DateTimePicker _clockTime;
    private readonly NumericUpDown _elapsedSeconds;
    private readonly ComboBox _sourceSoundCombo;
    private readonly ComboBox _actionCombo;
    private readonly ComboBox _targetSoundCombo;
    private readonly CheckBox _enabledCheck;
    private readonly TriggerEnableRules _enableRules;
    private readonly IReadOnlyList<TriggerDefinition> _otherTriggers;

    public TriggerDialog(
        TriggerDefinition definition,
        IReadOnlyList<SoundDefinition> sounds) : this(definition, sounds, [])
    {
    }

    internal TriggerDialog(TriggerDefinition definition, IReadOnlyList<SoundDefinition> sounds, IReadOnlyList<TriggerDefinition> otherTriggers)
    {
        Definition = definition;
        _enableRules = new TriggerEnableRules(sounds);
        _otherTriggers = otherTriggers;
        Text = "イベントトリガ";
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.Sizable;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(580, 310);
        MinimumSize = new Size(440, 210);
        DpiWindowHelper.Attach(this);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(14, 12, 14, 4),
            ColumnCount = 2,
            RowCount = 8
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var row = 0; row < 8; row++)
        {
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        _enabledCheck = new CheckBox { Text = "有効", Checked = definition.Enabled, AutoSize = true };
        _memoText = new TextBox { Text = definition.Memo, Dock = DockStyle.Fill, MaxLength = ProjectLimits.MaxMemoLength };
        _typeCombo = CreateEnumCombo<TriggerType>(definition.TriggerType);
        _clockTime = new DateTimePicker
        {
            Format = DateTimePickerFormat.Custom,
            CustomFormat = "HH:mm:ss",
            ShowUpDown = true,
            Width = 120,
            Value = DateTime.Today + (definition.Parameters.ClockTime?.ToTimeSpan() ?? TimeSpan.Zero)
        };
        _elapsedSeconds = new CompactNumericUpDown
        {
            Minimum = 0,
            Maximum = TriggerEnableRules.MaxElapsedSeconds,
            DecimalPlaces = 1,
            Increment = 0.1m,
            Value = (decimal)Math.Clamp(
                definition.Parameters.Elapsed?.TotalSeconds ?? 0,
                0,
                TriggerEnableRules.MaxElapsedSeconds),
            Width = 120
        };
        var names = BuildSoundNames(sounds);
        var soundItems = sounds.Select(sound => new SoundItem(sound.Id, names[sound.Id])).ToList();
        _sourceSoundCombo = CreateSoundCombo(soundItems, definition.Parameters.SourceSoundId);
        _actionCombo = CreateEnumCombo<TriggerAction>(definition.Action);
        var targetItems = soundItems
            .Select(sound => new TargetItem(sound.Id, null, $"音源: {sound.DisplayName}"))
            .Concat(sounds
                .Select(sound => sound.Group)
                .Where(group => !string.IsNullOrWhiteSpace(group))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(group => new TargetItem(null, group, $"グループ: {group}")))
            .ToList();
        _targetSoundCombo = CreateTargetCombo(targetItems, definition.TargetSoundId, definition.TargetGroup);

        AddRow(root, 0, "状態", _enabledCheck);
        AddRow(root, 1, "メモ", _memoText);
        AddRow(root, 2, "トリガ条件", _typeCombo);
        var timeLabel = AddRow(root, 3, "指定時刻", _clockTime);
        var elapsedField = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = Padding.Empty
        };
        elapsedField.Controls.AddRange([_elapsedSeconds, new Label { Text = "秒", AutoSize = true, Anchor = AnchorStyles.None }]);
        var elapsedLabel = AddRow(root, 4, "経過時間", elapsedField);
        var sourceLabel = AddRow(root, 5, "条件の音源", _sourceSoundCombo);
        AddRow(root, 6, "アクション", _actionCombo);
        AddRow(root, 7, "対象音源・グループ", _targetSoundCombo);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8, 4, 8, 8),
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false
        };
        var okButton = new Button { Text = "OK", AutoSize = true, MinimumSize = new Size(90, 32) };
        var cancelButton = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(90, 32) };
        okButton.Click += (_, _) => SaveAndClose();
        buttons.Controls.Add(okButton);
        buttons.Controls.Add(cancelButton);
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(root);
        Controls.Add(scroll);
        Controls.Add(buttons);
        AcceptButton = okButton;
        CancelButton = cancelButton;

        void UpdateAcceptButton()
        {
            okButton.Enabled = _typeCombo.SelectedItem is TriggerType type
                && _actionCombo.SelectedItem is TriggerAction
                && _targetSoundCombo.SelectedItem is TargetItem { Missing: false }
                && (type is not (TriggerType.SoundEnded or TriggerType.SoundElapsed)
                    || _sourceSoundCombo.SelectedItem is SoundItem { Missing: false });
        }
        void FitContent()
        {
            root.PerformLayout();
            var frame = Height - ClientSize.Height;
            var height = Math.Min(root.Height + buttons.Height, Screen.FromControl(this).WorkingArea.Height - frame);
            ClientSize = new Size(ClientSize.Width, height);
            DpiWindowHelper.FitToWorkingArea(this);
        }

        void UpdateConditionRows()
        {
            UpdateConditionControls();
            root.SuspendLayout();
            void SetVisible(int row, Label label, Control field, bool visible)
            {
                label.Visible = field.Visible = visible;
                root.RowStyles[row].SizeType = visible ? SizeType.AutoSize : SizeType.Absolute;
                root.RowStyles[row].Height = 0;
            }
            SetVisible(3, timeLabel, _clockTime, _clockTime.Enabled);
            SetVisible(4, elapsedLabel, elapsedField, _elapsedSeconds.Enabled);
            SetVisible(5, sourceLabel, _sourceSoundCombo, _sourceSoundCombo.Enabled);
            root.ResumeLayout(true);
        }

        _typeCombo.SelectedValueChanged += (_, _) =>
        {
            UpdateConditionRows();
            UpdateAcceptButton();
            if (Visible) { FitContent(); }
        };
        Shown += (_, _) =>
        {
            if (Height > MinimumSize.Height) { FitContent(); }
        };
        _actionCombo.SelectedValueChanged += (_, _) => UpdateAcceptButton();
        _targetSoundCombo.SelectedValueChanged += (_, _) => UpdateAcceptButton();
        _sourceSoundCombo.SelectedValueChanged += (_, _) => UpdateAcceptButton();
        UpdateConditionRows();
        UpdateAcceptButton();
    }

    public TriggerDefinition Definition { get; }

    internal bool HasChanges { get; private set; }

    private void SaveAndClose()
    {
        if (_targetSoundCombo.SelectedItem is not TargetItem { Missing: false } target)
        {
            MessageBox.Show(this, "アクション対象の音源を選択してください。", "入力確認", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (_typeCombo.SelectedItem is not TriggerType type || _actionCombo.SelectedItem is not TriggerAction action)
        {
            MessageBox.Show(this, "条件と操作を選択してください。", "入力確認", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var needsSource = type is TriggerType.SoundEnded or TriggerType.SoundElapsed;
        if (needsSource && _sourceSoundCombo.SelectedItem is not SoundItem { Missing: false })
        {
            MessageBox.Show(this, "条件となる音源を選択してください。", "入力確認", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var edited = new TriggerDefinition
        {
            Id = Definition.Id,
            Enabled = _enabledCheck.Checked,
            Memo = _memoText.Text,
            TriggerType = type,
            Action = action,
            TargetSoundId = target.SoundId ?? Guid.Empty,
            TargetGroup = target.Group ?? string.Empty,
            Parameters = new TriggerParameters
            {
                ExtensionData = Definition.Parameters.ExtensionData,
                ClockTime = type == TriggerType.ClockTime ? TimeOnly.FromDateTime(_clockTime.Value) : null,
                Elapsed = type is TriggerType.StopwatchElapsed or TriggerType.SoundElapsed
                    ? TimeSpan.FromSeconds((double)_elapsedSeconds.Value)
                    : null,
                SourceSoundId = needsSource && _sourceSoundCombo.SelectedItem is SoundItem source
                    ? source.Id
                    : null
            }
        };
        if (edited.Enabled && _enableRules.GetProblem(edited, _otherTriggers) is { } problem)
        {
            MessageBox.Show(this, problem, "イベントを有効にできません", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        HasChanges = edited.Enabled != Definition.Enabled || edited.Memo != Definition.Memo
            || edited.TriggerType != Definition.TriggerType || edited.Action != Definition.Action
            || edited.TargetSoundId != Definition.TargetSoundId || edited.TargetGroup != Definition.TargetGroup
            || Definition.TargetGroupOnHold
            || edited.Parameters.ClockTime != Definition.Parameters.ClockTime
            || edited.Parameters.Elapsed != Definition.Parameters.Elapsed
            || edited.Parameters.SourceSoundId != Definition.Parameters.SourceSoundId;
        if (HasChanges)
        {
            Definition.Enabled = edited.Enabled;
            Definition.Memo = edited.Memo;
            Definition.TriggerType = edited.TriggerType;
            Definition.Action = edited.Action;
            Definition.TargetSoundId = edited.TargetSoundId;
            Definition.TargetGroup = edited.TargetGroup;
            Definition.TargetGroupOnHold = false;
            Definition.Parameters = edited.Parameters;
        }
        DialogResult = DialogResult.OK;
        Close();
    }

    private void UpdateConditionControls()
    {
        if (_typeCombo.SelectedItem is not TriggerType type)
        {
            _clockTime.Enabled = false;
            _elapsedSeconds.Enabled = false;
            _sourceSoundCombo.Enabled = false;
            return;
        }

        _clockTime.Enabled = type == TriggerType.ClockTime;
        _elapsedSeconds.Enabled = type is TriggerType.StopwatchElapsed or TriggerType.SoundElapsed;
        _sourceSoundCombo.Enabled = type is TriggerType.SoundEnded or TriggerType.SoundElapsed;
    }

    private static ComboBox CreateEnumCombo<TEnum>(TEnum selected)
        where TEnum : struct, Enum
    {
        var values = Enum.GetValues<TEnum>();
        var combo = new ComboBox
        {
            FormattingEnabled = true,
            DropDownStyle = ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill
        };
        combo.Items.AddRange(values.Cast<object>().ToArray());
        combo.SelectedItem = selected;
        if (combo.SelectedIndex < 0)
        {
            combo.Items.Insert(0, "不明な設定。選び直してください");
            combo.SelectedIndex = 0;
        }

        combo.Format += (_, eventArgs) => eventArgs.Value = DisplayEnum(eventArgs.ListItem);
        return combo;
    }

    private static string DisplayEnum(object? value) => value switch
    {
        TriggerType.ClockTime => "指定時刻",
        TriggerType.StopwatchElapsed => "ストップウォッチ経過時間",
        TriggerType.SoundEnded => "音源の再生終了",
        TriggerType.SoundElapsed => "音源の再生経過時間",
        TriggerAction.Play => "再生",
        TriggerAction.Stop => "停止",
        TriggerAction.Pause => "一時停止",
        _ => value?.ToString() ?? string.Empty
    };

    private static ComboBox CreateSoundCombo(IReadOnlyList<SoundItem> sounds, Guid? selectedId)
    {
        var combo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill,
            DisplayMember = nameof(SoundItem.DisplayName)
        };
        combo.Items.AddRange(sounds.Cast<object>().ToArray());
        if (selectedId is { } id)
        {
            combo.SelectedItem = sounds.FirstOrDefault(sound => sound.Id == id);
            if (combo.SelectedIndex < 0)
            {
                var missing = new SoundItem(id, "不明な音源", Missing: true);
                combo.Items.Add(missing);
                combo.SelectedItem = missing;
            }
        }

        if (combo.SelectedIndex < 0)
        {
            var unselected = new SoundItem(Guid.Empty, "条件の音源を選んでください", Missing: true);
            combo.Items.Insert(0, unselected);
            combo.SelectedItem = unselected;
        }

        return combo;
    }

    private static ComboBox CreateTargetCombo(
        IReadOnlyList<TargetItem> targets,
        Guid selectedSoundId,
        string selectedGroup)
    {
        var combo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill,
            DisplayMember = nameof(TargetItem.DisplayName)
        };
        combo.Items.AddRange(targets.Cast<object>().ToArray());
        combo.SelectedItem = !string.IsNullOrWhiteSpace(selectedGroup)
            ? targets.FirstOrDefault(target => string.Equals(target.Group, selectedGroup, StringComparison.OrdinalIgnoreCase))
            : targets.FirstOrDefault(target => target.SoundId == selectedSoundId);
        if (combo.SelectedIndex < 0 && (selectedSoundId != Guid.Empty || !string.IsNullOrWhiteSpace(selectedGroup)))
        {
            var missing = new TargetItem(selectedSoundId, selectedGroup,
                !string.IsNullOrWhiteSpace(selectedGroup) ? $"不明なグループ: {selectedGroup}" : $"不明な音源: {selectedSoundId}",
                Missing: true);
            combo.Items.Add(missing);
            combo.SelectedItem = missing;
        }
        if (combo.SelectedIndex < 0)
        {
            var unselected = new TargetItem(null, null, "対象を選んでください", Missing: true);
            combo.Items.Insert(0, unselected);
            combo.SelectedItem = unselected;
        }

        return combo;
    }

    internal static Dictionary<Guid, string> BuildSoundNames(IReadOnlyList<SoundDefinition> sounds)
    {
        var names = new Dictionary<Guid, string>();
        foreach (var group in sounds.GroupBy(sound => sound.Name, StringComparer.OrdinalIgnoreCase))
        {
            var items = group.ToArray();
            if (items.Length == 1)
            {
                names[items[0].Id] = items[0].Name;
                continue;
            }
            foreach (var sound in items)
            {
                var label = $"{sound.Name} — {sound.Group} / {Path.GetFileName(sound.File)}";
                names[sound.Id] = $"{label} [{sound.Id.ToString()[..8]}]";
            }
        }
        return names;
    }

    private static Label AddRow(TableLayoutPanel root, int row, string text, Control control)
    {
        var label = new Label
        {
            Text = text,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(3, 4, 12, 4)
        };
        control.Margin = new Padding(control.Margin.Left, 4, control.Margin.Right, 4);
        root.Controls.Add(label, 0, row);
        root.Controls.Add(control, 1, row);
        return label;
    }

    private sealed record SoundItem(Guid Id, string Name, bool Missing = false)
    {
        public string DisplayName => Name;
    }

    private sealed record TargetItem(Guid? SoundId, string? Group, string DisplayName, bool Missing = false);
}
