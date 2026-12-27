using System.Drawing;
using System.Reflection;
using System.Diagnostics;
using System.Text.Json;
using Xunit.Abstractions;
using NAudio.Wave;
using pondex.Audio;
using pondex.Input;
using pondex.Project;
using pondex.Trigger;
using pondex.UI;
using pondex.Utility;

namespace pondex.Tests;

[Collection(WinFormsTestGroup.Name)]
public sealed class ReviewUiRegressionTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void SmokeLoop_ReturnsFailureForUiThreadException(bool fail, int expected) => WinFormsTest.Run(() =>
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException, threadScope: true);
        using var form = new Form { ShowInTaskbar = false };
        var errors = new List<Exception>();
        var result = Program.RunSmokeLoop(form, () =>
        {
            if (fail) { throw new InvalidOperationException("simulated UI exception"); }
        }, form.Close, errors.Add);
        Assert.Equal(expected, result);
        Assert.Equal(fail ? 1 : 0, errors.Count);
    });

    private static readonly bool[] ResizeMeasurementOrder = [true, false, false, true, true, false];
    private static readonly bool[] LargeResizeMeasurementOrder = [true, false];
    private static readonly AudioDeviceSnapshot Initial = new(
        [AudioDeviceInfo.Default, new AudioDeviceInfo(0, "Console", "console") { EndpointId = "console-endpoint" }, new AudioDeviceInfo(1, "Speakers", "speakers") { EndpointId = "speakers-endpoint" }], new(0, "console-endpoint"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HeaderGrip_DragClampsKeepsControlCentersAndRestoresWithoutEditingProject(bool dark) => WinFormsTest.Run(() =>
    {
        using var directory = new TestDirectory();
        var preferences = new UiPreferences(directory.Path);
        using var manager = new ProjectManager(new ProjectSerializer());
        manager.Current.Settings.DarkMode = dark;
        using var engine = new AudioEngine(new Logger(), (_, _) => new Output());
        MainForm Create() => new(manager, engine, new AudioDeviceManager(() => Initial), new TriggerEngine(), new Logger(),
            directory.Path, null, preferences, WinFormsTest.RememberDefaultOutput(directory.Path, new Logger()));
        int defaultHeight;
        int grownHeight;
        using (var form = Create())
        {
            Initialize(form);
            var grip = Descendants(form).OfType<HeaderResizeGrip>().Single();
            var root = (TableLayoutPanel)grip.Parent!;
            var header = (TableLayoutPanel)root.GetControlFromPosition(0, 1)!;
            var tabs = (TabControl)root.GetControlFromPosition(0, 3)!;
            defaultHeight = header.Height;
            var master = Descendants(header).OfType<TrackBar>().Single();
            var masterPanel = (TableLayoutPanel)master.Parent!;
            var controls = masterPanel.Controls.Cast<Control>()
                .Where(control => masterPanel.GetRow(control) == masterPanel.GetRow(master)).ToArray();
            var centers = controls.Select(control => control.Top + control.Height / 2).ToArray();
            var measuredControls = Descendants(header).Where(control => control is Button or CheckBox or NumericUpDown).ToArray();
            var controlHeights = measuredControls.Select(control => control.Height).ToArray();
            Assert.InRange(centers.Max() - centers.Min(), 0, 2);

            void Mouse(string method, int y) => typeof(HeaderResizeGrip).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(grip, [new MouseEventArgs(MouseButtons.Left, 1, 5, y, 0)]);
            Mouse("OnMouseDown", 2);
            Mouse("OnMouseMove", 2000);
            Mouse("OnMouseUp", 2);
            Application.DoEvents();
            grownHeight = header.Height;
            Assert.True(grownHeight > defaultHeight);
            Assert.Equal(6, measuredControls.OfType<Button>().Count());
            for (var i = 0; i < measuredControls.Length; i++)
            {
                var control = measuredControls[i];
                if (control is Button)
                {
                    Assert.InRange(control.Height - controlHeights[i], 1, HeaderHeight.Scale(18, root.DeviceDpi));
                    Assert.True(control.Width >= control.Height);
                }
                else { Assert.Equal(controlHeights[i], control.Height); }
            }
            Assert.Contains(controls, control => control.Text == "MASTER");
            var minimumTabsHeight = HeaderHeight.Scale(112, root.DeviceDpi);
            Assert.True(tabs.Height >= minimumTabsHeight,
                $"Tab height {tabs.Height}px is below {minimumTabsHeight}px at {root.DeviceDpi} DPI. "
                + $"Client height: {root.ClientSize.Height}px. Row heights: {string.Join(", ", root.GetRowHeights())}.");
            Pump(preferences.PendingHeaderWrite);
            Assert.True(preferences.HeaderHeight.HasValue);
            Assert.False(manager.IsDirty);
            form.CloseWithoutSavePromptForSmokeTest();
        }

        using var restored = Create();
        Initialize(restored);
        var restoredGrip = Descendants(restored).OfType<HeaderResizeGrip>().Single();
        var restoredRoot = (TableLayoutPanel)restoredGrip.Parent!;
        var restoredHeader = (TableLayoutPanel)restoredRoot.GetControlFromPosition(0, 1)!;
        Assert.InRange(restoredHeader.Height, grownHeight - 2, grownHeight + 2);
        typeof(HeaderResizeGrip).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(restoredGrip, [new KeyEventArgs(Keys.Home)]);
        Pump(preferences.PendingHeaderWrite);
        Assert.Null(preferences.HeaderHeight);
        Assert.InRange(restoredHeader.Height, defaultHeight - 2, defaultHeight + 2);
        Assert.False(manager.IsDirty);
        restored.CloseWithoutSavePromptForSmokeTest();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SafetyStop_LeavesUiResponsiveWhileOutputStopWaits(bool automatic) => WinFormsTest.Run(() =>
    {
        using var directory = new TestDirectory();
        using var manager = new ProjectManager(new ProjectSerializer());
        var trigger = new TriggerEngine();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var engine = new AudioEngine(new Logger(), (_, _) => new BlockingStopOutput(entered, release));
        using var form = CreateForm(manager, engine, trigger, () => Initial, directory.Path);
        Initialize(form);
        var sound = new SoundDefinition();
        var play = engine.StartPlaybackAsync(sound, CreateWave(directory));
        Pump(play);
        Assert.Equal(PlaybackStartResult.Started, play.GetAwaiter().GetResult());
        Assert.Contains(sound.Id, engine.GetActiveSoundIds());

        if (automatic)
        {
            var binding = Assert.IsType<AudioOutputBinding>(Field("_outputBinding").GetValue(form));
            Method("MarkOutputChanged").Invoke(form, [binding]);
        }
        else
        {
            Assert.True((bool)Method("HandleWindowShortcut").Invoke(form, [Keys.Control | Keys.Shift | Keys.R, true, false])!);
        }
        var task = (Task)Field("_manualEmergencyStopTask").GetValue(form)!;
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(task.IsCompleted);
            Assert.True(trigger.IsSuspended);
            var dispatched = false;
            form.BeginInvoke(() => dispatched = true);
            Application.DoEvents();
            Assert.True(dispatched);
        }
        finally { release.Set(); }
        Pump(task);
        Assert.Empty(engine.GetActiveSoundIds());
        form.CloseWithoutSavePromptForSmokeTest();
    });

    [Fact]
    public void SettingsOpening_DeliversOverdueClockBeforeEnteringModalLoop() => WinFormsTest.RunAsync(async () =>
    {
        using var directory = new TestDirectory();
        using var manager = new ProjectManager(new ProjectSerializer());
        using var engine = new AudioEngine(new Logger(), (_, _) => new Output());
        var triggers = new TriggerEngine();
        using var form = CreateForm(manager, engine, triggers, () => Initial, directory.Path);
        form.Show();
        await (Task)Field("_outputConfigurationTask").GetValue(form)!;
        var clock = (System.Windows.Forms.Timer)Field("_clockTimer").GetValue(form)!;
        var deliveredBeforeDialog = false;
        clock.Tick += (_, _) =>
        {
            if (form.Enabled && !form.OwnedForms.OfType<SettingsDialog>().Any()) { deliveredBeforeDialog = true; }
        };
        using var closer = new System.Windows.Forms.Timer { Interval = 25 };
        var opened = false;
        closer.Tick += (_, _) =>
        {
            var dialog = form.OwnedForms.OfType<SettingsDialog>().SingleOrDefault(window => window.Visible);
            if (dialog is null) { return; }
            opened = true;
            closer.Stop();
            dialog.DialogResult = DialogResult.Cancel;
        };
        closer.Start();
        // Model a synchronous layout slice with an overdue WM_TIMER.
        Thread.Sleep(clock.Interval * 2);
        await (Task)Method("ShowSettings").Invoke(form, null)!;
        Assert.True(opened);
        Assert.True(deliveredBeforeDialog);
        Assert.False(triggers.IsSuspended);
        form.CloseWithoutSavePromptForSmokeTest();
    });

    [Fact]
    public void DetailToggle_ServicesDueEventsAndStillStopsOnAStall() => WinFormsTest.Run(() =>
    {
        using var directory = new TestDirectory();
        using var manager = new ProjectManager(new ProjectSerializer());
        manager.Current.Sounds.Add(new SoundDefinition { Name = "loop" });
        var triggers = new TriggerEngine();
        using var engine = new AudioEngine(new Logger(), (_, _) => new Output());
        using var form = CreateForm(manager, engine, triggers, () => Initial, directory.Path);
        Initialize(form);
        var card = Descendants(form).OfType<SoundCard>().Single();
        var details = Descendants(card).OfType<Button>().Single(button => button.Text.StartsWith("詳細", StringComparison.Ordinal));
        var clock = (System.Windows.Forms.Timer)Field("_clockTimer").GetValue(form)!;
        var fired = 0;
        triggers.SetTriggers([new TriggerDefinition
        {
            TriggerType = TriggerType.StopwatchElapsed,
            Parameters = new TriggerParameters { Elapsed = TimeSpan.Zero }
        }]);
        triggers.TriggerFired += (_, _) => fired++;
        ((Stopwatch)Field("_stopwatch").GetValue(form)!).Start();
        clock.Start();
        // No message pumping between commands. Both paths must check the real gap.
        Field("_previousClockTick").SetValue(form,
            (DateTimeOffset.Now.AddSeconds(-1), Stopwatch.GetTimestamp() - Stopwatch.Frequency));
        details.PerformClick();
        Assert.Equal(1, fired);
        Assert.False(triggers.IsSuspended);
        Method("UpdateClockAndTriggers").Invoke(form, null);
        Assert.Equal(1, fired);
        Field("_previousClockTick").SetValue(form,
            (DateTimeOffset.Now.AddSeconds(-6), Stopwatch.GetTimestamp() - 6 * Stopwatch.Frequency));
        details.PerformClick();
        Assert.True(triggers.IsSuspended);
        Pump((Task)Field("_manualEmergencyStopTask").GetValue(form)!);
        form.CloseWithoutSavePromptForSmokeTest();
    });

    [Fact]
    public void ClockTimerGap_SuspendsTriggersAndReportsUiInterruption()
        => WinFormsTest.Run(() =>
        {
            using var directory = new TestDirectory();
            using var manager = new ProjectManager(new ProjectSerializer());
            var trigger = new TriggerEngine();
            using var engine = new AudioEngine(new Logger(), (_, _) => new Output());
            using var form = CreateForm(manager, engine, trigger, () => Initial, directory.Path);
            Initialize(form);
            Field("_previousClockTick").SetValue(form,
                (DateTimeOffset.Now.AddSeconds(-6), Stopwatch.GetTimestamp() - 6 * Stopwatch.Frequency));
            Method("UpdateClockAndTriggers").Invoke(form, null);
            Assert.True(trigger.IsSuspended);
            var status = (ToolStripStatusLabel)Field("_statusLabel").GetValue(form)!;
            Assert.Contains("画面の処理が長時間止まったため", status.Text);
            form.CloseWithoutSavePromptForSmokeTest();
        });

    [Fact]
    public void OutputChoices_DistinguishIdenticallyNamedDevices() => WinFormsTest.Run(() =>
    {
        using var dialog = new SettingsDialog(new ProjectSettings(),
            [AudioDeviceInfo.Default, new AudioDeviceInfo(0, "USB", "first"), new AudioDeviceInfo(2, "USB", "second")]);
        dialog.Show();
        var combo = Descendants(dialog).OfType<ComboBox>().Single(control => control.DataSource is not null);
        Assert.Contains(combo.Items.Cast<object>(), item => combo.GetItemText(item) == "USB（番号 0）");
        Assert.Contains(combo.Items.Cast<object>(), item => combo.GetItemText(item) == "USB（番号 2）");
        combo.SelectedValue = 2;
        Assert.Equal(2, dialog.SelectedDeviceNumber);
    });

    [Fact]
    public void OutputRefresh_RemainsResponsiveAndClearsSelectionAfterHotplug() => WinFormsTest.Run(() =>
    {
        var refresh = new TaskCompletionSource<AudioDeviceSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = false;
        using var dialog = new SettingsDialog(new ProjectSettings(), Initial.Devices, false, "console", null);
        dialog.ConfigureOutputRefresh(Initial, () => refresh.Task, () => stopped = true);
        dialog.Show();
        var refreshButton = Descendants(dialog).OfType<Button>().Single(button => button.Text == "更新");
        var emergency = Descendants(dialog).OfType<Button>().Single(button => button.Text == "緊急停止");
        refreshButton.PerformClick();
        Assert.False(refreshButton.Enabled);
        emergency.PerformClick();
        Assert.True(stopped);
        var changed = Initial with { Devices = [AudioDeviceInfo.Default, Initial.Devices[2]], DefaultOutput = new(1, "speakers-endpoint") };
        refresh.SetResult(changed);
        var deadline = Stopwatch.StartNew();
        while (!refreshButton.Enabled && deadline.Elapsed < TimeSpan.FromSeconds(5)) { Application.DoEvents(); }
        Assert.True(refreshButton.Enabled);
        Assert.Equal(changed, dialog.OutputSnapshot);
        var combo = Descendants(dialog).OfType<ComboBox>().Single(control => control.DataSource is not null);
        Assert.Equal(-1, combo.SelectedIndex);
        Assert.False(dialog.OutputSelectionExplicit);
        Assert.False(((Button)dialog.AcceptButton!).Enabled);
        combo.SelectedValue = 1;
        typeof(ComboBox).GetMethod("OnSelectionChangeCommitted", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(combo, [EventArgs.Empty]);
        Assert.True(dialog.OutputSelectionExplicit);
        Assert.True(((Button)dialog.AcceptButton!).Enabled);
    });

    [Fact]
    public void OutputRefresh_KeepsSameEndpointWhenAnotherDeviceIsAdded() => WinFormsTest.RunAsync(async () =>
    {
        var updated = Initial with { Devices = [.. Initial.Devices, new(9, "Other", "other")] };
        using var dialog = new SettingsDialog(new ProjectSettings(), Initial.Devices, false, "console", null);
        dialog.ConfigureOutputRefresh(Initial, () => Task.FromResult(updated), () => { });
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Shown += (_, _) => shown.SetResult();
        dialog.Show();
        await shown.Task;
        Descendants(dialog).OfType<Button>().Single(button => button.Text == "更新").PerformClick();
        Assert.Equal(updated, dialog.OutputSnapshot);
        Assert.Equal(0, dialog.SelectedDeviceNumber);
        Assert.True(((Button)dialog.AcceptButton!).Enabled);
        Assert.False(dialog.OutputSelectionExplicit);
    });

    [Fact]
    public void LocalOutputs_FollowEachPcAcrossProjectLoadsAndRestartsWithoutSavingProjectIds() => WinFormsTest.RunAsync(async () =>
    {
        using var directory = new TestDirectory();
        var path = directory.GetPath("show.pondex");
        var serializer = new ProjectSerializer();
        var model = new ProjectModel();
        model.Project.Name = " Show ";
        model.Settings.OutputDevice = "console";
        model.Settings.MasterVolume = 0.23f;
        model.Settings.ExtensionData = new() { ["extra"] = JsonSerializer.SerializeToElement(123) };
        await serializer.SaveAsync(path, model);
        var original = await File.ReadAllBytesAsync(path);
        var logger = new Logger();
        var pcA = new OutputDevicePreferences(Path.Combine(directory.Path, "A", "Audio"));
        var pcB = new OutputDevicePreferences(Path.Combine(directory.Path, "B", "Audio"));
        var outputB = new AudioDeviceInfo(3, "Stage", "stage") { EndpointId = "stage-endpoint" };
        var snapshotB = new AudioDeviceSnapshot([AudioDeviceInfo.Default, outputB], new(3, "stage-endpoint"));

        await OpenOnPc(pcA, Initial, "console", expectedDevice: 0, firstVisit: true);
        await OpenOnPc(pcB, snapshotB, "stage", expectedDevice: 3, firstVisit: true);
        await OpenOnPc(pcA, Initial, "console", expectedDevice: 0, firstVisit: false);
        Assert.Equal(original, await File.ReadAllBytesAsync(path));

        async Task OpenOnPc(OutputDevicePreferences store, AudioDeviceSnapshot snapshot, string id, int expectedDevice, bool firstVisit)
        {
            using var manager = new ProjectManager(serializer);
            var opens = new List<int>();
            using var engine = new AudioEngine(logger, (number, _) => { opens.Add(number); return new Output(); });
            using var form = new MainForm(manager, engine, new AudioDeviceManager(() => snapshot), new TriggerEngine(),
                logger, directory.Path, null, null, store)
            { Opacity = 0, ShowInTaskbar = false };
            form.Show();
            await (Task)Field("_outputConfigurationTask").GetValue(form)!;
            await (Task)Method("OpenProjectAsync").Invoke(form, [path])!;
            await (Task)Field("_outputConfigurationTask").GetValue(form)!;
            var revision = manager.Current.FileRevision;
            if (firstVisit)
            {
                Assert.Empty(opens);
                Assert.True((bool)Field("_outputUnavailable").GetValue(form)!);
                Assert.False(store.Load(logger).FileExists);
                Assert.Equal(id == "console" ? "console" : null,
                    store.Load(logger).FindLegacyCandidate(manager.Current.Settings.OutputDevice, snapshot)?.ConfiguredId);
                if (id == "console")
                {
                    await CloseLegacySettingsAsync(form, DialogResult.Cancel);
                    Assert.False(store.Load(logger).FileExists);
                    Assert.Empty(opens);
                    await CloseLegacySettingsAsync(form, DialogResult.OK);
                }
                else
                {
                    Assert.True(await form.ConfirmOutputSelectionAsync(AudioOutputBinding.Create(id, snapshot)!));
                }
            }
            Assert.Equal(expectedDevice, Assert.Single(opens));
            Assert.False((bool)Field("_outputUnavailable").GetValue(form)!);
            Assert.False(manager.IsDirty);
            Assert.Equal(revision, manager.Current.FileRevision);
            Assert.Equal("console", manager.Current.Settings.OutputDevice);
            Assert.Equal(" Show ", manager.Current.Project.Name);
            Assert.Equal(0.23f, manager.Current.Settings.MasterVolume);
            Assert.Equal(123, manager.Current.Settings.ExtensionData!["extra"].GetInt32());
            if (firstVisit && expectedDevice == 3)
            {
                var copy = directory.GetPath("copy.pondex");
                await manager.SaveAsAsync(copy);
                var copyModel = await serializer.LoadAsync(copy);
                Assert.Equal("console", copyModel.Settings.OutputDevice);
                Assert.Equal(123, copyModel.Settings.ExtensionData!["extra"].GetInt32());

                await (Task)Method("NewProjectAsync").Invoke(form, null)!;
                await (Task)Field("_outputConfigurationTask").GetValue(form)!;
                var freshPath = directory.GetPath("fresh.pondex");
                await manager.SaveAsAsync(freshPath);
                Assert.Null((await serializer.LoadAsync(freshPath)).Settings.OutputDevice);
                Assert.DoesNotContain("\"outputDevice\"", await File.ReadAllTextAsync(freshPath));
                Assert.Equal(expectedDevice, engine.OutputDeviceNumber);
            }
            form.CloseWithoutSavePromptForSmokeTest();
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FontOnly_PreviewsAndPersistsOnlyOnAcceptWithoutChangingProject(bool accept) => WinFormsTest.RunAsync(async () =>
    {
        using var directory = new TestDirectory();
        var preferences = new UiPreferences(directory.Path);
        using var manager = new ProjectManager(new ProjectSerializer());
        using var engine = new AudioEngine(new Logger(), (_, _) => new Output());
        using var form = new MainForm(manager, engine, new AudioDeviceManager(() => Initial), new TriggerEngine(), new Logger(),
            directory.Path, null, preferences, WinFormsTest.RememberDefaultOutput(directory.Path, new Logger()));
        Initialize(form);
        var originalFont = form.Font;
        using var timer = new System.Windows.Forms.Timer { Interval = 50 };
        Exception? failure = null;
        timer.Tick += (_, _) =>
        {
            var dialog = form.OwnedForms.OfType<SettingsDialog>().SingleOrDefault(window => window.Visible);
            if (dialog is null) { return; }
            timer.Stop();
            try
            {
                var size = Descendants(dialog).OfType<NumericUpDown>().Single(control => control.AccessibleName == "基本文字サイズ");
                var preview = Descendants(dialog).OfType<Label>().Single(label => label.Text.Contains("Playback", StringComparison.Ordinal));
                size.Value = 8;
                Assert.Equal(8F, preview.Font.SizeInPoints);
                Descendants(dialog).OfType<Button>().Single(button => button.Text == "標準に戻す").PerformClick();
                Assert.False(dialog.FontChangedByUser);
                size.Value = 12;
                Assert.True(dialog.FontChangedByUser);
                Assert.Equal(12F, preview.Font.SizeInPoints);
                ((Button)(accept ? dialog.AcceptButton! : dialog.CancelButton!)).PerformClick();
            }
            catch (Exception error)
            {
                failure = error;
                dialog.Close();
            }
        };
        timer.Start();
        await (Task)Method("ShowSettings").Invoke(form, null)!;
        Assert.Null(failure);
        Assert.False(timer.Enabled);
        Assert.Equal(accept ? 12 : 10, new UiPreferences(directory.Path).Font.Points);
        Assert.Equal(originalFont, form.Font);
        Assert.False(manager.IsDirty);
        form.CloseWithoutSavePromptForSmokeTest();
    });

    [Fact]
    public void Header_UsesWidthWithoutDuplicatingSaveStateOrLockTip() => WinFormsTest.Run(() =>
    {
        using var directory = new TestDirectory();
        using var manager = new ProjectManager(new ProjectSerializer());
        using var engine = new AudioEngine(new Logger(), (_, _) => new Output());
        using var form = CreateForm(manager, engine, new TriggerEngine(), () => Initial, directory.Path);
        Initialize(form);
        var root = (TableLayoutPanel)Descendants(form).OfType<HeaderResizeGrip>().Single().Parent!;
        var header = (TableLayoutPanel)root.GetControlFromPosition(0, 1)!;
        root.Dock = DockStyle.None;
        root.Size = new Size(HeaderHeight.Scale(500, form.DeviceDpi), 800);
        Application.DoEvents();
        var narrow = Descendants(header).OfType<Button>().ToDictionary(button => button, button => button.Size);
        Assert.Equal(6, narrow.Count);
        root.Width = HeaderHeight.Scale(1500, form.DeviceDpi);
        Application.DoEvents();
        foreach (var (button, size) in narrow)
        {
            Assert.True(button.Width > size.Width && button.Height > size.Height, button.Text);
            Assert.True(button.Parent!.ClientRectangle.Contains(button.Bounds));
        }
        manager.MarkDirty(shortcutBindingsChanged: false);
        Method("UpdateProjectHeader").Invoke(form, null);
        Assert.Contains("*", form.Text);
        Assert.Contains(Descendants(header).OfType<Label>(), label => label.Text.EndsWith('*'));
        Assert.DoesNotContain(Descendants(header).OfType<Label>(), label => label.Text is "保存済み" or "変更あり" or "未保存");
        var status = Descendants(form).OfType<HoverStatusStrip>().Single();
        var item = status.Items.OfType<ToolStripDropDownButton>().Single();
        typeof(HoverStatusStrip).GetMethod("OnMouseMove", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(status, [new MouseEventArgs(MouseButtons.None, 0, item.Bounds.Left + 2, item.Bounds.Top + 2, 0)]);
        Assert.False(status.ShowItemToolTips);
        Assert.Null(typeof(HoverStatusStrip).GetField("_hoveredItem", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(status));
        form.CloseWithoutSavePromptForSmokeTest();
    });

    [Fact]
    public void FontPreferences_RejectBrokenSettingsAndResolveUnavailableFamily()
    {
        using var directory = new TestDirectory();
        var preferences = new UiPreferences(directory.Path);
        Assert.Equal(UiFontPreference.Default, preferences.Font);
        File.WriteAllText(directory.GetPath("ui-font.json"), "{");
        Assert.Equal(UiFontPreference.Default, preferences.Font);
        preferences.SaveFont(new UiFontPreference("Segoe UI", 900));
        Assert.Equal(UiFontPreference.Default, preferences.Font);
        preferences.SaveFont(new UiFontPreference("missing-font-915258", 11));
        Assert.Equal(new UiFontPreference("missing-font-915258", 11), preferences.Font);
        Assert.Equal(UiTheme.ResolveFont(UiFontPreference.Default) with { Points = 11 }, UiTheme.ResolveFont(preferences.Font));
    }

    private static async Task CloseLegacySettingsAsync(MainForm form, DialogResult choice)
    {
        using var timer = new System.Windows.Forms.Timer { Interval = 50 };
        Exception? failure = null;
        timer.Tick += (_, _) =>
        {
            var dialog = form.OwnedForms.OfType<SettingsDialog>().SingleOrDefault(window => window.Visible);
            if (dialog is null) { return; }
            timer.Stop();
            try
            {
                Assert.True(dialog.OutputSelectionExplicit);
                Assert.Equal(0, dialog.SelectedDeviceNumber);
                ((Button)(choice == DialogResult.OK ? dialog.AcceptButton! : dialog.CancelButton!)).PerformClick();
            }
            catch (Exception exception)
            {
                failure = exception;
                dialog.DialogResult = DialogResult.Cancel;
                dialog.Close();
            }
        };
        timer.Start();
        await (Task)Method("ShowSettings").Invoke(form, null)!;
        Assert.Null(failure);
        Assert.False(timer.Enabled);
    }

    [Fact]
    public void LocalOutput_RejectsStaleConfirmationAndRequiresExplicitRecoveryAfterDefaultChanges() => WinFormsTest.RunAsync(async () =>
    {
        using var directory = new TestDirectory();
        using var manager = new ProjectManager(new ProjectSerializer());
        var logger = new Logger();
        var store = WinFormsTest.RememberDefaultOutput(directory.Path, logger);
        var current = Initial;
        var triggers = new TriggerEngine();
        using var engine = new AudioEngine(logger, (_, _) => new Output());
        using var form = new MainForm(manager, engine, new AudioDeviceManager(() => Volatile.Read(ref current)), triggers,
            logger, directory.Path, null, null, store)
        { Opacity = 0, ShowInTaskbar = false };
        form.Show();
        await (Task)Field("_outputConfigurationTask").GetValue(form)!;
        Assert.Equal(0, engine.OutputDeviceNumber);

        var changed = Initial with { DefaultOutput = new(1, "speakers-endpoint") };
        Volatile.Write(ref current, changed);
        await (Task)Method("CheckSelectedDeviceAvailability").Invoke(form, [true])!;
        Assert.True(triggers.IsSuspended);
        Assert.True((bool)Field("_outputUnavailable").GetValue(form)!);
        await (Task)Method("NewProjectAsync").Invoke(form, null)!;
        await (Task)Field("_outputConfigurationTask").GetValue(form)!;
        Assert.Equal(0, engine.OutputDeviceNumber);
        Assert.True((bool)Field("_outputUnavailable").GetValue(form)!);

        Assert.Null(await form.ConfirmOutputSelectionAsync(AudioOutputBinding.Create("default", Initial)!));
        Assert.True((bool)Field("_outputUnavailable").GetValue(form)!);
        manager.Current.Settings.SilentLoop = true;
        Assert.True(await form.ConfirmOutputSelectionAsync(AudioOutputBinding.Create("speakers", changed)!));
        Assert.False(manager.IsDirty);
        Assert.Equal(1, engine.OutputDeviceNumber);
        Assert.False(engine.SilentLoopEnabled);
        Assert.True(triggers.IsSuspended);
        Assert.Equal("speakers", store.Load(logger).SelectionId);
        form.CloseWithoutSavePromptForSmokeTest();
    });

    [Fact]
    public void LocalOutput_EmergencyInvalidatesConfirmationBeforeItCanOpenOrPersist() => WinFormsTest.RunAsync(async () =>
    {
        using var directory = new TestDirectory();
        using var manager = new ProjectManager(new ProjectSerializer());
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logger = new Logger();
        var store = new OutputDevicePreferences(directory.Path);
        var opens = 0;
        var devices = new AudioDeviceManager(() =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5))) { throw new TimeoutException(); }
            return Initial;
        });
        using var engine = new AudioEngine(logger, (_, _) => { opens++; return new Output(); });
        using var form = new MainForm(manager, engine, devices, new TriggerEngine(), logger, directory.Path, null, null, store)
        { Opacity = 0, ShowInTaskbar = false };
        form.Show();
        var configuring = form.ConfirmOutputSelectionAsync(AudioOutputBinding.Create("console", Initial)!);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Method("QueueEmergencyStop").Invoke(form, null);
            await (Task)Field("_manualEmergencyStopTask").GetValue(form)!;
        }
        finally { release.Set(); }
        Assert.Null(await configuring);
        Assert.Equal(0, opens);
        Assert.False(store.Load(logger).FileExists);
        Assert.False(manager.IsDirty);
        form.CloseWithoutSavePromptForSmokeTest();
    });

    [Fact]
    public void ProjectRuntimeReset_ZeroEventCanFireOnImmediateStartBeforeNextTimerTick() => WinFormsTest.Run(() =>
    {
        using var directory = new TestDirectory();
        using var manager = new ProjectManager(new ProjectSerializer());
        manager.Current.Triggers.Add(new TriggerDefinition
        {
            TriggerType = TriggerType.StopwatchElapsed,
            Parameters = new TriggerParameters { Elapsed = TimeSpan.Zero }
        });
        var triggerEngine = new TriggerEngine();
        using var engine = new AudioEngine(new Logger(), (_, _) => new Output());
        using var form = CreateForm(manager, engine, triggerEngine, () => Initial, directory.Path);
        Initialize(form);
        Method("ResetProjectRuntime").Invoke(form, null);
        Assert.Single(triggerEngine.Tick(DateTimeOffset.Now, TimeSpan.Zero, true));
        Assert.Empty(triggerEngine.Tick(DateTimeOffset.Now, TimeSpan.Zero, true));
        form.CloseWithoutSavePromptForSmokeTest();
    });

    [Fact]
    public void InitialProbe_EmergencyInvalidatesConfigurationBeforeItCanOpenAnOutput() => WinFormsTest.Run(() =>
    {
        using var directory = new TestDirectory();
        using var manager = new ProjectManager(new ProjectSerializer());
        manager.Current.Settings.SilentLoop = true;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var outputs = 0;
        using var engine = new AudioEngine(new Logger(), (_, _) => { outputs++; return new Output(); });
        using var form = CreateForm(manager, engine, new TriggerEngine(), () =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) { throw new TimeoutException(); }
            return Initial;
        }, directory.Path);
        form.Show();
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            Method("EmergencyStopAll").Invoke(form, null);
        }
        finally { release.Set(); }
        Pump((Task)Field("_outputConfigurationTask").GetValue(form)!);
        Assert.Equal(0, outputs);
        Pump((Task)Field("_manualEmergencyStopTask").GetValue(form)!);
        form.CloseWithoutSavePromptForSmokeTest();
    });

    [Fact]
    public void OpenPonDashiProject_RendersCuesAndAppliesExclusiveGroupsOnNormalPlay() => WinFormsTest.RunAsync(async () =>
    {
        using var directory = new TestDirectory();
        using var manager = new ProjectManager(new ProjectSerializer());
        var wave = Path.GetFileName(CreateWave(directory));
        var project = directory.GetPath("show");
        File.WriteAllText(project, $"""
            <ProjectSettings><masterVolume>1000</masterVolume><element>
              <SoundElement><name>最初</name><volume>100</volume><groupNo>1</groupNo><shortCutKey>1</shortCutKey><filePathRel>{wave}</filePathRel></SoundElement>
              <SoundElement><name>次</name><volume>100</volume><groupNo>1</groupNo><shortCutKey>2</shortCutKey><filePathRel>{wave}</filePathRel></SoundElement>
            </element></ProjectSettings>
            """);
        using var engine = new AudioEngine(new Logger(), (_, _) => new Output());
        using var form = CreateForm(manager, engine, new TriggerEngine(), () => Initial, directory.Path);
        form.Show();
        WinFormsTest.Note("import: configure initial output");
        await (Task)Field("_outputConfigurationTask").GetValue(form)!;
        ((System.Windows.Forms.Timer)Field("_clockTimer").GetValue(form)!).Stop();

        WinFormsTest.Note("import: open extensionless project");
        await (Task)Method("OpenProjectAsync").Invoke(form, [project])!;
        Assert.True(manager.RequiresSaveAs);
        Assert.True(manager.IsDirty);
        Assert.Contains(Descendants(form).OfType<Label>(), label => label.Text == "最初");
        Assert.Contains(Descendants(form).OfType<Label>(), label => label.Text == "次");

        var first = manager.Current.Sounds[0].Id;
        var next = manager.Current.Sounds[1].Id;
        WinFormsTest.Note("import: play first cue");
        await (Task)Method("PlaySoundAsync").Invoke(form, [first])!;
        Assert.Equal(first, Assert.Single(engine.GetActiveSoundIds()));
        WinFormsTest.Note("import: play second cue");
        await (Task)Method("PlaySoundAsync").Invoke(form, [next])!;
        Assert.Equal(next, Assert.Single(engine.GetActiveSoundIds()));
        form.CloseWithoutSavePromptForSmokeTest();
    });

    [Fact]
    public void ExclusiveSwitch_StopsFadingPeerImmediately() => WinFormsTest.Run(() =>
    {
        using var directory = new TestDirectory();
        using var manager = new ProjectManager(new ProjectSerializer());
        var path = CreateWave(directory);
        var first = new SoundDefinition { File = path, Group = "BGM", FadeOut = new FadeSettings { Enabled = true, Value = 3 } };
        var second = new SoundDefinition { File = path, Group = "bgm" };
        manager.Current.Sounds.AddRange([first, second]);
        using var engine = new AudioEngine(new Logger(), (_, _) => new Output());
        using var form = CreateForm(manager, engine, new TriggerEngine(), () => Initial, directory.Path);
        Initialize(form);
        engine.PlayAsync(first, path).GetAwaiter().GetResult();
        engine.Stop(first.Id);
        Assert.Equal(pondex.Audio.PlaybackState.Fading, engine.GetState(first.Id));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.PlaybackStarted += (_, args) => { if (args.SoundId == second.Id) { started.TrySetResult(); } };
        Method("ExecuteShortcuts").Invoke(form, [new[] { new ShortcutCommand(ShortcutCommandType.PlayExclusive, second.Id) }]);
        Pump(started.Task);
        Assert.Equal(pondex.Audio.PlaybackState.Stopped, engine.GetState(first.Id));
        Assert.Equal(second.Id, Assert.Single(engine.GetActiveSoundIds()));
        form.CloseWithoutSavePromptForSmokeTest();
    });

    [Fact]
    public void EmergencyDuringDriverInitializationStaysResponsiveAndCancelsSelection() => WinFormsTest.RunAsync(async () =>
    {
        using var directory = new TestDirectory();
        using var manager = new ProjectManager(new ProjectSerializer());
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var trigger = new TriggerEngine();
        var logger = new Logger();
        var store = new OutputDevicePreferences(directory.Path);
        using var engine = new AudioEngine(logger, (_, _) =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(8))) { throw new TimeoutException(); }
            return new Output();
        });
        using var form = new MainForm(manager, engine, new AudioDeviceManager(() => Initial), trigger,
            logger, directory.Path, null, null, store);
        form.Show();
        var confirmation = form.ConfirmOutputSelectionAsync(AudioOutputBinding.Create("console", Initial)!);
        Task? stop = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            stop = (Task)Method("EmergencyStopAll").Invoke(form, null)!;
            Assert.False(stop.IsCompleted);
            Assert.True(trigger.IsSuspended);
        }
        finally { release.Set(); }
        await stop!;
        Assert.Null(await confirmation);
        Assert.False(store.Load(logger).FileExists);
        Assert.Empty(engine.GetActiveSoundIds());
        form.CloseWithoutSavePromptForSmokeTest();
    });

    [Theory]
    [InlineData("key")]
    [InlineData("all-button")]
    [InlineData("individual")]
    public void StopWhileDriverBusy_CancelsPendingCueAndPreservesFade(string transport) => WinFormsTest.Run(() =>
    {
        using var directory = new TestDirectory();
        using var manager = new ProjectManager(new ProjectSerializer());
        var path = CreateWave(directory);
        var sound = manager.AddSound(path);
        sound.FadeOut = new FadeSettings { Enabled = true, Value = 3 };
        manager.Current.Settings.FadeOutOnStop = true;
        manager.Current.Settings.FadeOutOnStopAll = true;
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        using var engine = new AudioEngine(new Logger(), (_, _) => new Output());
        using var form = CreateForm(manager, engine, new TriggerEngine(), () => Initial, directory.Path);
        Initialize(form);
        Pump(engine.PlayAsync(sound, path));
        Assert.Equal(pondex.Audio.PlaybackState.Playing, engine.GetState(sound.Id));
        var version = Field("_outputConfigurationVersion").GetValue(form);
        var driver = (Task)Method("RunOutputDriverAsync").Invoke(form, [(Action)(() =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(8))) { throw new TimeoutException(); }
        }), version])!;
        Task stop;
        Task<PlaybackStartResult> cue;
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            cue = (Task<PlaybackStartResult>)Method("PlaySoundAsync").Invoke(form, [sound.Id])!;
            Assert.False(cue.IsCompleted);
            switch (transport)
            {
                case "key":
                    Assert.Equal(true, Method("HandleWindowShortcut").Invoke(form, [Keys.Control | Keys.R, true, false]));
                    break;
                case "all-button":
                    ((Button)Field("_stopAllButton").GetValue(form)!).PerformClick();
                    break;
                default:
                    Method("StopSound").Invoke(form, [sound.Id, false]);
                    break;
            }
            stop = (Task)Field("_outputDriverTask").GetValue(form)!;
            Assert.NotSame(driver, stop);
            Assert.False(stop.IsCompleted);
        }
        finally { release.Set(); }

        Pump(driver);
        Pump(stop);
        Pump(cue);
        Assert.Equal(PlaybackStartResult.Cancelled, cue.Result);
        Assert.Equal(pondex.Audio.PlaybackState.Fading, engine.GetState(sound.Id));
        form.CloseWithoutSavePromptForSmokeTest();
    });

    [Fact]
    public void SettingsCanConfirmProjectEditsWhileOutputIsUnselected() => WinFormsTest.RunAsync(async () =>
    {
        using var dialog = new SettingsDialog(new ProjectSettings(), [], requireOutputSelection: true, null, null);
        var project = new ProjectMetadata { Name = "旧名\0保存値" };
        dialog.SetProjectMetadata(project);
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Shown += (_, _) => shown.SetResult();
        dialog.Show();
        await shown.Task;
        Assert.Equal(project.Name, dialog.GetEditedProjectMetadata(project).Name);
        Assert.False(((Button)dialog.AcceptButton!).Enabled);
        Descendants(dialog).OfType<TextBox>().First().Text = "新しい名前";
        Assert.True(((Button)dialog.AcceptButton!).Enabled);
        Assert.False(dialog.OutputSelectionExplicit);
        Assert.Equal("新しい名前", dialog.GetEditedProjectMetadata(project).Name);
        dialog.Close();
    });

    [Fact]
    public void DefaultChange_StopsAndRequiresExplicitReselectionEvenAfterReconnection() => WinFormsTest.Run(() =>
    {
        using var directory = new TestDirectory();
        using var manager = new ProjectManager(new ProjectSerializer());
        var snapshot = Initial;
        var trigger = new TriggerEngine();
        using var engine = new AudioEngine(new Logger(), (_, _) => new Output());
        using var form = CreateForm(manager, engine, trigger, () => Volatile.Read(ref snapshot), directory.Path);
        Initialize(form);
        Assert.Equal(0, engine.OutputDeviceNumber); // WAVE_MAPPER (-1) must never be opened.
        var sound = new SoundDefinition();
        engine.PlayAsync(sound, CreateWave(directory)).GetAwaiter().GetResult();
        Assert.Single(engine.GetActiveSoundIds());
        Volatile.Write(ref snapshot, Initial with { DefaultOutput = new(1, "speakers-endpoint") });
        Pump((Task)Method("CheckSelectedDeviceAvailability").Invoke(form, [true])!);
        Assert.Empty(engine.GetActiveSoundIds());
        Assert.True(trigger.IsSuspended);
        Assert.True((bool)Field("_outputUnavailable").GetValue(form)!);
        Volatile.Write(ref snapshot, Initial);
        Pump((Task)Method("CheckSelectedDeviceAvailability").Invoke(form, [true])!);
        Assert.True((bool)Field("_outputUnavailable").GetValue(form)!);
        Method("ApplyProjectSettings").Invoke(form, null);
        Pump((Task)Field("_outputConfigurationTask").GetValue(form)!);
        Assert.True((bool)Field("_outputUnavailable").GetValue(form)!);
        var confirmed = form.ConfirmOutputSelectionAsync(AudioOutputBinding.Create("default", Initial)!);
        Pump(confirmed);
        Assert.True(confirmed.GetAwaiter().GetResult());
        Assert.False((bool)Field("_outputUnavailable").GetValue(form)!);
        Assert.True(trigger.IsSuspended);
        form.CloseWithoutSavePromptForSmokeTest();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SlowProbe_DoesNotBlockUiAndPendingPlayCannotReviveAfterStop(bool exclusiveSwitch) => WinFormsTest.Run(() =>
    {
        using var directory = new TestDirectory();
        using var manager = new ProjectManager(new ProjectSerializer());
        var path = CreateWave(directory);
        var first = new SoundDefinition { File = path, Key = "A", Group = "BGM" };
        var second = new SoundDefinition { File = path, Key = "B", Group = "BGM" };
        manager.Current.Sounds.AddRange([first, second]);
        var block = false;
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        var startedSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var engine = new AudioEngine(new Logger(), (_, _) => new Output());
        engine.PlaybackStarted += (_, args) => { if (args.SoundId == second.Id) { startedSecond.TrySetResult(); } };
        using var form = CreateForm(manager, engine, new TriggerEngine(), () =>
        {
            if (Volatile.Read(ref block))
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(10))) { throw new TimeoutException(); }
            }
            return Initial;
        }, directory.Path);
        Initialize(form);
        Volatile.Write(ref block, true);
        var firstPlay = (Task)Method("PlaySoundAsync").Invoke(form, [first.Id])!;
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(firstPlay.IsCompleted);
            // Both actions must finish on the UI thread while the driver probe is blocked.
            if (exclusiveSwitch)
            {
                Method("ExecuteShortcuts").Invoke(form, [new[] { new ShortcutCommand(ShortcutCommandType.PlayExclusive, second.Id) }]);
            }
            else { Method("EmergencyStopAll").Invoke(form, null); }
        }
        finally { release.Set(); }
        Pump(firstPlay);
        Pump((Task)Field("_manualEmergencyStopTask").GetValue(form)!);
        if (exclusiveSwitch)
        {
            Pump(startedSecond.Task);
            Assert.Equal(second.Id, Assert.Single(engine.GetActiveSoundIds()));
        }
        else { Assert.Empty(engine.GetActiveSoundIds()); }
        form.CloseWithoutSavePromptForSmokeTest();
    });

    [Fact]
    public void CardViewport_RestoresExpandedRowsBeyondNativeCoordinatesAndKeepsPendingInput() => WinFormsTest.RunAsync(async () =>
    {
        using var directory = new TestDirectory();
        using var manager = new ProjectManager(new ProjectSerializer());
        manager.Current.Settings.SoundListColumns = 1;
        using var engine = new AudioEngine(new Logger(), (_, _) => new Output());
        var triggers = new TriggerEngine();
        using var form = CreateForm(manager, engine, triggers, () => Initial, directory.Path);
        form.Show();
        await (Task)Field("_outputConfigurationTask").GetValue(form)!;
        manager.Current.Sounds.AddRange(Enumerable.Range(0, 500).Select(i => new SoundDefinition { Name = $"Sound {i}" }));
        var list = Descendants(form).OfType<ThemedFlowLayoutPanel>().Single();
        var clock = (System.Windows.Forms.Timer)Field("_clockTimer").GetValue(form)!;
        var ticksDuringLoad = 0;
        clock.Tick += (_, _) =>
        {
            if (list.Controls.Count is > 0 and < 500) { ticksDuringLoad++; }
        };
        await (Task)Method("RebuildSoundCardsAsync").Invoke(form, null)!;
        Assert.True(ticksDuringLoad > 0);
        Assert.False(triggers.IsSuspended);
        form.Size = form.MinimumSize;
        await Task.Yield();
        await (Task)Field("_soundCardResizeTask").GetValue(form)!;
        var cards = list.Controls.OfType<SoundCard>().ToArray();
        // Exercise rows outside the small set kept ready at each end.
        var first = cards[20];
        var last = cards[^21];
        static Button Details(SoundCard card) => Descendants(card).OfType<Button>()
            .Single(button => button.Text.StartsWith("詳細", StringComparison.Ordinal));
        async Task Visit(SoundCard card)
        {
            list.ScrollControlIntoView(card);
            // Wait behind the list's own BeginInvoke, not the thread context's queue.
            await list.InvokeAsync(() => { });
            Assert.True(list.ClientRectangle.IntersectsWith(card.Bounds),
                $"{card.Sound.Name}: {card.Bounds}, viewport {list.ClientRectangle}, scroll {list.AutoScrollPosition}, flow {card.FlowTop}");
            Assert.True(Details(card).IsHandleCreated);
        }

        Assert.True(list.ClientSize.Height >= list.LogicalToDeviceUnits(120));
        await Visit(first);
        var collapsed = first.Height;
        Details(first).PerformClick();
        Assert.True(first.Height > collapsed);
        await Visit(last);
        Assert.True(-list.AutoScrollPosition.Y > short.MaxValue);
        Assert.True(cards[^22].Bottom <= last.Top);
        Assert.False(Details(first).IsHandleCreated);
        Assert.False(Details(cards[250]).IsHandleCreated);
        Details(last).PerformClick();
        var group = (TextBox)typeof(SoundCard).GetField("_groupText", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(last)!;
        group.Text = "pending";
        await Visit(first);
        Assert.True(first.Height > collapsed);
        Details(first).PerformClick();
        Assert.Equal(collapsed, first.Height);
        await Visit(last);
        Assert.Equal("pending", group.Text);
        Assert.True(group.Visible);
        Assert.NotEqual("pending", last.Sound.Group);
        form.CloseWithoutSavePromptForSmokeTest();
    }, timeout: TimeSpan.FromMinutes(1));

    [Theory]
    [InlineData(100)]
    [InlineData(200)]
    [InlineData(500)]
    public void CardResize_BatchesParentLayoutsAndDetailsReuseControls(int count) => WinFormsTest.Run(() =>
    {
        WinFormsTest.Note($"card measurement: construct {count} cards");
        using var directory = new TestDirectory();
        using var manager = new ProjectManager(new ProjectSerializer());
        manager.Current.Sounds.AddRange(Enumerable.Range(0, count).Select(i => new SoundDefinition { Name = $"Sound {i}" }));
        using var engine = new AudioEngine(new Logger(), (_, _) => new Output());
        var trigger = new TriggerEngine();
        using var form = CreateForm(manager, engine, trigger, () => Initial, directory.Path);
        WinFormsTest.Note($"card measurement: show {count} cards");
        Initialize(form);
        var list = Descendants(form).OfType<ThemedFlowLayoutPanel>().Single();
        var layouts = 0;
        list.Layout += (_, _) => layouts++;
        form.Width += 100;
        Pump((Task)Field("_soundCardResizeTask").GetValue(form)!);
        Assert.InRange(layouts, 0, 12);
        var cards = list.Controls.OfType<SoundCard>().ToArray();
        var card = cards[0];
        WinFormsTest.Note("card measurement: create details");
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var started = Stopwatch.GetTimestamp();
        card.EnsureDetailsCreated();
        var firstDetailsMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var detailsBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        var controls = Descendants(card).ToArray();
        var button = Descendants(card).OfType<Button>().Single(b => b.Text.StartsWith("詳細", StringComparison.Ordinal));
        started = Stopwatch.GetTimestamp();
        button.PerformClick();
        var firstExpandMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        started = Stopwatch.GetTimestamp();
        WinFormsTest.Note("card measurement: reuse details");
        for (var i = 0; i < 10; i++) { button.PerformClick(); }
        var reusedToggleMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds / 10;
        Assert.Equal(controls, Descendants(card).ToArray());
        var targetWidth = card.Width;
        var baseline = new List<double>();
        var batched = new List<double>();
        var resizeBytes = new List<long>();
        // Keep the intentionally quadratic legacy comparison bounded at 500 cards.
        // All functional assertions still run for every size; report sample count.
        var measurementOrder = count >= 500 ? LargeResizeMeasurementOrder : ResizeMeasurementOrder;
        foreach (var before in measurementOrder)
        {
            WinFormsTest.Note($"card measurement: resize {count}, legacy={before}");
            list.SuspendLayout();
            foreach (var item in cards) { item.Width = targetWidth + 10; }
            list.ResumeLayout(true);
            started = Stopwatch.GetTimestamp();
            allocated = GC.GetAllocatedBytesForCurrentThread();
            if (before) { foreach (var item in cards) { item.Width = targetWidth; } }
            else { Pump((Task)Method("ResizeSoundCards").Invoke(form, null)!); }
            (before ? baseline : batched).Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            if (!before) { resizeBytes.Add(GC.GetAllocatedBytesForCurrentThread() - allocated); }
        }
        var header = (TableLayoutPanel)Descendants(form).OfType<TrackBar>().First().Parent!.Parent!;
        var visibleRows = cards.Where(item => list.ClientRectangle.Contains(item.Bounds)).Select(item => item.Top).Distinct().Count();
        var initialScroll = list.AutoScrollPosition;
        allocated = GC.GetAllocatedBytesForCurrentThread();
        started = Stopwatch.GetTimestamp();
        // Measure a fixed sequence of viewport movements on the actual list.
        for (var frame = 1; frame <= 30; frame++) { list.AutoScrollPosition = new Point(0, frame * 12); }
        var scrollMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var scrollBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.True(-list.AutoScrollPosition.Y > -initialScroll.Y);
        list.AutoScrollPosition = new Point(-initialScroll.X, -initialScroll.Y);

        started = Stopwatch.GetTimestamp();
        Method("OnProjectChanged").Invoke(form, [null, EventArgs.Empty]);
        var savedUiMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        output.WriteLine("NativeUiPerf " + JsonSerializer.Serialize(new
        {
            count,
            resize_samples = baseline.Count,
            first_details_ms = firstDetailsMs,
            first_expand_ms = firstExpandMs,
            saved_ui_ms = savedUiMs,
            reused_toggle_ms = reusedToggleMs,
            resize_before_ms = baseline.Order().ElementAt(baseline.Count / 2),
            resize_after_ms = batched.Order().ElementAt(batched.Count / 2),
            layout_count = layouts,
            details_allocated_bytes = detailsBytes,
            resize_allocated_bytes = resizeBytes.Order().ElementAt(resizeBytes.Count / 2),
            scroll_ms_30_steps = scrollMs,
            scroll_allocated_bytes = scrollBytes,
            header_height = header.Height,
            fully_visible_rows = visibleRows
        }));
        if (count == ProjectLimits.MaxSounds)
        {
            WinFormsTest.Note("card measurement: change columns with the safety clock and playback active");
            var clock = (System.Windows.Forms.Timer)Field("_clockTimer").GetValue(form)!;
            var audio = manager.Current.Sounds[0];
            var path = CreateWave(directory);
            Pump(engine.PlayAsync(audio, path));
            Assert.Contains(audio.Id, engine.GetActiveSoundIds());
            Field("_previousClockTick").SetValue(form, null);
            clock.Start();
            Method("UpdateClockAndTriggers").Invoke(form, null);
            manager.Current.Settings.SoundListColumns = 2;
            var resize = (Task)Method("ResizeSoundCards").Invoke(form, null)!;
            Pump(resize);
            Method("UpdateClockAndTriggers").Invoke(form, null);
            Assert.False(trigger.IsSuspended);
            Assert.Contains(audio.Id, engine.GetActiveSoundIds());
            Assert.True(cards[0].Width < targetWidth);
            Assert.All(cards, item => Assert.Equal(cards[0].Width, item.Width));
            clock.Stop();
        }
        form.CloseWithoutSavePromptForSmokeTest();
        // The 500-card case also runs a synchronous, quadratic reference benchmark.
    }, timeout: TimeSpan.FromMinutes(count == ProjectLimits.MaxSounds ? 3 : 2));

    [Theory]
    [InlineData(50)]
    [InlineData(200)]
    [InlineData(500)]
    public void SettingsDialog_KeepsPlaybackAndEventsRunningAtScale(int count) => WinFormsTest.RunAsync(async () =>
    {
        using var directory = new TestDirectory();
        using var manager = new ProjectManager(new ProjectSerializer());
        var path = CreateWave(directory);
        manager.Current.Sounds.AddRange(Enumerable.Range(0, count).Select(i => new SoundDefinition
        {
            Name = $"Sound {i}",
            File = path,
            Loop = new() { Enabled = i == 0 }
        }));
        var loop = manager.Current.Sounds[0];
        var cue = manager.Current.Sounds[1];
        var eventTime = TimeSpan.FromMilliseconds(300);
        const double heartbeatTargetMs = 1000;
        // Keep at least three seconds of margin to the production watchdog.
        const double heartbeatLimitMs = 2000;
        manager.Current.Triggers.Add(new TriggerDefinition
        {
            Enabled = true,
            Action = TriggerAction.Play,
            TriggerType = TriggerType.StopwatchElapsed,
            TargetSoundId = cue.Id,
            Parameters = new() { Elapsed = eventTime }
        });
        ISampleProvider? mixer = null;
        using var engine = new AudioEngine(new Logger(), (_, input) => { mixer = input; return new Output(); });
        var triggers = new TriggerEngine();
        using var form = CreateForm(manager, engine, triggers, () => Initial, directory.Path);
        WinFormsTest.Note($"settings with playback: initialize {count} sounds");
        form.Show();
        await ((Task)Field("_outputConfigurationTask").GetValue(form)!).WaitAsync(TimeSpan.FromSeconds(45));
        form.Width = 1050;
        await ((Task)Field("_soundCardResizeTask").GetValue(form)!).WaitAsync(TimeSpan.FromSeconds(35));
        var productClock = (System.Windows.Forms.Timer)Field("_clockTimer").GetValue(form)!;
        Assert.True(productClock.Enabled);
        var lastTick = Stopwatch.GetTimestamp();
        var maxTickGap = TimeSpan.Zero;
        var ticks = 0;
        productClock.Tick += (_, _) =>
        {
            var now = Stopwatch.GetTimestamp();
            var gap = Stopwatch.GetElapsedTime(lastTick, now);
            if (gap > maxTickGap) { maxTickGap = gap; }
            lastTick = now;
            ticks++;
        };
        var list = Descendants(form).OfType<ThemedFlowLayoutPanel>().Single();
        var cards = list.Controls.OfType<SoundCard>().ToArray();
        Assert.Equal(count, cards.Length);
        cards[0].EnsureDetailsCreated();
        Descendants(cards[0]).OfType<Button>().Single(button => button.Text.StartsWith("詳細", StringComparison.Ordinal)).PerformClick();
        var playbackClock = (Stopwatch)Field("_stopwatch").GetValue(form)!;
        var actualEvents = new List<double>();
        var cueStarts = 0;
        PlaybackEndReason? loopEnd = null;
        triggers.TriggerFired += (_, _) => actualEvents.Add(playbackClock.Elapsed.TotalMilliseconds);
        engine.PlaybackStarted += (_, args) => { if (args.SoundId == cue.Id) { Interlocked.Increment(ref cueStarts); } };
        engine.PlaybackEnded += (_, args) => { if (args.SoundId == loop.Id) { loopEnd = args.EndReason; } };
        await engine.PlayAsync(loop, path).WaitAsync(TimeSpan.FromSeconds(5));
        var input = Assert.IsAssignableFrom<ISampleProvider>(mixer);
        using var cancellation = new CancellationTokenSource();
        var render = Task.Run(async () =>
        {
            var buffer = new float[882];
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
            try
            {
                while (await timer.WaitForNextTickAsync(cancellation.Token)) { input.Read(buffer, 0, buffer.Length); }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        });
        try
        {
            for (var trial = 1; trial <= 3; trial++)
            {
                await ApplySettings(2, changeTheme: false, trial);
                await ApplySettings(1, changeTheme: false, trial);
                await ApplySettings(1, changeTheme: true, trial);
            }
            var emergency = Descendants(form).OfType<Button>().Single(button => button.Text == "緊急停止");
            var stopRequestedAt = Stopwatch.GetTimestamp();
            emergency.PerformClick();
            await ((Task)Field("_manualEmergencyStopTask").GetValue(form)!).WaitAsync(TimeSpan.FromSeconds(5));
            output.WriteLine($"RC01Stop {count} {Stopwatch.GetElapsedTime(stopRequestedAt).TotalMilliseconds:F2}ms reason={loopEnd}");
            Assert.Equal(PlaybackEndReason.StopAll, loopEnd);
            Assert.Empty(engine.GetActiveSoundIds());
            Assert.True(triggers.IsSuspended);
            form.CloseWithoutSavePromptForSmokeTest();
        }
        finally
        {
            cancellation.Cancel();
            await render.WaitAsync(TimeSpan.FromSeconds(5));
        }

        async Task ApplySettings(int columns, bool changeTheme, int trial)
        {
            WinFormsTest.Note($"settings with playback: {count} sounds, trial {trial}, {columns} columns, theme={changeTheme}");
            var previousCueStarts = Volatile.Read(ref cueStarts);
            var ticksBeforeOpen = ticks;
            var ticksAtConfirmation = 0;
            var suspendedAtConfirmation = false;
            var previousSamples = engine.GetSoundSamplesRead(loop.Id);
            var elapsed = new Stopwatch();
            var lastHeartbeat = 0.0;
            var largestGap = 0.0;
            var darkMode = manager.Current.Settings.DarkMode ^ changeTheme;
            var themeColor = changeTheme ? (darkMode ? "#A8FF30" : "#202020") : manager.Current.Project.ThemeColor;
            actualEvents.Clear();
            using var heartbeat = new System.Windows.Forms.Timer { Interval = 50 };
            heartbeat.Tick += (_, _) => RecordHeartbeat();
            using var dialogPoll = new System.Windows.Forms.Timer { Interval = 25 };
            Exception? dialogFailure = null;
            dialogPoll.Tick += (_, _) =>
            {
                var dialog = form.OwnedForms.OfType<SettingsDialog>().SingleOrDefault(window => window.Visible);
                if (dialog is null) { return; }
                dialogPoll.Stop();
                try
                {
                    ticksAtConfirmation = ticks;
                    suspendedAtConfirmation = triggers.IsSuspended;
                    var settingsFields = typeof(SettingsDialog);
                    ((NumericUpDown)settingsFields.GetField("_soundListColumns", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog)!).Value = columns;
                    ((CheckBox)settingsFields.GetField("_darkModeCheck", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog)!).Checked = darkMode;
                    ((TextBox)settingsFields.GetField("_themeColorText", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog)!).Text = themeColor;
                    triggers.ResetStopwatch();
                    playbackClock.Restart();
                    elapsed.Start();
                    heartbeat.Start();
                    WinFormsTest.Note($"settings OK: {count} sounds, trial {trial}, {columns} columns, theme={changeTheme}");
                    ((Button)dialog.AcceptButton!).PerformClick();
                }
                catch (Exception exception)
                {
                    dialogFailure = exception;
                    dialog.DialogResult = DialogResult.Cancel;
                    dialog.Close();
                }
            };
            dialogPoll.Start();
            var apply = (Task)Method("ShowSettings").Invoke(form, null)!;
            await apply.WaitAsync(TimeSpan.FromSeconds(25));
            var elapsedOnReturn = elapsed.Elapsed.TotalMilliseconds;
            await Task.Delay(550);
            RecordHeartbeat();
            heartbeat.Stop();
            playbackClock.Stop();
            var measuredColumns = cards[0].Top == cards[1].Top && cards[1].Left > cards[0].Left ? 2 : 1;
            output.WriteLine("RC01 " + JsonSerializer.Serialize(new
            {
                count,
                trial,
                phase = changeTheme ? "theme" : $"columns-{columns}",
                dpi = form.DeviceDpi,
                measured_columns = measuredColumns,
                card_width = cards[0].Width,
                apply_ms = elapsedOnReturn,
                ticks_before_ok = ticksAtConfirmation - ticksBeforeOpen,
                suspended_before_ok = suspendedAtConfirmation,
                product_max_gap_ms = maxTickGap.TotalMilliseconds,
                heartbeat_max_ms = largestGap,
                heartbeat_target_met = largestGap < heartbeatTargetMs,
                planned_ms = eventTime.TotalMilliseconds,
                actual_ms = actualEvents.ToArray(),
                cue_starts = Volatile.Read(ref cueStarts) - previousCueStarts,
                loop_end = loopEnd?.ToString(),
                suspended = triggers.IsSuspended,
                loop_samples = engine.GetSoundSamplesRead(loop.Id) - previousSamples
            }));
            Assert.Null(dialogFailure);
            Assert.False(dialogPoll.Enabled);
            Assert.Equal(columns, measuredColumns);
            Assert.All(cards, card => Assert.Equal(cards[0].Width, card.Width));
            Assert.Equal(darkMode, manager.Current.Settings.DarkMode);
            Assert.Equal(themeColor, manager.Current.Project.ThemeColor);
            Assert.InRange(Assert.Single(actualEvents), eventTime.TotalMilliseconds, eventTime.TotalMilliseconds + heartbeatLimitMs + 100);
            Assert.Equal(previousCueStarts + 1, Volatile.Read(ref cueStarts));
            Assert.Null(loopEnd);
            Assert.False(triggers.IsSuspended);
            Assert.Equal(pondex.Audio.PlaybackState.Playing, engine.GetState(loop.Id));
            Assert.True(engine.GetSoundSamplesRead(loop.Id) > previousSamples);
            Assert.InRange(largestGap, 0, heartbeatLimitMs);
            Assert.False(suspendedAtConfirmation);
            Assert.True(maxTickGap < TimeSpan.FromSeconds(5));

            void RecordHeartbeat()
            {
                var now = elapsed.Elapsed.TotalMilliseconds;
                largestGap = Math.Max(largestGap, now - lastHeartbeat);
                lastHeartbeat = now;
            }
        }
    }, timeout: TimeSpan.FromMinutes(3));

    private static MainForm CreateForm(ProjectManager manager, AudioEngine engine, TriggerEngine triggers,
        Func<AudioDeviceSnapshot> probe, string directory) =>
        new(manager, engine, new AudioDeviceManager(probe), triggers, new Logger(), directory, null, null,
            WinFormsTest.RememberDefaultOutput(directory, new Logger()))
        { ShowInTaskbar = false, Opacity = 0, Font = UiTheme.CreateFont(10F) };

    private static void Initialize(MainForm form)
    {
        // The Shown handler fits the window to the working area before UI operations.
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        form.Shown += (_, _) => shown.TrySetResult();
        form.Show();
        Pump(shown.Task);
        Pump((Task)Field("_outputConfigurationTask").GetValue(form)!);
        ((System.Windows.Forms.Timer)Field("_clockTimer").GetValue(form)!).Stop();
    }

    private static void Pump(Task task)
    {
        var deadline = Environment.TickCount64 + 12000;
        while (!task.IsCompleted && Environment.TickCount64 < deadline) { Application.DoEvents(); Thread.Yield(); }
        Assert.True(task.IsCompleted, "UI operation timed out");
        task.GetAwaiter().GetResult();
    }

    private static MethodInfo Method(string name) => typeof(MainForm).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static FieldInfo Field(string name) => typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static IEnumerable<Control> Descendants(Control root) => root.Controls.Cast<Control>().SelectMany(child => new[] { child }.Concat(Descendants(child)));
    private static string CreateWave(TestDirectory directory)
    {
        var path = directory.GetPath("test.wav");
        using var writer = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(44100, 1));
        for (var i = 0; i < 100; i++) { writer.WriteSample(0.05F); }
        return path;
    }
    private sealed class Logger : IAppLogger
    {
        public void Info(string message) { }
        public void Warning(string message) { }
        public void Error(string message, Exception? exception = null) { }
    }
    private sealed class BlockingStopOutput(ManualResetEventSlim entered, ManualResetEventSlim release) : IAudioOutput
    {
        public event EventHandler<StoppedEventArgs>? PlaybackStopped { add { } remove { } }
        public NAudio.Wave.PlaybackState PlaybackState { get; private set; }
        public void Play() => PlaybackState = NAudio.Wave.PlaybackState.Playing;
        public void Stop()
        {
            if (PlaybackState != NAudio.Wave.PlaybackState.Playing) { return; }
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) { throw new TimeoutException(); }
            PlaybackState = NAudio.Wave.PlaybackState.Stopped;
        }
        public void Dispose() { }
    }

    private sealed class Output : IAudioOutput
    {
        public event EventHandler<StoppedEventArgs>? PlaybackStopped { add { } remove { } }
        public NAudio.Wave.PlaybackState PlaybackState { get; private set; }
        public void Play() => PlaybackState = NAudio.Wave.PlaybackState.Playing;
        public void Stop() => PlaybackState = NAudio.Wave.PlaybackState.Stopped;
        public void Dispose() => Stop();
    }
}
