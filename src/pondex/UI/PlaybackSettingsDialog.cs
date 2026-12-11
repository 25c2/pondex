using System.ComponentModel;
using pondex.Project;

namespace pondex.UI;

public sealed class PlaybackSettingsDialog : Form
{
    private readonly NumericUpDown _speed;
    private readonly NumericUpDown _pitch;
    private readonly NumericUpDown _pan;
    private readonly CheckBox _allowVolumeBoost;
    private bool _resetting;

    public PlaybackSettingsDialog(SoundDefinition sound)
    {
        Text = $"再生中の調整 — {sound.Name}";
        ClientSize = new Size(650, 250);
        MinimumSize = new Size(480, 220);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = true;
        DpiWindowHelper.Attach(this);
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(16, 12, 16, 4),
            ColumnCount = 3,
            RowCount = 5
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (var row = 0; row < root.RowCount; row++)
        {
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }
        _speed = AddValue(root, 0, "再生速度（倍）", 0.5m, 2m, (decimal)sound.Speed, 2, 1);
        _pitch = AddValue(root, 1, "音程補正 Pitch（倍）", 0.5m, 2m, (decimal)sound.Pitch, 2, 1);
        _pan = AddValue(root, 2, "Pan（左 −100 ～ 右 +100）", -100, 100, (decimal)(sound.Pan * 100), 0, 0);
        _allowVolumeBoost = new CheckBox
        {
            Text = "この音源を200%まで増幅する",
            AutoSize = true,
            Checked = sound.AllowVolumeBoost,
            Anchor = AnchorStyles.Left
        };
        root.Controls.Add(_allowVolumeBoost, 0, 3);
        root.SetColumnSpan(_allowVolumeBoost, 3);
        var boostExplanation = new Label
        {
            Text = "オフにすると、100%を超えた音量は100%に戻ります。音が割れるときは音量を下げてください。",
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = new Padding(3, 6, 3, 3)
        };
        root.Controls.Add(boostExplanation, 0, 4);
        root.SetColumnSpan(boostExplanation, 3);
        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(12, 2, 12, 8),
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false
        };
        var reset = new Button { Text = "標準に戻す", AutoSize = true, MinimumSize = new Size(140, 32) };
        var close = new Button { Text = "閉じる", DialogResult = DialogResult.OK, AutoSize = true, MinimumSize = new Size(110, 32) };
        close.Click += (_, _) => Close();
        reset.Click += (_, _) => ResetValues();
        footer.Controls.Add(close);
        footer.Controls.Add(reset);
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(root);
        Controls.Add(scroll);
        Controls.Add(footer);
        CancelButton = close;
        void FitExplanation()
        {
            var width = Math.Max(1, scroll.ClientSize.Width - root.Padding.Horizontal - boostExplanation.Margin.Horizontal);
            boostExplanation.MaximumSize = new Size(width, 0);
        }

        scroll.ClientSizeChanged += (_, _) => FitExplanation();
        Shown += (_, _) =>
        {
            FitExplanation();
            root.PerformLayout();
            var frame = Height - ClientSize.Height;
            ClientSize = new Size(ClientSize.Width, Math.Min(root.Height + footer.Height,
                Screen.FromControl(this).WorkingArea.Height - frame));
            DpiWindowHelper.FitToWorkingArea(this);
        };
        _speed.ValueChanged += (_, _) => NotifySettingsChanged();
        _pitch.ValueChanged += (_, _) => NotifySettingsChanged();
        _pan.ValueChanged += (_, _) => NotifySettingsChanged();
        _allowVolumeBoost.CheckedChanged += (_, _) => NotifySettingsChanged();
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal MainForm? ShortcutHost { get; init; }

    public event EventHandler? SettingsChanged;

    public bool AllowVolumeBoost => _allowVolumeBoost.Checked;

    public float Speed => (float)_speed.Value;

    public float Pitch => (float)_pitch.Value;

    public float Pan => (float)_pan.Value / 100;

    public void UpdateValues(SoundDefinition sound)
    {
        _resetting = true;
        try
        {
            _speed.Value = (decimal)Math.Clamp(sound.Speed, 0.5f, 2f);
            _pitch.Value = (decimal)Math.Clamp(sound.Pitch, 0.5f, 2f);
            _pan.Value = (decimal)Math.Clamp(sound.Pan * 100, -100, 100);
            _allowVolumeBoost.Checked = sound.AllowVolumeBoost;
        }
        finally { _resetting = false; }
    }

    private void ResetValues()
    {
        var changed = _speed.Value != 1 || _pitch.Value != 1 || _pan.Value != 0 || _allowVolumeBoost.Checked;
        _resetting = true;
        try
        {
            _speed.Value = 1;
            _pitch.Value = 1;
            _pan.Value = 0;
            _allowVolumeBoost.Checked = false;
        }
        finally
        {
            _resetting = false;
        }

        if (changed)
        {
            NotifySettingsChanged();
        }
    }

    private void NotifySettingsChanged()
    {
        if (!_resetting)
        {
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static CompactNumericUpDown AddValue(TableLayoutPanel root, int row, string caption,
        decimal minimum, decimal maximum, decimal value, int decimals, decimal defaultValue)
    {
        root.Controls.Add(new Label { Text = caption, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        var scale = decimals == 0 ? 1 : 100;
        var initialValue = Math.Clamp(value, minimum, maximum);
        var slider = new TrackBar
        {
            Minimum = (int)(minimum * scale),
            Maximum = (int)(maximum * scale),
            Value = (int)decimal.Round(initialValue * scale),
            SmallChange = 1,
            LargeChange = 10,
            TickStyle = TickStyle.None,
            AutoSize = false,
            Height = 31,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            AccessibleName = caption + " スライダー"
        };
        var control = new CompactNumericUpDown
        {
            Minimum = minimum,
            Maximum = maximum,
            Value = initialValue,
            DecimalPlaces = decimals,
            Increment = decimals == 0 ? 1 : 0.01m,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            MinimumSize = new Size(88, 0),
            TextAlign = HorizontalAlignment.Right,
            AccessibleName = caption + " 数値"
        };
        var updatingSlider = false;
        slider.ValueChanged += (_, _) =>
        {
            if (!updatingSlider) { control.Value = (decimal)slider.Value / scale; }
        };
        control.ValueChanged += (_, _) =>
        {
            var position = (int)decimal.Round(control.Value * scale);
            if (slider.Value != position)
            {
                updatingSlider = true;
                try { slider.Value = position; }
                finally { updatingSlider = false; }
            }
        };
        slider.MouseDown += (_, args) =>
        {
            if (args.Button == MouseButtons.Right)
            {
                control.Value = defaultValue;
            }
        };
        root.Controls.Add(slider, 1, row);
        root.Controls.Add(control, 2, row);
        return control;
    }
}
