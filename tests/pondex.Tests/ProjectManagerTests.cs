using pondex.Project;

namespace pondex.Tests;

public sealed class ProjectManagerTests
{
    [Fact]
    public async Task RecoverySaveToOriginalName_PreservesBackupHashOnConflictAndSuccess()
    {
        using var directory = new TestDirectory();
        var path = directory.GetPath("show.pondex");
        var backup = path + ".bak";
        var serializer = new ProjectSerializer();
        await serializer.SaveAsync(backup, new ProjectModel { Project = new ProjectMetadata { Name = "復旧" } });
        await File.WriteAllTextAsync(path, "broken");
        byte[] BackupHash() => System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(backup));
        var original = BackupHash();
        using var manager = new ProjectManager(serializer);
        Assert.True(await manager.OpenAsync(backup));

        var destination = await ProjectSaveDestination.CaptureAsync(path, CancellationToken.None);
        await File.WriteAllTextAsync(path, "different broken version");
        await Assert.ThrowsAsync<IOException>(() => manager.SaveAsAsync(destination, null));
        Assert.Equal(original, BackupHash());

        await manager.SaveAsAsync(Path.Combine(Path.GetDirectoryName(path)!, ".", "show.pondex"));
        Assert.Equal("復旧", (await serializer.LoadAsync(path)).Project.Name);
        Assert.Equal(original, BackupHash());
        await manager.SaveAsync();
        Assert.Equal(original, BackupHash());
    }

    [Fact]
    public async Task OpeningBackupProtectsSourceAndCanSaveRecoveredProject()
    {
        using var directory = new TestDirectory();
        var backup = directory.GetPath("show.pondex.bak");
        var serializer = new ProjectSerializer();
        await serializer.SaveAsync(backup, new ProjectModel { Project = new ProjectMetadata { Name = "復旧" } });
        var original = await File.ReadAllBytesAsync(backup);
        using var manager = new ProjectManager(serializer);
        Assert.True(await manager.OpenAsync(backup));
        Assert.True(manager.RequiresSaveAs);
        Assert.True(manager.IsDirty);
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.SaveAsync());
        await manager.SaveAsAsync(directory.GetPath("recovered.pondex"));
        Assert.Equal(original, await File.ReadAllBytesAsync(backup));
        Assert.False(manager.IsDirty);
        Assert.Equal("復旧", manager.Current.Project.Name);
    }

    [Fact]
    public async Task OpeningCyclicPlaybackEventsDisablesThemAndProtectsSource()
    {
        using var directory = new TestDirectory();
        var source = directory.GetPath("cyclic.pondex");
        var recovered = directory.GetPath("resolved.pondex");
        var serializer = new ProjectSerializer();
        var a = new SoundDefinition { Group = "A", Loop = new() { Enabled = true } };
        var b = new SoundDefinition { Group = "B" };
        var c = new SoundDefinition { Group = "C" };
        var selfElapsed = Playback("self elapsed", a.Id, a.Id, TriggerType.SoundElapsed, TimeSpan.Zero);
        var selfEnded = Playback("self ended", b.Id, b.Id, TriggerType.SoundEnded);
        var forward = Playback("forward", a.Id, b.Id, TriggerType.SoundElapsed, TimeSpan.FromSeconds(2));
        var back = Playback("back", b.Id, Guid.Empty, TriggerType.SoundEnded);
        back.TargetGroup = "a";
        var normal = Playback("normal", b.Id, c.Id, TriggerType.SoundEnded);
        var disabled = Playback("disabled", c.Id, b.Id, TriggerType.SoundEnded);
        disabled.Enabled = false;

        await serializer.SaveAsync(source, new ProjectModel
        {
            Sounds = [a, b, c],
            Triggers = [selfElapsed, selfEnded, forward, back, normal, disabled]
        });
        var original = await File.ReadAllBytesAsync(source);

        using var manager = new ProjectManager(serializer);
        Assert.True(await manager.OpenAsync(source));
        Assert.True(manager.RequiresSaveAs);
        Assert.Single(manager.Current.Triggers, trigger => trigger.Enabled && trigger.Id == normal.Id);
        Assert.Equal(6, manager.Current.Triggers.Count);
        Assert.Equal(4, manager.Current.LoadWarnings.Count);
        foreach (var invalid in new[] { selfElapsed, selfEnded, forward, back })
        {
            Assert.False(Assert.Single(manager.Current.Triggers, trigger => trigger.Id == invalid.Id).Enabled);
            Assert.Contains(manager.Current.LoadWarnings, warning => warning.Contains(invalid.Memo, StringComparison.Ordinal)
                && warning.Contains("循環", StringComparison.Ordinal));
        }
        Assert.False(Assert.Single(manager.Current.Triggers, trigger => trigger.Id == disabled.Id).Enabled);
        Assert.True(manager.Current.Sounds[0].Loop.Enabled);
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.SaveAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.SaveAsAsync(source));
        await manager.SaveAsAsync(recovered);

        Assert.Equal(original, await File.ReadAllBytesAsync(source));
        Assert.True(await manager.OpenAsync(recovered));
        Assert.False(manager.RequiresSaveAs);
        Assert.Empty(manager.Current.LoadWarnings);
        Assert.Equal(normal.Id, Assert.Single(manager.Current.Triggers, trigger => trigger.Enabled).Id);
        Assert.Equal(back.TargetGroup, Assert.Single(manager.Current.Triggers, trigger => trigger.Id == back.Id).TargetGroup);

        static TriggerDefinition Playback(string memo, Guid from, Guid to, TriggerType type, TimeSpan? elapsed = null) =>
            new()
            {
                Memo = memo,
                Action = TriggerAction.Play,
                TriggerType = type,
                Enabled = true,
                TargetSoundId = to,
                Parameters = new() { SourceSoundId = from, Elapsed = elapsed }
            };
    }

    [Fact]
    public async Task SaveAsync_ClearsDirtyStateAndNotifiesHeaderConsumers()
    {
        using var directory = new TestDirectory();
        using var manager = new ProjectManager(new ProjectSerializer());
        var path = directory.GetPath("saved.pondex");
        await manager.SaveAsAsync(path);
        manager.MarkDirty();
        var notifications = 0;
        manager.ProjectChanged += (_, _) => notifications++;

        await manager.SaveAsync();

        Assert.False(manager.IsDirty);
        Assert.Equal(1, notifications);
    }

    [Fact]
    public async Task ReplaceSoundFile_StoresPathRelativeToProject()
    {
        using var directory = new TestDirectory();
        var projectPath = directory.GetPath("show.pondex");
        var audioPath = directory.GetPath(Path.Combine("audio", "replacement.wav"));
        Directory.CreateDirectory(Path.GetDirectoryName(audioPath)!);
        await File.WriteAllBytesAsync(audioPath, []);
        using var manager = new ProjectManager(new ProjectSerializer());
        await manager.SaveAsAsync(projectPath);
        var sound = manager.AddSound(directory.GetPath("old.wav"));

        manager.ReplaceSoundFile(sound, audioPath);

        Assert.Equal("audio/replacement.wav", sound.File);
        Assert.True(manager.IsDirty);
    }

    [Fact]
    public async Task SaveAsync_ValidatesSnapshotWithoutMutatingLiveModel()
    {
        using var directory = new TestDirectory();
        using var manager = new ProjectManager(new ProjectSerializer());
        var projectPath = directory.GetPath("show.pondex");
        var audioPath = directory.GetPath("sound.wav");
        await File.WriteAllBytesAsync(audioPath, []);
        await manager.SaveAsAsync(projectPath);
        var sound = manager.AddSound(audioPath);
        sound.Volume = 2.0f;
        manager.MarkDirty();

        await manager.SaveAsync();

        Assert.Equal(2.0f, sound.Volume);
        var saved = await new ProjectSerializer().LoadAsync(projectPath);
        Assert.Equal(1.0f, Assert.Single(saved.Sounds).Volume);
    }
}
