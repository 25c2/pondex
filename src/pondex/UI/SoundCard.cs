using System.Globalization;
using pondex.Audio;
using pondex.Input;
using pondex.Project;

namespace pondex.UI;

public sealed class SoundCard : UserControl
{
    private const int DefaultCollapsedHeight = 144;
    private static readonly SemaphoreSlim LoopProbeSlots = new(2);
    private const int VolumeRowHeight = 40;
    private readonly CardContent _content;
    private readonly Label _stateLabel;
    private readonly Label _nameLabel;
    private readonly Label _summaryLabel;
    private readonly Button _pauseButton;
    private readonly Button _detailsButton;
    private readonly TrackBar _volumeTrack;
    private readonly NumericUpDown _volumeValue;
    private readonly Panel _detailsPanel;
    private readonly FlowLayoutPanel _detailsContent;
    private TextBox _keyText = null!;
    private TextBox _groupText = null!;
    private TextBox _nameText = null!;
    private TextBox _fileText = null!;
    private NumericUpDown _panValue = null!;
    private NumericUpDown _pitchValue = null!;
    private CheckBox _loopCheck = null!;
    private CompactNumericUpDown _loopStart = null!;
    private CheckBox _fadeInCheck = null!;
    private NumericUpDown _fadeInValue = null!;
    private CheckBox _fadeOutCheck = null!;
    private NumericUpDown _fadeOutValue = null!;
    private readonly Dictionary<Control, object> _editSnapshots = [];
    private ToolTip? _fileTip;
    private PlaybackState _state;
    private bool _suppressVolumeChanged;
    private bool _normalizingKey;
    private bool _loopSecondsEdited;
    private bool _darkMode;
    private string _committedGroup;
    private string _committedKey;
    private bool _updatingPlaybackSettings;
    private bool _detailsCreated;
    private PlaybackSettingsDialog? _playbackDialog;
    private bool _updatingHeight;
    private int _collapsedHeight = DefaultCollapsedHeight;
    private bool _editingLocked;
    private readonly Func<string> _resolveSoundPath;
    private Label? _legacyLoopLabel;
    private CancellationTokenSource? _loopProbe;

    internal bool DetailsCreated => _detailsCreated;
    internal Task LoopDisplayTask { get; private set; } = Task.CompletedTask;

    public SoundCard(SoundDefinition sound, Func<string>? resolveSoundPath = null)
    {
        Sound = sound;
        _resolveSoundPath = resolveSoundPath ?? (() => Sound.File);
        _committedGroup = sound.Group;
        _committedKey = sound.Key;
        sound.FadeIn.Value = NormalizeFadeValue(sound.FadeIn);
        sound.FadeOut.Value = NormalizeFadeValue(sound.FadeOut);
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;
        BorderStyle = BorderStyle.FixedSingle;
        BackColor = Color.FromArgb(245, 245, 245);
        Tag = UiTheme.ElevatedSurfaceRole;
        Margin = new Padding(6);
        MinimumSize = new Size(320, _collapsedHeight);
        Height = _collapsedHeight;

        var root = _content = new CardContent
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 4,
            Padding = new Padding(8)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, VolumeRowHeight));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _nameLabel = new Label
        {
            Text = sound.Name,
            Dock = DockStyle.Fill,
            AutoEllipsis = true,
            Font = UiTheme.RoleFont(10, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        };
        _stateLabel = new Label
        {
            Text = "停止中",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            BorderStyle = BorderStyle.FixedSingle
        };
        _summaryLabel = new Label
        {
            Text = SummaryText(),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true
        };
        var playButton = CreateButton("▶ 再生", Color.FromArgb(215, 245, 215));
        playButton.Name = "playSoundButton";
        var stopButton = CreateButton("■ 停止", Color.FromArgb(255, 225, 225));
        _pauseButton = CreateButton("Ⅱ 一時停止", Color.FromArgb(255, 245, 205));
        _detailsButton = CreateButton("詳細 ▼", SystemColors.Control);
        void UpdateAccessibleNames()
        {
            playButton.AccessibleName = $"{_nameLabel.Text}を再生";
            stopButton.AccessibleName = $"{_nameLabel.Text}を停止";
        }
        _nameLabel.TextChanged += (_, _) => UpdateAccessibleNames();
        UpdateAccessibleNames();
        playButton.Tag = UiTheme.SuccessButtonRole;
        stopButton.Tag = UiTheme.StopButtonRole;
        _pauseButton.Tag = UiTheme.WarningButtonRole;

        _volumeTrack = new TrackBar
        {
            Minimum = 0,
            Maximum = ProjectLimits.GetMaxVolumePercent(sound),
            TickFrequency = 10,
            TickStyle = TickStyle.None,
            Value = ProjectLimits.ToVolumePercent(sound.Volume, ProjectLimits.GetMaxVolume(sound)),
            Dock = DockStyle.Fill
        };
        _volumeValue = new CompactNumericUpDown
        {
            IsVolumePercent = true,
            Minimum = 0,
            Maximum = ProjectLimits.GetMaxVolumePercent(sound),
            DecimalPlaces = ProjectLimits.VolumePercentDecimalPlaces,
            Increment = 1,
            Value = ProjectLimits.ToVolumeEditorPercent(sound.Volume, ProjectLimits.GetMaxVolume(sound)),
            Dock = DockStyle.Fill,
            TextAlign = HorizontalAlignment.Right,
            Margin = new Padding(3, 5, 0, 5)
        };
        var volumePanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1 };
        volumePanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        volumePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute));
        volumePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        volumePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute));
        volumePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute));
        var volumeLabel = new Label { Text = "音量", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
        var volumeUnit = new Label { Text = "%", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        volumePanel.Controls.Add(volumeLabel, 0, 0);
        volumePanel.Controls.Add(_volumeTrack, 1, 0);
        volumePanel.Controls.Add(_volumeValue, 2, 0);
        volumePanel.Controls.Add(volumeUnit, 3, 0);
        void FitVolumeInput()
        {
            static int LabelWidth(Label label) =>
                TextRenderer.MeasureText(label.Text, label.Font, Size.Empty, TextFormatFlags.SingleLine).Width + label.Margin.Horizontal;
            volumePanel.ColumnStyles[0].Width = Math.Max(volumeLabel.LogicalToDeviceUnits(48), LabelWidth(volumeLabel));
            volumePanel.ColumnStyles[3].Width = LabelWidth(volumeUnit);
            var sample = 888.88888m.ToString(CultureInfo.CurrentCulture);
            var valueWidth = TextRenderer.MeasureText(sample, _volumeValue.Font, Size.Empty, TextFormatFlags.SingleLine).Width;
            var spinner = _volumeValue.Controls.Cast<Control>().Where(child => child is not TextBoxBase)
                .Select(child => child.Width).DefaultIfEmpty().Max();
            volumePanel.ColumnStyles[2].Width = valueWidth + Math.Max(spinner, _volumeValue.LogicalToDeviceUnits(20))
                + _volumeValue.Margin.Horizontal + _volumeValue.LogicalToDeviceUnits(10);

            var volumeHeight = _volumeValue.PreferredHeight + _volumeValue.Margin.Vertical + volumePanel.Margin.Vertical;
            root.RowStyles[2].Height = Math.Max(_volumeValue.LogicalToDeviceUnits(VolumeRowHeight), volumeHeight);
            var contentHeight = (int)Math.Ceiling(root.RowStyles[0].Height + root.RowStyles[1].Height + root.RowStyles[2].Height)
                + root.Padding.Vertical;
            _collapsedHeight = Math.Max(_volumeValue.LogicalToDeviceUnits(DefaultCollapsedHeight), Height - ClientSize.Height + contentHeight);
            MinimumSize = new Size(MinimumSize.Width, _collapsedHeight);
            UpdatePreferredHeight();
        }

        root.Controls.Add(_nameLabel, 0, 0);
        root.SetColumnSpan(_nameLabel, 2);
        root.Controls.Add(_summaryLabel, 2, 0);
        root.Controls.Add(_stateLabel, 3, 0);
        root.Controls.Add(playButton, 0, 1);
        root.Controls.Add(stopButton, 1, 1);
        root.Controls.Add(_pauseButton, 2, 1);
        root.Controls.Add(_detailsButton, 3, 1);
        root.Controls.Add(volumePanel, 0, 2);
        root.SetColumnSpan(volumePanel, 4);

        _detailsPanel = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty,
            Visible = false
        };
        _detailsContent = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Padding = new Padding(4)
        };
        _detailsPanel.Controls.Add(_detailsContent);
        root.Controls.Add(_detailsPanel, 0, 3);
        root.SetColumnSpan(_detailsPanel, 4);

        Controls.Add(root);
        volumeLabel.FontChanged += (_, _) => FitVolumeInput();
        volumeUnit.FontChanged += (_, _) => FitVolumeInput();
        _volumeValue.FontChanged += (_, _) => FitVolumeInput();
        _volumeValue.DpiChangedAfterParent += (_, _) => FitVolumeInput();
        FitVolumeInput();

        playButton.Click += (_, _) =>
        {
            CommitLoopStartInput();
            PlayRequested?.Invoke(this, EventArgs.Empty);
        };
        stopButton.Click += (_, _) => StopRequested?.Invoke(this, EventArgs.Empty);
        _pauseButton.Click += (_, _) =>
        {
            if (_state == PlaybackState.Paused)
            {
                ResumeRequested?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                PauseRequested?.Invoke(this, EventArgs.Empty);
            }
        };
        Disposed += (_, _) => _playbackDialog?.Dispose();
        _detailsButton.Click += (_, _) =>
        {
            EnsureDetailsCreated();
            ToggleDetails();
            DetailsToggled?.Invoke(this, EventArgs.Empty);
        };
        var lastDetailsWidth = ClientSize.Width;
        SizeChanged += (_, _) =>
        {
            if (lastDetailsWidth == ClientSize.Width) { return; }
            lastDetailsWidth = ClientSize.Width;
            if (_detailsPanel.Visible)
            {
                UpdatePreferredHeight();
            }
        };
        _volumeTrack.ValueChanged += (_, _) => EditVolume(_volumeTrack.Value / 100f);
        _volumeValue.ValueChanged += (_, _) => EditVolume((float)(_volumeValue.Value / 100));
        _volumeTrack.MouseUp += (_, eventArgs) =>
        {
            if (_editingLocked || eventArgs.Button != MouseButtons.Right)
            {
                return;
            }

            var availableWidth = Math.Max(1, _volumeTrack.ClientSize.Width - 1);
            var targetPercent = Math.Clamp(
                (int)Math.Round(eventArgs.X * (double)_volumeTrack.Maximum / availableWidth),
                _volumeTrack.Minimum,
                _volumeTrack.Maximum);
            Sound.Volume = targetPercent / 100f;
            UpdateVolumeRange();
            var seconds = Sound.FadeOut.Enabled ? Sound.FadeOut.Value : 0;
            if (seconds > 0)
            {
                VolumeFadeRequested?.Invoke(
                    this,
                    new VolumeFadeRequestedEventArgs(Sound.Volume, TimeSpan.FromSeconds(seconds)));
            }
            else
            {
                DefinitionChanged?.Invoke(this, EventArgs.Empty);
            }
        };
        VolumeContextMenu.Attach(_volumeValue);
        RegisterEditor(_volumeValue);
        RegisterBackgroundFocusTargets(this);

        UpdateSummary();
        _pauseButton.SizeChanged += (_, _) => FitPauseButtonText();
        _pauseButton.FontChanged += (_, _) => FitPauseButtonText();
        UpdateState(PlaybackState.Stopped);
    }

    // Keep the outer card in the flow and keep the same editors, event handlers,
    // keyboard order and expansion state even when their HWNDs are not needed.
    private sealed class CardContent : TableLayoutPanel
    {
        internal void ReleaseWindows()
        {
            Visible = false;
            DestroyHandle();
        }
    }

    internal int FlowTop { get; private set; }

    protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
    {
        // Native child positions saturate at +/-32767. Remember the flow engine's
        // logical row before Win32 clips it, including rows with expanded cards.
        if (specified == BoundsSpecified.None && Parent is ThemedFlowLayoutPanel list)
        {
            FlowTop = y - list.AutoScrollPosition.Y;
            // A long list can request the same clipped native position on
            // every flow pass. Keep the logical row above for ScrollToControl.
            if (y > short.MaxValue && IsHandleCreated && Top == short.MaxValue
                && x == Left && width == Width && height == Height)
            {
                return;
            }
        }
        base.SetBoundsCore(x, y, width, height, specified);
    }

    internal void DeferContent() => _content.Visible = false;

    internal void ApplyListWidth(int width)
    {
        // SizeChanged recalculates the expanded fields and the card height.
        // Lay out the table once both dimensions are final.
        if (!_detailsPanel.Visible) { Width = width; return; }
        _content.SuspendLayout();
        try { Width = width; }
        finally { _content.ResumeLayout(true); }
    }

    internal void UpdateViewport(Rectangle viewport, bool keepReady)
    {
        if (IsDisposed || Disposing || !IsHandleCreated) { return; }
        if (keepReady || Bounds.IntersectsWith(viewport) || ContainsFocus)
        {
            ShowContent();
        }
        else if (_content.IsHandleCreated && _playbackDialog is null && !HasPendingInput())
        {
            _content.ReleaseWindows();
        }
    }

    private bool HasPendingInput() =>
        _volumeValue is CompactNumericUpDown { HasUncommittedText: true }
        || (_detailsCreated && (_keyText.Text != _committedKey || _groupText.Text != _committedGroup
            || _nameText.Text != Sound.Name || _loopStart.HasUncommittedText
            || _panValue is CompactNumericUpDown { HasUncommittedText: true }
            || _pitchValue is CompactNumericUpDown { HasUncommittedText: true }
            || _fadeInValue is CompactNumericUpDown { HasUncommittedText: true }
            || _fadeOutValue is CompactNumericUpDown { HasUncommittedText: true }));

    private void ShowContent()
    {
        if (_content.Visible) { return; }
        _content.Visible = true;
        if (_detailsPanel.Visible) { UpdatePreferredHeight(); }
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        if (Parent is ThemedFlowLayoutPanel list) { list.QueueViewportUpdate(); }
    }

    protected override void OnEnter(EventArgs e)
    {
        ShowContent();
        base.OnEnter(e);
    }

    internal void SetEditingLocked(bool locked)
    {
        _editingLocked = locked;
        _detailsContent.Enabled = !locked;
        _volumeTrack.Enabled = !locked;
        _volumeValue.Enabled = !locked;
        if (locked) { _playbackDialog?.Dispose(); }
    }

    private void EditVolume(float volume)
    {
        if (_suppressVolumeChanged) { return; }
        if (_editingLocked)
        {
            UpdateVolumeRange();
            return;
        }

        if (Sound.Volume != volume)
        {
            Sound.Volume = volume;
            UpdateVolumeRange();
            DefinitionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void UpdateVolumeRange()
    {
        var previous = _suppressVolumeChanged;
        _suppressVolumeChanged = true;
        try
        {
            var maximum = ProjectLimits.GetMaxVolumePercent(Sound);
            _volumeTrack.Maximum = maximum;
            _volumeValue.Maximum = maximum;
            var maxGain = ProjectLimits.GetMaxVolume(Sound);
            _volumeTrack.Value = ProjectLimits.ToVolumePercent(Sound.Volume, maxGain);
            _volumeValue.Value = ProjectLimits.ToVolumeEditorPercent(Sound.Volume, maxGain);
        }
        finally { _suppressVolumeChanged = previous; }
    }

    internal void EnsureDetailsCreated()
    {
        if (_detailsCreated) { return; }
        var sound = Sound;
        _detailsContent.SuspendLayout();
        try
        {
            _nameText = new TextBox { Text = sound.Name, Width = 170, MaxLength = ProjectLimits.MaxNameLength };
            _keyText = new TextBox { Text = sound.Key, Width = 52, MaxLength = 20 };
            _groupText = new TextBox { Text = sound.Group, Width = 100, MaxLength = ProjectLimits.MaxGroupLength };
            _panValue = new CompactNumericUpDown
            {
                Minimum = -100,
                Maximum = 100,
                DecimalPlaces = 0,
                Value = (decimal)Math.Clamp(sound.Pan * 100, -100, 100),
                Width = 64
            };
            _loopCheck = new CheckBox { Text = "ループ", Checked = sound.Loop.Enabled, AutoSize = true };
            _loopStart = new CompactNumericUpDown
            {
                Minimum = 0,
                Maximum = 24 * 60 * 60,
                DecimalPlaces = 2,
                Increment = 0.10m,
                Value = (decimal)Math.Clamp(
                    Sound.Loop.StartSeconds,
                    0,
                    24 * 60 * 60),
                Width = 92
            };
            _pitchValue = new CompactNumericUpDown
            {
                Minimum = 0.50m,
                Maximum = 2.00m,
                DecimalPlaces = 2,
                Increment = 0.05m,
                Value = (decimal)Math.Clamp(sound.Pitch, 0.5f, 2.0f),
                Width = 68
            };
            _fadeInCheck = new CheckBox { Text = "Fade In", Checked = sound.FadeIn.Enabled, AutoSize = true };
            _fadeInValue = CreateFadeValue(sound.FadeIn.Value);
            _fadeOutCheck = new CheckBox { Text = "Fade Out", Checked = sound.FadeOut.Enabled, AutoSize = true };
            _fadeOutValue = CreateFadeValue(sound.FadeOut.Value);
            AddLabeled(_detailsContent, "名前", _nameText);
            AddLabeled(_detailsContent, "キー", _keyText);
            AddLabeled(_detailsContent, "グループ", _groupText);
            AddLabeled(_detailsContent, "Pan", _panValue);
            AddLabeled(_detailsContent, "Pitch", _pitchValue);
            AddToggleValue(_detailsContent, _loopCheck, "開始", _loopStart);
            AddToggleValue(_detailsContent, _fadeInCheck, null, _fadeInValue);
            AddToggleValue(_detailsContent, _fadeOutCheck, null, _fadeOutValue);
            _fileText = new TextBox
            {
                Text = sound.File,
                ReadOnly = true,
                Width = 280,
                TabStop = false
            };
            _fileText.MouseEnter += (_, _) =>
            {
                var text = _fileText.Text;
                var clipped = TextRenderer.MeasureText(text, _fileText.Font).Width > _fileText.ClientSize.Width;
                if (clipped) { _fileTip ??= new ToolTip(); }
                var tip = clipped ? text : string.Empty;
                if (_fileTip is not null && _fileTip.GetToolTip(_fileText) != tip) { _fileTip.SetToolTip(_fileText, tip); }
            };
            var filePanel = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false,
                Margin = Padding.Empty
            };
            var browseButton = new Button { Text = "参照…", AutoSize = true, MinimumSize = new Size(96, 32), Margin = new Padding(4, 0, 0, 0) };
            var deleteButton = new Button
            {
                Text = "この音源を削除…",
                AutoSize = true,
                Height = 28,
                BackColor = Color.FromArgb(255, 225, 225),
                UseVisualStyleBackColor = false,
                Margin = new Padding(8, 2, 4, 2)
            };
            deleteButton.Tag = UiTheme.StopButtonRole;
            filePanel.Controls.Add(_fileText);
            filePanel.Controls.Add(browseButton);
            AddLabeled(_detailsContent, "ファイル", filePanel);
            _detailsContent.Controls.Add(deleteButton);
            var playbackSettingsButton = new Button { Text = "再生調整…", AutoSize = true, Height = 28 };
            playbackSettingsButton.Click += (_, _) => ShowPlaybackSettings();
            _detailsContent.Controls.Add(playbackSettingsButton);

            browseButton.Click += (_, _) => { if (!_editingLocked) { FileBrowseRequested?.Invoke(this, EventArgs.Empty); } };
            deleteButton.Click += (_, _) => { if (!_editingLocked) { DeleteRequested?.Invoke(this, EventArgs.Empty); } };
            _nameText.TextChanged += (_, _) => UpdateDefinition();
            _keyText.TextChanged += (_, _) => NormalizeKeyAndUpdate();
            _keyText.Validated += (_, _) => CommitKeyInput();
            _groupText.Validated += (_, _) => CommitGroupChange();
            _panValue.ValueChanged += (_, _) => UpdateDefinition();
            _panValue.MouseDown += (_, eventArgs) =>
            {
                if (eventArgs.Button == MouseButtons.Right)
                {
                    _panValue.Value = 0;
                }
            };
            _pitchValue.ValueChanged += (_, _) => UpdateDefinition();
            _loopCheck.CheckedChanged += (_, _) => UpdateDefinition();
            _loopStart.ValueChanged += (_, _) =>
            {
                if (_updatingPlaybackSettings) { return; }
                _loopSecondsEdited = true;
                UpdateDefinition();
            };
            _fadeInCheck.CheckedChanged += (_, _) =>
            {
                SetDefaultFadeSecondsWhenEnabled(_fadeInCheck, _fadeInValue);
                UpdateDefinition();
            };
            _fadeInValue.ValueChanged += (_, _) => UpdateDefinition();
            _fadeOutCheck.CheckedChanged += (_, _) =>
            {
                SetDefaultFadeSecondsWhenEnabled(_fadeOutCheck, _fadeOutValue);
                UpdateDefinition();
            };
            _fadeOutValue.ValueChanged += (_, _) => UpdateDefinition();

            RegisterEditor(_nameText);
            RegisterEditor(_keyText);
            RegisterEditor(_groupText);
            RegisterEditor(_panValue);
            RegisterEditor(_pitchValue);
            RegisterEditor(_loopStart);
            RegisterEditor(_fadeInValue);
            RegisterEditor(_fadeOutValue);

            RegisterBackgroundFocusTargets(_detailsContent);
            _detailsCreated = true;
            UiTheme.Apply(_detailsPanel, _darkMode);
            StartLoopDisplayProbe();
        }
        finally
        {
            _detailsContent.ResumeLayout(true);
        }
    }

    public SoundDefinition Sound { get; }

    public event EventHandler? PlayRequested;

    public event EventHandler? StopRequested;

    public event EventHandler? PauseRequested;

    public event EventHandler? ResumeRequested;

    public event EventHandler? DefinitionChanged;

    internal event EventHandler? DetailsToggled;

    public event EventHandler? FileBrowseRequested;

    public event EventHandler? DeleteRequested;

    public event EventHandler? InvalidKeyRejected;

    public event EventHandler<VolumeFadeRequestedEventArgs>? VolumeFadeRequested;


    public event EventHandler<GroupChangedEventArgs>? GroupChangeCommitted;

    internal void ApplyDarkMode(bool darkMode)
    {
        _darkMode = darkMode;
        UiTheme.Apply(this, darkMode);
        if (_playbackDialog is { IsDisposed: false }) { UiTheme.Apply(_playbackDialog, darkMode); }
        UpdateState(_state);
    }

    public void UpdateState(PlaybackState state)
    {
        _state = state;
        (_stateLabel.Text, _stateLabel.BackColor) = state switch
        {
            PlaybackState.CheckingOutput => ("出力確認中", _darkMode ? Color.FromArgb(45, 78, 105) : Color.LightSkyBlue),
            PlaybackState.Preparing => ("準備中", _darkMode ? Color.FromArgb(45, 78, 105) : Color.LightSkyBlue),
            PlaybackState.Missing => ("音源なし", _darkMode ? Color.FromArgb(113, 49, 54) : Color.MistyRose),
            PlaybackState.Failed => ("再生失敗", _darkMode ? Color.FromArgb(113, 49, 54) : Color.MistyRose),
            PlaybackState.Playing => ("再生中", _darkMode ? Color.FromArgb(42, 91, 59) : Color.LightGreen),
            PlaybackState.Paused => ("一時停止", _darkMode ? Color.FromArgb(105, 86, 38) : Color.Khaki),
            PlaybackState.Fading => ("フェード中", _darkMode ? Color.FromArgb(45, 78, 105) : Color.LightSkyBlue),
            _ => ("停止中", _darkMode ? Color.FromArgb(58, 62, 67) : SystemColors.Control)
        };
        _stateLabel.ForeColor = _darkMode ? Color.FromArgb(238, 240, 242) : SystemColors.ControlText;
        _stateLabel.AccessibleDescription = state is PlaybackState.Missing or PlaybackState.Failed
            ? "失敗の詳細はログを確認してください。" : null;
        FitPauseButtonText();
    }

    private void FitPauseButtonText()
    {
        var pauseTextWidth = TextRenderer.MeasureText("Ⅱ 一時停止", _pauseButton.Font).Width
            + _pauseButton.Padding.Horizontal + 10 * DeviceDpi / 96;
        _pauseButton.AccessibleName = $"{Sound.Name}を{(_state == PlaybackState.Paused ? "再開" : "一時停止")}";
        _pauseButton.Text = _state == PlaybackState.Paused ? "▶ 再開"
            : (_pauseButton.ClientSize.Width < pauseTextWidth ? "Ⅱ 休止" : "Ⅱ 一時停止");
        _pauseButton.AccessibleDescription = _state is PlaybackState.CheckingOutput or PlaybackState.Preparing
            ? "保留中の再生を取り消す" : null;
    }

    internal void EndEditing() => _detailsButton.Focus();

    internal void UpdateFilePath(string path)
    {
        if (_detailsCreated)
        {
            _fileText.Text = path;
            StartLoopDisplayProbe();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _loopProbe?.Cancel();
            _fileTip?.Dispose();
        }

        base.Dispose(disposing);
    }

    private static Button CreateButton(string text, Color color) => new()
    {
        Text = text,
        Dock = DockStyle.Fill,
        BackColor = color,
        UseVisualStyleBackColor = false,
        Margin = new Padding(4),
        Font = UiTheme.RoleFont(10F, FontStyle.Bold)
    };

    private static void AddLabeled(FlowLayoutPanel panel, string text, Control control) =>
        AddDetailField(panel, DetailLabel(text), control);

    private static void AddToggleValue(FlowLayoutPanel panel, CheckBox toggle, string? caption, Control valueControl)
    {
        if (caption is null)
        {
            AddDetailField(panel, toggle, valueControl, DetailLabel("秒"));
        }
        else
        {
            AddDetailField(panel, toggle, DetailLabel(caption), valueControl, DetailLabel("秒"));
        }
    }

    private static Label DetailLabel(string text) =>
        new() { Text = text, AutoSize = true, Margin = new Padding(3, 0, 2, 0) };

    private static void AddDetailField(FlowLayoutPanel panel, params Control[] controls)
    {
        var field = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = controls.Length,
            RowCount = 1,
            Margin = new Padding(4, 2, 4, 2)
        };
        foreach (var control in controls)
        {
            control.Anchor = AnchorStyles.Left;
            field.Controls.Add(control);
        }

        panel.Controls.Add(field);
    }

    private static CompactNumericUpDown CreateFadeValue(float value) => new()
    {
        Minimum = 0,
        Maximum = 60,
        DecimalPlaces = 2,
        Increment = 0.10m,
        Value = (decimal)Math.Clamp(value, 0, 60),
        Width = 70
    };

    private static float NormalizeFadeValue(FadeSettings settings) =>
        settings.Enabled && settings.Value <= 0 ? 1.0f : Math.Clamp(settings.Value, 0, 60);

    private static void SetDefaultFadeSecondsWhenEnabled(CheckBox toggle, NumericUpDown value)
    {
        if (toggle.Checked && value.Value <= 0)
        {
            value.Value = 1.00m;
        }
    }

    private void RegisterEditor(Control editor)
    {
        editor.Enter += (_, _) => _editSnapshots[editor] = GetEditorValue(editor);
        editor.KeyDown += OnEditorKeyDown;
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs eventArgs)
    {
        if (sender is not Control editor || eventArgs.KeyCode is not (Keys.Enter or Keys.Escape))
        {
            return;
        }

        if (eventArgs.KeyCode == Keys.Escape && _editSnapshots.TryGetValue(editor, out var value))
        {
            SetEditorValue(editor, value);
            UpdateDefinition();
        }

        eventArgs.Handled = true;
        eventArgs.SuppressKeyPress = true;
        _detailsButton.Focus();
    }

    private void RegisterBackgroundFocusTargets(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            if (child is not TextBoxBase and not NumericUpDown and not ComboBox
                and not Button and not CheckBox and not TrackBar)
            {
                child.MouseDown += (_, _) => _detailsButton.Focus();
            }

            RegisterBackgroundFocusTargets(child);
        }
    }

    private static object GetEditorValue(Control editor) => editor switch
    {
        TextBoxBase textBox => textBox.Text,
        NumericUpDown numeric => numeric.Value,
        _ => throw new InvalidOperationException($"未対応の編集コントロールです: {editor.GetType().Name}")
    };

    private static void SetEditorValue(Control editor, object value)
    {
        switch (editor)
        {
            case TextBoxBase textBox:
                textBox.Text = (string)value;
                break;
            case NumericUpDown numeric:
                numeric.Value = (decimal)value;
                break;
            default:
                throw new InvalidOperationException($"未対応の編集コントロールです: {editor.GetType().Name}");
        }
    }

    private void ToggleDetails()
    {
        // Showing the editors creates their native windows. Keep each child
        // from resizing both auto-sized parents while the row is incomplete.
        _content.SuspendLayout();
        _detailsPanel.SuspendLayout();
        try
        {
            _detailsContent.SuspendLayout();
            try { _detailsPanel.Visible = !_detailsPanel.Visible; }
            finally { _detailsContent.ResumeLayout(false); }
            _detailsButton.Text = _detailsPanel.Visible ? "詳細 ▲" : "詳細 ▼";
            UpdatePreferredHeight();
        }
        finally
        {
            _detailsPanel.ResumeLayout(true);
            _content.ResumeLayout(true);
        }
    }

    private void UpdatePreferredHeight()
    {
        if (_updatingHeight) { return; }
        _updatingHeight = true;
        try
        {
            if (!_detailsPanel.Visible)
            {
                if (Height != _collapsedHeight)
                {
                    Height = _collapsedHeight;
                }

                return;
            }

            var availableWidth = Math.Max(1, ClientSize.Width - 24);
            // File + browse must fit as a single field even in a three-column card.
            var fileField = _fileText.Parent!.Parent!;
            var otherWidth = fileField.GetPreferredSize(Size.Empty).Width - _fileText.Width;
            _detailsContent.SuspendLayout();
            try
            {
                _fileText.Width = Math.Max(40, availableWidth - _detailsContent.Padding.Horizontal
                    - fileField.Margin.Horizontal - otherWidth);
                _detailsContent.MaximumSize = new Size(availableWidth, 0);
                _detailsContent.Width = availableWidth;
            }
            finally { _detailsContent.ResumeLayout(false); }
            _detailsContent.PerformLayout();
            var detailsHeight = _detailsContent.Controls.Cast<Control>()
                .Select(control => control.Bottom + control.Margin.Bottom).DefaultIfEmpty(0).Max()
                + _detailsContent.Padding.Bottom;
            var targetHeight = _collapsedHeight + Math.Max(36, detailsHeight) + 12;
            if (Height != targetHeight)
            {
                Height = targetHeight;
            }
        }
        finally { _updatingHeight = false; }
    }

    private void UpdateDefinition()
    {
        if (_editingLocked || !_detailsCreated || _updatingPlaybackSettings)
        {
            return;
        }

        Sound.Name = string.IsNullOrWhiteSpace(_nameText.Text) ? "名称未設定" : _nameText.Text.Trim();
        Sound.Key = _keyText.Text.Trim();
        Sound.Pan = (float)_panValue.Value / 100.0f;
        Sound.Pitch = (float)_pitchValue.Value;
        Sound.Loop.Enabled = _loopCheck.Checked;
        if (_loopSecondsEdited)
        {
            Sound.Loop.StartSeconds = (double)_loopStart.Value;
            Sound.Loop.StartSample = 0;
            if (_legacyLoopLabel is not null) { _legacyLoopLabel.Visible = false; }
        }
        Sound.FadeIn.Enabled = _fadeInCheck.Checked;
        Sound.FadeIn.Value = (float)_fadeInValue.Value;
        Sound.FadeOut.Enabled = _fadeOutCheck.Checked;
        Sound.FadeOut.Value = (float)_fadeOutValue.Value;
        _nameLabel.Text = Sound.Name;
        UpdateSummary();
        _playbackDialog?.UpdateValues(Sound);
        DefinitionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowPlaybackSettings()
    {
        if (_editingLocked) { return; }
        if (_playbackDialog is { IsDisposed: false } existing)
        {
            if (existing.WindowState == FormWindowState.Minimized) { existing.WindowState = FormWindowState.Normal; }
            existing.Activate();
            return;
        }
        var host = FindForm();
        var dialog = new PlaybackSettingsDialog(Sound) { ShortcutHost = host as MainForm };
        if (host is not null)
        {
            var area = Screen.FromControl(host).WorkingArea;
            var bounds = host.Bounds;
            var placement = new Rectangle(
                bounds.X + (bounds.Width - dialog.Width) / 2,
                bounds.Y + (bounds.Height - dialog.Height) / 2,
                dialog.Width, dialog.Height);
            dialog.StartPosition = FormStartPosition.Manual;
            dialog.Location = DpiWindowHelper.CalculateFittedBounds(placement, area).Location;
        }

        _playbackDialog = dialog;
        dialog.Disposed += (_, _) => _playbackDialog = null;
        UiTheme.Apply(dialog, _darkMode);
        dialog.SettingsChanged += (_, _) =>
        {
            if (_editingLocked) { return; }
            _updatingPlaybackSettings = true;
            try
            {
                Sound.AllowVolumeBoost = dialog.AllowVolumeBoost;
                Sound.Volume = Math.Clamp(Sound.Volume, 0, ProjectLimits.GetMaxVolume(Sound));
                UpdateVolumeRange();
                Sound.Speed = dialog.Speed;
                _pitchValue.Value = (decimal)dialog.Pitch;
                _panValue.Value = (decimal)(dialog.Pan * 100);
            }
            finally
            {
                _updatingPlaybackSettings = false;
            }

            UpdateDefinition();
        };
        dialog.Show();
    }

    private void NormalizeKeyAndUpdate()
    {
        if (_editingLocked) { return; }
        if (_normalizingKey)
        {
            return;
        }

        var normalized = new string(_keyText.Text.Where(character => !char.IsWhiteSpace(character)).ToArray());
        if (!string.Equals(normalized, _keyText.Text, StringComparison.Ordinal))
        {
            _normalizingKey = true;
            try
            {
                var selectionStart = Math.Min(normalized.Length, _keyText.SelectionStart);
                _keyText.Text = normalized;
                _keyText.SelectionStart = selectionStart;
            }
            finally
            {
                _normalizingKey = false;
            }
        }

        UpdateDefinition();
    }

    private void CommitKeyInput()
    {
        if (_editingLocked) { return; }
        if (string.IsNullOrWhiteSpace(_keyText.Text))
        {
            _committedKey = string.Empty;
            return;
        }

        var valid = ShortcutKey.TryNormalize(_keyText.Text, out var normalized);
        _normalizingKey = true;
        try
        {
            _keyText.Text = valid ? normalized : _committedKey;
            _keyText.SelectionStart = _keyText.TextLength;
        }
        finally
        {
            _normalizingKey = false;
        }

        if (valid) { _committedKey = normalized; }
        UpdateDefinition();
        if (!valid)
        {
            InvalidKeyRejected?.Invoke(this, EventArgs.Empty);
        }
    }

    private void CommitLoopStartInput()
    {
        if (!_editingLocked && _detailsCreated)
        {
            _ = _loopStart.Value;
        }
    }

    private void CommitGroupChange()
    {
        if (_editingLocked) { return; }
        var currentGroup = _groupText.Text.Trim();
        if (string.Equals(_committedGroup, currentGroup, StringComparison.Ordinal)) { return; }

        var previousGroup = _committedGroup;
        var change = new GroupChangedEventArgs(previousGroup, currentGroup);
        _committedGroup = currentGroup;
        GroupChangeCommitted?.Invoke(this, change);
        if (change.Cancel)
        {
            _committedGroup = previousGroup;
            _groupText.Text = previousGroup;
            return;
        }


        Sound.Group = currentGroup;
        UpdateDefinition();
    }

    private void StartLoopDisplayProbe()
    {
        _loopProbe?.Cancel();
        if (Sound.Loop.StartSeconds > 0 || Sound.Loop.StartSample <= 0) { return; }
        if (_legacyLoopLabel is null)
        {
            _legacyLoopLabel = new Label { AutoSize = true };
            _detailsContent.Controls.Add(_legacyLoopLabel);
            UiTheme.Apply(_legacyLoopLabel, _darkMode);
        }
        var samples = Sound.Loop.StartSample;
        _legacyLoopLabel.Text = $"旧開始位置: {samples} sample（秒を確認中）";
        _loopProbe = new CancellationTokenSource();
        LoopDisplayTask = ReadLegacyLoopSecondsAsync(samples, _loopProbe);
    }

    private async Task ReadLegacyLoopSecondsAsync(long samples, CancellationTokenSource request)
    {
        try
        {
            var sampleRate = await ProbeSampleRateAsync(request.Token);
            if (request.IsCancellationRequested || IsDisposed || Sound.Loop.StartSample != samples) { return; }
            _legacyLoopLabel!.Text = $"旧開始位置: {samples} sample";
            if (_loopStart.HasUncommittedText || sampleRate <= 0) { return; }
            _updatingPlaybackSettings = true;
            try
            {
                _loopStart.Value = Math.Clamp((decimal)samples / sampleRate, _loopStart.Minimum, _loopStart.Maximum);
            }
            finally { _updatingPlaybackSettings = false; }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or NotSupportedException or ArgumentException or FormatException or InvalidOperationException or InvalidDataException
            or System.Runtime.InteropServices.ExternalException)
        {
            if (!request.IsCancellationRequested && !IsDisposed && Sound.Loop.StartSample == samples)
            {
                _legacyLoopLabel!.Text = $"旧開始位置: {samples} sample（秒換算不可）";
            }
        }
        finally
        {
            if (ReferenceEquals(_loopProbe, request)) { _loopProbe = null; }
            request.Dispose();
        }
    }

    private async Task<int> ProbeSampleRateAsync(CancellationToken cancellationToken)
    {
        await LoopProbeSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                using var decoder = AudioDecoderFactory.Open(_resolveSoundPath());
                return decoder.WaveFormat.SampleRate;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally { LoopProbeSlots.Release(); }
    }

    private string SummaryText()
    {
        var key = string.IsNullOrWhiteSpace(Sound.Key) ? string.Empty : $"[{Sound.Key.Trim()}]";
        var group = Sound.Group?.Trim() ?? string.Empty;
        return key.Length == 0 ? (group.Length == 0 ? "キー未設定" : group)
            : group.Length == 0 ? key : $"{key}  {group}";
    }

    private void UpdateSummary()
    {
        _summaryLabel.Text = SummaryText();
        var detail = $"キー: {DisplayOrDash(Sound.Key)}\nグループ: {DisplayOrDash(Sound.Group)}";
        _summaryLabel.AccessibleName = "キーとグループ";
        _summaryLabel.AccessibleDescription = detail;
    }

    private static string DisplayOrDash(string value) => string.IsNullOrWhiteSpace(value) ? "—" : value;
}

public sealed class GroupChangedEventArgs : EventArgs
{
    public GroupChangedEventArgs(string previousGroup, string currentGroup)
    {
        PreviousGroup = previousGroup;
        CurrentGroup = currentGroup;
    }

    public bool Cancel { get; set; }

    public string PreviousGroup { get; }

    public string CurrentGroup { get; }
}

public sealed class VolumeFadeRequestedEventArgs : EventArgs
{
    public VolumeFadeRequestedEventArgs(float targetVolume, TimeSpan duration)
    {
        TargetVolume = targetVolume;
        Duration = duration;
    }

    public float TargetVolume { get; }

    public TimeSpan Duration { get; }
}
